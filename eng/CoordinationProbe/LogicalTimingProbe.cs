using System.Collections.Frozen;
using System.Diagnostics;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Domain;
using Midora.Playback;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.CoordinationProbe;

internal static class LogicalTimingProbe
{
    // Invoked by the isolated load harness, including its process tree guard.
    internal static string Measure(MidoraProgramDataPaths paths, string mode, int count, bool sparse)
    {
        const long MiB = 1 << 20;
        int tpqn = mode switch { "up" => 960, "down" or "cancel" => 240, _ => 480 };
        using var project = new MidoraProject(tpqn);
        var endpoint = new MusicEndpoint(Kind.LogicalTrack, default);
        const int chunk = 65536;
        long Tick(int index) => sparse ? 480L * index : index / 128;
        if (mode is "copy" or "cut")
        {
            var host = EventInstrumentLibrary.Create(project, "Shared");
            host.SubVoices[0].Events.Add(TemplateEvent.Note(project, 10, 14, 60, 100));
            var param = new LogicalParameterDefinition(project)
                { Name = "Expression", Type = LogicalParameterType.Integer, Maximum = 127 };
            host.LogicalParameters.Add(param);
            var track = new LogicalTrack(project) { Name = "First" };
            ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, host.Id);
            endpoint = new(Kind.LogicalTrack, track.Id);
            for (int n = 1; n < 16; n++)
            {
                var sibling = new LogicalTrack(project) { Name = $"More {n}", EventInstrumentUsageId = track.EventInstrumentUsageId };
                project.Tracks.Add(sibling);
                project.ArrangementTracks.Add(new(ArrangementTrackKind.LogicalTrack, sibling.Id));
            }
            for (int first = 0; first < count; first += chunk)
            {
                var part = new Segment(project) { ProjectStartTick = first / chunk * (Tick(chunk) + 480),
                    LengthTicks = Tick(chunk) + 480 };
                track.Segments.Add(part);
                var lane = new LogicalParameterLane(project) { ParameterId = param.Id };
                part.ParameterLanes.Add(lane);
                using var batch = part.Notes.BeginBatchChange();
                for (int i = 0; i < Math.Min(count - first, chunk); i++)
                {
                    part.Notes.Add(new LogicalNote(project)
                        { StartTick = Tick(i), LengthTicks = 2, Note = i % 128, Velocity = 100 });
                    if (i % 128 == 0) lane.Points.Add(new(project, Tick(i), (i / 128) % 128, CurveInterpolation.Step));
                }
            }
        }

        using var compilation = new ProjectCompilationSession(project, executionMode: ProjectCompilationExecutionMode.Background,
            backgroundDebounce: TimeSpan.FromMinutes(2));
        using var doc = new ProjectDocumentSession(compilation);
        var resources = new BoundedEditResources(temporaryRoot: paths.CompilerRunsDirectory);
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        var slot = new MusicSlot(paths);
        var watch = Stopwatch.StartNew();
        long start = GC.GetTotalAllocatedBytes(true);
        var marks = new List<string>();
        void Mark(string stage)
        {
            marks.Add($"{stage}={watch.Elapsed.TotalMilliseconds:F1}");
            watch.Restart();
        }
        if (mode == "empty")
            return slot.Query().Empty ? "OK empty" : throw new InvalidDataException();
        if (mode is "copy" or "cut")
        {
            using var receipt = new MusicCopyRequest(doc, endpoint, project.Tracks.Select(t => t.Id).ToFrozenSet(),
                cut: mode == "cut", deletionConfirmed: true).Publish(slot);
            var result = receipt.Complete(doc);
            if (result.Outcome != (mode == "cut" ? MusicOutcome.Cut : MusicOutcome.Copied))
                throw new IOException("Publication failed.", result.Reason);
            Mark(mode);
            if (mode == "cut")
            {
                if (project.Tracks.Count != 0) throw new InvalidDataException("Incomplete deletion.");
                doc.Undo();
                Mark("undo");
                if (project.Tracks.Count != 16 || project.Tracks[0].Segments.Sum(s => s.Notes.Count) != count)
                    throw new InvalidDataException("Incomplete restoration.");
                doc.Redo();
                Mark("redo");
                if (project.Tracks.Count != 0) throw new InvalidDataException("Incomplete redo.");
            }
        }
        else if (mode == "cancel")
        {
            long signal = 0;
            using var cancellation = new CancellationTokenSource();
            try
            {
                using var paste = new MusicPasteRequest(doc, endpoint, slot.Query(), 0)
                    .Prepare(slot, cancellation.Token, prepareRoots: (_, _) => { signal = Stopwatch.GetTimestamp(); cancellation.Cancel(); });
                throw new InvalidDataException("Cancellation ignored.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                var latency = Stopwatch.GetElapsedTime(signal);
                Mark("cancel");
                marks.Add($"signalToStop={latency.TotalMilliseconds:F2}");
            }
            if (doc.CanUndo || project.Tracks.Count != 0) throw new InvalidDataException("Partial commit.");
        }
        else
        {
            using var paste = new MusicPasteRequest(doc, endpoint, slot.Query(), 0).Prepare(slot);
            Mark("prepare");
            if (paste.ResultIds.Count != 16 || !paste.Commit(doc).Changed) throw new InvalidDataException("Commit failed.");
            Mark("commit");
            doc.Undo();
            Mark("undo");
            if (project.Tracks.Count != 0 || project.EventInstruments.Count != 0) throw new InvalidDataException("Undo failed.");
            doc.Redo();
            Mark("redo");
            if (project.Tracks.Count != 16 || project.EventInstrumentUsages.Count != 1 ||
                project.EventInstruments.Single().SubVoices[0].Events.Single().Tick != 10L * tpqn / 480)
                throw new InvalidDataException("Dependency mismatch.");
            int first = 0;
            foreach (var segment in project.Tracks[0].Segments)
            {
                var notes = segment.Notes.CreateQuerySnapshot();
                int ordinal = 0, points = 0;
                for (int i = 0; i < Math.Min(count - first, chunk); i++)
                {
                    if (tpqn == 240 && !sparse && i >= 128 && i / 128 % 2 == 0) continue;
                    if (i % 128 == 0) points++;
                    var note = notes.GetByOrdinal(ordinal++);
                    if (note.StartTick != (Tick(i) * tpqn + 240) / 480 || note.Note != i % 128 || note.LengthTicks != tpqn / 240)
                        throw new InvalidDataException($"Incorrect logical note at {i}.");
                }
                if (ordinal != notes.Count || points != segment.ParameterLanes.Single().Points.Count)
                    throw new InvalidDataException("Incorrect survivor count.");
                first += chunk;
            }
            if (first < count) throw new InvalidDataException("Lost segments.");
        }
        long allocated = GC.GetTotalAllocatedBytes(true) - start;
        if (mode is "copy" or "cancel" && (resources.ResidentBytes != 0 || resources.SpillBytes != 0 || resources.WorkingBytes != 0))
            throw new InvalidDataException("Retained logical clipboard staging.");
        return $"OK {string.Join(',', marks)} alloc={allocated/MiB} live={GC.GetTotalMemory(true)/MiB} " +
            $"spill={resources.PeakSpillBytes/MiB} working={resources.PeakWorkingBytes/MiB}";
    }
}
