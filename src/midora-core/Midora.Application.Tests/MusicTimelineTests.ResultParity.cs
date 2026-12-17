using Midora.Application.MusicClipboard;
using Midora.Compiler;
using Midora.Domain;
using Midora.MidiExport;
using Midora.Persistence;
using Direct = Midora.Domain.DirectMidiChannelEventKind;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublishedPagesRemainReadableAfterRedoEvictionAndAreReleasedOnClose(bool sparse)
    {
        const int count = 4097;
        long Tick(int i) => sparse ? i * 4L : i / 128;
        using (Song source = new())
        {
            var ids = Enumerable.Range(0, count).Select(i => source.Note(Tick(i), i % 128, order: 2L * i)).ToArray();
            Share(source, source.DirectNotes, ids);
        }

        var resources = new BoundedEditResources(temporaryRoot: _paths.CompilerRunsDirectory);
        using (Song target = new())
        {
            ProjectTimelineSourceChange? change = null;
            IReadOnlyList<MidoraId> selected;
            using (BulkEditPreparationContext.Enter(resources: resources))
            using (var paste = Request(target, target.DirectNotes).Prepare(_slot,
                prepareSelection: (edit, _) => change = edit.Prepared.Changes.TimelineOwnerChanges.Single().Sources.Single()))
            {
                selected = paste.ResultIds;
                Assert.Equal(count, selected.Count);
                Assert.True(paste.Commit(target.Doc).Changed);
                Assert.Throws<ObjectDisposedException>(() => paste.Commit(target.Doc));
            }
            var reader = CurrentMidi(target).Notes.CreateObjectSource();
            target.Doc.Undo();
            Assert.True(target.Doc.CanRedo);
            target.Edit();
            Assert.False(target.Doc.CanRedo);
            Assert.Empty(CurrentMidi(target).Notes);
            Assert.True(_slot.Clear(_slot.Query().Change));
            _slot.Collect();
            Assert.True(resources.SpillBytes > 0);
            Assert.NotNull(change);
            Assert.Same(change.ContentRanges, change.CurrentContentRanges);
            Assert.Equal(sparse ? count : 128, change.ContentRanges.Count);
            Assert.Equal(new ProjectTimelineContentChangeRange(sparse ? Tick(count - 2) : 0,
                Tick(count - 2) + 21, 127, 127), change.CurrentContentRanges[^1]);
            Assert.Equal(Tick(count - 1), reader.GetByOrdinal(count - 1).StartTick);
            Assert.Equal(reader.GetByOrdinal(count - 1).Id, selected[^1]);
            Assert.Equal(97, reader.GetByOrdinal(0).NoteOffVelocity);
        }
        Assert.Equal(0, resources.SpillBytes);
        Assert.Equal(0, resources.ResidentBytes);
        Assert.Equal(0, resources.WorkingBytes);
        Assert.Equal(0, resources.BorrowedPayloadBytes);
    }

    [Theory]
    [InlineData(240)]
    [InlineData(480)]
    [InlineData(960)]
    public async Task MusicTargetRetainsDirectAndConductorOrderThroughHistoryAndPackage(int tpqn)
    {
        using Song target = new(tpqn), manual = new(tpqn);
        const int tick = 12;
        using (Song source = new())
        {
            var cc = source.Event(Direct.ControlChange, 11, 77, 8, 4);
            var first = source.Note(8, 48, 80, 6);
            var second = source.Note(8, 50, 82, 7);
            var meta = ImportedEvent(source, 8, OpaqueMidiEventKind.Meta, [65, 66], 5, 1);
            var marker = AddMarker(source, "同拍", 8);
            var tempo = new TempoChange(source.Project, 8, 150);
            source.Project.Conductor.Tempos.Add(tempo);

            Share(source, source.Events, cc);
            Assert.Single(Insert(target, target.Events, tick));
            Share(source, Imported(source), meta);
            Assert.Single(Insert(target, Imported(target), tick));
            Share(source, source.DirectNotes, second, first);
            Assert.Equal(2, Insert(target, target.DirectNotes, tick).Length);
            Share(source, Markers, marker, tempo.Id);
            Assert.Equal(2, Insert(target, Markers, tick).Length);
        }
        manual.Event(Direct.ControlChange, 11, 77, tick, 4);
        ImportedEvent(manual, tick, OpaqueMidiEventKind.Meta, [65, 66], 5, 1);
        manual.Note(tick, 48, 80, 6);
        manual.Note(tick, 50, 82, 7);
        foreach (var note in manual.Midi.Notes)
            note.LengthTicks = tpqn switch { 240 => 11, 960 => 42, _ => 21 };
        manual.Project.Conductor.Tempos.Add(new(manual.Project, tick, 150));
        AddMarker(manual, "同拍", tick);

        await AssertMusicTargetAsync(target, manual, 4, project =>
        {
            var midi = Assert.Single(Assert.Single(project.PureMidiTracks).Segments);
            Assert.Equal(2, midi.Notes.Count);
            Assert.All(midi.Notes, n => Assert.Equal(97, n.NoteOffVelocity));
            Assert.Equal(77, Assert.Single(midi.ChannelEvents).Data2);
            Assert.Equal(new byte[] { 65, 66 }, Assert.Single(midi.OpaqueEvents).Payload);
            Assert.Equal("同拍", Assert.Single(project.Conductor.Markers).Name);
        });
    }

    [Fact]
    public async Task MusicTargetRetainsSubVoiceAndLogicalSourcesAfterReplacingClipboard()
    {
        using Song target = new(), manual = new();
        using (Song source = new())
        {
            source.Voice.Events.Add(TemplateEvent.Note(source.Project, 0, 25, 60, 100));
            var note = new LogicalNote(source.Project) { Note = 58, Velocity = 80, LengthTicks = 35 };
            source.Segment.Notes.Add(note);
            Share(source, Structure(source, Kind.SubVoice), source.Voice.Id);
            Assert.Single(Insert(target, Structure(target, Kind.SubVoice), 0));
            Share(source, source.LogicalNotes, note.Id);
            Assert.Single(Insert(target, target.LogicalNotes, 15));
        }

        var voice = new SubVoice(manual.Project);
        voice.Events.Add(TemplateEvent.Note(manual.Project, 0, 25, 60, 100));
        manual.Instrument.SubVoices.Add(voice);
        manual.Segment.Notes.Add(new LogicalNote(manual.Project) { Note = 58, Velocity = 80, LengthTicks = 35, StartTick = 15 });
        await AssertMusicTargetAsync(target, manual, 2, project =>
        {
            var definition = project.EventInstruments.First();
            Assert.Equal(2, definition.SubVoices.Count);
            Assert.Single(definition.SubVoices.Last().Events);
            Assert.Equal(definition.Id, project.ResolveEventInstrumentDefinitionId(project.Tracks.Single()));
        });
    }

    private async Task AssertMusicTargetAsync(Song target, Song manual, int actions, Action<MidoraProject> verify)
    {
        using var compiler = new MidoraCompiler();
        var reference = compiler.CompileFull(manual.Project);
        Assert.True(reference.IsConsumable, string.Join("\n", reference.Diagnostics));
        var bytes = Encode(manual.Project);
        var initial = target.Doc.Compilation.LastAttempt;
        Assert.True(initial.IsConsumable, string.Join("\n", initial.Diagnostics));
        Assert.True(initial.TotalNoteOnEventCount > 0);
        Assert.True(_slot.Clear(_slot.Query()));
        Assert.Equal(actions, target.Doc.History.Count);

        byte[] Encode(MidoraProject project)
        {
            var compiled = compiler.CompileFull(project, new CompilationRequest { Purpose = CompilationPurpose.MidiExport });
            Assert.True(compiled.IsConsumable);
            var layouts = compiled.Allocations.ToArray().Where(a => a.MidiChannelRootId == default)
                .GroupBy(a => a.TrackId).Select(g => new MidiExportLogicalTrackLayout(g.Key, g
                    .Select(a => new MidiExportChannelUnit(a.ZeroBasedPort, a.ZeroBasedChannel))
                    .Distinct().ToDictionary(unit => unit, unit => $"Port {unit.ZeroBasedPort + 1} / Channel {unit.ZeroBasedChannel + 1}")));
            var result = CanonicalMidiFileExporter.EncodeWholeProject(new()
            { CompiledResult = compiled, ConductorTrackName = project.Metadata.ProjectName, LogicalTracks = layouts.ToArray() });
            Assert.True(result.Succeeded);
            return result.FileBytes;
        }
        static CanonicalMidiEvent[] Events(CanonicalCompiledResult result) =>
            result.QueryEventPages(result.StartTick, result.EndTick).SelectMany(p => p.Items).ToArray();

        static CanonicalSmfTrackChannelEvent[] Channels(CanonicalCompiledResult result) =>
            result.SmfTracks.ToArray().Where(t => t.Kind == CanonicalSmfTrackKind.PureMidiTrack)
                .SelectMany(t => result.QuerySmfTrackChannelEventPages(t.ExportTrackId))
                .SelectMany(p => p.Items).ToArray();

        void Check(MidoraProject project)
        {
            verify(project);
            var full = compiler.CompileFull(project);
            Assert.True(full.IsConsumable, string.Join("\n", full.Diagnostics));
            Assert.Equal(reference.Diagnostics.Select(d => (d.Code, d.Severity, d.Message)),
                full.Diagnostics.Select(d => (d.Code, d.Severity, d.Message)));
            Assert.Equal(Events(reference).Select(e => (e.Tick, e.Message, e.Role)),
                Events(full).Select(e => (e.Tick, e.Message, e.Role)));
            Assert.Equal(Channels(reference).Select(e => (e.Tick, e.Message, e.EventOrder)),
                Channels(full).Select(e => (e.Tick, e.Message, e.EventOrder)));
            var incremental = target.Doc.Compilation.LastAttempt;
            Assert.Equal(incremental.Diagnostics.ToArray(), full.Diagnostics.ToArray());
            Assert.Equal(Events(initial), Events(full));
            Assert.Equal(Events(incremental), Events(full));
            Assert.Equal(Channels(initial), Channels(full));
            Assert.Equal(Channels(incremental), Channels(full));
            Assert.Equal(bytes, Encode(project));
        }
        Check(target.Project);
        for (int i = 0; i < actions; i++) target.Doc.Undo();
        Assert.False(target.Doc.CanUndo);
        Assert.Equal(0, target.Doc.Compilation.LastAttempt.TotalNoteOnEventCount);
        for (int i = 0; i < actions; i++) target.Doc.Redo();
        Check(target.Project);
        var package = new MidoraProjectPackageV1("1.0.0");
        string path = Path.Combine(_root, "result.midora");
        await new ProjectPersistenceCoordinator(target.Doc, package).SaveProjectAsync(path);
        await using var reopened = await package.OpenAsync(path);
        Check(reopened.Project);
    }
}
