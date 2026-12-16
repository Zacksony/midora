using System.Collections.Frozen;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Midora.Persistence;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    private static MusicEndpoint Structure(Song song, Kind kind, MidoraId owner = default) =>
        new(kind, owner, kind == Kind.EventInstrument ? default : song.Instrument.Id);

    private static EventInstrument Live(Song song) => song.Project.EventInstruments.Single(v => v.Id == song.Instrument.Id);

    private static (LogicalParameterDefinition Parameter, InstrumentEnvelope Envelope, CSharpMappingFunction Function,
        MappingChain Chain, LogicalParameterMapping Route) Populate(Song song)
    {
        var project = song.Project;
        var host = song.Instrument;
        host.RequiresChannelIsolation = true;
        host.RootNote = 65;
        host.LoopStartTick = 12;
        host.LoopEndTick = 192;
        host.PreRollTicks = 8;
        host.Color = new(123, 45, 67);
        host.Description = "音楽\n🎻";
        host.InitialState.Controllers.Add(11, 43);
        host.InitialState.NonRegisteredParameters.Add(1000, 1250);
        song.Voice.InitialState.PitchBend = -5000;
        song.Voice.RootNoteOverride = 51;
        song.Voice.Name = "Main";
        song.Voice.Events.Add(TemplateEvent.Note(project, 1, 10, 60, 100));
        var param = new LogicalParameterDefinition(project) { Name = "P", Type = LogicalParameterType.Enum,
            UsesExplicitEnumValues = true, Maximum = 50, DefaultValue = 2, DisplayMaximum = 20 };
        param.EnumItems.Add(new(project) { Name = "High", Value = 20 });
        param.EnumItems.Add(new(project) { Name = "Low", Value = 2 });
        host.LogicalParameters.Add(param);
        var env = new InstrumentEnvelope(project) { Name = "E", DelayTicks = 1, AttackTicks = 2, HoldTicks = 3,
            DecayTicks = 4, ReleaseTicks = 5, StartValue = .1, PeakValue = .75, SustainValue = .25, EndValue = .1 };
        host.Envelopes.Add(env);
        var f = new CSharpMappingFunction(project) { Name = "Transform", Body = "value + context.TriggerNote" };
        f.DeclaredContextFields.Add("TriggerNote");
        host.MappingFunctions.Add(f);
        var chain = song.Voice.GetOrCreateEventMapping(new(TemplateEventKind.Note, 0, TemplateEventMappingParameter.Value)).Steps;
        chain.IsEnabled = false;
        chain.Add(new(project) { Operation = MappingOperation.CustomCSharp, MappingFunctionId = f.Id });
        chain.Add(new(project) { IsEnabled = false, Source = MappingSource.Envelope, EnvelopeId = env.Id });
        chain.Add(new(project) { Source = MappingSource.LogicalParameter, LogicalParameterId = param.Id });
        var route = new LogicalParameterMapping(project) { ParameterId = param.Id, SubVoiceId = song.Voice.Id,
            Target = MidiValueTarget.ControlChange(11) };
        route.TargetSettings.Overflow = MappingOverflow.Clamp;
        route.TargetSettings.Rounding = MappingRounding.Ceiling;
        route.Steps.Add(new(project) { Operation = MappingOperation.CustomCSharp, MappingFunctionId = f.Id });
        host.ParameterMappings.Add(route);
        return (param, env, f, chain, route);
    }

    private MusicPasteRequest Request(Song b, MusicEndpoint target, long tick = 0) =>
        new(b.Doc, target, _slot.Query(), tick);

    [Fact]
    public async Task StructureDefinitionClosesReferencesPreservesValuesAndReopensWithoutClipboard()
    {
        using Song b = new();
        var target = Structure(b, Kind.EventInstrument) with { InsertionIndex = 1 };
        using (Song a = new())
        {
            Populate(a);
            AddGroup(a, true);
            a.Instrument.MappingFunctions.Add(new(a.Project) { Name = "Unused", Body = "value" });
            var curve = new ValueCurve(a.Project) { Target = MidiValueTarget.PitchBend };
            curve.Points.Add(new(a.Project, 20, 100, CurveInterpolation.Linear));
            curve.Points.Add(new(a.Project, 44, 12, CurveInterpolation.Step));
            a.Voice.Curves.Add(curve);
            Share(a, Structure(a, Kind.EventInstrument), a.Instrument.Id);
        }

        long initial = b.Project.NextStableId;
        using var prepared = Request(b, target).Prepare(_slot);
        MidoraId id = Assert.Single(prepared.ResultIds);
        Assert.Equal(initial, b.Project.NextStableId);
        Assert.Equal(MusicPasteEffect.NewRoots, prepared.Effect);
        Assert.True(_slot.Clear(_slot.Query()));
        prepared.Commit(b.Doc);
        void AssertContent(MidoraProject project)
        {
            var host = project.EventInstruments[1];
            Assert.Equal(id, host.Id);
            Assert.Equal("First Copy 1", host.Name);
            Assert.Equal("音楽\n🎻", host.Description);
            Assert.Equal(new MidoraColor(123, 45, 67), host.Color);
            Assert.True(host.RequiresChannelIsolation);
            Assert.Equal(65, host.RootNote);
            Assert.Equal((12L, 192L, 8L), (host.LoopStartTick!.Value, host.LoopEndTick!.Value, host.PreRollTicks));
            Assert.Equal(43, host.InitialState.Controllers[11]);
            Assert.Equal(1250, host.InitialState.NonRegisteredParameters[1000]);
            var voice = Assert.Single(host.SubVoices);
            Assert.Equal(51, voice.RootNoteOverride);
            Assert.Equal(-5000, voice.InitialState.PitchBend);
            Assert.Equal(3, voice.Events.Count);
            Assert.True(InstrumentChangeResolver.TryRead(voice, Assert.Single(voice.InstrumentChanges.Values), out _));
            var points = Assert.Single(voice.Curves).Points;
            Assert.Equal([CurveInterpolation.Linear, CurveInterpolation.Step], points.Select(p => p.Interpolation));
            var chain = voice.EventMappings.Single(v => v.Steps.Count == 3).Steps;
            Assert.False(chain.IsEnabled);
            Assert.False(chain[1].IsEnabled);
            Assert.Equal(Assert.Single(host.Envelopes).Id, chain[1].EnvelopeId);
            var p = Assert.Single(host.LogicalParameters);
            Assert.Equal([20, 2], p.EnumItems.Select(v => v.Value));
            Assert.Equal(p.Id, chain[2].LogicalParameterId);
            Assert.Equal(2, host.MappingFunctions.Count);
            Assert.Equal(host.MappingFunctions[0].Id, chain[0].MappingFunctionId);
            var route = Assert.Single(host.ParameterMappings);
            Assert.Equal(voice.Id, route.SubVoiceId);
            Assert.Equal(p.Id, route.ParameterId);
            Assert.Equal(chain[0].MappingFunctionId, Assert.Single(route.Steps).MappingFunctionId);
            Assert.Single(project.EventInstrumentUsages);
            Assert.Single(project.Tracks);
        }
        AssertContent(b.Project);
        b.Doc.Undo();
        Assert.Equal(2, b.Project.EventInstruments.Count);
        b.Doc.Redo();
        AssertContent(b.Project);
        var packages = new MidoraProjectPackageV1("1.0.0");
        string path = Path.Combine(_root, "instrument.midora");
        await new ProjectPersistenceCoordinator(b.Doc, packages).SaveProjectAsync(path);
        await using var opened = await packages.OpenAsync(path);
        AssertContent(opened.Project);
    }

    [Fact]
    public void StructureVoiceHasOnlyUsedDependenciesAndNoInboundRoutes()
    {
        using Song a = new(), b = new();
        var src = Populate(a);
        a.Instrument.MappingFunctions.Add(new(a.Project) { Name = "Extra", Body = "value" });
        a.Voice.EventMappings[0].Steps.Add(new(a.Project) { MappingFunctionId = src.Function.Id, IsEnabled = false });
        var existing = Populate(b);
        var endpoint = Structure(b, Kind.SubVoice);
        var current = Share(a, Structure(a, Kind.SubVoice), a.Voice.Id);
        Assert.Equal(1, current.Objects!.Value.Omitted);
        long first = b.Project.NextStableId;
        Assert.ThrowsAny<OperationCanceledException>(() => Request(b, endpoint).Prepare(_slot, confirmStructure: _ => false));
        Assert.Equal(first, b.Project.NextStableId);
        Assert.False(b.Doc.CanUndo);
        for (int i = 1; i <= 2; ++i)
        {
            using var prepared = Request(b, endpoint).Prepare(_slot, confirmStructure: question =>
            {
                Assert.Equal((1, 1, 1, 1), (question.NewFunctions, question.NewEnvelopes, question.NewParameters, question.OmittedRoutes));
                return true;
            });
            var voice = Assert.Single(prepared.ResultIds);
            prepared.Commit(b.Doc);
            var host = Live(b);
            Assert.Equal(voice, host.SubVoices[i].Id);
            Assert.Single(host.ParameterMappings);
            Assert.Equal(i + 1, host.MappingFunctions.Count);
            Assert.Equal(existing.Function.Id, host.ParameterMappings[0].Steps[0].MappingFunctionId);
            Assert.Equal($"Transform Copy {i + 1}", host.MappingFunctions[i].Name);
            var calls = host.SubVoices[i].EventMappings.SelectMany(m => m.Steps).Where(s => s.MappingFunctionId != null).ToArray();
            Assert.Equal(2, calls.Length);
            Assert.All(calls, step => Assert.Equal(host.MappingFunctions[i].Id, step.MappingFunctionId));
            Assert.NotEqual(host.MappingFunctions[i - 1].Id, host.MappingFunctions[i].Id);
        }
    }
}
