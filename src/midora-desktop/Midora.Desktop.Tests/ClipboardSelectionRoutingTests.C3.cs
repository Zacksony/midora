using System.IO;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.CoordinationProbe;
using Midora.Desktop.Presentation.Interaction;
using Midora.Compiler;
using Midora.Domain;
using Midora.MidiExport;
using Xunit;
using Kind = Midora.Application.ProjectObjectClipboardKind;
using Site = Midora.Desktop.MusicCommandContext.Site;

namespace Midora.Desktop.Tests;

public sealed partial class ClipboardSelectionRoutingTests
{
    [Fact]
    public async Task C3MixedWrapperRequiresExplicitPartitionAndInstrumentAcceptsAnUnselectedRoot()
    {
        using var storage = new PrivateSlot();
        string root = storage.Paths.TemporaryRoot;
        await MusicSamples.CreateTrioAsync(root);
        await using var a = new DesktopSessionController();
        await using var b = new DesktopSessionController();
        await a.OpenProjectAsync(Path.Combine(root, "A-480.midora"));
        await b.OpenProjectAsync(Path.Combine(root, "B-480.midora"));
        var midi = a.Project!.PureMidiTracks.Single().Segments.Single();
        var roll = a.OpenSegment(midi.Id);
        var members = midi.InstrumentChanges.Values.Single().MemberIds;
        roll.Selection.ApplyRange(members.Append(midi.Notes.First().Id).ToArray(), WorkspaceSelectionRangeMode.Replace);
        var inst = MusicCommandContext.For(a.Document, roll, Site.Inst)!.Value;
        var selection = TimelineObjectSelection.Capture(a.Project, inst.Owner, roll.Selection.SharedIds);
        Assert.True(selection.IsMixed);
        Assert.Equal(MusicCommandContext.Mixed, inst.Copy(a.Document!, roll, false, false, out _, selection).Reason);
        Assert.True(inst.Copy(a.Document!, roll, false, true, out var rootSource, selection, false).Allowed);
        Assert.Equal(Kind.InstrumentChanges, rootSource.Family);
        Assert.False(inst.Copy(a.Document!, roll, true, true, out _, selection, false).Allowed);
        var notePart = MusicCommandContext.Capture(a.Document, roll)!.Value;
        Assert.True(notePart.Copy(a.Document!, roll, false, true, out var notes, selection, true).Allowed);
        Assert.Equal(Kind.DirectMidiNotes, notes.Family);
        var host = a.Project.EventInstruments.Single();
        var from = a.OpenInstrument(host.Id);
        var id = host.SubVoices.Single().Id;
        from.Selection.Replace(id);
        var source = MusicCommandContext.For(a.Document, from, Site.Structure, id)!.Value;
        await new Exchange(a, storage.Slot).Copy(source);
        var into = b.OpenInstrument(b.Project!.EventInstruments.Single().Id);
        into.Selection.Clear();
        var empty = MusicCommandContext.For(b.Document, into, Site.Structure)!.Value;
        Assert.False(empty.Copy(b.Document!, into, false, false, out _).Allowed);
        Assert.False(empty.Paste(b.Document!, storage.Slot.Query(), true, out _).Allowed);
        var target = new Exchange(b, storage.Slot);
        await target.Paste(empty, questions: new(_ => null, _ => true, _ => false, _ => false));
        var voices = b.Project.EventInstruments.Single().SubVoices;
        Assert.Equal(2, voices.Count);
        Assert.Equal(voices[1].Id, into.Selection.Primary);
        b.Undo();
        Assert.Single(b.Project.EventInstruments.Single().SubVoices);
    }

    private sealed class Exchange(DesktopSessionController session, MusicSlot slot)
    {
        public TimelineWorkspaceViewModel Arrangement => session.OpenArrangement();

        public MusicCommandContext Header(MidoraId? id = null)
        {
            var view = Arrangement;
            view.SelectedArrangementTrackId = id;
            return MusicCommandContext.For(session.Document, view, Site.Header, id)!.Value;
        }

        public MusicCommandContext Browser(MidoraId? id = null)
        {
            var view = Arrangement;
            view.SelectedBrowserInstrumentId = id;
            return MusicCommandContext.For(session.Document, view, Site.Browser, id)!.Value;
        }

