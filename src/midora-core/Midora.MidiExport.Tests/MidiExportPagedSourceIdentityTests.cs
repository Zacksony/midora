using System.Text;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.MidiExport.Tests;

public sealed class MidiExportPagedSourceIdentityTests
{
    // More than 131,072 endpoints forces the production SMF sorter onto disk,
    // including Root-generated records that have no DirectMidiObjectId.
    private const int NoteCount = 70_000;
    private const long EndTick = NoteCount * 4L + 11;

    [Fact]
    public void EmptySharedAutoWindowsEncodeBothTracksWithoutPhantomCleanup()
    {
        using MidoraProject project = new(480);
        MidiChannelRoot root = new(project) { Name = "Auto", RoutingMode = MidiChannelRootRoutingMode.Auto };
        project.MidiChannelRoots.Add(root);
        MidiSegment a = AddTrack(project, root, "Notes");
        MidiSegment b = AddTrack(project, root, "Events");
        a.LengthTicks = b.LengthTicks = 100;
        a.Notes.Add(new(project) { StartTick = 1, LengthTicks = 98, Key = 60, NoteOnVelocity = 90 });
        b.ChannelEvents.Add(new(project)
            { Tick = 10, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = 45 });
        using MidoraCompiler compiler = new();
        foreach (long tick in new long[] { 0, 22, 99, 100, 101 })
        {
            CanonicalCompiledResult compiled = compiler.CompileIncremental(project, new(),
                new() { Purpose = CompilationPurpose.MidiExport, StartTick = tick, EndTick = tick });
            Assert.True(compiled.IsConsumable, string.Join("\n", compiled.Diagnostics));
            Assert.Equal(0, compiled.Statistics.AllocatedMidiRootUnitCount);
            Assert.Empty(compiled.Events.ToArray());
            Assert.Empty(compiled.ChannelModeSystemExclusiveEvents.ToArray());
            Assert.Empty(compiled.Allocations.ToArray());
            Assert.All(compiled.SmfTracks.ToArray(), descriptor => Assert.Equal(0, descriptor.EndTick));
            var encoded = CanonicalMidiFileExporter.EncodeWholeProject(new()
                { CompiledResult = compiled, ConductorTrackName = "Song", LogicalTracks = [] });
            Assert.True(encoded.Succeeded, string.Join("\n", encoded.Diagnostics));
            using MemoryStream bytes = new();
            encoded.WriteTo(bytes);
            bytes.Position = 0;
            StandardMidiFile.ValidateType1(bytes);
            var parsed = StandardMidiFile.ParseType0Or1(bytes.ToArray());
            Assert.Equal(3, parsed.Tracks.Count);
            Assert.All(parsed.Tracks, track =>
            {
                Assert.Equal(0, track.EndTick);
                // GP2: no rendered music, restoration or cleanup on an empty range.
                // GP8a / GAP-SRS20 separately removes exporter-only send initialization
                // for unallocated Auto tracks. It is not part of the canonical stream.
                Assert.DoesNotContain(track.Events, e => e.Kind == StandardMidiFileEventKind.ChannelVoice
                    && !IsControl(e, 91, 0) && !IsControl(e, 93, 0));
            });
        }
    }

