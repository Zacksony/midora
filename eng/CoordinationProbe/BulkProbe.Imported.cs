using System.Collections.Frozen;
using System.Diagnostics;
using System.Security.Cryptography;
using Midora.Application;
using Midora.Domain;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;

namespace Midora.CoordinationProbe;

internal static partial class BulkProbe
{
    // Optional real-world companion to synthetic deterministic benchmarks.
    // Only the controller accepts a path. Never pass it through the peer protocol.
    private const string FixtureSha = "948fdddfff2f050c1b4e70f240b6138e5ba10939030a82286e149ddcb93e6249";
    internal static void CopyFixture(string path, Fixtures files, out bool created)
    {
        created = false;
        files.Verify();
        using var input = File.OpenRead(path);
        if (input.Length != 144_175_201 || Convert.ToHexStringLower(SHA256.HashData(input)) != FixtureSha)
            throw new InvalidDataException("Expected the exact 9KX2 fixture described in BulkEditPerformance.md.");
        input.Position = 0;
        using var output = new FileStream(files.Copy, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        created = true;
        input.CopyTo(output);
    }

    private static (int, int) Imported(Fixtures files, string action, int n, Timer timer, Fingerprint hash)
    {
        files.Verify();
        var watch = Stopwatch.StartNew();
        using var project = MidiProjectImportService.ImportFile(files.Copy, "9KX2").Project;
        timer.ImportMs = watch.Elapsed.TotalMilliseconds;
        var track = project.PureMidiTracks.Single(t => t.Name == "MIDI Out #23");
        MidiSegment Current() => track.Segments.Single();
        var original = Current();
        using var compilation = new ProjectCompilationSession(project, executionMode: ProjectCompilationExecutionMode.Background,
            backgroundDebounce: TimeSpan.FromMinutes(10));
        using var doc = new ProjectDocumentSession(compilation);
        Watch(project, compilation, doc);
        timer.SessionMs = watch.Elapsed.TotalMilliseconds - timer.ImportMs;
        watch.Restart();
        long start = Math.Max(0, checked(168960 - original.ProjectStartTick + original.ContentOffsetTick));
        var ids = original.Notes.QueryValues(start, original.ContentEndTick)
            .Where(v => v.StartTick >= start).Take(n).Select(v => v.Id).ToFrozenSet();
        Require(ids.Count == n, "Not enough distinct notes in the real-world fixture");
        timer.SelectMs = watch.Elapsed.TotalMilliseconds;
        int count = original.Notes.Count;
        string before = Digest(original);
        timer.Start();
        var command = action switch
        {
            "quant" => QuantizeDirectMidiNotes(original.Id, ids, new(TimelineQuantizeGrid.FromCustomTicks(3))),
            "human" => HumanizeDirectMidiNotes(original.Id, ids,
                new(TimelineHumanizeField.Disabled, TimelineHumanizeField.Disabled, TimelineHumanizeField.Add(-5, 5), 123)),
            _ => throw new ArgumentException(action)
        };
        using var edit = doc.PrepareEdit(command, progress: timer);
        var selection = edit.PreparedSelection;
        var changes = edit.Prepared.Changes;
        timer.PreparationMs = timer.Elapsed;
        Require(doc.ExecutePrepared(edit).Changed, "No changes to imported notes");
        timer.Done();
        var result = Current();
        var selected = selection?.ResultSelectionIds ?? throw new InvalidDataException("Missing selection");
        // Formal-order collisions may also displace unselected incumbents.
        // Count differences alone cannot determine how many selected IDs survive.
        Require(selected.Count <= n && result.Notes.Count <= count - (n - selected.Count),
            $"Invalid count {count} -> {result.Notes.Count}, selected {n} -> {selected.Count}");
        using var expected = selected.GetEnumerator();
        // The canonical hash below still includes both orders and the complete trace.
        // A second, order-independent projection isolates any change to surviving
        // identities, source positions, values or selection across order policies.
        using var values = new Fingerprint();
        string after = Digest(result, id =>
        {
            if (ids.Contains(id)) Require(expected.MoveNext() && expected.Current == id,
                "Surviving selection differs from source order of live IDs.");
        }, values);
        foreach (var id in selected) values.Add(id.Value);
        timer.ImportedFields = values.Finish();
        Require(!expected.MoveNext(), "An unselected or deleted note entered the selection");
        Require(after != before, "Edit did not change any imported note");
        timer.History(doc, () => Current().Notes.Count, count, result.Notes.Count,
            () => Require(Digest(Current()) == before, "Imported Note undo"));
        Require(Digest(Current()) == after, "Imported Note redo");
        hash.SelectionAndTrace(selection, changes);
        foreach (var c in before) hash.Add(c);
        foreach (var c in after) hash.Add(c);
        return (result.Notes.Count, selected.Count);

        static string Digest(MidiSegment segment, Action<MidoraId>? visit = null, Fingerprint? values = null)
        {
            using var fingerprint = new Fingerprint();
            var notes = segment.Notes.CreateObjectSource();
            fingerprint.Add(notes.Count);
            for (int index = 0; index < notes.Count; ++index)
            {
                var v = notes.GetByOrdinal(index);
                visit?.Invoke(v.Id);
                values?.Add(v.Id.Value, v.StartTick, v.LengthTicks, v.Key, v.NoteOnVelocity, v.NoteOffVelocity);
                fingerprint.Add(v.Id.Value, v.StartTick, v.LengthTicks, v.Key, v.NoteOnVelocity, v.NoteOffVelocity,
                    v.NoteOnOrder, v.NoteOffOrder);
            }
            return fingerprint.Finish();
        }
    }
}
