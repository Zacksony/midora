using Midora.Compiler;
using Midora.Domain;

namespace Midora.AudioRender.Tests;

public sealed class AudioRenderCompilationCoordinatorTests
{
    [Fact]
    public void WholeMixUsesOneDedicatedCanonicalContextAndIgnoresMuteSoloState()
    {
        MidoraProject project = AudioRenderTestProject.Create(
            ("Piano", 192, 60),
            ("Strings", 384, 64));
        LogicalTrack unbound = new(project) { Name = "Unbound" };
        ProjectGraphConstruction.AddUnboundLogicalTrack(project, unbound);
        using MidoraCompiler compiler = new();

        AudioRenderCompilationResult result = new AudioRenderCompilationCoordinator(compiler).Compile(new()
        {
            Project = project,
            StartTick = 24,
            EndTick = 480,
            SelectedTrackIds = new HashSet<MidoraId>
            {
                project.Tracks[0].Id,
                project.Tracks[1].Id,
                unbound.Id
            }
        });

        CanonicalCompiledResult mix = Assert.IsType<CanonicalCompiledResult>(result.CompiledResult);
        Assert.True(result.HasRenderableOutput);
        Assert.Equal(CompilationPurpose.AudioRender, mix.Purpose);
        Assert.Equal(24, mix.StartTick);
        Assert.Equal(480, mix.EndTick);
        Assert.Contains(result.Diagnostics, value =>
            value.Code == "MIDORA-AUDIO-RENDER-TRACK-UNBOUND"
            && value.Severity == AudioRenderDiagnosticSeverity.Info);
    }

    [Fact]
    public void NaturalRangeAndAllocationsFollowTheSelectionBeforeMixing()
    {
        MidoraProject project = AudioRenderTestProject.Create(
            ("Short", 192, 60),
            ("Long", 768, 64));
        using MidoraCompiler compiler = new();

        var coordinator = new AudioRenderCompilationCoordinator(compiler);
        foreach (int count in new[] { 2, 1, 2 })
        {
            var ids = project.Tracks.Take(count).Select(t => t.Id).ToHashSet();
            var result = coordinator.Compile(new() { Project = project, SelectedTrackIds = ids });
            Assert.True(result.HasRenderableOutput);
            var mix = Assert.IsType<CanonicalCompiledResult>(result.CompiledResult);
            Assert.Equal(CompilationPurpose.AudioRender, mix.Purpose);
            Assert.Equal(count == 1 ? 192 : 768, mix.EndTick);
            Assert.True(ids.SetEquals(mix.Allocations.ToArray().Select(a => a.TrackId)));
        }
    }