    [Theory]
    [InlineData("blank")]
    [InlineData("text")]
    [InlineData("control")]
    [InlineData("notes")]
    [InlineData("explicit")]
    public void EncodedRootCleanupAndTrackEndDoNotDependOnExtraConsumerTick(string content)
    {
        using MidoraProject p = new(480);
        MidiChannelRoot root = new(p) { Name = "Fixed", RoutingMode = MidiChannelRootRoutingMode.Fixed };
        p.MidiChannelRoots.Add(root);
        MidiSegment s = AddTrack(p, root, "A");
        s.LengthTicks = 10;
        if (content is "explicit" or "notes")
            s.Notes.Add(new(p) { StartTick = 1, LengthTicks = 4, Key = 60, NoteOnVelocity = 90, NoteOffVelocity = 26 });
        if (content == "text")
            s.OpaqueEvents.Add(new(p) { Tick = 6, Kind = OpaqueMidiEventKind.Meta, MetaType = 1, Payload = "Test"u8.ToArray() });
        if (content == "control")
            s.ChannelEvents.Add(new(p) { Tick = 2, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = 45 });
        if (content == "explicit")
            for (int i = 0; i < 2; i++)
                s.ChannelEvents.Add(new(p)
                    { Tick = 6, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 120, Data2 = 0, Order = i });

        using MidoraCompiler compiler = new();
        foreach (long? end in new long?[] { null, 10, 11, 4, 0 })
        {
            CanonicalCompiledResult compiled = compiler.CompileIncremental(p, new(),
                new() { Purpose = CompilationPurpose.MidiExport, EndTick = end });
            Assert.True(compiled.IsConsumable, string.Join("\n", compiled.Diagnostics));
            var encoded = CanonicalMidiFileExporter.EncodeWholeProject(new()
                { CompiledResult = compiled, ConductorTrackName = "Song", LogicalTracks = [] });
            Assert.True(encoded.Succeeded, string.Join("\n", encoded.Diagnostics));
            using MemoryStream bytes = new();
            encoded.WriteTo(bytes);
            bytes.Position = 0;
            StandardMidiFile.ValidateType1(bytes);
            var parsed = StandardMidiFile.ParseType0Or1(bytes.ToArray());
            var track = parsed.Tracks[1];
            long expectedEnd = Math.Min(end ?? 10, 10);
            // The reader consumes FF 2F 00 into EndTick, not Events.
            Assert.Equal(expectedEnd, track.EndTick);
            Assert.True(bytes.ToArray().AsSpan().EndsWith(new byte[] { 0xff, StandardMidiFile.EndOfTrackMetaType, 0 }));
            long[] expected = expectedEnd == 0 ? []
                : content == "explicit" && expectedEnd > 6 ? [6, 6, expectedEnd] : [expectedEnd];
            Assert.Equal(expected, track.Events.Where(e => IsControl(e, 120, 0)).Select(e => e.Tick));
            if (content is "notes" or "explicit" && expectedEnd == 4)
                Assert.Equal(new[] { MidiMessage.NoteOff(0, 60, 0), MidiMessage.ControlChange(0, 120, 0) },
                    track.Events.Where(e => e.Tick == 4 && e.Kind == StandardMidiFileEventKind.ChannelVoice)
                        .Select(e => e.Message));
        }
    }

