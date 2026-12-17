using System.Collections.Frozen;
using Midora.Application;
using Midora.Domain;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;

namespace Midora.CoordinationProbe;

internal static partial class BulkProbe
{
    // Control groups, independent of the Direct MIDI delta implementation.
    private static (int, int) Other(string type, string action, int n, Timer timer, Fingerprint hash)
    {
        using MidoraProject project = new(480);
        var host = EventInstrumentLibrary.Create(project, "Instrument");
        host.TemplateLengthTicks = 4L * n + 480;
        var voice = host.SubVoices[0];
        LogicalTrack track = new(project) { Name = "L" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, host.Id);
        Segment segment = new(project) { LengthTicks = 4L * n + 480 };
        track.Segments.Add(segment);
        LogicalParameterDefinition parameter = new(project) { Name = "Gain", Maximum = 127 };
        host.LogicalParameters.Add(parameter);
        LogicalParameterLane lane = new(project) { ParameterId = parameter.Id };
        segment.ParameterLanes.Add(lane);
        long first = project.NextStableId;
        var range = Enumerable.Range(0, n);
        switch (type)
        {
            case "logical":
                segment.Notes.AddRange(range.Select(i => new LogicalNote(project)
                    { StartTick = 4L * i, LengthTicks = 2, Note = 12 + i % 96, Velocity = 90 }));
                break;
            case "parameter":
                lane.Points.AddRange(range.Select(i => new CurvePoint(project, 4L * i, i % 100, CurveInterpolation.Step)));
                break;
            case "template":
                voice.Events.AddRange(range.Select(i => TemplateEvent.Note(project, 4L * i, 2, 12 + i % 96, 90)));
                break;
            case "template-cc":
                voice.Events.AddRange(range.Select(i => TemplateEvent.ControlChange(project, 4L * i, 11, i % 100)));
                break;
            default: throw new ArgumentException(type);
        }

        using ProjectCompilationSession compilation = new(project, executionMode: ProjectCompilationExecutionMode.Background,
            backgroundDebounce: TimeSpan.FromMinutes(10));
        using ProjectDocumentSession doc = new(compilation);
        Watch(project, compilation, doc);
        var ids = range.Select(i => new MidoraId(first + i)).ToFrozenSet();
        Segment Current() => project.Tracks.Single().Segments.Single();
        SubVoice CurrentVoice() => project.EventInstruments.Single().SubVoices[0];
        int Count() => type switch
        {
            "logical" => Current().Notes.Count,
            "parameter" => Current().ParameterLanes.Single().Points.Count,
            _ => CurrentVoice().Events.Count
        };
        var grid = TimelineQuantizeGrid.FromCustomTicks(3);
        timer.Start();
        IProjectEditCommand command = (type, action) switch
        {
            ("logical", "move") => MoveLogicalNotes(segment.Id, ids, 1, 0),
            ("template", "move") => MoveTemplateNotes(host.Id, voice.Id, ids, 1, 0),
            ("parameter", "move") => AdjustLogicalParameterPoints(segment.Id, lane.Id, ids, 1, 0),
            ("template-cc", "move") => AdjustSubVoiceEventPoints(host.Id, voice.Id, ids, MidiValueTarget.ControlChange(11), 1, 0, false),
            ("parameter", "quant") => QuantizeLogicalParameterPoints(segment.Id, lane.Id, ids, grid),
            ("template-cc", "quant") => QuantizeTemplateEvents(host.Id, voice.Id, ids, grid),
            ("logical", "quant") => QuantizeLogicalNotes(segment.Id, ids, new(grid)),
            ("template", "quant") => QuantizeTemplateNotes(host.Id, voice.Id, ids, new(grid)),
            ("parameter", "delete") => DeleteLogicalParameterPoints(segment.Id, lane.Id, ids),
            ("logical", "delete") => DeleteLogicalNotes(segment.Id, ids),
            ("template-cc" or "template", "delete") => DeleteTemplateEvents(host.Id, voice.Id, ids),
            _ => throw new ArgumentException(action)
        };
        using var edit = doc.PrepareEdit(command, progress: timer);
        var changes = edit.Prepared.Changes;
        var selection = edit.PreparedSelection;
        timer.PreparationMs = timer.Elapsed;
        Require(doc.ExecutePrepared(edit).Changed, "Expected a control edit");
        timer.Done();
        int count = Count();
        Require(count == (action == "delete" ? 0 : n), "Control count");
        timer.History(doc, Count, n, count);
        hash.SelectionAndTrace(selection, changes);
        if (type == "logical")
            foreach (var v in Current().Notes.CreateQuerySnapshot().EnumerateAll())
                hash.Add(v.Id.Value, v.StartTick, v.LengthTicks, v.Note, v.Velocity);
        else if (type == "parameter")
            foreach (var v in Current().ParameterLanes.Single().Points.CreateQuerySnapshot().EnumerateAll())
                hash.Add(v.Id.Value, v.Tick, BitConverter.DoubleToInt64Bits(v.Value), (long)v.Interpolation);
        else
            foreach (var v in CurrentVoice().Events.CreateQuerySnapshot().EnumerateAll())
                hash.Add(v.Id.Value, (long)v.Kind, v.Tick, v.LengthTicks, v.Number, v.Value, v.SecondaryValue,
                    v.HasBankMsb ? 1 : 0, v.HasBankLsb ? 1 : 0, v.FollowPitchDelta ? 1 : 0);
        return (count, selection?.ResultSelectionIds.Count ?? -1);
    }
}