    [Fact]
    public void WholeMixRendersPureMidiOnlyProjectAndUsesItsNaturalRange()
    {
        MidoraProject project = new(192);
        MidiChannelRoot root = new(project)
        {
            Name = "Piano",
            RoutingMode = MidiChannelRootRoutingMode.Auto,
            ChannelMode = MidiChannelMode.Melodic
        };
        PureMidiTrack track = new(project)
        {
            Name = "Imported Track",
            MidiChannelRootId = root.Id
        };
        MidiSegment segment = new(project)
        {
            ProjectStartTick = 384,
            LengthTicks = 768
        };
        segment.Notes.Add(new(project)
        {
            StartTick = 0,
            LengthTicks = 384,
            Key = 60,
            NoteOnVelocity = 100
        });
        track.Segments.Add(segment);
        project.MidiChannelRoots.Add(root);
        project.PureMidiTracks.Add(track);
        project.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
        using MidoraCompiler compiler = new();

        AudioRenderCompilationResult result = new AudioRenderCompilationCoordinator(compiler).Compile(new()
        {
            Project = project
        });

        var mix = Assert.IsType<CanonicalCompiledResult>(result.CompiledResult);
        Assert.True(result.HasRenderableOutput, string.Join(Environment.NewLine, mix.Diagnostics));
        Assert.Equal(1152, mix.EndTick);
        Assert.Contains(mix.Events.ToArray(), value =>
            value.Role == CanonicalEventRole.DirectMidi
            && value.Source.PureMidiTrackId == track.Id);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WholeMixIncludesExactlyTheSelectedLogicalAndPureMidiTracks(bool logical, bool midi)
    {
        using MidoraProject project = AudioRenderTestProject.Create(("Logical", 192, 60));
        MidiChannelRoot root = new(project)
        {
            Name = "Root",
            RoutingMode = MidiChannelRootRoutingMode.Auto,
            ChannelMode = MidiChannelMode.Melodic
        };
        PureMidiTrack track = new(project) { Name = "MIDI", MidiChannelRootId = root.Id };
        MidiSegment segment = new(project) { LengthTicks = 384 };
        segment.Notes.Add(new(project)
        {
            LengthTicks = 192,
            Key = 72,
            NoteOnVelocity = 90
        });
        track.Segments.Add(segment);
        project.MidiChannelRoots.Add(root);
        project.PureMidiTracks.Add(track);
        project.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
        using MidoraCompiler compiler = new();
        HashSet<MidoraId> selected = [];
        if (logical) selected.Add(project.Tracks[0].Id);
        if (midi) selected.Add(track.Id);

        AudioRenderCompilationResult result = new AudioRenderCompilationCoordinator(compiler).Compile(new()
        {
            Project = project,
            SelectedTrackIds = selected
        });

        var mix = Assert.IsType<CanonicalCompiledResult>(result.CompiledResult);
        Assert.True(result.HasRenderableOutput, string.Join(Environment.NewLine, mix.Diagnostics));
        var events = mix.Events.ToArray();
        Assert.Equal(midi, events.Any(value =>
            value.Role == CanonicalEventRole.DirectMidi && value.Source.PureMidiTrackId == track.Id));
        Assert.Equal(logical, events.Any(value =>
            value.Role == CanonicalEventRole.NoteOn && value.Source.TrackId == project.Tracks[0].Id));
    }

    [Fact]
    public void ExplicitlySelectedBoundEmptyInstrumentRemainsASilentTarget()
    {
        MidoraProject project = AudioRenderTestProject.Create(("Audible", 192, 60));
        EventInstrument emptyInstrument = new(project)
        {
            Name = "Empty",
            RootNote = 60,
            TemplateLengthTicks = 192
        };
        SubVoice emptyVoice = new(project) { Name = "Empty Voice" };
        emptyInstrument.SubVoices.Add(emptyVoice);
        project.EventInstruments.Add(emptyInstrument);
        LogicalTrack silentTrack = new(project) {
            Name = "Silent",
        };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, silentTrack, emptyInstrument.Id);
        Segment silentSegment = new(project) { LengthTicks = 384 };
        silentSegment.Notes.Add(new(project)
        {
            LengthTicks = 384,
            Note = 64,
            Velocity = 100
        });
        silentTrack.Segments.Add(silentSegment);
        using MidoraCompiler compiler = new();

        AudioRenderCompilationResult result = new AudioRenderCompilationCoordinator(compiler).Compile(new()
        {
            Project = project,
            SelectedTrackIds = new HashSet<MidoraId> { silentTrack.Id }
        });

        Assert.True(result.HasRenderableOutput);
        var silent = Assert.IsType<CanonicalCompiledResult>(result.CompiledResult);
        Assert.Equal(384, silent.EndTick);
        Assert.DoesNotContain(silent.Events.ToArray(), value =>
            value.Role is CanonicalEventRole.NoteOn or CanonicalEventRole.NoteOff);
        Assert.Equal(silentTrack.Id, Assert.Single(silent.Allocations.ToArray()).TrackId);
        Assert.Contains(silent.Diagnostics, value =>
            value.Code == "MIDORA1225"
            && value.Severity == DiagnosticSeverity.Info
            && value.Source.SubVoiceId == emptyVoice.Id);
    }

    [Fact]
    public void NoBoundSelectedTrackBlocksBeforeRendering()
    {
        MidoraProject project = new(192);
        LogicalTrack track = new(project) { Name = "Unbound" };
        project.Tracks.Add(track);
        using MidoraCompiler compiler = new();

        AudioRenderCompilationResult result = new AudioRenderCompilationCoordinator(compiler).Compile(new()
        {
            Project = project,
            SelectedTrackIds = new HashSet<MidoraId> { track.Id }
        });

        Assert.False(result.HasRenderableOutput);
        Assert.Null(result.CompiledResult);
        Assert.Contains(result.Diagnostics, value => value.Code == "MIDORA-AUDIO-RENDER-NO-TARGETS");
    }

