using System.Collections.Frozen;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Domain;
using Midora.Playback;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.CoordinationProbe;

internal static class MusicLoadProbe
{
    private const long MiB = 1 << 20;
    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public uint Size, Load;
        public ulong Physical, Available, PageFile, AvailablePageFile, Virtual, AvailableVirtual, Extended;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref Status status);

    internal static ulong AvailableBytes()
    {
        Status status = new() { Size = (uint)Marshal.SizeOf<Status>() };
        return GlobalMemoryStatusEx(ref status) ? status.Available : throw new IOException("Cannot sample physical memory.");
    }

    internal static async Task<int> RunAsync(Fixtures files, EventWaitHandle barrier, bool markers, bool parameters, bool structures, bool arrangement, bool timing, bool logical)
    {
        var paths = MidoraProgramData.Resolve(files.A);
        MusicSlot slot = new(paths);
        string command = logical ? "music-logical-load" : timing ? "music-timing-load" : arrangement ? "music-arrangement-load" : structures ? "music-structure-load" : parameters ? "music-parameter-load" : markers ? "music-marker-load" : "music-load";
        using MusicSlotFiles storage = new(paths);
        using var parent = Process.GetCurrentProcess();
        foreach (var (count, workers) in new[] { (0,1), (1,1), (4095,1), (4096,1), (4097,4), (400000,2), (1000000,1) })
        {
            List<Peer> peers = [];
            try
            {
                for (int i = 0; i < (logical ? 1 : workers); ++i) peers.Add(new Peer(files, i));
                await Task.WhenAll(peers.Select(p => p.ReadyAsync()));
                foreach (var shape in count == 0 ? new[] { "dense" } : new[] { "dense", "sparse" })
                {
                    foreach (var mode in count == 0 ? new[] { "empty" } : logical
                        ? new[] { "copy", "equal", "up", "down", "down", "cancel" } : markers || parameters || structures || arrangement || timing
                        ? new[] { "copy", "paste", "copy", "paste", "cut" } : new[] { "local", "copy", "paste", "copy", "paste", "cut" })
                    {
                        barrier.Reset();
                        var active = peers.Take(mode is "local" or "cut" ? 1 : workers).ToArray();
                        await Task.WhenAll(active.Select(p => p.ExpectAsync($"{command} {mode} {count} {shape}", "ARMED")));
                        var replies = Task.WhenAll(active.Select(p => p.ReadAsync(70)));
                        long maxPrivate = 0, maxWorking = 0;
                        barrier.Set();
                        do
                        {
                            parent.Refresh();
                            long committed = parent.PrivateMemorySize64, resident = parent.WorkingSet64;
                            foreach (Peer p in peers)
                            {
                                var mem = p.Memory();
                                committed += mem.Private;
                                resident += mem.Working;
                            }
                            maxPrivate = Math.Max(committed, maxPrivate);
                            maxWorking = Math.Max(resident, maxWorking);
                            Status status = new() { Size = (uint)Marshal.SizeOf<Status>() };
                            if (!GlobalMemoryStatusEx(ref status) || status.Available < 2UL << 30 ||
                                Math.Max(maxPrivate, maxWorking) >= 6L << 30)
                            {
                                await Task.WhenAll(peers.Select(p => p.AbortAsync()));
                                throw new IOException("Stopped at memory guard.");
                            }
                            if (!replies.IsCompleted) await Task.WhenAny(replies, Task.Delay(40));
                        } while (!replies.IsCompleted);
                        string[] lines = await replies;
                        if (lines.Any(s => !s.StartsWith("OK ", StringComparison.Ordinal)))
                            throw new IOException(string.Join(";", lines));
                        Console.WriteLine($"{count} {shape} {mode} treeMiB={maxPrivate/MiB}/{maxWorking/MiB} bytes={slot.Query().Bytes} {string.Join(" | ", lines)}");
                    }
                    var seen = slot.Query();
                    if (count > 0 && !slot.Clear(seen.Change)) throw new IOException("Clear failed.");
                    slot.Collect();
                    if (!slot.Query().Empty || Directory.GetFiles(storage.Work).Length != 0 ||
                        Directory.GetFiles(storage.Data, "*.music").Length != 0)
                        throw new InvalidDataException("Retained transfer files.");
                }
            }
            finally
            {
                barrier.Set();
                await Task.WhenAll(peers.Select(p => p.DisposeAsync().AsTask()));
            }
        }
        return 0;
    }

    internal static void SourcePages(MidoraProgramDataPaths paths, MidoraProject project,
        MidiSegment segment, int count, Func<int, long> tick, int gate, int velocity)
    {
        Directory.CreateDirectory(paths.SessionContentDirectory);
        string path = Path.Combine(paths.SessionContentDirectory, $"{Guid.NewGuid():N}.mpk");
        using var writer = new PureMidiContentPackWriter(path);
        for (int i = 0; i < count; i++)
            writer.AddNote(segment.Id, new(project.AllocateStableId(), tick(i), gate, i % 128, velocity, 73, i * 2L, i * 2L + 1));
        var pack = writer.Complete();
        project.RegisterRuntimeResource(pack);
        segment.AttachPagedContent(pack.GetSegmentSource(segment.Id));
    }

    // Outside the stopwatch: verify the published trace, not just the root's size.
    private static void VerifyAppend(ProjectTimelineSourceChange? change, IReadOnlyList<MidoraId>? selected,
        long firstResultId, int count, bool sparse)
    {
        if (selected?.Count != count || change == null || change.SourceKind != ProjectTimelineSourceKind.DirectMidiNotes ||
            change.OrdinalRanges.Count != 0 || change.PreviousContentRanges.Count != 0 ||
            change.CurrentOrdinalRanges.Single() != new TimelineOrdinalRange(0, count))
            throw new InvalidDataException("Unexpected paste selection or ordinal trace.");
        long nextId = firstResultId;
        foreach (var id in selected)
            if (id.Value != nextId++) throw new InvalidDataException("Paste selection order changed.");

        using var actual = change.CurrentContentRanges.GetEnumerator();
        for (int key = 0; key < Math.Min(count, 128); key++)
        {
            if (sparse)
                for (int i = key; i < count; i += 128) Expect(4L * i, 4L * i + 1, key);
            else
                Expect(0, (count - key + 127) / 128, key);
        }
        if (actual.MoveNext() || !change.ContentRanges.SequenceEqual(change.CurrentContentRanges))
            throw new InvalidDataException("Unexpected paste invalidation ranges.");

        void Expect(long start, long end, int key)
        {
            if (!actual.MoveNext() || actual.Current != new ProjectTimelineContentChangeRange(start, end, key, key))
                throw new InvalidDataException($"Unexpected paste footprint on key {key} at {start}.");
        }
    }

    internal static string Measure(MidoraProgramDataPaths paths, string mode, int count, bool sparse, Action pause, bool paged = false)
    {
        bool pinned = mode == "pinned";
        if (pinned) mode = "paste";
        else pause();
        using MidoraProject project = new(480);
        PureMidiTrack track = new(project) { Name = "MIDI" };
        ProjectGraphConstruction.AddPureMidiTrack(project, new(project) { Name = "Root" }, track, addRoot: true);
        long duration = 4L * count + 480;
        MidiSegment source = new(project) { LengthTicks = duration };
        MidiSegment target = new(project) { ProjectStartTick = duration, LengthTicks = duration };
        track.Segments.Add(source);
        track.Segments.Add(target);
        long Tick(int i) => sparse ? 4L * i : i / 128;
        long firstId = project.NextStableId;
        if (paged && mode is "copy" or "cut" or "local" or "same")
            SourcePages(paths, project, source, count, Tick, 1, 100);
        else if (mode is "local" or "copy" or "cut")
            for (int i = 0; i < count; ++i)
                source.Notes.Add(new(project) { StartTick = Tick(i), LengthTicks = 1, Key = i % 128,
                    NoteOnVelocity = 100, NoteOffVelocity = 73, NoteOnOrder = 2L*i, NoteOffOrder = 2L*i+1 });
        using ProjectCompilationSession compilation = new(project, executionMode: ProjectCompilationExecutionMode.Background,
            backgroundDebounce: TimeSpan.FromMinutes(1));
        using ProjectDocumentSession document = new(compilation);
        var resources = new BoundedEditResources(temporaryRoot: paths.CompilerRunsDirectory);
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        var ids = paged
            ? Enumerable.Range(0, source.Notes.Count).Select(i => new MidoraId(firstId + i)).ToFrozenSet()
            : source.Notes.Select(n => n.Id).ToFrozenSet();
        MusicEndpoint from = new(Kind.DirectMidiNotes, source.Id);
        MusicEndpoint to = new(Kind.DirectMidiNotes, target.Id);
        List<string> marks = [];
        var watch = Stopwatch.StartNew();
        void Mark(string part) => marks.Add($"{part}={watch.Elapsed.TotalMilliseconds:F1}");
        long signal = 0;
        using var cancellation = new CancellationTokenSource();
        void Signal()
        {
            if (signal != 0) return;
            signal = Stopwatch.GetTimestamp();
            cancellation.Cancel();
        }
        MusicSlot slot = new(paths)
        {
            Checkpoint = stage =>
            {
                Mark(stage.ToString());
                if (pinned && stage == MusicStage.Reading)
                {
                    pause();
                    Mark("released");
                }
            },
            PageRead = _ => { if (mode == "cancel-page") Signal(); }
        };
        if (mode is "cancel-page" or "cancel-ready")
        {
            var original = slot.Query();
            try
            {
                using var cancelled = new MusicPasteRequest(document, to, original, 0)
                    .Prepare(slot, cancellation.Token, prepareSelection: mode == "cancel-ready" ? (_, _) => Signal() : null);
                throw new InvalidOperationException("Cancelled paste was accepted.");
            }
            catch (OperationCanceledException) when (signal != 0)
            {
                double stopped = Stopwatch.GetElapsedTime(signal).TotalMilliseconds;
                if (document.CanUndo || target.Notes.Count != 0 || slot.Query() != original)
                    throw new InvalidDataException("Partial edit or changed generation.");
                AssertReleased();
                double released = Stopwatch.GetElapsedTime(signal).TotalMilliseconds;
                document.Execute(ProjectDomainEditCommands.RenamePureMidiTrack(track.Id, "Re-entry"));
                if (!document.CanUndo || project.PureMidiTracks.Single().Name != "Re-entry")
                    throw new InvalidDataException("Cannot edit after cancelling.");
                return $"OK {string.Join(',', marks)} signalToStop={stopped:F3} released={released:F3} edited={Stopwatch.GetElapsedTime(signal).TotalMilliseconds:F3}";
            }
        }
        void AssertReleased()
        {
            if (resources.WorkingBytes != 0 || resources.ResidentBytes != 0 || resources.SpillBytes != 0 ||
                resources.BorrowedPayloadBytes != 0)
                throw new InvalidDataException($"Retained staging {resources.WorkingBytes}/{resources.ResidentBytes}/{resources.SpillBytes}/{resources.BorrowedPayloadBytes}.");
        }
        long start = GC.GetTotalAllocatedBytes(true);
        if (mode == "empty")
        {
            if (!slot.Query().Empty) throw new IOException("Expected empty slot.");
            try { _ = new MusicCopyRequest(document, from, ids); }
            catch (InvalidOperationException) { return "OK empty rejected"; }
            throw new InvalidOperationException("Empty selection accepted.");
        }
        long firstResultId = project.NextStableId;
        ProjectTimelineSourceChange? change = null;
        IReadOnlyList<MidoraId>? selected = null;
        void Capture(StagedProjectEdit edit) =>
            change = edit.Prepared.Changes.TimelineOwnerChanges.Single().Sources.Single();
        void BeginPaste()
        {
            Mark("copy");
            start = GC.GetTotalAllocatedBytes(true);
            watch.Restart();
        }
        bool sameDocument = mode == "same";
        if (sameDocument)
        {
            using (var copy = new MusicCopyRequest(document, from, ids).Publish(slot))
                if (copy.Complete(document).Outcome != MusicOutcome.Copied)
                    throw new InvalidOperationException("In-place copy failed.");
            mode = "paste";
            BeginPaste();
        }
        if (mode == "local")
        {
            using var transfer = ProjectObjectClipboard.PrepareTransfer(document,
                () => ProjectObjectClipboard.CopyDirectMidiNotes(document, source.Id, ids));
            using var payload = transfer.TakePayload();
            BeginPaste();
            var command = ProjectObjectClipboard.CreatePasteNotesCommand(document, payload, target.Id, 0, true);
            using var commandLease = command as IDisposable;
            using var edit = document.PrepareEdit(command);
            Capture(edit);
            selected = edit.PreparedSelection?.ResultSelectionIds;
            Mark("ready");
            if (!document.ExecutePrepared(edit).Changed) throw new InvalidDataException("Local paste failed.");
        }
        else if (mode == "paste")
        {
            var current = slot.Query();
            if (current.IsLocal(document) != sameDocument) throw new InvalidDataException("Wrong document scope.");
            Mark("query");
            using var paste = new MusicPasteRequest(document, to, current, 0).Prepare(slot,
                prepareSelection: (staged, _) => Capture(staged));
            selected = paste.ResultIds;
            Mark("ready");
            if (paste.ResultIds.Count != count || !paste.Commit(document).Changed) throw new InvalidDataException();
        }
        else
        {
            using var receipt = new MusicCopyRequest(document, from, ids, cut: mode == "cut").Publish(slot);
            var result = receipt.Complete(document);
            if (result.Outcome != (mode == "cut" ? MusicOutcome.Cut : MusicOutcome.Copied))
                throw new IOException("Unexpected publication " + result.Outcome, result.Reason);
        }
        Mark("done");
        MidiSegment Current() => document.Project.PureMidiTracks.Single().Segments[mode == "cut" ? 0 : 1];
        if (mode != "copy")
        {
            if (Current().Notes.Count != (mode == "cut" ? 0 : count)) throw new InvalidDataException("Commit count");
            document.Undo();
            Mark("undo");
            if (Current().Notes.Count != (mode == "cut" ? count : 0)) throw new InvalidDataException("Undo count");
            document.Redo();
            Mark("redo");
            if (Current().Notes.Count != (mode == "cut" ? 0 : count)) throw new InvalidDataException("Redo count");
        }
        long allocated = GC.GetTotalAllocatedBytes(true) - start;
        if (mode is "local" or "paste")
        {
            VerifyAppend(change, selected, firstResultId, count, sparse);
            var notes = Current().Notes.CreateObjectSource();
            for (int i = 0; i < count; i++)
            {
                var note = notes.GetByOrdinal(i);
                if (note.Id.Value != firstResultId + i || note.LengthTicks != 1 || note.NoteOffVelocity != 73 || note.NoteOnVelocity != 100 ||
                    note.Key != i % 128 || note.StartTick != Tick(i) || note.NoteOnOrder != i * 2L || note.NoteOffOrder != i * 2L + 1)
                    throw new InvalidDataException($"Unexpected direct note at {i}.");
            }
        }
        using var process = Process.GetCurrentProcess();
        long retained = resources.SpillBytes;
        if (mode is "local" or "paste")
        {
            document.Undo();
            long redoBytes = resources.SpillBytes;
            document.Execute(ProjectDomainEditCommands.RenamePureMidiTrack(track.Id, "Drop redo"));
            if (document.CanRedo) throw new InvalidDataException("Redo survived a new edit.");
            // Eviction drops history's reference. A published page may still have a live compiler
            // or query reader. Only cancellation and closing the project demand immediate release.
            marks.Add($"redoSpillBytes={redoBytes},evictedSpillBytes={resources.SpillBytes}");
        }
        document.Dispose();
        compilation.Dispose();
        project.Dispose();
        AssertReleased();
        return $"OK {string.Join(',', marks)} alloc={allocated/MiB} live={GC.GetTotalMemory(true)/MiB} handles={process.HandleCount} " +
            $"spill={resources.PeakSpillBytes/MiB} working={resources.PeakWorkingBytes/MiB} retainedBytes={retained} afterClose=0";
    }
}
