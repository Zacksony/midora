using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.MidiExport.Tests;

public sealed partial class CanonicalMidiFileExporterTests
{
    private static MidiExportEncodingResult EncodeTimbre(CanonicalCompiledResult compiled, MidoraId track, MidiExportMode mode)
    {
        var layout = Layout(track, 0, "Voice");
        return mode switch
        {
            MidiExportMode.WholeProject => CanonicalMidiFileExporter.EncodeWholeProject(new()
                { CompiledResult = compiled, ConductorTrackName = "State", LogicalTracks = [layout] }),
            MidiExportMode.PerPort => CanonicalMidiFileExporter.EncodePort(new()
            {
                CompiledResult = compiled, ConductorTrackName = "State", LogicalTracks = [layout],
                ZeroBasedOriginalPort = 0
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    private static string[] TimbreMessages(MidiExportEncodingResult result, long tick)
    {
        Assert.True(result.Succeeded, string.Join("\n", result.Diagnostics));
        StandardMidiFile.ValidateType1(result.FileBytes);
        return ParseTracks(result.FileBytes)[1].ChannelEvents.Where(e => e.Tick == tick)
            .Where(e => e.Data[0] == 0xb0 && e.Data[1] is 0 or 32 || e.Data[0] == 0xc0)
            .Select(e => e.Data[0] == 0xc0 ? $"P{e.Data[1]}" : $"{e.Data[1]}:{e.Data[2]}").ToArray();
    }

    [Theory]
    [InlineData(MidiExportMode.WholeProject)]
    [InlineData(MidiExportMode.PerPort)]
    public void PendingBankIsOnlyAllowedOncePerComponentAfterARestoredProgram(MidiExportMode mode)
    {
        var track = MidoraId.FromSequence(7);
        var pc = SyntheticEvent(track, 0, MidiMessage.ProgramChange(0, 12), 0)
            with { Role = CanonicalEventRole.RangeRestore };
        var msb = SyntheticEvent(track, 0, MidiMessage.ControlChange(0, 0, 5), 1)
            with { Role = CanonicalEventRole.RangeRestore, IsPendingBankRestore = true };
        var lsb = msb with { Message = MidiMessage.ControlChange(0, 32, 9), StableOrder = 2 };
        Assert.Equal(["P12", "0:5", "32:9"],
            TimbreMessages(EncodeTimbre(CreateSyntheticCompiled([pc, msb, lsb]), track, mode), 0));
        CanonicalMidiEvent[][] invalid =
        [
            [msb], [pc, msb with { IsPendingBankRestore = false }], [pc, msb, msb],
            [pc, lsb, msb], [pc, msb with { Tick = 1 }], [pc, pc with { IsPendingBankRestore = true }],
            [pc, msb with { Role = CanonicalEventRole.InitialState }],
            [pc, msb with { Message = MidiMessage.ControlChange(0, 11, 0) }]
        ];
        foreach (var rows in invalid)
        {
            var failed = EncodeTimbre(CreateSyntheticCompiled(rows, 2), track, mode);
            Assert.False(failed.Succeeded);
            Assert.Contains(failed.Diagnostics, d => d.Code == "MIDORA-MIDI-EXPORT-BANK-ORDER");
            Assert.Empty(failed.FileBytes);
        }
    }

    [Theory]
    [InlineData(MidiExportMode.WholeProject)]
    [InlineData(MidiExportMode.PerPort)]
    public void EveryWriterConsumesCompletedGroupsWithoutSortingOrIgnoringBadOrder(MidiExportMode mode)
    {
        var f = CreateProject();
        using var project = f.Project;
        f.Voice.InitialState.BankMsb = 5;
        f.Voice.InitialState.BankLsb = 7;
        f.Voice.InitialState.Program = 12;
        f.Voice.Events.Add(TemplateEvent.ControlChange(project, 0, 32, 9));
        f.Voice.Events.Add(TemplateEvent.Program(project, 12, 14));
        f.Voice.Events.Add(TemplateEvent.ControlChange(project, 12, 32, 33));
        using MidoraCompiler compiler = new();
        var compiled = compiler.CompileFull(project, new() { Purpose = CompilationPurpose.MidiExport });
        var encoded = EncodeTimbre(compiled, f.Track.Id, mode);
        Assert.Equal(["0:0", "32:0", "P0", "0:5", "32:9", "P12"], TimbreMessages(encoded, 0));
        Assert.Equal(["32:33", "P14"], TimbreMessages(encoded, 12));

        // A phase transition is not an excuse to allow a reversal inside
        // the same activation, even when the source roles differ.
        var pc = SyntheticEvent(f.Track.Id, 0, MidiMessage.ProgramChange(0, 12), 0) with
            { Role = CanonicalEventRole.InitialState };
        var lsb = SyntheticEvent(f.Track.Id, 0, MidiMessage.ControlChange(0, 32, 9), 1);
        var msb = SyntheticEvent(f.Track.Id, 0, MidiMessage.ControlChange(0, 0, 5), 2);
        foreach (var bad in new[] { new[] { pc, lsb }, [lsb, msb], [pc, msb] })
        {
            var failed = EncodeTimbre(CreateSyntheticCompiled(bad), f.Track.Id, mode);
            Assert.False(failed.Succeeded);
            Assert.Contains(failed.Diagnostics, d => d.Code == "MIDORA-MIDI-EXPORT-BANK-ORDER");
            Assert.Empty(failed.FileBytes);
        }
    }

    [Theory]
    [InlineData(0, 192)]
    [InlineData(12, 192)]
    [InlineData(0, 48)]
    [InlineData(12, 48)]
    public void ConcurrentSharedTracksDoNotEmitTwoCopiesOfTheSameBankGroup(int tick, int end)
    {
        var f = CreateProject();
        using var project = f.Project;
        f.Instrument.RequiresChannelIsolation = false;
        f.Voice.Events.Add(TemplateEvent.Bank(project, tick, 5, 9));
        f.Voice.Events.Add(TemplateEvent.Program(project, tick, 12));
        LogicalTrack other = new(project) { Name = "Second", EventInstrumentUsageId = f.Track.EventInstrumentUsageId };
        Segment segment = new(project) { LengthTicks = 192 };
        segment.Notes.Add(new(project) { StartTick = 0, LengthTicks = 192, Note = 65, Velocity = 100 });
        other.Segments.Add(segment);
        project.Tracks.Add(other);
        project.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, other.Id));
        using MidoraCompiler compiler = new();
        var compiled = compiler.CompileFull(project, new() { Purpose = CompilationPurpose.MidiExport, EndTick = end });
        MidiExportLogicalTrackLayout[] layouts = [Layout(f.Track.Id, 0, "Voice"), Layout(other.Id, 0, "Voice")];
        var encoded = CanonicalMidiFileExporter.EncodeWholeProject(new()
        {
            CompiledResult = compiled, ConductorTrackName = "State", LogicalTracks = layouts
        });
        var port = CanonicalMidiFileExporter.EncodePort(new()
        {
            CompiledResult = compiled, ConductorTrackName = "State", LogicalTracks = layouts,
            ZeroBasedOriginalPort = 0
        });
        string[] expected = tick == 0 ? ["0:0", "32:0", "P0", "0:5", "32:9", "P12"] : ["0:5", "32:9", "P12"];
        Assert.Equal(expected, TimbreMessages(encoded, tick));
        Assert.Equal(expected, TimbreMessages(port, tick));
        Assert.Equal(encoded.FileBytes, port.FileBytes);
        var parsed = ParseTracks(encoded.FileBytes);
        Assert.Equal(2, parsed.Length);
        var events = parsed[1].ChannelEvents;
        Assert.Equal(2, events.Count(e => e.Data[0] == 0x90 && e.Data[2] != 0));
        Assert.Equal(2, events.Count(e => e.Data[0] == 0x80));
        Assert.Single(events, e => e.Tick == end && e.Data[0] == 0xb0 && e.Data[1] == 120);
        Assert.Equal(["0:0", "32:0", "P0"], TimbreMessages(encoded, end));
    }

    [Fact]
    public void FinalResetRejectsMissingOrConflictingAssignmentsAndChecksEveryLayout()
    {
        static MidoraId Id(long n) => MidoraId.FromSequence(n);
        var a = new ChannelUnitAllocation(Id(1), Id(3), Id(4), Id(5), Id(6), Id(7),
            0, 64, 0, 0, EventInstrumentUsageId: Id(8));
        var b = a with { TrackId = Id(2), SegmentId = Id(9), InstanceId = Id(10) };
        var reset = new CanonicalMidiEvent(64, 0, 0, MidiMessage.ProgramChange(0, 0),
            CanonicalEventRole.Reset, long.MaxValue, 0, 1, new(Origin: SourceOrigin.ProjectResetDefaults));
        MidiExportEncodingResult Export(ChannelUnitAllocation[] allocations, bool both = true)
        {
            CanonicalCompiledResult compiled = new(480,
                new(new CompilationRequest { Purpose = CompilationPurpose.MidiExport, EndTick = 64 }, 64,
                    CompilationEndTickSource.ExplicitRequest), [reset],
                new([new CanonicalTempo(0, 120m)], [], [], [], [], null), allocations, [], false, true, null, 0,
                new(0, 0, 0, 0));
            var track = Layout(a.TrackId, 0, "Unit");
            return CanonicalMidiFileExporter.EncodeWholeProject(new()
            {
                CompiledResult = compiled, ConductorTrackName = "Test",
                LogicalTracks = both ? [track, Layout(b.TrackId, 0, "Unit")] : [track]
            });
        }
        Assert.Equal(["P0"], TimbreMessages(Export([a, b]), 64));
        Assert.Equal(["P0"], TimbreMessages(Export([a, b with { EndTick = 50, InstanceGroupId = Id(14) }], false), 64));
        Assert.Contains(Export([a, b], false).Diagnostics, d => d.Code == "MIDORA-MIDI-EXPORT-UNIT-LAYOUT");
        ChannelUnitAllocation[][] invalid =
        [
            [], [a with { EndTick = 63 }], [a with { StartTick = 64 }],
            [a, b with { InstanceGroupId = Id(11) }], [a, b with { SubVoiceId = Id(12) }],
            [a, b with { EventInstrumentUsageId = Id(13) }], [a, b with { StartTick = 1 }],
            [a, b with { EndTick = 65 }], [a, b with { EventInstrumentId = Id(14) }]
        ];
        foreach (var rows in invalid)
        {
            var failed = Export(rows);
            Assert.False(failed.Succeeded);
            Assert.Contains(failed.Diagnostics, d => d.Code == "MIDORA-MIDI-EXPORT-OWNER");
            Assert.Empty(failed.FileBytes);
        }
    }

    [Theory]
    [InlineData(0, 48)]
    [InlineData(0, 192)]
    [InlineData(0, 193)]
    [InlineData(10, 48)]
    [InlineData(10, 192)]
    [InlineData(10, 193)]
    public void SharedVoiceRetainsActiveProgramAtSecondAttackInEveryExportAndSelection(int delay, int end)
    {
        var f = CreateProject();
        using var project = f.Project;
        f.Instrument.RequiresChannelIsolation = false;
        f.Voice.Events.Add(TemplateEvent.Note(project, 72, 48, 62, 100));
        f.Voice.Events.Add(TemplateEvent.Bank(project, 12, 5, 9));
        f.Voice.Events.Add(TemplateEvent.Program(project, 12, 12));
        LogicalTrack other = new(project) { Name = "Second", EventInstrumentUsageId = f.Track.EventInstrumentUsageId };
        Segment segment = new(project) { LengthTicks = 192 };
        segment.Notes.Add(new(project) { StartTick = delay, LengthTicks = 192 - delay, Note = 65, Velocity = 90 });
        other.Segments.Add(segment);
        project.Tracks.Add(other);
        project.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, other.Id));
        using MidoraCompiler compiler = new();
        MidiExportCompilationCoordinator coordinator = new(compiler);

        foreach (MidoraId? only in new MidoraId?[] { null, f.Track.Id, other.Id })
        {
            byte[]? whole = null;
            foreach (MidiExportMode mode in new[] { MidiExportMode.WholeProject, MidiExportMode.PerPort })
            {
                var compilation = coordinator.Compile(new()
                {
                    Project = project, Mode = mode, Routing = MidiExportRoutingStrategy.Preserve, EndTick = end,
                    SelectedTrackIds = only.HasValue ? new HashSet<MidoraId> { only.Value } : null
                });
                Assert.True(compilation.Succeeded, string.Join("\n", compilation.Diagnostics));
                MidiExportEncodingResult encoded = mode == MidiExportMode.WholeProject
                    ? CanonicalMidiFileExporter.EncodeWholeProject(new()
                    {
                        CompiledResult = compilation.CompiledResult!, ConductorTrackName = "State",
                        LogicalTracks = compilation.Layouts
                    })
                    : CanonicalMidiFileExporter.EncodePort(new()
                    {
                        CompiledResult = compilation.CompiledResult!, ConductorTrackName = "State",
                        LogicalTracks = compilation.Layouts, ZeroBasedOriginalPort = 0
                    });
                Assert.True(encoded.Succeeded, string.Join("\n", encoded.Diagnostics));
                StandardMidiFile.ValidateType1(encoded.FileBytes);
                if (whole is null) whole = encoded.FileBytes;
                else Assert.Equal(whole, encoded.FileBytes);

                // Inspect the state actually latched by Program Change in the encoded Unit,
                // not just the canonical events or the currently pending Bank.
                ParsedTrack[] tracks = ParseTracks(encoded.FileBytes);
                Assert.Equal(2, tracks.Length);
                int msb = -1, lsb = -1;
                var active = (-1, -1, -1);
                List<(long Tick, int Key)> attacks = [];
                foreach (var (tick, data) in tracks[1].ChannelEvents)
                {
                    if (data[0] == 0xb0 && data[1] == 0) msb = data[2];
                    if (data[0] == 0xb0 && data[1] == 32) lsb = data[2];
                    if (data[0] == 0xc0) active = (msb, lsb, (int)data[1]);
                    if (data[0] != 0x90 || data[2] == 0) continue;
                    attacks.Add((tick, data[1]));
                    if (tick >= 72) Assert.Equal((5, 9, 12), active);
                }
                List<(long Tick, int Key)> expected = [];
                if (only != other.Id) expected.Add((0, 60));
                if (only != f.Track.Id) expected.Add((delay, 65));
                if (end > 72 && only != other.Id) expected.Add((72, 62));
                if (end > 72 + delay && only != f.Track.Id) expected.Add((72 + delay, 67));
                Assert.Equal(expected, attacks);
                Assert.Equal(attacks.Count, tracks[1].ChannelEvents.Count(e => e.Data[0] == 0x80));
            }
        }
    }
}
