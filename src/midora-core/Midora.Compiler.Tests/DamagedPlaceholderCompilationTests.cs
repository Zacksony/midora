using Midora.Domain;

namespace Midora.Compiler.Tests;

public sealed class DamagedPlaceholderCompilationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IndexedDamagedMemberKeepsItsArrangementPositionButDoesNotGenerateMusic(bool shared)
    {
        var fixture = CompilerTestProject.Create(segmentLength: 480);
        using MidoraProject p = fixture.Project;
        fixture.Voice.Events.Add(TemplateEvent.Note(p, 0, 120, 60, 100));
        CompilerTestProject.AddNote(fixture.Segment, fixture.Instrument, 0, 240);
        EventInstrumentUsage parent = Assert.Single(p.EventInstrumentUsages);
        if (!shared)
        {
            parent = new(p) { EventInstrumentId = fixture.Instrument.Id };
            p.EventInstrumentUsages.Add(parent);
        }
        MidoraId missing = p.AllocateStableId();
        p.DamagedLogicalTracks.Add(new(missing, "Unreadable", "logical-tracks/missing.pb",
            "checksum mismatch", 1, parent.Id));
        p.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, missing));
        LogicalTrack sibling = new(p) { Name = "Healthy", EventInstrumentUsageId = fixture.Track.EventInstrumentUsageId };
        if (shared)
        {
            p.Tracks.Add(sibling);
            p.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, sibling.Id));
        }

        using MidoraCompiler compiler = new();
        foreach (CompilationRequest request in new CompilationRequest[] { new(), new() { IncludedTrackIds = [fixture.Track.Id] } })
        {
            CanonicalCompiledResult result = compiler.CompileFull(p, request);
            Assert.True(result.IsConsumable, string.Join(Environment.NewLine, result.Diagnostics));
            Assert.Equal(1, result.TotalNoteOnEventCount);
            Assert.DoesNotContain(result.Allocations.ToArray(), a => a.TrackId == missing);
        }
    }

    [Fact]
    public void TrackBoundToDamagedInstrumentFailsOnlyWhenItParticipates()
    {
        var fixture = CompilerTestProject.Create(segmentLength: 480);
        fixture.Voice.Events.Add(TemplateEvent.Note(fixture.Project, 0, 120, 60, 100));
        CompilerTestProject.AddNote(fixture.Segment, fixture.Instrument, 0, 240);
        MidoraId damagedInstrumentId = fixture.Project.AllocateStableId();
        fixture.Project.DamagedEventInstruments.Add(new(
            damagedInstrumentId,
            "Damaged",
            "instruments/damaged.pb",
            "hash mismatch",
            1));
        EventInstrumentUsage damagedUsage = new(fixture.Project)
        {
            EventInstrumentId = damagedInstrumentId
        };
        fixture.Project.EventInstrumentUsages.Add(damagedUsage);
        LogicalTrack damagedTrack = new(fixture.Project)
        {
            Name = "Damaged binding",
            EventInstrumentUsageId = damagedUsage.Id
        };
        Segment damagedSegment = new(fixture.Project) { LengthTicks = 480 };
        damagedSegment.Notes.Add(new LogicalNote(fixture.Project)
        {
            LengthTicks = 120,
            Note = 64,
            Velocity = 100
        });
        damagedTrack.Segments.Add(damagedSegment);
        fixture.Project.Tracks.Add(damagedTrack);
        fixture.Project.ArrangementTracks.Add(new(
            ArrangementTrackKind.LogicalTrack,
            damagedTrack.Id));

        CanonicalCompiledResult wholeProject = new MidoraCompiler().CompileFull(
            fixture.Project,
            new CompilationRequest { EndTick = 480 });
        CanonicalCompiledResult healthySelection = new MidoraCompiler().CompileFull(
            fixture.Project,
            new CompilationRequest
            {
                Purpose = CompilationPurpose.LogicalTrackAudioRender,
                EndTick = 480,
                IncludedTrackIds = [fixture.Track.Id]
            });
        CanonicalCompiledResult damagedSelection = new MidoraCompiler().CompileFull(
            fixture.Project,
            new CompilationRequest
            {
                Purpose = CompilationPurpose.LogicalTrackAudioRender,
                EndTick = 480,
                IncludedTrackIds = [damagedTrack.Id]
            });

        AssertDamagedBindingFailure(wholeProject, damagedTrack.Id, damagedInstrumentId);
        Assert.True(healthySelection.IsConsumable);
        Assert.DoesNotContain(healthySelection.Diagnostics, value =>
            value.Source.TrackId == damagedTrack.Id
            || value.Source.EventInstrumentId == damagedInstrumentId);
        AssertDamagedBindingFailure(damagedSelection, damagedTrack.Id, damagedInstrumentId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrWrongKindDefinitionIsAnErrorEvenWithWarningsAllowed(bool pointsAtTrack)
    {
        var fixture = CompilerTestProject.Create(segmentLength: 480);
        MidoraId missingInstrumentId = pointsAtTrack
            ? fixture.Track.Id
            : MidoraId.FromSequence(fixture.Project.NextStableId + 100);
        fixture.Project.FindEventInstrumentUsage(fixture.Track)!.EventInstrumentId = missingInstrumentId;
        CompilerTestProject.AddNote(fixture.Segment, fixture.Instrument, 0, 120);

        CanonicalCompiledResult result = new MidoraCompiler().CompileFull(
            fixture.Project,
            new CompilationRequest { EndTick = 480 });

        Assert.False(result.IsConsumable);
        Assert.Equal(CompilationFailureStage.SemanticValidation, result.FailureStage);
        Assert.Empty(result.Events.ToArray());
        Assert.Contains(result.Diagnostics, value =>
            value.Code == "MIDORA1303"
            && value.Severity == DiagnosticSeverity.Error
            && value.Source.EventInstrumentUsageId == fixture.Track.EventInstrumentUsageId
            && value.Source.EventInstrumentId == missingInstrumentId
            && value.Source.TrackId == fixture.Track.Id);
        Assert.DoesNotContain(result.Diagnostics, value => value.Code is "MIDORA1304" or "MIDORA1305");
    }

    [Fact]
    public void DuplicateParticipatingUsageIsRejectedWithoutSilentlyPickingOneBinding()
    {
        var f = CompilerTestProject.Create();
        using var project = f.Project;
        var usage = Assert.Single(project.EventInstrumentUsages);
        project.EventInstrumentUsages.Add(usage);
        using MidoraCompiler compiler = new();
        var result = compiler.CompileFull(project, new() { IncludedTrackIds = [f.Track.Id], EndTick = 480 });
        Assert.False(result.IsConsumable);
        Assert.Contains(result.Diagnostics, d => d.Code == "MIDORA1003" && d.Source.EventInstrumentUsageId == usage.Id);
        Assert.Empty(result.Events.ToArray());
    }

    [Fact]
    public void DamagedUsageWithIndexedParentIsNotAnUnboundTrackOrAProjectWideFailure()
    {
        var fixture = CompilerTestProject.Create(segmentLength: 480);
        EventInstrumentUsage usage = Assert.Single(fixture.Project.EventInstrumentUsages);
        fixture.Project.EventInstrumentUsages.Clear();
        fixture.Project.DamagedEventInstrumentUsages.Add(new(
            usage.Id, "Damaged", "usage.pb", "hash mismatch", 0, usage.EventInstrumentId));
        LogicalTrack healthy = new(fixture.Project) { Name = "Healthy" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(fixture.Project, healthy, fixture.Instrument.Id);
        MidoraCompiler compiler = new();
        CanonicalCompiledResult broken = compiler.CompileFull(fixture.Project, new() { EndTick = 480 });
        AssertDamagedBindingFailure(broken, fixture.Track.Id, fixture.Instrument.Id);
        Assert.DoesNotContain(broken.Diagnostics, d => d.Code == "MIDORA1413");
        CanonicalCompiledResult scoped = compiler.CompileFull(fixture.Project, new()
        {
            IncludedTrackIds = [healthy.Id],
            EndTick = 480
        });
        Assert.True(scoped.IsConsumable);
        Assert.DoesNotContain(scoped.Diagnostics, d => d.Source.EventInstrumentUsageId == usage.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WholeProjectRejectsDamagedPlaceholderStableIdCollision(bool logicalTrack)
    {
        var fixture = CompilerTestProject.Create(segmentLength: 480);
        if (logicalTrack)
        {
            fixture.Project.DamagedLogicalTracks.Add(new(
                fixture.Track.Id,
                "Damaged Track",
                "tracks/damaged.pb",
                "hash mismatch",
                1));
        }
        else
        {
            fixture.Project.DamagedEventInstruments.Add(new(
                fixture.Instrument.Id,
                "Damaged Instrument",
                "instruments/damaged.pb",
                "hash mismatch",
                1));
        }

        CanonicalCompiledResult result = new MidoraCompiler().CompileFull(
            fixture.Project,
            new CompilationRequest { EndTick = 480 });

        Assert.False(result.IsConsumable);
        Assert.Equal(CompilationFailureStage.SemanticValidation, result.FailureStage);
        Assert.Contains(result.Diagnostics, value =>
            value.Code == "MIDORA1003"
            && (logicalTrack
                ? value.Source.TrackId == fixture.Track.Id
                : value.Source.EventInstrumentId == fixture.Instrument.Id));
    }

    [Fact]
    public void ExplicitTrackScopeIgnoresUnrelatedDamagedPlaceholderStableIdCollisions()
    {
        var fixture = CompilerTestProject.Create(segmentLength: 480);
        EventInstrument excludedInstrument = new(fixture.Project)
        {
            Name = "Excluded",
            TemplateLengthTicks = 480
        };
        excludedInstrument.SubVoices.Add(new SubVoice(fixture.Project));
        fixture.Project.EventInstruments.Add(excludedInstrument);
        LogicalTrack excludedTrack = new(fixture.Project) {
            Name = "Excluded",
        };
        ProjectGraphConstruction.AddIndependentLogicalTrack(fixture.Project, excludedTrack, excludedInstrument.Id);
        fixture.Project.DamagedEventInstruments.Add(new(
            excludedInstrument.Id,
            "Damaged Instrument",
            "instruments/damaged.pb",
            "hash mismatch",
            1));
        fixture.Project.DamagedLogicalTracks.Add(new(
            excludedTrack.Id,
            "Damaged Track",
            "tracks/damaged.pb",
            "hash mismatch",
            1));

        CanonicalCompiledResult result = new MidoraCompiler().CompileFull(
            fixture.Project,
            new CompilationRequest
            {
                Purpose = CompilationPurpose.LogicalTrackAudioRender,
                EndTick = 480,
                IncludedTrackIds = [fixture.Track.Id]
            });

        Assert.True(result.IsConsumable);
        Assert.DoesNotContain(result.Diagnostics, value => value.Code == "MIDORA1003");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WholeProjectRejectsInvalidDamagedPlaceholderStableId(
        bool logicalTrack,
        bool zero)
    {
        var fixture = CompilerTestProject.Create(segmentLength: 480);
        MidoraId invalidId = zero
            ? default
            : MidoraId.FromSequence(fixture.Project.NextStableId);
        DamagedProjectObject placeholder = new(
            invalidId,
            "Damaged",
            logicalTrack ? "tracks/damaged.pb" : "instruments/damaged.pb",
            "hash mismatch",
            1);
        if (logicalTrack)
        {
            fixture.Project.DamagedLogicalTracks.Add(placeholder);
        }
        else
        {
            fixture.Project.DamagedEventInstruments.Add(placeholder);
        }

        CanonicalCompiledResult result = new MidoraCompiler().CompileFull(
            fixture.Project,
            new CompilationRequest { EndTick = 480 });

        Assert.False(result.IsConsumable);
        Assert.Equal(CompilationFailureStage.SemanticValidation, result.FailureStage);
        Assert.Contains(result.Diagnostics, value => value.Code == "MIDORA1003");
    }

    private static void AssertDamagedBindingFailure(
        CanonicalCompiledResult result,
        MidoraId trackId,
        MidoraId instrumentId)
    {
        Assert.False(result.IsConsumable);
        Assert.True(result.IsPartial);
        Assert.Equal(CompilationFailureStage.SemanticValidation, result.FailureStage);
        Assert.Contains(result.Diagnostics, value =>
            value.Code == "MIDORA1305"
            && value.Severity == DiagnosticSeverity.Error
            && value.Source.TrackId == trackId
            && value.Source.EventInstrumentId == instrumentId);
        Assert.DoesNotContain(result.Diagnostics, value =>
            value.Source.TrackId == trackId
            && value.Code is "MIDORA1303" or "MIDORA1304");
    }
}
