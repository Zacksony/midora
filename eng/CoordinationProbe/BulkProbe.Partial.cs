using System.Collections.Frozen;
using Midora.Application;
using Midora.Common;
using Midora.Domain;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.CoordinationProbe;

internal static partial class BulkProbe
{
    // N selected objects, N unselected neighbors interleaved on disk.
    // After a one-tick move, even neighbors collide; odd neighbors belong
    // to a different key / CC and must not be touched.
    private static (int, int) Partial(MidoraProgramDataPaths paths, string type, string action, int n, Timer timer, Fingerprint hash)
    {
        bool events = type == "partial-cc", split = action == "split";
        using MidoraProject project = new(480);
        PureMidiTrack track = new(project) { Name = "Partial" };
        ProjectGraphConstruction.AddPureMidiTrack(project, new(project) { Name = "Root" }, track, addRoot: true);
        MidiSegment segment = new(project) { LengthTicks = 4L * n + 16 };
        track.Segments.Add(segment);
        long first = project.NextStableId;
        Directory.CreateDirectory(paths.SessionContentDirectory);
        using (var writer = new PureMidiContentPackWriter(Path.Combine(paths.SessionContentDirectory, $"{Guid.NewGuid():N}.mpk")))
        {
            for (int i = 0; i < n; i++)
            {
                long t = i * 4L;
                if (events)
                {
                    writer.AddChannelEvent(segment.Id, new(project.AllocateStableId(), t, Kind.ControlChange, 11, 34, t));
                    writer.AddChannelEvent(segment.Id, new(project.AllocateStableId(), t + 1, Kind.ControlChange,
                        i % 2 == 0 ? 11 : 7, 80, t + 1));
                }
                else
                {
                    writer.AddNote(segment.Id, new(project.AllocateStableId(), t, 2, 60, 90, 73, t, t + 2));
                    writer.AddNote(segment.Id, new(project.AllocateStableId(), t + 1, 1, 60 + i % 2, 88, 59, t + 1, t + 3));
                }
            }
            var pack = writer.Complete();
            project.RegisterRuntimeResource(pack);
            segment.AttachPagedContent(pack.GetSegmentSource(segment.Id));
        }

        using ProjectCompilationSession compilation = new(project, executionMode: ProjectCompilationExecutionMode.Background,
            backgroundDebounce: TimeSpan.FromMinutes(10));
        using ProjectDocumentSession doc = new(compilation);
        Watch(project, compilation, doc);
        var ids = Enumerable.Range(0, n).Select(i => new MidoraId(first + 2L * i)).ToFrozenSet();
        MidiSegment Current() => project.PureMidiTracks[0].Segments[0];
        int Count() => events ? Current().ChannelEvents.Count : Current().Notes.Count;
        timer.Start();
        var command = action switch
        {
            "move" => WithTimelineObjectSelection(
                events ? AdjustDirectMidiEventPoints(segment.Id, ids, 1, 0, 0, false) : MoveDirectMidiNotes(segment.Id, ids, 1, 0),
                new(ProjectTimelineOwnerKind.DirectMidiSegment, segment.Id), ids),
            "split" when !events => SplitDirectMidiNotes(segment.Id, ids, new()
                { Mode = NoteSplitMode.FixedPieceLength, FixedPieceLengthTicks = 1 }),
            _ => throw new ArgumentException(action)
        };
        using var staged = doc.PrepareEdit(command, progress: timer);
        var selection = staged.PreparedSelection ?? throw new InvalidOperationException("Partial edit lost selection.");
        var trace = staged.Prepared.Changes;
        timer.PreparationMs = timer.Elapsed;
        Require(doc.ExecutePrepared(staged).Changed, "No partial changes");
        timer.Done();
        int count = Count();
        Require(count == (split ? 2 * n : n) + n / 2, "Wrong number of partial survivors");
        timer.History(doc, Count, n * 2, count);
        Require(selection.OriginalSelectionIds.Count == n &&
                selection.ResultSelectionIds.Count == (split ? 2 * n : events ? n : n / 2), "Partial result selection");
        hash.SelectionAndTrace(selection, trace);

        var points = Current().ChannelEvents.CreateObjectSource();
        var notes = Current().Notes.CreateObjectSource();
        using var survivors = selection.ResultSelectionIds.GetEnumerator();
        int index = 0;
        for (int i = 0; i < n; ++i)
        {
            long tick = 4L * i;
            long id = first + 2L * i;
            if (events)
            {
                CheckId(id);
                // The same-class incumbent stays first. Even neighbors are
                // overwritten, so only odd arrivals must acquire a later order.
                CheckPoint(id, tick + 1, 11, 34, i % 2 == 0 ? tick : tick + 2);
                if (i % 2 != 0) CheckPoint(id + 1, tick + 1, 7, 80, tick + 1);
            }
            else if (split)
            {
                CheckId(id);
                CheckId(first + 2L * n + i);
                // At odd cuts a different-key attack survives. Insert the
                // release before it. Preserve the final release of the source.
                CheckNote(id, tick, 1, 60, 90, 73, tick, i % 2 == 0 ? tick + 2 : tick);
                if (i % 2 != 0) CheckNote(id + 1, tick + 1, 1, 61, 88, 59, tick + 1, tick + 3);
            }
            else
            {
                if (i % 2 != 0)
                {
                    CheckId(id);
                    CheckNote(id, tick + 1, 2, 60, 90, 73, tick + 2, tick + 2);
                }
                CheckNote(id + 1, tick + 1, 1, 60 + i % 2, 88, 59, tick + 1, tick + 3);
            }
        }
        if (split)
            for (int i = 0; i < n; i++)
                CheckNote(first + 2L * n + i, 4L * i + 1, 1, 60, 90, 73, 4L * i + 3, 4L * i + 2);
        Require(index == count && !survivors.MoveNext(), "Unexpected partial tail");
        return (count, selection.ResultSelectionIds.Count);

        void CheckId(long expected) =>
            Require(survivors.MoveNext() && survivors.Current.Value == expected, "Wrong partial selection ID");

        void CheckPoint(long id, long tick, int cc, int value, long order)
        {
            var point = points.GetByOrdinal(index++);
            Require(point == new DirectMidiChannelEventValue(new(id), tick, Kind.ControlChange, cc, value, order),
                "Wrong partial CC winner");
            hash.Add(point.Id.Value, point.Tick, (long)point.Kind, point.Data1, point.Data2, point.Order);
        }

        void CheckNote(long id, long tick, long gate, int key, int velocity, int release, long on, long off)
        {
            var note = notes.GetByOrdinal(index++);
            Require(note == new DirectMidiNoteValue(new(id), tick, gate, key, velocity, release, on, off),
                "Wrong partial note/endpoint");
            hash.Add(note.Id.Value, note.StartTick, note.LengthTicks, note.Key, note.NoteOnVelocity,
                note.NoteOffVelocity, note.NoteOnOrder, note.NoteOffOrder);
        }
    }
}