    [Theory]
    [InlineData(false, 0L)]
    [InlineData(true, 0L)]
    [InlineData(false, 16L)]
    [InlineData(true, 16L)]
    public void LargeSharedRootExportsKeepGeneratedStateAndExactNoteEndpoints(bool fixedRoute, long startTick)
    {
        using TestDirectory directory = new();
        using MidoraProject project = new(480);
        MidiChannelRoot root = new(project)
        {
            Name = "Shared", RoutingMode = fixedRoute ? MidiChannelRootRoutingMode.Fixed : MidiChannelRootRoutingMode.Auto,
            FixedZeroBasedPort = fixedRoute ? (byte)1 : (byte)0,
            FixedZeroBasedChannel = fixedRoute ? (byte)9 : (byte)0
        };
        project.MidiChannelRoots.Add(root);
        MidiSegment notes = AddTrack(project, root, "Notes");
        MidiSegment controls = AddTrack(project, root, "Controls");
        using PureMidiContentPackWriter writer = new(Path.Combine(directory.Root, "source.mpk"));
        for (int index = 0; index < NoteCount; index++)
            writer.AddNote(notes.Id, new(project.AllocateStableId(), index * 4L, 2,
                index % 128, index % 127 + 1, 37, index * 2L, index * 2L + 1));
        writer.AddChannelEvent(controls.Id, new(project.AllocateStableId(), 1,
            DirectMidiChannelEventKind.ControlChange, 11, 40, 0));
        writer.AddOpaqueEvent(controls.Id, new(project.AllocateStableId(), 32,
            OpaqueMidiEventKind.Meta, StandardMidiFile.MarkerMetaType, "Marker"u8.ToArray(), 1));
        using PureMidiContentPack pack = writer.Complete();
        notes.AttachPagedContent(pack.GetSegmentSource(notes.Id));
        controls.AttachPagedContent(pack.GetSegmentSource(controls.Id));

        using MidoraCompiler compiler = new();
        var compiled = compiler.CompileFull(project, new()
        {
            Purpose = CompilationPurpose.MidiExport, StartTick = startTick
        });
        Assert.True(compiled.IsConsumable, string.Join("\n", compiled.Diagnostics));
        Assert.True(compiled.HasPagedEvents);
        Assert.Equal(NoteCount - startTick / 4, compiled.TotalNoteOnEventCount);
        foreach (bool perPort in new[] { false, true })
        {
            var encoded = perPort
                ? CanonicalMidiFileExporter.EncodePort(new()
                {
                    CompiledResult = compiled, ConductorTrackName = "Song", LogicalTracks = [],
                    ZeroBasedOriginalPort = fixedRoute ? (byte)1 : (byte)0
                })
                : CanonicalMidiFileExporter.EncodeWholeProject(new()
                {
                    CompiledResult = compiled, ConductorTrackName = "Song", LogicalTracks = []
                });
            Assert.True(encoded.Succeeded, string.Join("\n", encoded.Diagnostics));
            using MemoryStream first = new(), second = new();
            encoded.WriteTo(first);
            encoded.WriteTo(second);
            Assert.Equal(first.ToArray(), second.ToArray());
            first.Position = 0;
            StandardMidiFile.ValidateType1(first);
            var parsed = StandardMidiFile.ParseType0Or1(first.ToArray());
            Assert.Equal(new[] { "Song", "Notes", "Controls" }, parsed.Tracks.Select(track =>
                Encoding.UTF8.GetString(track.Events.Single(e => e.Kind == StandardMidiFileEventKind.Meta
                    && e.Type == StandardMidiFile.TrackNameMetaType).Data.Span)));
            Assert.All(parsed.Tracks, track => Assert.Equal(EndTick - startTick, track.EndTick));
            var noteEvents = parsed.Tracks[1].Events.Where(e => e.Kind == StandardMidiFileEventKind.ChannelVoice
                && e.Message.MessageType is MidiMessageType.NoteOn or MidiMessageType.NoteOff).ToArray();
            int firstNote = (int)(startTick / 4);
            Assert.Equal((NoteCount - firstNote) * 2, noteEvents.Length);
            byte channel = fixedRoute ? (byte)9 : (byte)0;
            for (int index = firstNote; index < NoteCount; index++)
            {
                int offset = (index - firstNote) * 2;
                Assert.Equal(index * 4L - startTick, noteEvents[offset].Tick);
                Assert.Equal(MidiMessage.NoteOn(channel, (byte)(index % 128), (byte)(index % 127 + 1)), noteEvents[offset].Message);
                Assert.Equal(index * 4L + 2 - startTick, noteEvents[offset + 1].Tick);
                Assert.Equal(MidiMessage.NoteOff(channel, (byte)(index % 128), 37), noteEvents[offset + 1].Message);
            }
            Assert.Contains(parsed.Tracks[1].Events, e => e.Tick == 0 && IsControl(e, 121, 0));
            Assert.Contains(parsed.Tracks[1].Events, e => e.Tick == EndTick - startTick && IsControl(e, 120, 0));
            // §23.7.5: the original stays on Controls; the generated
            // restore belongs to the first active child, Notes.
            int owner = startTick == 0 ? 2 : 1;
            Assert.Single(parsed.Tracks[owner].Events, e => e.Tick == (startTick == 0 ? 1 : 0) && IsControl(e, 11, 40));
            Assert.DoesNotContain(parsed.Tracks[3 - owner].Events, e => IsControl(e, 11, 40));
            Assert.Single(parsed.Tracks[2].Events, e => e.Tick == 32 - startTick
                && e.Kind == StandardMidiFileEventKind.Meta && e.Type == StandardMidiFile.MarkerMetaType
                && e.Data.Span.SequenceEqual("Marker"u8));
        }
    }

    private static MidiSegment AddTrack(MidoraProject project, MidiChannelRoot root, string name)
    {
        PureMidiTrack track = new(project) { Name = name, MidiChannelRootId = root.Id };
        MidiSegment segment = new(project) { LengthTicks = EndTick };
        track.Segments.Add(segment);
        project.PureMidiTracks.Add(track);
        project.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
        return segment;
    }

    private static bool IsControl(ParsedStandardMidiFileEvent value, byte controller, byte data) =>
        value.Kind == StandardMidiFileEventKind.ChannelVoice && value.Message.MessageType == MidiMessageType.ControlChange
        && value.Message.Byte1 == controller && value.Message.Byte2 == data;

    private sealed class TestDirectory : IDisposable
    {
        public TestDirectory() => Directory.CreateDirectory(Root);
        public string Root { get; } = Path.Combine(AppContext.BaseDirectory, ".tmp", "smf-spill-" + Guid.NewGuid().ToString("N"));
        public void Dispose() => Directory.Delete(Root, true);
    }
}