        public async Task Copy(MusicCommandContext request, bool cut = false)
        {
            var workspace = session.ActiveWorkspace!;
            request.Copy(session.Document!, workspace, cut, false, out var endpoint).Require();
            var result = await InTask(session, () => session.CopyMusicAsync(slot, workspace, endpoint, cut,
                single: request.Single, deletionConfirmed: true, validate: () => request.Matches(session.Document, session.ActiveWorkspace), origin: request));
            Assert.Equal(cut ? MusicOutcome.Cut : MusicOutcome.Copied, result.Outcome);
        }

        public async Task Paste(MusicCommandContext request, MusicTimingMode mode = MusicTimingMode.PreserveBeats,
            MusicPrompts? questions = null)
        {
            var current = slot.Query();
            request.Paste(session.Document!, current, false, out var endpoint, mode).Require();
            var result = await InTask(session, () => session.PasteMusicAsync(slot, session.ActiveWorkspace!, endpoint,
                current, request.Tick, mode: mode, prompts: questions,
                validate: () => request.Matches(session.Document, session.ActiveWorkspace), origin: request));
            Assert.True(result.Changed);
        }
    }

    [Fact]
    public async Task MixedTracksPreserveSelectionAndInsertOnceAfterThePrimaryInBothHeaderHosts()
    {
        using var storage = new PrivateSlot();
        string root = storage.Paths.TemporaryRoot;
        await MusicSamples.CreateTrioAsync(root);
        await using var session = new DesktopSessionController();
        await session.OpenProjectAsync(Path.Combine(root, "A-480.midora"));
        var exchange = new Exchange(session, storage.Slot);
        var p = session.Project!;
        var original = p.ArrangementTracks.ToArray();
        Assert.Equal(2, original.Length);
        var headers = exchange.Arrangement.TrackHeaders;
        var view = session.OpenSegment(p.Tracks[0].Segments[0].Id);
        view.ShowTracks = true;
        headers.Select(original.Select(t => t.TrackId).ToArray(), original[0].TrackId);
        MusicCommandContext Context() =>
            MusicCommandContext.For(session.Document, view, Site.Header, headers.SelectedTrackId)!.Value;
        var source = Context();
        Assert.Equal(Kind.MixedTracks, source.Fixed.Family);
        await exchange.Copy(source);
        Assert.Equal(Kind.MixedTracks, storage.Slot.Query().Objects?.Family);
        await exchange.Paste(Context());
        Assert.Same(view, session.ActiveWorkspace);
        Assert.Equal(4, p.ArrangementTracks.Count);
        var copies = p.ArrangementTracks.Skip(1).Take(2).ToArray();
        Assert.Equal(original.Select(t => t.Kind), copies.Select(t => t.Kind));
        Assert.True(headers.SelectedIds.SetEquals(copies.Select(t => t.TrackId)));
        Assert.Empty(view.Selection.Ids);
        Assert.Single(p.EventInstruments);
        Assert.Equal(2, p.EventInstrumentUsages.Count);
        session.Undo();
        Assert.True(headers.SelectedIds.SetEquals(original.Select(t => t.TrackId)));
        session.Redo();
        Assert.True(headers.SelectedIds.SetEquals(copies.Select(t => t.TrackId)));
        var arrangement = exchange.Arrangement;
        await exchange.Copy(MusicCommandContext.For(session.Document, arrangement, Site.Header,
            headers.SelectedTrackId)!.Value, cut: true);
        Assert.Equal(original, p.ArrangementTracks);
        Assert.Empty(headers.SelectedIds);
        session.Undo();
        Assert.True(headers.SelectedIds.SetEquals(copies.Select(t => t.TrackId)));
    }

