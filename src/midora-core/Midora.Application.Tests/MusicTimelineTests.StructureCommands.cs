using System.Collections.Frozen;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Theory]
    [InlineData(Kind.MappingStep, 480)]
    [InlineData(Kind.MappingChain, 480)]
    [InlineData(Kind.LogicalParameterMapping, 480)]
    [InlineData(Kind.MappingStep, 960)]
    [InlineData(Kind.MappingChain, 960)]
    [InlineData(Kind.LogicalParameterMapping, 960)]
    public void StructureReplacementPreservesOwnersAndInsertsOnlyOneStep(Kind kind, int tpqn)
    {
        using Song a = new(), b = new(tpqn);
        var src = Populate(a);
        var target = Populate(b);
        target.Route.Target = MidiValueTarget.PitchBend;
        target.Route.TargetSettings.Rounding = MappingRounding.Round;
        target.Route.TargetSettings.Overflow = MappingOverflow.Fail;
        b.Instrument.RequiresChannelIsolation = false;
        var item = kind switch
        {
            Kind.MappingStep => src.Chain[0].Id,
            Kind.MappingChain => src.Chain.Id,
            _ => src.Route.Id
        };
        var current = Share(a, Structure(a, kind, kind == Kind.MappingStep ? src.Chain.Id : default), item);
        var endpoint = Structure(b, kind, kind == Kind.LogicalParameterMapping ? target.Route.Id : target.Route.Steps.Id)
            with { InsertionIndex = kind == Kind.MappingStep ? 0 : null };
        if (kind != Kind.MappingStep)
        {
            long next = b.Project.NextStableId;
            Assert.Throws<InvalidOperationException>(() => Request(b, endpoint).Prepare(_slot));
            Assert.ThrowsAny<OperationCanceledException>(() => Request(b, endpoint).Prepare(_slot,
                confirmStructure: _ => false, confirmTiming: _ => false));
            Assert.False(b.Doc.CanUndo);
            Assert.Equal(next, b.Project.NextStableId);
            Assert.Equal(current, _slot.Query());
        }
        bool Accept(MusicStructureQuestion question)
        {
            Assert.Equal(1, question.ReplacedSteps);
            return true;
        }
        using var paste = Request(b, endpoint).Prepare(_slot, confirmStructure: Accept,
            confirmTiming: q => Accept(q.Structure!.Dependencies!));
        var selected = Assert.Single(paste.ResultIds);
        paste.Commit(b.Doc);
        var host = Live(b);
        Assert.False(host.RequiresChannelIsolation);
        var route = Assert.Single(host.ParameterMappings);
        Assert.Equal(MidiValueTarget.PitchBend, route.Target);
        Assert.Equal(target.Parameter.Id, route.ParameterId);
        Assert.Equal(target.Route.SubVoiceId, route.SubVoiceId);
        Assert.Equal(target.Route.Id, route.Id);
        Assert.Equal(host.MappingFunctions[1].Id, route.Steps[0].MappingFunctionId);
        Assert.Equal(kind == Kind.LogicalParameterMapping ? MappingOverflow.Clamp : MappingOverflow.Fail, route.TargetSettings.Overflow);
        Assert.Equal(kind == Kind.LogicalParameterMapping ? MappingRounding.Ceiling : MappingRounding.Round, route.TargetSettings.Rounding);
        Assert.Equal(kind == Kind.MappingStep, route.Steps.Id == target.Route.Steps.Id);
        if (kind == Kind.MappingStep)
        {
            Assert.Equal(route.Steps[0].Id, selected);
            Assert.Equal(target.Route.Steps[0].Id, route.Steps[1].Id);
        }
        else if (kind == Kind.MappingChain)
        {
            Assert.Equal(route.Steps.Id, selected);
            Assert.False(route.Steps.IsEnabled);
            Assert.Equal(host.Envelopes[1].Id, route.Steps[1].EnvelopeId);
            Assert.Equal(5 * tpqn / 480, host.Envelopes[1].ReleaseTicks);
            Assert.Equal(host.LogicalParameters[1].Id, route.Steps[2].LogicalParameterId);
        }
        else
        {
            Assert.Equal(route.Id, selected);
            Assert.Single(host.Envelopes);
            Assert.Single(host.LogicalParameters);
        }
        b.Doc.Undo();
        Assert.Same(b.Instrument, Live(b));
        b.Doc.Redo();
        Assert.Equal(selected, kind == Kind.MappingChain ? Live(b).ParameterMappings[0].Steps.Id
            : kind == Kind.MappingStep ? Live(b).ParameterMappings[0].Steps[0].Id : Live(b).ParameterMappings[0].Id);
    }

    [Fact]
    public void StructurePreservesMissingIdentityNeverBindsCoincidentIdEvenAfterRedo()
    {
        using Song a = new(), b = new();
        var src = Populate(a);
        var dst = Populate(b);
        Assert.Equal(dst.Function.Id, src.Function.Id);
        a.Instrument.MappingFunctions.Clear();
        var current = Share(a, Structure(a, Kind.EventInstrument), a.Instrument.Id);
        Assert.Equal(1, current.Objects!.Value.Missing);
        var endpoint = Structure(b, Kind.EventInstrument);
        Assert.Throws<InvalidOperationException>(() => Request(b, endpoint).Prepare(_slot));
        var missing = new HashSet<MidoraId>();
        for (int i = 0; i < 2; ++i)
        {
            long start = b.Project.NextStableId;
            using var paste = Request(b, endpoint).Prepare(_slot, confirmStructure: q =>
                Assert.Single(q.Missing) == MusicDependency.Function);
            paste.Commit(b.Doc);
            var host = b.Project.EventInstruments[^1];
            var reserved = host.ParameterMappings[0].Steps[0].MappingFunctionId!.Value;
            Assert.Empty(host.MappingFunctions);
            Assert.InRange(reserved.Value, start, b.Project.NextStableId - 1);
            Assert.NotEqual(dst.Function.Id, reserved);
            Assert.True(missing.Add(reserved));
            Assert.Equal(reserved, host.SubVoices[0].EventMappings.Single(m => m.Steps.Count == 3).Steps[0].MappingFunctionId);
            b.Doc.Undo();
            b.Doc.Redo();
            Assert.Equal(reserved, b.Project.EventInstruments[^1].ParameterMappings[0].Steps[0].MappingFunctionId);
        }
    }

    [Fact]
    public void StructureCutProtectsReferencedAndMandatoryOwnersAndAllowsOptionalChain()
    {
        using Song a = new(), b = new();
        var src = Populate(a);
        var old = Send(b, b.DirectNotes, b.Note());
        foreach ((Kind kind, MidoraId id) in new[]
        {
            (Kind.EventInstrument, a.Instrument.Id), (Kind.SubVoice, a.Voice.Id),
            (Kind.LogicalParameterDefinition, src.Parameter.Id), (Kind.EnvelopePreset, src.Envelope.Id),
            (Kind.MappingFunction, src.Function.Id), (Kind.MappingChain, src.Chain.Id)
        })
        {
            Assert.Throws<InvalidOperationException>(() => CutRequest(a, Structure(a, kind), id).Publish(_slot));
            Assert.Equal(old, _slot.Query());
            Assert.False(a.Doc.CanUndo);
        }
        var source = Structure(a, Kind.MappingChain);
        using var receipt = new MusicCopyRequest(a.Doc, source, new[] { src.Route.Steps.Id }.ToFrozenSet(),
            cut: true, deletionConfirmed: true).Publish(_slot);
        Assert.Equal(MusicOutcome.Cut, receipt.Complete(a.Doc).Outcome);
        Assert.Empty(Live(a).ParameterMappings);
        a.Doc.Undo();
        Assert.Single(Live(a).ParameterMappings);
        a.Doc.Redo();
        Assert.Empty(Live(a).ParameterMappings);
        Assert.Equal(Kind.MappingChain, _slot.Query().Objects!.Value.Family);
    }

    [Theory]
    [InlineData(480)]
    [InlineData(960)]
    public void StructureIndependentResourcesAndSameSessionReferencesAreDistinctPolicies(int tpqn)
    {
        using Song a = new(), b = new(tpqn);
        var src = Populate(a);
        Populate(b);
        src.Function.Name = string.Concat(Enumerable.Repeat("🎹", 256));
        b.Instrument.MappingFunctions[0].Name = src.Function.Name;
        b.Instrument.RequiresChannelIsolation = false;
        Share(a, Structure(a, Kind.EnvelopePreset), src.Envelope.Id);
        Assert.Throws<InvalidOperationException>(() => Request(b, Structure(b, Kind.EnvelopePreset)));
        Insert(a, Structure(a, Kind.EnvelopePreset) with { InsertionIndex = 0 }, 0);
        Assert.Equal(5, Live(a).Envelopes[0].ReleaseTicks);
        Assert.NotEqual(src.Envelope.Id, Live(a).Envelopes[0].Id);
        Share(a, Structure(a, Kind.LogicalParameterDefinition), src.Parameter.Id);
        Insert(b, Structure(b, Kind.LogicalParameterDefinition), 0);
        Assert.Equal("P Copy 2", Live(b).LogicalParameters[1].Name);
        Assert.True(Live(b).LogicalParameters[1].UsesExplicitEnumValues);
        Share(a, Structure(a, Kind.MappingFunction), src.Function.Id);
        Insert(b, Structure(b, Kind.MappingFunction), 0);
        Assert.EndsWith(" Copy 2", Live(b).MappingFunctions[1].Name);
        var local = Structure(a, Kind.MappingStep, src.Chain.Id);
        Share(a, local, src.Chain[0].Id);
        Assert.Throws<InvalidOperationException>(() => Request(a, local with { Instrument = a.Other.Id }));
        Insert(a, local, 0);
        Assert.Single(Live(a).MappingFunctions);
        Assert.Equal(src.Function.Id, Live(a).SubVoices[0].EventMappings.Single(m => m.Steps.Id == src.Chain.Id).Steps[^1].MappingFunctionId);
    }

    [Theory]
    [InlineData(480, 429)]
    [InlineData(240, 454)]
    [InlineData(960, 379)]
    public void StructureCurveRetainsInterpolationAndRejectsWrongTargetsOrOverlap(int tpqn, long lastLanding)
    {
        using Song a = new(), b = new(tpqn);
        b.Instrument.TemplateLengthTicks = 480; // Fix the host limit independently of TPQN.
        ValueCurve Add(Song song, MidiValueTarget target)
        {
            var curve = new ValueCurve(song.Project) { Target = target };
            song.Voice.Curves.Add(curve);
            return curve;
        }
        var source = Add(a, MidiValueTarget.PitchBend);
        source.Points.Add(new(a.Project, 70, 3, CurveInterpolation.Step));
        source.Points.Add(new(a.Project, 20, -2.5, CurveInterpolation.Linear));
        var dest = Add(b, source.Target);
        var mismatch = Add(b, MidiValueTarget.ControlChange(7));
        MusicEndpoint Curve(Song song, ValueCurve c) => Structure(song, Kind.ValueCurveContent, song.Voice.Id) with { Curve = c.Id };
        Share(a, Curve(a, source), source.Points.Select(x => x.Id).ToArray());
        Assert.Throws<InvalidOperationException>(() => Request(b, Curve(b, mismatch)).Prepare(_slot));
        Assert.Throws<InvalidOperationException>(() => Request(b, Curve(b, dest), lastLanding + 1));
        var ids = Insert(b, Curve(b, dest), lastLanding);
        var result = Live(b).SubVoices[0].Curves[0].Points;
        Assert.Equal(ids, result.Select(p => p.Id));
        Assert.Equal((lastLanding, -2.5, CurveInterpolation.Linear), (result[0].Tick, result[0].Value, result[0].Interpolation));
        Assert.Equal((479L, 3d, CurveInterpolation.Step), (result[1].Tick, result[1].Value, result[1].Interpolation));
        Assert.Throws<InvalidOperationException>(() => Request(b, Curve(b, dest), lastLanding).Prepare(_slot));
        b.Doc.Undo();
        Assert.Empty(Live(b).SubVoices[0].Curves[0].Points);
    }
}
