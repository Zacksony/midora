using System.Collections.Frozen;
using System.Diagnostics;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Domain;
using Midora.Playback;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.CoordinationProbe;

internal static class MusicStructureProbe
{
    internal static async Task RunAsync(Fixtures files)
    {
        foreach (var kind in Enum.GetValues<Kind>().Where(k => MusicCapability.Query(k).Adapter == MusicAdapter.StructureV3))
        {
            await using (var source = new Peer(files, 0))
            {
                await source.ReadyAsync();
                await source.ExpectAsync($"music-structure {kind} cut", "Cut");
            }
            await using var target = new Peer(files, 1);
            await target.ReadyAsync();
            await target.ExpectAsync($"music-structure {kind} paste", "Redone");
            Console.WriteLine($"PASS structure: {kind}, Cut/Undo/Redo, source exit, Paste/Clear/Undo/Redo");
        }
    }

    internal static string Exchange(MusicSlot slot, string sample, bool send, Action? beforeConfirm = null, bool local = false)
    {
        using MidoraProject project = new(480);
        if (!send) EventInstrumentLibrary.Create(project, "Existing");
        var host = EventInstrumentLibrary.Create(project, "Synth");
        host.RequiresChannelIsolation = true;
        var voice = host.SubVoices[0];
        host.SubVoices.Add(new(project));
        var function = new CSharpMappingFunction(project) { Name = "Transform", Body = "value * 0.5" };
        host.MappingFunctions.Add(function);
        var parameter = new LogicalParameterDefinition(project) { Name = "P" };
        host.LogicalParameters.Add(parameter);
        var env = new InstrumentEnvelope(project) { Name = "E", ReleaseTicks = 5 };
        host.Envelopes.Add(env);
        var route = new LogicalParameterMapping(project) { ParameterId = parameter.Id, SubVoiceId = voice.Id,
            Target = MidiValueTarget.ControlChange(send ? 11 : 7) };
        host.ParameterMappings.Add(route);
        var chain = voice.GetOrCreateEventMapping(new(TemplateEventKind.ControlChange, 11, TemplateEventMappingParameter.Value)).Steps;
        var curve = new ValueCurve(project) { Target = MidiValueTarget.PitchBend };
        voice.Curves.Add(curve);
        var kind = Enum.Parse<Kind>(sample);
        if (send)
        {
            chain.Add(new(project) { Operation = MappingOperation.CustomCSharp, MappingFunctionId = function.Id });
            route.Steps.Add(new(project) { Operation = MappingOperation.CustomCSharp, MappingFunctionId = function.Id });
            curve.Points.Add(new(project, 10, -15, CurveInterpolation.Linear));
        }
        MusicEndpoint? destination = null;
        if (local && kind == Kind.LogicalParameterMapping)
        {
            var other = new LogicalParameterMapping(project) { ParameterId = parameter.Id,
                SubVoiceId = voice.Id, Target = MidiValueTarget.ControlChange(7) };
            host.ParameterMappings.Add(other);
            destination = new(kind, other.Id, host.Id);
        }
        if (local && kind == Kind.MappingChain)
        {
            var other = voice.GetOrCreateEventMapping(new(TemplateEventKind.ControlChange, 7, TemplateEventMappingParameter.Value));
            destination = new(kind, other.Steps.Id, host.Id);
        }
        var endpoint = new MusicEndpoint(kind, kind switch
        {
            Kind.MappingStep or Kind.MappingChain => chain.Id,
            Kind.LogicalParameterMapping => route.Id,
            Kind.ValueCurveContent => voice.Id,
            _ => default
        }, kind == Kind.EventInstrument ? default : host.Id, Curve: kind == Kind.ValueCurveContent ? curve.Id : default);
        using ProjectCompilationSession session = new(project);
        using ProjectDocumentSession doc = new(session);
        if (send)
        {
            var id = kind switch
            {
                Kind.EventInstrument => host.Id,
                Kind.SubVoice => voice.Id,
                Kind.LogicalParameterDefinition => parameter.Id,
                Kind.LogicalParameterMapping => route.Id,
                Kind.MappingChain => chain.Id,
                Kind.MappingStep => chain[0].Id,
                Kind.MappingFunction => function.Id,
                Kind.ValueCurveContent => curve.Points[0].Id,
                Kind.EnvelopePreset => env.Id,
                _ => throw new ArgumentException(sample)
            };
            if (local) return MusicInPlace.Check(slot, doc, endpoint, [id], destination);
            using var receipt = new MusicCopyRequest(doc, endpoint, new[] { id }.ToFrozenSet(), cut: true,
                deletionConfirmed: true).Publish(slot);
            if (receipt.Complete(doc).Outcome != MusicOutcome.Cut) throw new InvalidDataException("Cut failed.");
            doc.Undo();
            doc.Redo();
            return "Cut";
        }
        var seen = slot.Query();
        using var paste = new MusicPasteRequest(doc, endpoint, seen, 25).Prepare(slot, confirmStructure: _ => { beforeConfirm?.Invoke(); return true; });
        var selected = paste.ResultIds.Single();
        if (!paste.Commit(doc).Changed || !slot.Clear(seen)) throw new InvalidDataException("Paste or Clear failed.");
        doc.Undo();
        doc.Redo();
        var dest = project.EventInstruments[^1];
        var first = dest.SubVoices[0];
        var step = first.EventMappings[0].Steps;
        var ok = kind switch
        {
            Kind.EventInstrument => dest.Id == selected && dest.ParameterMappings[0].Steps[0].MappingFunctionId == step[0].MappingFunctionId,
            Kind.SubVoice => dest.SubVoices[^1].Id == selected && dest.ParameterMappings.Count == 1 && dest.MappingFunctions.Count == 2,
            Kind.LogicalParameterDefinition => dest.LogicalParameters[^1].Id == selected,
            Kind.LogicalParameterMapping => dest.ParameterMappings.Single().Id == selected
                && dest.ParameterMappings[0].Target == MidiValueTarget.ControlChange(7) && dest.ParameterMappings[0].Steps.Count == 1,
            Kind.MappingChain => step.Id == selected && step[0].MappingFunctionId == dest.MappingFunctions[1].Id,
            Kind.MappingStep => step[0].Id == selected && step[0].MappingFunctionId == dest.MappingFunctions[1].Id,
            Kind.MappingFunction => dest.MappingFunctions[^1].Id == selected && dest.MappingFunctions.Count == 2,
            Kind.ValueCurveContent => first.Curves[0].Points.Single() is { Tick: 25, Value: -15, Interpolation: CurveInterpolation.Linear },
            Kind.EnvelopePreset => dest.Envelopes[^1].Id == selected && dest.Envelopes[^1].ReleaseTicks == 5,
            _ => false
        };
        return ok ? "Redone" : "Bad destination";
    }