    [Fact]
    public async Task C3HeadersIsolateDependenciesKeepRootSelectionAndHistoryAfterClear()
    {
        using var storage = new PrivateSlot();
        string root = storage.Paths.TemporaryRoot;
        await MusicSamples.CreateTrioAsync(root);
        await using var b = new DesktopSessionController();
        await b.OpenProjectAsync(Path.Combine(root, "B-480.midora"));
        var dst = new Exchange(b, storage.Slot);
        var project = b.Project!;
        var original = project.Tracks.Single().Id;
        var existing = project.EventInstruments.Single();
        var before = dst.Header(original);
        PureMidiTrack added;
        await using (var a = new DesktopSessionController())
        {
            await a.OpenProjectAsync(Path.Combine(root, "A-480.midora"));
            var src = new Exchange(a, storage.Slot);
            await src.Copy(src.Header(a.Project!.Tracks.Single().Id));
            await dst.Paste(before);
            Assert.False(before.Matches(b.Document, b.ActiveWorkspace));
            var first = dst.Arrangement.SelectedArrangementTrackId;
            Assert.NotNull(first);
            Assert.NotEqual(original, first);
            Assert.Empty(dst.Arrangement.Selection.Ids);
            b.Undo();
            Assert.Equal(original, dst.Arrangement.SelectedArrangementTrackId);
            b.Redo();
            Assert.Equal(first, dst.Arrangement.SelectedArrangementTrackId);
            await dst.Paste(dst.Header(first));
            Assert.Equal(3, project.Tracks.Count);
            Assert.Equal(3, project.EventInstruments.Count);
            Assert.Equal(48, existing.RootNote);
            Assert.Equal(3, project.EventInstruments.SelectMany(i => i.MappingFunctions).Select(f => f.Id).Distinct().Count());
            foreach (var host in project.EventInstruments.Where(i => i.Id != existing.Id))
            {
                Assert.Equal(60, host.RootNote);
                var function = host.MappingFunctions.Single().Id;
                Assert.Equal(function, host.ParameterMappings.Single().Steps.Single().MappingFunctionId);
                Assert.Contains(host.SubVoices.Single().EventMappings, m => m.Steps.Any(s => s.MappingFunctionId == function));
            }
            await src.Copy(src.Header(a.Project.PureMidiTracks.Single().Id));
            await dst.Paste(dst.Header());
            added = project.PureMidiTracks.Single(t => t.Id == dst.Arrangement.SelectedArrangementTrackId);
            Assert.Equal(a.Project.PureMidiTracks.Single().Color, added.Color);
            Assert.Single(added.Segments.Single().InstrumentChanges.Values);
            Assert.Equal(MidiChannelRootRoutingMode.Auto, project.MidiChannelRoots.Single(r => r.Id == added.MidiChannelRootId).RoutingMode);
            Assert.Single(project.MidiChannelRoots, r => r.RoutingMode == MidiChannelRootRoutingMode.Fixed);
            await src.Copy(src.Browser(a.Project.EventInstruments.Single().Id));
        }
        await dst.Paste(dst.Browser(existing.Id));
        var pasted = dst.Arrangement.SelectedBrowserInstrumentId;
        Assert.NotNull(pasted);
        Assert.NotEqual(existing.Id, pasted);
        Assert.Equal(4, project.EventInstruments.Count);
        Assert.Equal(5, project.ArrangementTracks.Count);
        Assert.True(storage.Slot.Clear(storage.Slot.Query()));
        b.Undo();
        Assert.Equal(existing.Id, dst.Arrangement.SelectedBrowserInstrumentId);
        b.Redo();
        Assert.Equal(pasted, dst.Arrangement.SelectedBrowserInstrumentId);
        var saved = Path.Combine(root, "reopen.midora");
        await b.SaveCopyAsync(saved, false);
        await using var check = new DesktopSessionController();
        await check.OpenProjectAsync(saved);
        Assert.Equal(4, check.Project!.EventInstruments.Count);
        Assert.Equal(5, check.Project.ArrangementTracks.Count);
        Assert.Equal(2, check.Project.Tracks.Count(t => t.Segments.Single().ParameterLanes.Count == 1));
        await dst.Copy(dst.Header(added.Id), cut: true);
        Assert.Null(dst.Arrangement.SelectedArrangementTrackId);
        b.Undo();
        Assert.Equal(added.Id, dst.Arrangement.SelectedArrangementTrackId);
        b.Redo();
        Assert.Null(dst.Arrangement.SelectedArrangementTrackId);
    }

