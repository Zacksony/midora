global using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Compiler;
using Midora.Desktop;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["guard", var dir, var path] && !Directory.Exists(dir)
                && string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
                return MemoryGuard.Run([dir, "6144", "3072", Environment.ProcessPath!, typeof(Program).Assembly.Location, "run", path]);
            if (args is not ["run", var file]) throw new ArgumentException("guard NEW_OUTPUT FIXTURE");
            using var stream = File.OpenRead(file);
            if (Convert.ToHexStringLower(SHA256.HashData(stream)) != "948fdddfff2f050c1b4e70f240b6138e5ba10939030a82286e149ddcb93e6249")
                throw new InvalidDataException("Expected 9KX2 fixture.");
            MidoraProgramData.EnsureReadyAndProbe(MidoraProgramData.Resolve(AppContext.BaseDirectory));
            Run(file).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    // Only this fixed fixture has four consecutive, dense destination ticks.
    // Each starts with 24 releases then 24 attacks, with no spare labels.
    // The arrivals are earlier in the file and already release before attack.
    // Preserve each run's order: old releases, new releases, old attacks, new
    // attacks. The only room for the new labels is by shifting the suffix.
    private static DirectMidiNoteValue[] ExpectedLanding(DirectMidiNoteValue[] residents, DirectMidiNoteValue[] moved, long tick)
    {
        if (moved.Any(n => n.StartTick < tick || n.StartTick + n.LengthTicks >= tick + 4))
            throw new InvalidDataException("Expected all moved endpoints inside the four-tick landing.");
        var result = residents.Concat(moved).ToDictionary(n => n.Id);
        for (int i = 0; i < 4; i++)
        {
            long t = tick + i;
            long first = 897065 + 48L * i;
            var old = Ends(residents, t);
            var arrivals = Ends(moved, t);
            int releases = new[] { 0, 32, 32, 20 }[i];
            int attacks = new[] { 32, 32, 20, 0 }[i];
            if (old.Length != 48 || arrivals.Length != releases + attacks ||
                old.Where((x, j) => x.Order != first + j || x.On != (j >= 24)).Any() ||
                arrivals.Where((x, j) => x.Order >= first || x.On != (j >= releases)).Any())
                throw new InvalidDataException($"Unexpected source sequence at {t}.");
            long label = first;
            foreach (var e in old.Take(24).Concat(arrivals.Take(releases)).Concat(old.Skip(24)).Concat(arrivals.Skip(releases)))
            {
                var n = result[e.Id];
                result[e.Id] = e.On ? n with { NoteOnOrder = label } : n with { NoteOffOrder = label };
                label++;
            }
        }
        return result.Values.OrderBy(n => n.Id).ToArray();

        static (MidoraId Id, bool On, long Order)[] Ends(DirectMidiNoteValue[] area, long tick) =>
            area.Where(n => n.StartTick == tick).Select(n => (n.Id, On: true, Order: n.NoteOnOrder))
                .Concat(area.Where(n => n.StartTick + n.LengthTicks == tick).Select(n => (n.Id, On: false, Order: n.NoteOffOrder)))
                .OrderBy(e => e.Order).ThenBy(e => e.Id).ToArray();
    }

    private static async Task Run(string file)
    {
        await using var session = new DesktopSessionController(ApplicationPreferences.Default);
        await session.ImportMidiAsNewProjectAsync(file);
        var project = session.Project!;
        var trackId = project.PureMidiTracks.Single(t => t.Name == "MIDI Out #23").Id;
        MidiSegment Current() => session.Project!.PureMidiTracks.Single(t => t.Id == trackId).Segments.Single();
        var segment = Current();
        var owner = new TimelineObjectOwner(ProjectTimelineOwnerKind.DirectMidiSegment, segment.Id);
        var workspace = session.OpenSegment(segment.Id);
        const long start = 168960;
        var notes = segment.Notes.QueryValues(start, start + 128).Where(x => x.StartTick >= start && x.StartTick < start + 128)
            .DistinctBy(x => (x.StartTick, x.Key)).Take(128).ToArray();
        var ids = notes.Select(x => x.Id).ToArray();
        var dest = segment.Notes.QueryValues(start + 256, start + 384).Select(x => (x.StartTick, x.Key)).ToHashSet();
        var expected = notes.Where(n => !dest.Contains((n.StartTick + 256, n.Key))).Select(n => n.Id).ToHashSet();
        workspace.Selection.ApplyRange(ids, WorkspaceSelectionRangeMode.Replace,
            new(WorkspaceTimelineSelectionKind.DirectMidiNote, segment.Id));
        session.RefreshWorkspaceSelection(workspace);
        Check("original", ids.ToHashSet());
        const long landing = start + 256;
        DirectMidiNoteValue[] Area() => Current().Notes.QueryValues(landing - 1, landing + 5).OrderBy(n => n.Id).ToArray();
        var before = Area();
        Move(30000);
        Check("empty", ids.ToHashSet());
        Move(256 - 30000);
        Check("collision", expected);
        if (ids.Length != 128 || expected.Count != 84 || Current().Notes.Count != 1_824_592)
            throw new InvalidOperationException("Unexpected fixture or collision baseline.");
        var survivors = notes.Where(n => expected.Contains(n.Id))
            .Select(n => n with { StartTick = n.StartTick + 256 }).OrderBy(n => n.Id).ToArray();
        var exact = ExpectedLanding(before, survivors, landing);
        VerifyNotes();
        session.Undo();
        if (!before.SequenceEqual(Area()))
            throw new InvalidOperationException("Undo did not restore the destination's original endpoint orders.");
        Check("undo", ids.ToHashSet());
        session.Redo();
        Check("redo", expected);
        VerifyNotes();

        using var expression = BatchEditExpressionProgram.Compile(new Dictionary<BatchEditField, string?>
        {
            [BatchEditField.Velocity] = "=128-v0", [BatchEditField.Tick] = null,
            [BatchEditField.Gate] = null, [BatchEditField.KeyNumber] = null
        });

        var sid = segment.Id;
        var kinds = new[] { "copy", "cut", "delete", "scale", "flip-horizontal", "flip-vertical",
            "transpose", "batch-edit", "humanize", "split", "join", "quantize", "properties",
            "left-edge", "right-edge", "move", "copy-drag" };
        foreach (string kind in kinds)
        {
            var selected = workspace.Selection.SharedIds;
            using var copy = kind is "copy" or "cut"
                ? ProjectObjectClipboard.CopyDirectMidiNotes(session.Document!, sid, selected) : null;
            if (copy is not null && copy.ObjectCount != expected.Count)
                throw new InvalidOperationException("Incorrect clipboard object count.");
            if (kind == "copy")
            {
                Check(kind, expected);
                continue;
            }
            IProjectEditCommand command = kind switch
            {
                "cut" => DeleteDirectMidiNotes(sid, selected),
                "delete" => DeleteTimelineObjects(owner, selected),
                "scale" => ScaleDirectMidiNotes(sid, selected, 2),
                "flip-horizontal" => FlipDirectMidiNotesHorizontal(sid, selected),
                "flip-vertical" => FlipDirectMidiNotesVertical(sid, selected),
                "transpose" => TransposeDirectMidiNotes(sid, selected, -3),
                "batch-edit" => BatchEditDirectMidiNotes(sid, selected, expression),
                "humanize" => HumanizeDirectMidiNotes(sid, selected,
                    new(TimelineHumanizeField.Disabled, TimelineHumanizeField.Disabled, TimelineHumanizeField.Add(-5, 5), 123)),
                "split" => SplitDirectMidiNotes(sid, selected,
                    new() { Mode = NoteSplitMode.FixedPieceLength, FixedPieceLengthTicks = 2 }),
                "join" => JoinDirectMidiNotes(sid, selected, new()),
                "quantize" => QuantizeDirectMidiNotes(sid, selected, new(TimelineQuantizeGrid.FromCustomTicks(3))),
                "properties" => SetDirectMidiNoteValues(sid, selected, noteOnVelocity: 71),
                "left-edge" => AdjustDirectMidiNoteEdges(sid, selected, -1, 0),
                "right-edge" => AdjustDirectMidiNoteEdges(sid, selected, 0, 2),
                "move" => MoveDirectMidiNotes(sid, selected, 30000, 0),
                "copy-drag" => DuplicateDirectMidiNotes(sid, selected, 30000, 0),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            using var lifetime = command as IDisposable;
            using var plan = session.PrepareProjectEdit(command, workspace);
            var changed = session.ExecutePreparedPreservingWorkspaceSelection(plan, workspace,
                command as ITimelineSelectionResultEditCommand).Changed;
            session.RefreshWorkspaceSelection(workspace);
            var actual = workspace.Selection.SharedIds;
            if (ProjectTimelineObjectSelection.ReadMembers(project, owner, actual).Count() != actual.Count)
                throw new InvalidOperationException("Invalid result for " + kind);
            if (kind is "delete" or "cut" && (actual.Count != 0 || Current().Notes.Count != 1_824_592 - expected.Count))
                throw new InvalidOperationException("Incorrect deletion result: " + kind);
            int wantedCount = kind switch
            {
                "cut" or "delete" => 0, "flip-vertical" => 54, "transpose" => 31,
                "join" => 32, "quantize" => 64, _ => expected.Count
            };
            // In this fixture all survivors are too short to cut at two ticks.
            if (changed != (kind != "split") || actual.Count != wantedCount
                || (kind == "copy-drag" ? actual.Any(expected.Contains)
                    : kind is not ("join" or "split") && !actual.IsSubsetOf(selected)))
                throw new InvalidOperationException($"Unexpected {kind} result: changed={changed}, selected={actual.Count}.");
            Console.WriteLine(JsonSerializer.Serialize(new { operation = kind, changed, selected = actual.Count }));
            if (changed) session.Undo();
            Check("after-" + kind, expected);
            VerifyNotes();
        }
        // Use the same desktop clipboard transaction as Ctrl+C/X/V. Its
        // storage belongs to this isolated probe, never to a running editor.
        string privateRoot = Path.Combine(AppContext.BaseDirectory, ".tmp", "slot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(privateRoot);
        try
        {
            var paths = MidoraProgramData.Resolve(privateRoot);
            MidoraProgramData.EnsureReadyAndProbe(paths);
            var slot = new MusicSlot(paths);
            var endpoint = new MusicEndpoint(ProjectObjectClipboardKind.DirectMidiNotes, sid);
            foreach (bool cut in new[] { false, true })
            {
                var result = await InTask(() => session.CopyMusicAsync(slot, workspace, endpoint, cut));
                var current = slot.Query();
                if (result.Outcome != (cut ? MusicOutcome.Cut : MusicOutcome.Copied)
                    || result.Reason is not null || current.Timeline?.Count != expected.Count)
                    throw new InvalidOperationException("Clipboard did not publish all survivors.", result.Reason);
                if (cut)
                {
                    if (workspace.Selection.Ids.Count != 0 || Current().Notes.Count != 1_824_592 - survivors.Length)
                        throw new InvalidOperationException("Cut did not remove exactly the survivors.");
                    session.Undo();
                }
                Check(cut ? "clipboard-cut" : "clipboard-copy", expected);
                VerifyNotes();
            }
            var observed = slot.Query();
            const long pasteTick = 210000;
            await InTask(() => session.PasteMusicAsync(slot, workspace, endpoint, observed, pasteTick));
            var pasted = workspace.Selection.SharedIds;
            if (pasted.Count != survivors.Length || pasted.Any(expected.Contains))
                throw new InvalidOperationException("Paste must select only the new IDs.");
            var pasteNotes = Current().Notes.QueryValues(pasteTick, pasteTick + 128)
                .Where(n => pasted.Contains(n.Id)).ToArray();
            var origin = survivors.Min(n => n.StartTick);
            if (!survivors.Select(n => (Tick: n.StartTick - origin, n.Key, n.LengthTicks, n.NoteOnVelocity, n.NoteOffVelocity))
                .Order().SequenceEqual(pasteNotes.Select(n => (Tick: n.StartTick - pasteTick,
                    n.Key, n.LengthTicks, n.NoteOnVelocity, n.NoteOffVelocity)).Order()))
                throw new InvalidOperationException("Pasted note values do not match the survivors.");
            session.Undo();
            Check("clipboard-paste-undo", expected);
            VerifyNotes();
        }
        finally
        {
            Directory.Delete(privateRoot, recursive: true);
        }
        Console.WriteLine(JsonSerializer.Serialize(new { complete = true, operations = kinds.Length,
            survivors = survivors.Length, privateClipboard = true }));

        async Task<T> InTask<T>(Func<Task<T>> action)
        {
            var task = session.BeginTask("Clipboard check", canCancel: true);
            try { return await action(); }
            finally { session.CompleteTask(task, "Finished"); }
        }

        void VerifyNotes()
        {
            if (Current().Notes.Count != 1_824_592 || !exact.SequenceEqual(Area()))
                throw new InvalidOperationException("Unexpected destination, endpoint order, surviving note values or track count.");
        }

        void Move(long delta)
        {
            var command = MoveDirectMidiNotes(segment.Id, workspace.Selection.SharedIds, delta, 0);
            using var staged = session.PrepareProjectEdit(command, workspace);
            session.ExecutePreparedPreservingWorkspaceSelection(staged, workspace);
            session.RefreshWorkspaceSelection(workspace);
        }

        void Check(string stage, HashSet<MidoraId> wanted)
        {
            var selected = workspace.Selection.SharedIds;
            var pair = ObjectPropertiesProjection.ReadMultiSelection(project, ObjectPropertiesSelectionContext.Capture(workspace), default, null);
            var found = ProjectTimelineObjectSelection.ReadMembers(project, owner, selected).Select(x => x.Id).ToHashSet();
            Console.WriteLine(JsonSerializer.Serialize(new { stage, size = Current().Notes.Count, selected = selected.Count,
                live = found.Count, expected = wanted.Count, pair.Title, pair.Context, pair.HasEditableFields }));
            string[] keys = ["start", "length", "key", "onVelocity", "offVelocity"];
            if (!wanted.SetEquals(selected) || !wanted.SetEquals(found) || !pair.HasEditableFields
                || workspace.Selection.Primary is not { } primary || !wanted.Contains(primary)
                || workspace.Selection.Anchor is not { } anchor || !wanted.Contains(anchor)
                || !pair.Fields.Where(f => f.IsEditable).Select(f => f.Key).ToHashSet()
                    .SetEquals(keys.Select(k => "batch.midiNote." + k)))
                throw new InvalidOperationException("Incorrect selection after " + stage);
        }
    }
}
