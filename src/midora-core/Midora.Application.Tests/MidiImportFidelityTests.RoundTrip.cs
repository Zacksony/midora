using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Midora.MidiExport;
using Midora.Persistence;

namespace Midora.Application.Tests;

public sealed partial class MidiImportFidelityTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void PairedEndsStayPutButUnmatchedAndOpaqueTailsHaveOwners(int tick)
    {
        var first = Name("One") + $"{tick:X2}913C64" + "00803C32009241000093416400834133" + Text + "00FF2F00";
        var tracks = Smf(first, Name("Two") + "00924064" + Xg + "00FF2F00",
            Name("Three") + "00FF010000F70301234500FF2F00", Name("Four") + "00FF2F00");
        var a = Read(tracks, false);
        using var memory = a.Project;
        var b = Read(tracks, true);
        using var disk = b.Project;
        Assert.Equal(a.Diagnostics.ToArray(), b.Diagnostics.ToArray());
        var warnings = a.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
        Assert.Equal(2, warnings.Length);
        Assert.Equal([1, 2], warnings.Select(d => d.SourceTrackIndex!.Value));
        Assert.All(warnings, d => Assert.Equal("MIDORA-MIDI-IMPORT-UNPAIRED-NOTE", d.Code));
        Assert.Equal(tick, warnings[0].Tick);
        Assert.Equal((byte)1, warnings[0].ZeroBasedChannel);
        var extension = Assert.Single(a.Diagnostics, d => d.Severity == DiagnosticSeverity.Info);
        Assert.Equal(warnings[0].SourceByteOffset, extension.SourceByteOffset);
        Assert.Equal(tick, extension.Tick);
        Assert.Contains("7 derived", extension.Message);
        foreach (var p in new[] { memory, disk })
        {
            Assert.Equal(8, p.PureMidiTracks.Count);
            Assert.All(Enumerable.Range(0, 4), i => Assert.Equal(tick + 1, Segment(p, i).LengthTicks));
            Assert.All(Enumerable.Range(4, 3), i => Assert.Equal(1, Segment(p, i).LengthTicks));
            Assert.Empty(p.PureMidiTracks[7].Segments);
            Assert.Single(Segment(p, 0).OpaqueEvents);
            Assert.Equal(DirectMidiChannelEventKind.NoteOn, Assert.Single(Segment(p, 0).ChannelEvents).Kind);
            Assert.Equal(DirectMidiChannelEventKind.NoteOff, Assert.Single(Segment(p, 1).ChannelEvents).Kind);
            Assert.Equal(DirectMidiChannelEventKind.NoteOff, Assert.Single(Segment(p, 2).ChannelEvents).Kind);
            Assert.Equal([100, 51], Segment(p, 3).ChannelEvents.EnumerateValues().Select(e => e.Data2));
            Assert.Empty(Segment(p, 3).Notes);
            Assert.Single(Segment(p, 5).OpaqueEvents);
            Assert.Equal(2, Segment(p, 6).OpaqueEvents.Count);
        }
    }

    [Fact]
    public void TailCannotWrapOrTruncateFileOffsets()
    {
        Assert.Equal(long.MaxValue, MidiProjectImportService.ExtendImportTail(1, long.MaxValue - 1, 0));
        var error = Assert.Throws<InvalidDataException>(() =>
            MidiProjectImportService.ExtendImportTail(19, long.MaxValue, 4294967398L));
        Assert.Contains("MTrk 19", error.Message);
        Assert.Contains("byte 4294967398", error.Message);
        Assert.Contains(long.MaxValue.ToString(), error.Message);
    }

    private static byte[] Export(MidoraProject p, long? end)
    {
        using MidoraCompiler compiler = new();
        var compiled = compiler.CompileFull(p, new() { Purpose = CompilationPurpose.MidiExport, EndTick = end });
        Assert.True(compiled.IsConsumable, string.Join(Environment.NewLine, compiled.Diagnostics));
        var encoded = CanonicalMidiFileExporter.EncodeWholeProject(new()
        {
            CompiledResult = compiled, ConductorTrackName = "Fidelity", LogicalTracks = []
        });
        Assert.True(encoded.Succeeded, string.Join(Environment.NewLine, encoded.Diagnostics));
        return encoded.FileBytes;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FullReadSaveOpenEncodeAndFourReimportsKeepRealEndpoints(bool onlyNote)
    {
        var source = onlyNote ? "00903C640A803C3300FF2F00" : "00B007640AB00B49" + Text + "00FF2F00";
        byte[] bytes = FileBytes(1, Conductor.Replace("00FF2F00", "60FF2F00"), Name("Source") + source);
        var package = new MidoraProjectPackageV1("1.0.0-dev",
            instrumentChangeStorage: BoundedInstrumentChangeStorageLoader.Instance);
        for (int round = 0; round < 4; round++)
        {
            var a = Read(bytes, false);
            var b = Read(bytes, true);
            using var resident = a.Project;
            using var file = b.Project;
            Assert.Equal(a.Diagnostics.ToArray(), b.Diagnostics.ToArray());
            Assert.Equal(file.NextStableId, resident.NextStableId);
            long expectedEnd = (onlyNote ? 10 : 11) + round;
            Assert.Equal(expectedEnd, Segment(file, 0).LengthTicks);
            string path = Path.Combine(_dir, $"round{round}.midora");
            await package.SaveCopyAsync(file, path);
            using var reopened = (await package.OpenAsync(path)).Project;
            long? end = onlyNote ? null : 96;
            bytes = Export(reopened, end);
            Assert.Equal(bytes, Export(resident, end));
            Assert.Equal(bytes, Export(file, end));
            var encoded = StandardMidiFile.ParseType0Or1(bytes).Tracks[1];
            Assert.Equal(expectedEnd, encoded.EndTick);
            var events = encoded.Events.Where(e => e.Kind == StandardMidiFileEventKind.ChannelVoice).ToArray();
            output.WriteLine($"onlyNote={onlyNote} round={round + 1} EOT={encoded.EndTick} channel={events.Length}");
            if (onlyNote)
            {
                var note = Assert.Single(Segment(reopened, 0).Notes);
                Assert.Equal(10, note.LengthTicks);
                var off = Assert.Single(events, e => e.Message.MessageType == MidiMessageType.NoteOff);
                Assert.Equal(10, off.Tick);
                Assert.Equal(51, off.Message.Byte2);
            }
            else
            {
                static bool IsPoint(ParsedStandardMidiFileEvent e) => e.Tick == 10
                    && (e.Kind == StandardMidiFileEventKind.Meta && e.Type == 1
                    || e.Kind == StandardMidiFileEventKind.ChannelVoice && e.Message.Byte1 == 11 && e.Message.Byte2 == 73);
                Assert.Equal(2, encoded.Events.Count(IsPoint));
                Assert.DoesNotContain(StandardMidiFile.ParseType0Or1(Export(reopened, 10)).Tracks[1].Events, IsPoint);
            }
        }
    }

    // Opt-in local comparison. Never use the input directory for intermediate output.
    [Fact]
    public async Task OptInSmfFidelityThroughBothImportsSaveReopenAndEncode()
    {
        string? input = Environment.GetEnvironmentVariable("MIDORA_FIDELITY_MIDI_PATH");
        if (string.IsNullOrEmpty(input))
        {
            output.WriteLine("No external fidelity sample requested.");
            return;
        }
        string fileName = Path.GetFullPath(input);
        Assert.InRange(new FileInfo(fileName).Length, 1, StandardMidiFile.MaximumImportFileByteCount);
        var a = MidiProjectImportService.Import(File.ReadAllBytes(fileName), "Test");
        using var resident = a.Project;
        var b = MidiProjectImportService.ImportFile(fileName, "Test");
        using var paged = b.Project;
        Assert.Equal(a.Diagnostics.ToArray(), b.Diagnostics.ToArray());
        Assert.Equal(resident.NextStableId, paged.NextStableId);
        var package = new MidoraProjectPackageV1("1.0.0-dev",
            instrumentChangeStorage: BoundedInstrumentChangeStorageLoader.Instance);
        string saved = Path.Combine(_dir, "sample.midora");
        await package.SaveCopyAsync(paged, saved);
        using var reopened = (await package.OpenAsync(saved)).Project;
        byte[] initial = Export(paged, null);
        Assert.Equal(initial, Export(resident, null));
        Assert.Equal(initial, Export(reopened, null));
        var parsed = StandardMidiFile.ParseType0Or1(initial);
        Assert.Equal(paged.PureMidiTracks.Count + 1, parsed.Tracks.Count);
        using var left = Read(initial, false).Project;
        using var right = Read(initial, true).Project;
        Assert.Equal(paged.PureMidiTracks.Count, right.PureMidiTracks.Count);
        Assert.Equal(Export(left, null), Export(right, null));
        output.WriteLine($"tracks={paged.PureMidiTracks.Count}; notes={paged.PureMidiTracks.Sum(t => t.Segments.Sum(s => (long)s.Notes.Count))}; "
            + $"encoded={initial.Length}; parsed={parsed.Tracks.Sum(t => (long)t.Events.Count)}; reimport={right.PureMidiTracks.Count}.");
    }
}
