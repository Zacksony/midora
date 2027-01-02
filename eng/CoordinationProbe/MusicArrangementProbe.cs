using System.Collections.Frozen;
using System.Diagnostics;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Domain;
using Midora.Playback;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.CoordinationProbe;

internal static class MusicArrangementProbe
{
    internal static int MixedTrackLoad(Fixtures files)
    {
        const int rows = 100, notes = 10_000;
        var paths = MidoraProgramData.Resolve(files.A);
        MidoraProgramData.EnsureReadyAndProbe(paths);
        var slot = new MusicSlot(paths);
        slot.EnsureStorageReady();
        var resources = new BoundedEditResources(temporaryRoot: paths.CompilerRunsDirectory);
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        using var p = new MidoraProject(480);
        var instrument = EventInstrumentLibrary.Create(p, "Synth");
        for (int i = 0; i < rows; i++)
        {
            if (i % 2 == 0)
            {
                var logical = new LogicalTrack(p) { Name = $"Track {i}" };
                ProjectGraphConstruction.AddIndependentLogicalTrack(p, logical, instrument.Id);
                var segment = new Segment(p) { LengthTicks = notes * 4 };
                logical.Segments.Add(segment);
                segment.Notes.AddRange(Enumerable.Range(0, notes).Select(n => new LogicalNote(p)
                    { Note = n % 128, StartTick = n * 4, LengthTicks = 2, Velocity = 94 }));
            }
            else
            {
                var direct = new PureMidiTrack(p) { Name = $"Track {i}" };
                ProjectGraphConstruction.AddPureMidiTrack(p, new(p) { Name = "MIDI" }, direct, addRoot: true);
                var segment = new MidiSegment(p) { LengthTicks = notes * 4 };
                direct.Segments.Add(segment);
                MusicLoadProbe.SourcePages(paths, p, segment, notes, n => n * 4, 2, 99);
            }
        }
        using var compilation = new ProjectCompilationSession(p, executionMode: ProjectCompilationExecutionMode.Background,
            backgroundDebounce: TimeSpan.FromMinutes(10));
        using var doc = new ProjectDocumentSession(compilation);
        var ids = p.ArrangementTracks.Select(t => t.TrackId).ToFrozenSet();
        var endpoint = new MusicEndpoint(Kind.MixedTracks, p.ArrangementTracks[^1].TrackId);
        using var process = Process.GetCurrentProcess();
        void Measure(string action, Action run, int factor)
        {
            long allocation = GC.GetTotalAllocatedBytes(true);
            var clock = Stopwatch.StartNew();
            run();
            clock.Stop();
            allocation = GC.GetTotalAllocatedBytes(true) - allocation;
            var tracks = p.ArrangementTracks;
            if (tracks.Count != rows * factor || tracks.Skip(rows).Any(t => ids.Contains(t.TrackId))
                || p.EventInstruments.Count != 1 || p.EventInstrumentUsages.Count != rows * factor / 2
                || p.MidiChannelRoots.Count != rows * factor / 2
                || p.Tracks.Any(t => t.Segments.Single().Notes.Count != notes)
                || p.PureMidiTracks.Any(t => t.Segments.Single().Notes.Count != notes))
                throw new InvalidDataException(action + " lost a track, member, dependency or note.");
            process.Refresh();
            Console.WriteLine($"{action} ms={clock.Elapsed.TotalMilliseconds:F2} alloc={allocation} private={process.PrivateMemorySize64} peakWorking={process.PeakWorkingSet64}");
        }
        Measure("copy", () =>
        {
            using var receipt = new MusicCopyRequest(doc, endpoint, ids, cut: false).Publish(slot);
            if (receipt.Complete(doc).Outcome != MusicOutcome.Copied) throw new InvalidDataException();
        }, 1);
        Measure("paste", () =>
        {
            using var paste = new MusicPasteRequest(doc, endpoint, slot.Query(), 0).Prepare(slot);
            if (paste.ResultIds.Count != rows || !paste.Commit(doc).Changed) throw new InvalidDataException();
        }, 2);
        foreach (string action in new[] { "paste", "duplicate" })
        {
            if (action == "duplicate")
                Measure(action, () => doc.Execute(ProjectDomainEditCommands.DuplicateTracks(
                    new TrackBatch(p, ids), TrackCopyPlacement.Together)), 2);
            var after = TrackRow.Read(p);
            Measure(action + ".undo", () => doc.Undo(), 1);
            Measure(action + ".redo", () => doc.Redo(), 2);
            if (!after.SequenceEqual(TrackRow.Read(p))) throw new InvalidDataException("Unexpected Redo topology.");
            doc.Undo();
        }
        return 0;
    }

