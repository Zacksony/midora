using System.Collections.Frozen;
using System.Diagnostics;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Domain;
using Midora.Playback;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.CoordinationProbe;

// No object values or project handles travel through the harness pipe.
internal static class MusicEventProbe
{
    internal static async Task RunAsync(Fixtures files)
    {
        foreach (string sample in new[] { "conductor", "opaque", "raw", "inst2", "inst3", "points", "lane" })
        {
            await using (var source = new Peer(files, 0))
            {
                await source.ReadyAsync();
                await source.ExpectAsync($"music-event {sample} cut", "Cut");
            }
            await using var target = new Peer(files, 1);
            await target.ReadyAsync();
            await target.ExpectAsync($"music-event {sample} paste", "Redone");
            Console.WriteLine($"PASS events: {sample} cut/undo/redo, source exit, paste/clear/undo/redo");
        }
    }

    internal static string Exchange(MusicSlot slot, string sample, bool send, bool local = false)
    {
        using MidoraProject project = new(480);
        if (!send) EventInstrumentLibrary.Create(project, "Unrelated");
        var instrument = EventInstrumentLibrary.Create(project, "Synth");
        var voice = instrument.SubVoices[0];
        LogicalTrack logical = new(project) { Name = "Track" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, logical, instrument.Id);
        Segment segment = new(project) { LengthTicks = 480 };
        logical.Segments.Add(segment);
        PureMidiTrack track = new(project) { Name = "MIDI" };
        ProjectGraphConstruction.AddPureMidiTrack(project, new(project) { Name = "Root" }, track, addRoot: true);
        MidiSegment midi = new(project) { LengthTicks = 480 };
        track.Segments.Add(midi);
        if (local && sample == "lane") logical.Segments.Add(new(project) { ProjectStartTick = 480, LengthTicks = 480 });
        LogicalParameterDefinition parameter = new(project) { Name = "Gain", Maximum = 127 };
        instrument.LogicalParameters.Add(parameter);
        LogicalParameterLane lane = new(project) { ParameterId = parameter.Id };
        if (sample == "points" || send && sample == "lane") segment.ParameterLanes.Add(lane);
        bool template = sample == "inst2" ? send : !send;
        MusicEndpoint endpoint = sample switch
        {
            "conductor" => MusicEndpoint.Conductor,
            "opaque" => new(Kind.OpaqueMidiEvents, midi.Id),
            "raw" => new(Kind.DirectMidiEvents, midi.Id),
            "inst2" or "inst3" => template ? new(Kind.InstrumentChanges, voice.Id, instrument.Id)
                : new(Kind.InstrumentChanges, midi.Id),
            "points" => new(Kind.LogicalParameterLaneContent, segment.Id, ParameterLane: lane.Id),
            "lane" => new(Kind.LogicalParameterLane, segment.Id, ParameterLane: send ? lane.Id : default),
            _ => throw new ArgumentOutOfRangeException(nameof(sample))
        };
        List<MidoraId> ids = [];
        if (send)
        {
            switch (sample)
            {
                case "conductor":
                    var tempo = new TempoChange(project, 10, 150);
                    var marker = new ProjectMarker(project, 10, "♪");
                    project.Conductor.Tempos.Add(tempo);
                    project.Conductor.Markers.Add(marker);
                    ids.AddRange([marker.Id, tempo.Id]);
                    break;
                case "opaque":
                    byte[] bytes = new byte[140_001];
                    bytes[^1] = 247;
                    OpaqueMidiEvent opaque = new(project) { Kind = OpaqueMidiEventKind.SystemExclusive, Tick = 10, Payload = bytes };
                    midi.OpaqueEvents.Add(opaque);
                    ids.Add(opaque.Id);
                    break;
                case "raw":
                    DirectMidiChannelEvent raw = new(project) { Kind = DirectMidiChannelEventKind.NoteOff,
                        Tick = 10, Data1 = 23, Data2 = 80, Order = 77 };
                    midi.ChannelEvents.Add(raw);
                    ids.Add(raw.Id);
                    break;
                case "lane":
                case "points":
                    CurvePoint point = new(project, 10, 88, CurveInterpolation.Step);
                    lane.Points.Add(point);
                    ids.Add(sample == "lane" ? lane.Id : point.Id);
                    break;
            }
        }
        using ProjectCompilationSession compilation = new(project);
        using ProjectDocumentSession doc = new(compilation);
        MidiSegment Midi() => project.PureMidiTracks.Single().Segments.Single();
        LogicalParameterLane? Lane() => project.Tracks.Single().Segments.Single().ParameterLanes.SingleOrDefault();
        int Count() => sample switch
        {
            "conductor" => project.Conductor.Tempos.Count - 1 + project.Conductor.Markers.Count,
            "raw" => Midi().ChannelEvents.Count,
            "opaque" => Midi().OpaqueEvents.Count,
            "lane" or "points" => Lane()?.Points.Count ?? 0,
            _ => InstrumentChangeSelectionQuery.Capture(project, endpoint.GroupOwner).Groups.Count
        };

        if (send)
        {
            if (sample is "inst2" or "inst3")
            {
                doc.Execute(template
                    ? ProjectDomainEditCommands.SetSubVoiceInstrumentChange(instrument.Id, voice.Id, 10, new(2, 3, 4))
                    : ProjectDomainEditCommands.SetMidiInstrumentChange(midi.Id, 10, new(2, 3, 4)));
                ids.AddRange(InstrumentChangeSelectionQuery.Capture(project, endpoint.GroupOwner).Groups.Values.Single().MemberIds);
            }
            if (local)
            {
                var target = sample == "lane" ? endpoint with { ParameterLane = default, Owner = logical.Segments[1].Id } : endpoint;
                return MusicInPlace.Check(slot, doc, endpoint, ids, target);
            }
            int original = Count();
            using var receipt = new MusicCopyRequest(doc, endpoint, ids.ToFrozenSet(), cut: true).Publish(slot);
            var cut = receipt.Complete(doc);
            if (cut.Outcome != MusicOutcome.Cut || Count() != 0) return "Not cut";
            doc.Undo();
            if (Count() != original) return "Bad undo";
            doc.Redo();
            return Count() == 0 ? "Cut" : "Bad redo";
        }
        var seen = slot.Query();
        using var paste = new MusicPasteRequest(doc, endpoint, seen, 20)
            .Prepare(slot, chooseParameter: q => q.Options.Single().Id);
        var selected = paste.ResultIds.ToArray();
        if (!paste.Commit(doc).Changed || !slot.Clear(seen)) return "Not pasted";
        doc.Undo();
        if (Count() != 0) return "Bad undo";
        doc.Redo();
        bool ValidGroup()
        {
            var context = InstrumentChangeSelectionQuery.Capture(project, endpoint.GroupOwner);
            var group = context.Groups.Values.Single();
            return group.MemberIds.Order().SequenceEqual(selected.Order())
                && context.Read(group) is { Tick: 20, BankMsb: 2, BankLsb: 3, Program: 4 };
        }
        bool ok = sample switch
        {
            "inst2" or "inst3" => ValidGroup(),
            "conductor" => project.Conductor.Tempos.Last() is { Tick: 20, BeatsPerMinute: 150 }
                && project.Conductor.Markers.Single().Name == "♪",
            "raw" => Midi().ChannelEvents.Single() is { Kind: DirectMidiChannelEventKind.NoteOff, Tick: 20, Order: 77, Data2: 80 },
            "opaque" => Midi().OpaqueEvents.Single() is { Tick: 20, Payload.Length: 140_001 } item && item.Payload[^1] == 247,
            _ => Lane() is { } created && created.ParameterId == parameter.Id && created.Points.Single() is { Tick: 20, Value: 88 }
                && selected.Single() == (sample == "lane" ? created.Id : created.Points.Single().Id)
        };
        return ok && slot.Query().Empty ? "Redone" : "Bad destination";
    }