    [Fact]
    public void BrokenDefinitionCannotDisappearBehindAHealthyAudioRenderTarget()
    {
        using MidoraProject project = AudioRenderTestProject.Create(("Healthy", 192, 60), ("Broken", 192, 68));
        LogicalTrack healthy = project.Tracks[0], broken = project.Tracks[1];
        EventInstrumentUsage usage = project.FindEventInstrumentUsage(broken)!;
        using MidoraCompiler compiler = new();
        AudioRenderCompilationCoordinator coordinator = new(compiler);
        foreach (var wrong in new[] { healthy.Id, project.AllocateStableId() })
        {
            usage.EventInstrumentId = wrong;
            var result = coordinator.Compile(new() { Project = project });
            Assert.False(result.HasRenderableOutput);
            Assert.True(result.HasGlobalError);
            Assert.Contains(result.Diagnostics, d => d.Code == "MIDORA1303" && d.TrackId == broken.Id);
            Assert.DoesNotContain(result.Diagnostics, d => d.Code is "MIDORA-AUDIO-RENDER-TRACK-UNBOUND"
                or "MIDORA-AUDIO-RENDER-EMPTY-RANGE");
            Assert.Contains(result.CompiledResult!.Diagnostics, d =>
                d.Code == "MIDORA1303" && d.Source.EventInstrumentUsageId == usage.Id);
            var selected = coordinator.Compile(new()
            {
                Project = project, SelectedTrackIds = new HashSet<MidoraId> { healthy.Id }
            });
            Assert.True(selected.HasRenderableOutput);
            Assert.Single(selected.CompiledResult!.Context.IncludedTrackIds.ToArray());
        }
    }

    [Theory]
    [InlineData(false, "MIDORA1413")]
    [InlineData(true, "MIDORA1003")]
    public void MissingOrDuplicateUsageIsNotAPartialRender(bool duplicate, string code)
    {
        using var project = AudioRenderTestProject.Create(("Healthy", 192, 60), ("Broken", 192, 68));
        var track = project.Tracks[1];
        var usage = project.FindEventInstrumentUsage(track)!;
        if (duplicate) project.EventInstrumentUsages.Add(usage);
        else project.EventInstrumentUsages.Remove(usage);

        using var compiler = new MidoraCompiler();
        var coordinator = new AudioRenderCompilationCoordinator(compiler);
        var result = coordinator.Compile(new() { Project = project });
        Assert.True(result.HasGlobalError);
        Assert.False(result.HasRenderableOutput);
        Assert.Contains(result.Diagnostics, d => d.Code == code);
        Assert.Contains(result.CompiledResult!.Diagnostics, d =>
            d.Code == code && d.Source.EventInstrumentUsageId == usage.Id);
    }