    internal static async Task RunAsync(Fixtures files)
    {
        foreach (var kind in Enum.GetValues<Kind>().Where(k => MusicCapability.Query(k).Adapter == MusicAdapter.ArrangementV3))
        {
            foreach (bool copy in kind is Kind.MidiSegments or Kind.MixedTracks
                ? new[] { false, true } : new[] { false })
            {
                await using (var source = new Peer(files, 0))
                {
                    await source.ReadyAsync();
                    await source.ExpectAsync($"music-arrangement {kind} {(copy ? "copy" : "cut")}", copy ? "Copied" : "Cut");
                }
                await using var target = new Peer(files, 1);
                await target.ReadyAsync();
                await target.ExpectAsync($"music-arrangement {kind} paste", "Redone");
                Console.WriteLine($"PASS Arrangement: {kind}, {(copy ? "Copy" : "Cut/Undo/Redo")}, source exit, Paste/Clear/Undo/Redo");
            }
        }
    }

    internal static string Exchange(MusicSlot slot, string sample, bool send, bool local = false, bool copy = false)
    {
        using MidoraProject project = new(480);
        if (!send) EventInstrumentLibrary.Create(project, "Existing");
        var instrument = EventInstrumentLibrary.Create(project, "Synth");
        var parameter = new LogicalParameterDefinition(project) { Name = "P", Type = LogicalParameterType.Integer, Maximum = 127 };
        instrument.LogicalParameters.Add(parameter);
        var logical = new LogicalTrack(project) { Name = "L" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, logical, instrument.Id);
        var midi = new PureMidiTrack(project) { Name = "M" };
        ProjectGraphConstruction.AddPureMidiTrack(project, new(project)
            { Name = "R", RoutingMode = MidiChannelRootRoutingMode.Fixed }, midi, addRoot: true);
        var kind = Enum.Parse<Kind>(sample);
        bool whole = MusicArrangement.Header(kind);
        bool hasLogical = kind is not (Kind.MidiSegments or Kind.PureMidiTrack);
        bool hasMidi = kind is not (Kind.Segments or Kind.LogicalTrack);
        List<MidoraId> ids = [];
        if (send && hasLogical)
        {
            Segment s = new(project) { ProjectStartTick = 120, LengthTicks = 90 };
            logical.Segments.Add(s);
            var lane = new LogicalParameterLane(project) { ParameterId = parameter.Id };
            lane.Points.Add(new(project, 18, 30, CurveInterpolation.Step));
            s.ParameterLanes.Add(lane);
            ids.Add(whole ? logical.Id : s.Id);
        }
        if (send && hasMidi)
        {
            MidiSegment m = new(project) { ProjectStartTick = 180, LengthTicks = 90 };
            midi.Segments.Add(m);
            // Same data and same explicit order; only the old IDs tell us
            // which PC was heard. No source process remains at paste time.
            void ProgramAt(long tick, int program) => m.ChannelEvents.Add(new(project)
            {
                Tick = tick, Order = 8, Kind = DirectMidiChannelEventKind.ProgramChange, Data1 = program
            });
            void NoteAt(long tick) => m.Notes.Add(new(project)
            {
                StartTick = tick, Key = 65, LengthTicks = 8, NoteOnVelocity = 36, NoteOffVelocity = 80,
                NoteOnOrder = 8, NoteOffOrder = 9
            });
            ProgramAt(0, 27);
            NoteAt(0);
            NoteAt(12);
            ProgramAt(12, 48);
            ids.Add(whole ? midi.Id : m.Id);
        }
        using ProjectCompilationSession session = new(project);
        using ProjectDocumentSession doc = new(session);
        if (send)
        {
            if (local)
                return MusicInPlace.Check(slot, doc, new(kind, ids[^1]), ids,
                    whole ? new(kind, default) : new(Kind.ArrangementSegments, hasMidi ? midi.Id : logical.Id));
            using var receipt = new MusicCopyRequest(doc, new(kind, ids[^1]), ids.ToFrozenSet(), cut: !copy,
                deletionConfirmed: true).Publish(slot);
            if (copy)
                return receipt.Complete(doc).Outcome == MusicOutcome.Copied && doc.History.Count == 0 ? "Copied" : "Bad copy";
            if (receipt.Complete(doc).Outcome != MusicOutcome.Cut) throw new InvalidDataException("Cut failed.");
            doc.Undo();
            doc.Redo();
            return project.Tracks.All(t => t.Segments.Count == 0) && project.PureMidiTracks.All(t => t.Segments.Count == 0)
                && project.ArrangementTracks.Count == (whole ? 2 - ids.Count : 2) ? "Cut" : "Bad cut";
        }
        var seen = slot.Query();
        var endpoint = whole ? new MusicEndpoint(kind, default)
            : new MusicEndpoint(Kind.ArrangementSegments, hasMidi ? midi.Id : logical.Id);
        using var paste = new MusicPasteRequest(doc, endpoint, seen, 12).Prepare(slot, chooseParameter: _ => parameter.Id);
        if (paste.ResultIds.Count != (hasMidi && hasLogical ? 2 : 1) || !paste.Commit(doc).Changed || !slot.Clear(seen))
            throw new InvalidDataException("Paste or Clear failed.");
        doc.Undo();
        doc.Redo();
        if (hasLogical)
        {
            var s = project.Tracks.Last().Segments.Single();
            if (s.ProjectStartTick != (whole ? 120 : 12) || s.ParameterLanes.Single().Points.Single().Value != 30
                || s.ParameterLanes.Single().ParameterId != project.EventInstruments.Last().LogicalParameters.Single().Id)
                throw new InvalidDataException("Logical Segment mismatch.");
        }
        if (hasMidi)
        {
            var m = project.PureMidiTracks.Last().Segments.Single();
            if (m.ProjectStartTick != (whole ? 180 : hasLogical ? 72 : 12) || m.Notes.Count != 2 || m.ChannelEvents.Count != 2
                || whole && project.MidiChannelRoots.Last().RoutingMode != MidiChannelRootRoutingMode.Auto)
                throw new InvalidDataException("MIDI Segment mismatch.");
            foreach (long tick in new long[] { 0, 12 })
            {
                var note = m.Notes.Single(n => n.StartTick == tick);
                var pc = m.ChannelEvents.Single(e => e.Tick == tick);
                if (pc.Kind != DirectMidiChannelEventKind.ProgramChange || pc.Data1 != (tick == 0 ? 27 : 48)
                    || (tick == 0 ? pc.Order >= note.NoteOnOrder : pc.Order <= note.NoteOnOrder)
                    || note is not { NoteOffVelocity: 80, NoteOnVelocity: 36, NoteOffOrder: 9, LengthTicks: 8, Key: 65 })
                    throw new InvalidDataException($"Changed old performance at {tick}.");
            }
        }
        return "Redone";
    }

