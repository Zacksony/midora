using Midora.Domain;
using Midora.Midi;
using Xunit.Abstractions;

namespace Midora.Compiler.Tests;

public sealed class PureMidiSegmentDirectoryTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(0, 1024)]
    [InlineData(70, 860)]
    [InlineData(155, 410)]
    [InlineData(160, 640)]
    [InlineData(240, 521)]
    [InlineData(285, 500)]
    public void SeparateAndConnectedIntervalsRetainHistoryAndOrdering(long start, long end)
    {
        // Intentionally not sorted. A holds CC11; B extends the active interval
        // past A. An adjacent C starts exactly at B's end, then there is a gap.
        using var project = new MidoraProject(480);
        var root = new MidiChannelRoot(project) { Name = "Shared" };
        project.MidiChannelRoots.Add(root);
        var a = AddTrack("A");
        var b = AddTrack("B");
        foreach (long tick in new long[] { 480, 0, 720, 240 })
        {
            var state = new MidiSegment(project) { ProjectStartTick = tick, LengthTicks = 60 };
            a.Segments.Add(state);
            state.ChannelEvents.Add(new(project)
            {
                Tick = 3, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = 62 + (int)(tick / 240), Order = 1
            });
            var notes = new MidiSegment(project) { ProjectStartTick = tick + 30, LengthTicks = 100, ContentOffsetTick = 10 };
            b.Segments.Add(notes);
            notes.Notes.Add(new(project)
            {
                StartTick = 55, LengthTicks = 90, Key = 60, NoteOnVelocity = 108, NoteOffVelocity = 32, NoteOnOrder = 1, NoteOffOrder = 2
            });
            var tail = new MidiSegment(project) { ProjectStartTick = tick + 130, LengthTicks = 30 };
            a.Segments.Add(tail);
            tail.ChannelEvents.Add(new(project) { Tick = 2, Kind = DirectMidiChannelEventKind.NoteOn, Data1 = 67, Data2 = 87, Order = 1 });
            tail.ChannelEvents.Add(new(project) { Tick = 4, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 7, Data2 = 48, Order = 2 });
        }
        using MidoraCompiler compiler = new();
        var request = new CompilationRequest { Purpose = CompilationPurpose.Playback, StartTick = start, EndTick = end };
        using var control = new MidoraCompiler();
        var materialized = control.CompileFull(project, request);
        var expectedEvents = materialized.QueryEventPages(start, end, includeStateAtStart: true)
            .SelectMany(p => p.Items).ToArray();
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var writer = new PureMidiContentPackWriter(Path.Combine(dir.FullName, "input.mpk"));
            var segments = project.PureMidiTracks.SelectMany(t => t.Segments).OrderBy(s => s.Id).ToArray();
            foreach (var segment in segments)
            {
                foreach (var note in segment.Notes)
                    writer.AddNote(segment.Id, new(note.Id, note.StartTick, note.LengthTicks,
                        note.Key, note.NoteOnVelocity, note.NoteOffVelocity, note.NoteOnOrder, note.NoteOffOrder));
                foreach (var value in segment.ChannelEvents)
                    writer.AddChannelEvent(segment.Id, new(value.Id, value.Tick, value.Kind,
                        value.Data1, value.Data2, value.Order));
            }
            using var pack = writer.Complete();
            foreach (var segment in segments)
            {
                segment.Notes.Clear();
                segment.ChannelEvents.Clear();
                segment.AttachPagedContent(pack.GetSegmentSource(segment.Id));
            }
            var result = compiler.CompileFull(project, request);
            Assert.True(result.IsConsumable, string.Join(Environment.NewLine, result.Diagnostics));
            var events = result.QueryEventPages(start, end, includeStateAtStart: true).SelectMany(p => p.Items).ToArray();
            Assert.Equal(result.TotalEventCount, events.LongLength);
            var expected = new long[] { 0, 240, 480, 720 }.Where(t => t < end && t + 160 > start).ToArray();
            Assert.Equal(expected.Select(t => (Math.Max(t, start), Math.Min(t + 160, end))),
                result.PureMidiAudioFragments.Select(f => (f.StartTick, f.EndTick)));
            foreach (var fragment in result.PureMidiAudioFragments)
                Assert.Equal(new[] { a.Id, b.Id }, fragment.ContributingTrackIds);
            if (start == 70)
                Assert.Contains(events, e => e.Tick == start && e.Role == CanonicalEventRole.RangeRestore
                    && e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte1 == 11 && e.Message.Byte2 == 62);
            string fragments = string.Join(",", result.PureMidiAudioFragments.Select(f => f.SemanticFingerprint));
            output.WriteLine($"TRACK-compiler {start}..{end} fp={result.Fingerprint} total={result.TotalEventCount} fragments={fragments}");
            var smf = project.PureMidiTracks.SelectMany(t => result.QuerySmfTrackChannelEventPages(t.Id)).SelectMany(p => p.Items).ToArray();
            var again = compiler.CompileIncremental(project, ProjectChangeSet.Everything, request);
            Assert.Equal(result.Fingerprint, again.Fingerprint);
            Assert.Equal(events, again.QueryEventPages(start, end, includeStateAtStart: true).SelectMany(p => p.Items));
            Assert.Equal(smf, project.PureMidiTracks.SelectMany(t => again.QuerySmfTrackChannelEventPages(t.Id)).SelectMany(p => p.Items));
            Assert.Equal(result.PureMidiAudioFragments.Select(f => f.SemanticFingerprint),
                again.PureMidiAudioFragments.Select(f => f.SemanticFingerprint));
            Assert.True(result.HasPagedEvents);
            Assert.Equal(expectedEvents, events);
        }
        finally { dir.Delete(true); }

        PureMidiTrack AddTrack(string name)
        {
            var track = new PureMidiTrack(project) { Name = name, MidiChannelRootId = root.Id };
            project.PureMidiTracks.Add(track);
            project.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
            return track;
        }
    }
}