    [Fact]
    public void DamagedUsageBlocksTheMixButIsNotAnUnboundShell()
    {
        using MidoraProject project = AudioRenderTestProject.Create(("Healthy", 192, 60), ("Damaged", 192, 68));
        LogicalTrack damaged = project.Tracks[1];
        EventInstrumentUsage usage = project.FindEventInstrumentUsage(damaged)!;
        project.EventInstrumentUsages.Remove(usage);
        project.DamagedEventInstrumentUsages.Add(new(
            usage.Id, "Damaged", "usage.pb", "Invalid protobuf", 1, usage.EventInstrumentId));
        using MidoraCompiler compiler = new();
        var result = new AudioRenderCompilationCoordinator(compiler).Compile(new() { Project = project });
        Assert.False(result.HasRenderableOutput);
        var item = Assert.IsType<CanonicalCompiledResult>(result.CompiledResult);
        Assert.False(item.IsConsumable);
        Assert.Contains(item.Diagnostics, d => d.Code == "MIDORA1305" && d.Source.TrackId == damaged.Id
            && d.Source.EventInstrumentUsageId == usage.Id);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "MIDORA-AUDIO-RENDER-TRACK-UNBOUND"
            or "MIDORA-AUDIO-RENDER-EMPTY-RANGE");
        Assert.Contains(result.Diagnostics, d => d.Code == "MIDORA1305" && d.TrackId == damaged.Id);
    }

    [Fact]
    public void WholeMixPreservesDamagedInstrumentBindingAsCanonicalError()
    {
        MidoraProject project = AudioRenderTestProject.Create(("Healthy", 192, 60));
        MidoraId damagedInstrumentId = project.AllocateStableId();
        project.DamagedEventInstruments.Add(new(
            damagedInstrumentId,
            "Damaged",
            "event-instruments/damaged.pb",
            "Invalid protobuf",
            1));
        LogicalTrack damagedTrack = CreateDamagedTrack(project, damagedInstrumentId);
        project.Tracks.Add(damagedTrack);
        project.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, damagedTrack.Id));
        using MidoraCompiler compiler = new();

        AudioRenderCompilationResult result = new AudioRenderCompilationCoordinator(compiler).Compile(new()
        {
            Project = project,
            SelectedTrackIds = new HashSet<MidoraId>
            {
                project.Tracks[0].Id,
                damagedTrack.Id
            }
        });

        var item = Assert.IsType<CanonicalCompiledResult>(result.CompiledResult);
        Assert.False(item.IsConsumable);
        Assert.False(result.HasRenderableOutput);
        Assert.Contains(damagedTrack.Id, item.Context.IncludedTrackIds.ToArray());
        Assert.Contains(item.Diagnostics, value =>
            value.Code == "MIDORA1305"
            && value.Severity == DiagnosticSeverity.Error
            && value.Source.TrackId == damagedTrack.Id
            && value.Source.EventInstrumentId == damagedInstrumentId);
        Assert.DoesNotContain(result.Diagnostics, value =>
            value.Code == "MIDORA-AUDIO-RENDER-TRACK-UNBOUND"
            && value.TrackId == damagedTrack.Id);

        var healthy = new AudioRenderCompilationCoordinator(compiler).Compile(new()
        {
            Project = project,
            SelectedTrackIds = new HashSet<MidoraId> { project.Tracks[0].Id }
        });
        Assert.True(healthy.HasRenderableOutput);
        Assert.DoesNotContain(healthy.CompiledResult!.Diagnostics, value => value.Source.TrackId == damagedTrack.Id);
    }

    [Fact]
    public void RangeMixRestoresCrossTrackParameterBeforeOriginalDataAndOnlyForSelectedSources()
    {
        using MidoraProject p = new(480);
        MidiChannelRoot root = new(p) { Name = "Shared" };
        PureMidiTrack selectors = new(p) { Name = "Select" }, data = new(p) { Name = "Write" };
        ProjectGraphConstruction.AddPureMidiTrack(p, root, selectors, addRoot: true);
        ProjectGraphConstruction.AddPureMidiTrack(p, root, data, addRoot: false);
        MidiSegment a = new(p) { LengthTicks = 80 }, b = new(p) { LengthTicks = 180 };
        selectors.Segments.Add(a);
        data.Segments.Add(b);
        void Send(MidiSegment s, int tick, int cc, int value) => s.ChannelEvents.Add(new(p)
        {
            Tick = tick, Kind = DirectMidiChannelEventKind.ControlChange,
            Data1 = cc, Data2 = value, Order = s.ChannelEvents.Count
        });
        Send(a, 1, 101, 0); Send(a, 2, 100, 0); Send(b, 4, 6, 48); Send(b, 96, 38, 21);
        b.Notes.Add(new(p) { StartTick = 99, LengthTicks = 24, Key = 64, NoteOnVelocity = 90, NoteOffOrder = 1 });
        using var compiler = new MidoraCompiler();
        AudioRenderCompilationCoordinator coordinator = new(compiler);
        foreach (bool both in new[] { true, false, true })
        {
            var item = coordinator.Compile(new()
            {
                Project = p, StartTick = 96, EndTick = 150,
                SelectedTrackIds = both ? new HashSet<MidoraId> { selectors.Id, data.Id }
                    : new HashSet<MidoraId> { data.Id }
            });
            Assert.True(item.HasRenderableOutput, string.Join("\n", item.Diagnostics));
            var messages = item.CompiledResult!.QueryEventPages(96, 97).SelectMany(p => p.Items)
                .Where(e => e.Message.MessageType == Midora.Midi.MidiMessageType.ControlChange
                    && e.Message.Byte1 is 101 or 100 or 6 or 38).ToArray();
            Assert.Equal(both ? new[] { "101:0", "100:0", "6:48", "38:21" } : ["38:21"],
                messages.Select(e => $"{e.Message.Byte1}:{e.Message.Byte2}"));
            Assert.Equal(CanonicalEventRole.DirectMidi, messages[^1].Role);
            Assert.All(messages.SkipLast(1), e => Assert.Equal(CanonicalEventRole.RangeRestore, e.Role));
        }
    }

    [Fact]
    public void RejectsZeroLengthManualRange()
    {
        MidoraProject project = AudioRenderTestProject.Create(("Track", 192, 60));
        using MidoraCompiler compiler = new();
        AudioRenderCompilationCoordinator coordinator = new(compiler);

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => coordinator.Compile(new()
        {
            Project = project,
            StartTick = 100,
            EndTick = 100
        }));
    }

    private static LogicalTrack CreateDamagedTrack(
        MidoraProject project,
        MidoraId damagedInstrumentId)
    {
        EventInstrumentUsage usage = new(project)
        {
            EventInstrumentId = damagedInstrumentId
        };
        project.EventInstrumentUsages.Add(usage);
        LogicalTrack track = new(project)
        {
            Name = "Damaged Track",
            EventInstrumentUsageId = usage.Id
        };
        Segment segment = new(project) { LengthTicks = 192 };
        segment.Notes.Add(new(project)
        {
            LengthTicks = 96,
            Note = 64,
            Velocity = 100
        });
        track.Segments.Add(segment);
        return track;
    }
}