    internal static string Measure(MidoraProgramDataPaths paths, string mode, int count, bool sparse, bool timing, bool paged = false)
    {
        const long MiB = 1 << 20;
        using MidoraProject project = new(timing && mode == "paste" ? 240 : 480);
        var track = new PureMidiTrack(project) { Name = "M" };
        ProjectGraphConstruction.AddPureMidiTrack(project, new(project) { Name = "Root" }, track, addRoot: true);
        long Tick(int i) => sparse ? i * 480L : i / 128;
        if (mode is "copy" or "cut")
        {
            MidiSegment midi = new(project) { LengthTicks = Tick(count) + 480 };
            track.Segments.Add(midi);
            if (paged) MusicLoadProbe.SourcePages(paths, project, midi, count, Tick, 2, 99);
            else
                for (int i = 0; i < count; ++i)
                    midi.Notes.Add(new(project) { StartTick = Tick(i), LengthTicks = 2, Key = i % 128,
                        NoteOnVelocity = 99, NoteOffVelocity = 73, NoteOnOrder = 2L*i, NoteOffOrder = 2L*i+1 });
        }
        using ProjectCompilationSession compilation = new(project, executionMode: ProjectCompilationExecutionMode.Background,
            backgroundDebounce: TimeSpan.FromMinutes(2));
        using ProjectDocumentSession doc = new(compilation);
        MusicEndpoint endpoint = new(Kind.PureMidiTrack, default);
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
            using var receipt = new MusicCopyRequest(doc, endpoint, new[] { track.Id }.ToFrozenSet(),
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
            if (project.PureMidiTracks.Count != 1) throw new InvalidDataException("Undo count");
            doc.Redo();
            Mark("redo");
        }
        long allocation = GC.GetTotalAllocatedBytes(true) - start;
        if (project.PureMidiTracks.Count != (mode == "cut" ? 0 : mode == "paste" ? 2 : 1))
            throw new InvalidDataException("Result count");
        if (mode == "paste")
        {
            var notes = project.PureMidiTracks[1].Segments.Single().Notes;
            var formal = notes.CreateObjectSource();
            int expected = 0;
            for (int i = 0; i < count; ++i)
            {
                // Half-up leaves row zero, then the first (odd) row of each pair.
                if (timing && !sparse && i >= 128 && i / 128 % 2 == 0) continue;
                Check(formal.GetByOrdinal(expected++), i);
            }
            if (formal.Count != expected) throw new InvalidDataException("Segment count");
            // The spatial index is not a formal-order enumerator.
            var seen = new System.Collections.BitArray(count);
            int hits = 0;
            foreach (var item in notes.CreateQuerySnapshot().QueryValues(0, long.MaxValue))
            {
                // Identify by the surviving source coordinate, independently of
                // the two order numbers we are validating.
                long row = sparse ? item.StartTick / (timing ? 240 : 480) :
                    timing && item.StartTick != 0 ? checked(2 * item.StartTick - 1) : item.StartTick;
                int i = checked((int)(sparse ? row : row * 128 + item.Key));
                if ((uint)i >= (uint)count) throw new InvalidDataException("Unexpected source row.");
                Check(item, i);
                if (seen[i]) throw new InvalidDataException("Duplicate query result.");
                seen[i] = true;
                hits++;
            }
            if (hits != expected) throw new InvalidDataException("Incomplete spatial query.");

            void Check(DirectMidiNoteValue item, int index)
            {
                // 480 -> 240: attacks at source 1 (orders 256, 258, ...,
                // 510) and releases from row 0 at source 2 both land at 1.
                // ORD09 preserves source time: all these releases follow the
                // last surviving attack. Subsequent odd rows release at the
                // same SOURCE tick as their successors and keep their orders.
                long release = timing && !sparse && count > 128 && index < 128
                    ? 2L * Math.Min(256, count) - 1 + index
                    : index * 2L + 1;
                if (item.StartTick != (timing ? (Tick(index) + 1) / 2 : Tick(index)) || item.Key != index % 128 || item.NoteOffVelocity != 73
                    || item.NoteOnVelocity != 99 || item.LengthTicks != (timing ? 1 : 2) || item.NoteOnOrder != index * 2L
                    || item.NoteOffOrder != release)
                    throw new InvalidDataException($"Segment mismatch at {index}: {item}.");
            }
        }
        if (mode == "copy" && (resources.ResidentBytes != 0 || resources.SpillBytes != 0 || resources.WorkingBytes != 0))
            throw new InvalidDataException("Retained track staging.");
        using var process = Process.GetCurrentProcess();
        return $"OK {string.Join(',', marks)} alloc={allocation/MiB} live={GC.GetTotalMemory(true)/MiB} " +
            $"handles={process.HandleCount} spill={resources.PeakSpillBytes/MiB} working={resources.PeakWorkingBytes/MiB}";
    }
}