    internal static string Measure(MidoraProgramDataPaths paths, string mode, int count, bool sparse)
    {
        const long MiB = 1 << 20;
        using MidoraProject project = new(480);
        var host = EventInstrumentLibrary.Create(project, "Large");
        long Tick(int i) => sparse ? i * 480L : i;
        host.TemplateLengthTicks = Tick(count) + 480;
        if (mode is "copy" or "cut")
        {
            var voice = host.SubVoices[0];
            for (int i = 0; i < count; i += 4096)
                voice.Events.AddRange(Enumerable.Range(i, Math.Min(count - i, 4096))
                    .Select(j => TemplateEvent.Note(project, Tick(j), 120, j % 128, 99)));
        }
        using ProjectCompilationSession compilation = new(project, executionMode: ProjectCompilationExecutionMode.Background,
            backgroundDebounce: TimeSpan.FromMinutes(2));
        using ProjectDocumentSession doc = new(compilation);
        MusicEndpoint endpoint = new(Kind.EventInstrument, default);
        var resources = new BoundedEditResources(temporaryRoot: paths.CompilerRunsDirectory);
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        var marks = new List<string>();
        long start = GC.GetTotalAllocatedBytes(true);
        var watch = Stopwatch.StartNew();
        void Mark(string part) => marks.Add($"{part}={watch.Elapsed.TotalMilliseconds:F1}");
        MusicSlot slot = new(paths) { Checkpoint = stage => Mark(stage.ToString()) };
        if (mode == "empty")
            return slot.Query().Empty && !MusicTimelinePolicy.Copy(doc, endpoint, 0).Allowed
                ? "OK empty rejected" : throw new InvalidDataException();
        if (mode == "paste")
        {
            var seen = slot.Query();
            Mark("query");
            using var paste = new MusicPasteRequest(doc, endpoint, seen, 0).Prepare(slot);
            Mark("ready");
            if (paste.ResultIds.Count != 1 || !paste.Commit(doc).Changed) throw new InvalidDataException();
        }
        else
        {
            using var receipt = new MusicCopyRequest(doc, endpoint, new[] { host.Id }.ToFrozenSet(),
                cut: mode == "cut", deletionConfirmed: true).Publish(slot);
            var result = receipt.Complete(doc);
            if (result.Outcome != (mode == "cut" ? MusicOutcome.Cut : MusicOutcome.Copied))
                throw new IOException("Unexpected structure publication", result.Reason);
        }
        Mark("done");
        if (mode != "copy")
        {
            doc.Undo();
            Mark("undo");
            if (project.EventInstruments.Count != 1) throw new InvalidDataException("Undo count");
            doc.Redo();
            Mark("redo");
        }
        long allocation = GC.GetTotalAllocatedBytes(true) - start;
        if (project.EventInstruments.Count != (mode == "cut" ? 0 : mode == "paste" ? 2 : 1))
            throw new InvalidDataException("Result count");
        if (mode == "paste")
        {
            int i = 0;
            foreach (var item in project.EventInstruments[1].SubVoices[0].Events.CreateQuerySnapshot().EnumerateAll())
                if (item.Tick != Tick(i) || item.Number != i++ % 128 || item.Value != 99 || item.LengthTicks != 120)
                    throw new InvalidDataException("Template mismatch.");
            if (i != count) throw new InvalidDataException("Template count");
        }
        if (mode == "copy" && (resources.ResidentBytes != 0 || resources.SpillBytes != 0 || resources.WorkingBytes != 0))
            throw new InvalidDataException("Retained structure staging.");
        using var process = Process.GetCurrentProcess();
        return $"OK {string.Join(',', marks)} alloc={allocation/MiB} live={GC.GetTotalMemory(true)/MiB} " +
            $"handles={process.HandleCount} spill={resources.PeakSpillBytes/MiB} working={resources.PeakWorkingBytes/MiB}";
    }
}
