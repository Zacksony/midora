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

    internal static string Measure(MidoraProgramDataPaths paths, string mode, int count, bool sparse, Action pause)
    {
        pause();
        using MidoraProject project = new(480);
        PureMidiTrack track = new(project) { Name = "MIDI" };
        ProjectGraphConstruction.AddPureMidiTrack(project, new(project) { Name = "Root" }, track, addRoot: true);
        long duration = 4L * count + 480;
        MidiSegment source = new(project) { LengthTicks = duration };
        MidiSegment target = new(project) { ProjectStartTick = duration, LengthTicks = duration };
        track.Segments.Add(source);
        track.Segments.Add(target);
        long Tick(int i) => sparse ? 4L * i : i / 128;
        if (mode != "paste")
            for (int i = 0; i < count; ++i)
                source.Notes.Add(new(project) { StartTick = Tick(i), LengthTicks = 1, Key = i % 128,
                    NoteOnVelocity = 100, NoteOffVelocity = 73, NoteOnOrder = 2L*i, NoteOffOrder = 2L*i+1 });
        using ProjectCompilationSession compilation = new(project, executionMode: ProjectCompilationExecutionMode.Background,
            backgroundDebounce: TimeSpan.FromMinutes(1));
        using ProjectDocumentSession document = new(compilation);
        var ids = source.Notes.Select(n => n.Id).ToFrozenSet();
        MusicEndpoint from = new(Kind.DirectMidiNotes, source.Id);
        MusicEndpoint to = new(Kind.DirectMidiNotes, target.Id);
        List<string> marks = [];
        var watch = Stopwatch.StartNew();
        void Mark(string part) => marks.Add($"{part}={watch.Elapsed.TotalMilliseconds:F1}");
        MusicSlot slot = new(paths) { Checkpoint = stage => Mark(stage.ToString()) };
        long start = GC.GetTotalAllocatedBytes(true);
        if (mode == "empty")
        {
            if (!slot.Query().Empty) throw new IOException("Expected empty slot.");
            try { _ = new MusicCopyRequest(document, from, ids); }
            catch (InvalidOperationException) { return "OK empty rejected"; }
            throw new InvalidOperationException("Empty selection accepted.");
        }
        if (mode == "local")
        {
            using var transfer = ProjectObjectClipboard.PrepareTransfer(document,
                () => ProjectObjectClipboard.CopyDirectMidiNotes(document, source.Id, ids));
            using var payload = transfer.TakePayload();
            Mark("copy");
            var command = ProjectObjectClipboard.CreatePasteNotesCommand(document, payload, target.Id, 0, true);
            using var edit = document.PrepareEdit(command);
            Mark("ready");
            document.ExecutePrepared(edit);
        }
        else if (mode == "paste")
        {
            var current = slot.Query();
            Mark("query");
            using var paste = new MusicPasteRequest(document, to, current, 0).Prepare(slot);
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
        if (mode is "local" or "paste" && !Current().Notes.All(n => n.NoteOffVelocity == 73 && n.LengthTicks == 1))
            throw new InvalidDataException("Bad release or gate");
        using var process = Process.GetCurrentProcess();
        return $"OK {string.Join(',', marks)} alloc={allocated/MiB} live={GC.GetTotalMemory(true)/MiB} handles={process.HandleCount}";
    }
}