    internal static string Measure(MidoraProgramDataPaths paths, string mode, int count, bool sparse)
    {
        const long MiB = 1 << 20;
        using MidoraProject project = new(480);
        var instrument = EventInstrumentLibrary.Create(project, "Large");
        LogicalTrack track = new(project) { Name = "Track" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, instrument.Id);
        long Tick(int i) => sparse ? i * 480L : i;
        Segment segment = new(project) { LengthTicks = Tick(count) + 480 };
        track.Segments.Add(segment);
        LogicalParameterDefinition parameter = new(project) { Name = "Gain", Maximum = 127 };
        instrument.LogicalParameters.Add(parameter);
        LogicalParameterLane lane = new(project) { ParameterId = parameter.Id };
        segment.ParameterLanes.Add(lane);
        if (mode is "copy" or "cut")
            lane.Points.AddRange(Enumerable.Range(0, count)
                .Select(i => new CurvePoint(project, Tick(i), i % 128, CurveInterpolation.Step)));
        using ProjectCompilationSession compilation = new(project, executionMode: ProjectCompilationExecutionMode.Background,
            backgroundDebounce: TimeSpan.FromMinutes(2));
        using ProjectDocumentSession document = new(compilation);
        var ids = lane.Points.CreateQuerySnapshot().EnumerateAll().Select(p => p.Id).ToFrozenSet();
        MusicEndpoint endpoint = new(Kind.LogicalParameterLaneContent, segment.Id, ParameterLane: lane.Id);
        var resources = new BoundedEditResources(temporaryRoot: paths.CompilerRunsDirectory);
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        var marks = new List<string>();
        long start = GC.GetTotalAllocatedBytes(true);
        var watch = Stopwatch.StartNew();
        void Mark(string part) => marks.Add($"{part}={watch.Elapsed.TotalMilliseconds:F1}");
        MusicSlot slot = new(paths) { Checkpoint = stage => Mark(stage.ToString()) };
        LogicalParameterLane Current() => project.Tracks[0].Segments[0].ParameterLanes.Single();
        if (mode == "empty")
        {
            if (slot.Query().Empty && !MusicTimelinePolicy.Copy(document, endpoint, 0).Allowed)
                return "OK empty rejected";
            throw new InvalidDataException("Empty point selection accepted.");
        }
        if (mode == "paste")
        {
            var seen = slot.Query();
            Mark("query");
            using var paste = new MusicPasteRequest(document, endpoint, seen, 7)
                .Prepare(slot, chooseParameter: q => q.Options.Single().Id);
            Mark("ready");
            if (paste.ResultIds.Count != count || !paste.Commit(document).Changed) throw new InvalidDataException();
        }
        else
        {
            using var receipt = new MusicCopyRequest(document, endpoint, ids, mode == "cut").Publish(slot);
            var result = receipt.Complete(document);
            if (result.Outcome != (mode == "cut" ? MusicOutcome.Cut : MusicOutcome.Copied))
                throw new IOException("Unexpected parameter publication", result.Reason);
        }
        Mark("done");
        if (mode != "copy")
        {
            document.Undo();
            Mark("undo");
            if (Current().Points.Count != (mode == "cut" ? count : 0)) throw new InvalidDataException("Undo count");
            document.Redo();
            Mark("redo");
        }
        long allocation = GC.GetTotalAllocatedBytes(true) - start;
        if (Current().Points.Count != (mode == "cut" ? 0 : count)) throw new InvalidDataException("Result count");
        if (mode == "paste")
        {
            int i = 0;
            foreach (var item in Current().Points.CreateQuerySnapshot().EnumerateAll())
            {
                if (item.Tick != Tick(i) + 7 || item.Value != i++ % 128 || item.Interpolation != CurveInterpolation.Step)
                    throw new InvalidDataException("Parameter mismatch.");
            }
        }
        if (mode == "copy" && (resources.ResidentBytes != 0 || resources.SpillBytes != 0 || resources.WorkingBytes != 0))
            throw new InvalidDataException($"Parameter transfer retained staging: {resources.WorkingBytes}/{resources.ResidentBytes}/{resources.SpillBytes} bytes.");
        using var process = Process.GetCurrentProcess();
        return $"OK {string.Join(',', marks)} alloc={allocation/MiB} live={GC.GetTotalMemory(true)/MiB} " +
            $"handles={process.HandleCount} spill={resources.PeakSpillBytes/MiB} working={resources.PeakWorkingBytes/MiB}";
    }
}