    [Fact]
    public async Task C3SuppliedProjectsKeepTicksOrBeatsForNotesAndEntireLogicalTrack()
    {
        using var storage = new PrivateSlot();
        string root = storage.Paths.TemporaryRoot;
        await MusicSamples.CreateTrioAsync(root);
        await using var a = new DesktopSessionController();
        await using var c = new DesktopSessionController();
        await a.OpenProjectAsync(Path.Combine(root, "A-480.midora"));
        await c.OpenProjectAsync(Path.Combine(root, "C-960.midora"));
        var src = new Exchange(a, storage.Slot);
        var dst = new Exchange(c, storage.Slot);
        static byte[] Export(MidoraProject project)
        {
            using var compiler = new MidoraCompiler();
            var compilation = new MidiExportCompilationCoordinator(compiler).Compile(new()
            {
                Project = project, Mode = MidiExportMode.WholeProject, Routing = MidiExportRoutingStrategy.Compact,
                StartTick = 0, EndTick = 3840
            });
            Assert.True(compilation.Succeeded);
            var result = CanonicalMidiFileExporter.EncodeWholeProject(new()
            {
                CompiledResult = compilation.CompiledResult, ConductorTrackName = "C-960", LogicalTracks = compilation.Layouts
            });
            Assert.True(result.Succeeded);
            return result.FileBytes;
        }
        var source = a.Project!.PureMidiTracks.Single().Segments.Single();
        var target = c.Project!.PureMidiTracks.Single().Segments.Single();
        var from = a.OpenSegment(source.Id);
        var to = c.OpenSegment(target.Id);
        Assert.False(to.EditorSettings.SnapEnabled);
        from.Selection.ApplyRange(source.Notes.Select(n => n.Id).ToArray(),
            Midora.Desktop.Presentation.Interaction.WorkspaceSelectionRangeMode.Replace,
            new(Midora.Desktop.Presentation.Interaction.WorkspaceTimelineSelectionKind.DirectMidiNote, source.Id));
        await src.Copy(MusicCommandContext.Capture(a.Document, from)!.Value);
        foreach (var mode in Enum.GetValues<MusicTimingMode>())
        {
            int factor = mode == MusicTimingMode.KeepTicks ? 1 : 2;
            to.EditCursorTick = 1000;
            var frozen = MusicCommandContext.Capture(c.Document, to)!.Value;
            to.EditCursorTick = 1500;
            await dst.Paste(frozen, mode);
            Assert.Equal(2, to.Selection.Ids.Count);
            var notes = c.Project.PureMidiTracks.Single().Segments.Single().Notes.Where(n => to.Selection.IdSet.Contains(n.Id)).OrderBy(n => n.StartTick);
            Assert.Equal([(1000L, 120L * factor), (1000L + 240 * factor, 60L * factor)],
                notes.Select(n => (n.StartTick, n.LengthTicks)));
            await using var reference = new DesktopSessionController();
            string baseline = Path.Combine(root, $"manual-{mode}.midora");
            File.Copy(Path.Combine(root, "C-960.midora"), baseline);
            await reference.OpenProjectAsync(baseline);
            var dest = reference.Project!.PureMidiTracks.Single().Segments.Single().Id;
            reference.Execute(ProjectDomainEditCommands.CreateDirectMidiNote(dest, 1000, 120 * factor, 60, 100));
            reference.Execute(ProjectDomainEditCommands.CreateDirectMidiNote(dest, 1000 + 240 * factor, 60 * factor, 64, 80));
            Assert.Equal(Export(reference.Project), Export(c.Project));
            c.Undo();
            Assert.Single(c.Project.PureMidiTracks.Single().Segments.Single().Notes);
        }
        await src.Copy(src.Header(a.Project.Tracks.Single().Id));
        var state = c.Document!.CurrentStateId;
        var current = storage.Slot.Query();
        foreach (var mode in Enum.GetValues<MusicTimingMode>())
        {
            var entry = dst.Header();
            Assert.True(entry.Paste(c.Document, current, false, out _, mode).Allowed);
            Assert.False(entry.Paste(c.Document, current, true, out _, mode).Allowed);
            Assert.True(c.Document.CanRedo);
            await dst.Paste(entry, mode);
            int factor = mode == MusicTimingMode.KeepTicks ? 1 : 2;
            var track = c.Project.Tracks.Last();
            Assert.Equal(track.Id, dst.Arrangement.SelectedArrangementTrackId);
            var segment = Assert.Single(track.Segments);
            Assert.Equal(1920 * factor, segment.LengthTicks);
            Assert.Equal(720 * factor, segment.Notes.Single().LengthTicks);
            var lane = Assert.Single(segment.ParameterLanes);
            Assert.Equal(48 * factor, lane.Points.Single().Tick);
            Assert.Equal(100, lane.Points.Single().Value);
            var host = c.Project.EventInstruments.Last();
            Assert.Equal(host.LogicalParameters.Single().Id, lane.ParameterId);
            Assert.Equal(60, host.RootNote);
            Assert.Equal(120 * factor, host.LoopStartTick);
            Assert.Equal(360 * factor, host.LoopEndTick);
            Assert.Equal(360 * factor, host.SubVoices.Single().Events.Single().LengthTicks);
            Assert.Equal("value * 0.9", host.MappingFunctions.Single().Body);
            Assert.Equal(48, c.Project.EventInstruments.First().RootNote);
            c.Undo();
            Assert.Equal(state, c.Document.CurrentStateId);
            Assert.True(c.Document.CanRedo);
            Assert.Single(c.Project.Tracks);
        }
        await using var b = new DesktopSessionController();
        await b.OpenProjectAsync(Path.Combine(root, "B-480.midora"));
        var same = new Exchange(b, storage.Slot);
        await same.Paste(same.Header());
        Assert.Equal(2, b.Project!.Tracks.Count);
    }
    [Fact]
    public async Task C3hRiskSamplesConfirmOnceCancelAndRetryWithoutDamagingHistory()
    {
        using var storage = new PrivateSlot();
        string root = storage.Paths.TemporaryRoot;
        await MusicSamples.CreateTrioAsync(root);
        await MusicSamples.CreateTimingAsync(root);
        await using var d = new DesktopSessionController();
        await using var b = new DesktopSessionController();
        await d.OpenProjectAsync(Path.Combine(root, "D-960.midora"));
        await b.OpenProjectAsync(Path.Combine(root, "B-480.midora"));
        var src = new Exchange(d, storage.Slot);
        var dst = new Exchange(b, storage.Slot);
        int calls = 0;
        bool accept = false;
        MusicPrompts prompts = new(_ => null, _ => false, _ => false, r =>
        {
            calls++;
            Assert.Contains("Clock dynamics", MainWindow.DescribeStructureRisks(r.Structure));
            Assert.Equal(1, r.Structure!.ActiveTimeSources);
            return accept;
        });
        var state = b.Document!.CurrentStateId;
        await src.Copy(src.Header(d.Project!.Tracks[0].Id));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dst.Paste(dst.Header(), questions: prompts));
        Assert.Equal(state, b.Document.CurrentStateId);
        accept = true;
        await dst.Paste(dst.Header(), questions: prompts);
        var added = b.Project!.EventInstruments.Last();
        Assert.Equal(60, added.SubVoices.Single().Events.Single().Tick);
        Assert.Equal("value + context.TemplateTick / 120", added.MappingFunctions.Single().Body);
        b.Undo();
        await src.Copy(src.Header(d.Project.Tracks[1].Id));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => dst.Paste(dst.Header(), questions: prompts));
        Assert.Contains("Loop", MainWindow.MusicFailure(error));
        Assert.Equal(state, b.Document.CurrentStateId);
        Assert.True(b.Document.CanRedo);
        Assert.Single(b.Project.Tracks);
        Assert.Single(b.Project.EventInstruments);
        await dst.Paste(dst.Header(), MusicTimingMode.KeepTicks, prompts);
        Assert.Equal(2, b.Project.EventInstruments.Last().LoopEndTick);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task C3ExplicitParameterMappingAndStructureReviewAreAtomic()
    {
        using var storage = new PrivateSlot();
        string root = storage.Paths.TemporaryRoot;
        await MusicSamples.CreateTrioAsync(root);
        await using var a = new DesktopSessionController();
        await using var b = new DesktopSessionController();
        await a.OpenProjectAsync(Path.Combine(root, "A-480.midora"));
        await b.OpenProjectAsync(Path.Combine(root, "B-480.midora"));
        var src = new Exchange(a, storage.Slot);
        var dst = new Exchange(b, storage.Slot);
        var aHost = a.Project!.EventInstruments.Single();
        var bHost = b.Project!.EventInstruments.Single();
        var from = a.OpenInstrument(aHost.Id);
        var to = b.OpenInstrument(bHost.Id);
        from.Selection.Replace(aHost.ParameterMappings.Single().Id);
        to.Selection.Replace(bHost.ParameterMappings.Single().Id);
        var first = MusicCommandContext.For(a.Document, from, Site.Structure, from.Selection.Primary)!.Value;
        var second = MusicCommandContext.For(b.Document, to, Site.Structure, to.Selection.Primary)!.Value;
        await src.Copy(first);
        bool accept = false;
        int structures = 0, pairs = 0;
        MusicPrompts answers = new(question =>
        {
            pairs++;
            Assert.Equal("Expression", question.SourceName);
            return accept ? question.Options.Single().Id : null;
        }, question =>
        {
            structures++;
            Assert.Equal(1, question.ReplacedSteps);
            return accept;
        }, _ => false, _ => false);
        var original = b.Document!.CurrentStateId;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dst.Paste(second, questions: answers));
        Assert.Equal(original, b.Document.CurrentStateId);
        Assert.Single(bHost.MappingFunctions);
        accept = true;
        await dst.Paste(second, questions: answers);
        Assert.Equal(2, structures);
        Assert.Equal(second.Single, to.Selection.Primary);
        Assert.Equal(2, b.Project.EventInstruments.Single().MappingFunctions.Count);
        b.Undo();
        Assert.Single(b.Project.EventInstruments.Single().MappingFunctions);
        var aSegment = a.Project.Tracks.Single().Segments.Single();
        var bSegment = b.Project.Tracks.Single().Segments.Single();
        var lane = aSegment.ParameterLanes.Single();
        var av = a.OpenSegment(aSegment.Id);
        var bv = b.OpenSegment(bSegment.Id);
        av.Selection.Replace(lane.Id);
        await src.Copy(MusicCommandContext.For(a.Document, av, Site.WholeLane, lane.Id)!.Value);
        var target = MusicCommandContext.Capture(b.Document, bv, here: 148)!.Value;
        accept = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dst.Paste(target, questions: answers));
        Assert.Empty(b.Project.Tracks.Single().Segments.Single().ParameterLanes);
        Assert.Equal(original, b.Document.CurrentStateId);
        accept = true;
        await dst.Paste(target, questions: answers);
        Assert.Equal(2, pairs);
        var added = b.Project.Tracks.Single().Segments.Single().ParameterLanes.Single();
        Assert.Equal(added.Id, bv.Selection.Primary);
        Assert.Equal(148, added.Points.Single().Tick);
        Assert.Equal(bHost.LogicalParameters.Single().Id, added.ParameterId);
        av.Selection.ApplyRange([lane.Points.Single().Id], WorkspaceSelectionRangeMode.Replace,
            new(WorkspaceTimelineSelectionKind.LogicalParameterPoint, aSegment.Id, lane.Id));
        await src.Copy(MusicCommandContext.Capture(a.Document, av)!.Value);
        Assert.False(MusicCommandContext.For(b.Document, bv, Site.WholeLane, added.Id)!.Value
            .Paste(b.Document!, storage.Slot.Query(), false, out _).Allowed);
        var option = bv.ParameterLaneOptions.Single(item => item.LaneId == added.Id);
        bv.IsLowerEditorVisible = true;
        bv.ActiveParameterLaneIndex = bv.ParameterLaneOptions.IndexOf(option);
        bv.PresentedLane = (new object(), bSegment.Id, LaneTabKey.From(option));
        var intoExisting = MusicCommandContext.For(b.Document, bv, Site.WholeLane, added.Id)!.Value;
        await dst.Paste(intoExisting with { Tick = 240 }, questions: answers);
        Assert.Equal([148L, 240L], b.Project.Tracks.Single().Segments.Single().ParameterLanes.Single().Points
            .Select(p => p.Tick).Order().ToArray());
        b.Undo();
        Assert.Equal(added.Id, bv.Selection.Primary);
        b.Undo();
        Assert.Empty(b.Project.Tracks.Single().Segments.Single().ParameterLanes);
    }
}
