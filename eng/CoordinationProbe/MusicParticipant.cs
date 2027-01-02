using System.Diagnostics;
using Midora.Application.MusicClipboard;
using Midora.Common;

namespace Midora.CoordinationProbe;

internal sealed class MusicParticipant(string root, EventWaitHandle barrier) : IDisposable
{
    private readonly MidoraProgramDataPaths _paths = MidoraProgramData.Resolve(root);
    private MusicRead? _held;
    private Guid _seen;

    private void Pause()
    {
        Console.WriteLine("ARMED");
        if (!barrier.WaitOne(TimeSpan.FromSeconds(10))) throw new TimeoutException("Music barrier timed out.");
    }

    internal string Execute(string command)
    {
        string[] parts = command.Split(' ');
        bool formalControl = parts[0] == "official";
        if (formalControl) parts = parts[1..];
        MusicSlot slot = new(_paths, fixture: !formalControl);
        switch (parts[0])
        {
            case "in-place":
                var self = new MusicSlot(_paths);
                return parts[1] switch
                {
                    "event" => MusicEventProbe.Exchange(self, parts[2], true, local: true),
                    "structure" => MusicStructureProbe.Exchange(self, parts[2], true, local: true),
                    "arrangement" => MusicArrangementProbe.Exchange(self, parts[2], true, local: true),
                    _ => TimelineProbe.Exchange(self, parts[1], true, local: true)
                };
            case "read-pinned":
                var pinned = new MusicSlot(_paths) { Checkpoint = state => { if (state == MusicStage.Reading) Pause(); } };
                return TimelineProbe.Exchange(pinned, parts[1], false, transaction: true, replaced: true);
            case "empty":
                return new MusicSlot(_paths).Query().Empty.ToString();
            case "confirm":
                return MusicStructureProbe.Exchange(new MusicSlot(_paths), "SubVoice", false, Pause);
            case "fault":
                return MusicFaultProbe.Execute(_paths, parts, Pause);
            case "marker":
                MusicStage? pauseAt = parts.Length > 3 ? Enum.Parse<MusicStage>(parts[3]) : null;
                return MarkerProbe.Exchange(new MusicSlot(_paths)
                {
                    Checkpoint = state => { if (state == pauseAt) Pause(); }
                }, parts[1], parts[2]);
            case "arrangement":
                return MusicArrangementProbe.Exchange(new MusicSlot(_paths), parts[1],
                    parts[2] is "cut" or "copy", copy: parts[2] == "copy");
            case "logical-load":
                Pause();
                return LogicalTimingProbe.Measure(_paths, parts[1], int.Parse(parts[2]), parts[3] == "sparse");
            case "timing-load":
            case "arrangement-load":
                Pause();
                return MusicArrangementProbe.Measure(_paths, parts[1], int.Parse(parts[2]), parts[3] == "sparse", parts[0] == "timing-load", parts.Length > 4 && parts[4] == "paged");
            case "structure":
                return MusicStructureProbe.Exchange(new MusicSlot(_paths), parts[1], parts[2] == "cut");
            case "structure-load":
                Pause();
                return MusicStructureProbe.Measure(_paths, parts[1], int.Parse(parts[2]), parts[3] == "sparse");
            case "event":
                return MusicEventProbe.Exchange(new MusicSlot(_paths), parts[1], parts[2] == "cut");
            case "parameter-load":
                Pause();
                return MusicEventProbe.Measure(_paths, parts[1], int.Parse(parts[2]), parts[3] == "sparse");
            case "marker-load":
                Pause();
                return MarkerProbe.Measure(_paths, parts[1], int.Parse(parts[2]), parts[3] == "sparse");
            case "load":
                return MusicLoadProbe.Measure(_paths, parts[1], int.Parse(parts[2]), parts[3] == "sparse", Pause, parts.Length > 4 && parts[4] == "paged");
            case "send-timeline":
            case "verify-timeline":
                return TimelineProbe.Exchange(new MusicSlot(_paths), parts[1], parts[0] == "send-timeline");
            case "cut":
            case "paste":
                MusicStage? stop = parts.Length > 2 ? Enum.Parse<MusicStage>(parts[2]) : null;
                var formal = new MusicSlot(_paths) { Checkpoint = state => { if (state == stop) Pause(); } };
                return TimelineProbe.Exchange(formal, parts[1], parts[0] == "cut", transaction: true);
            case "write":
                return slot.Publish(new SyntheticMusic(parts[1]), () => true).Outcome.ToString();
            case "wait":
                var stage = Enum.Parse<MusicStage>(parts[2]);
                slot = new(_paths, fixture: true) { Checkpoint = state => { if (stage == state) Pause(); } };
                return slot.Publish(new SyntheticMusic(parts[1]), () => true).Outcome.ToString();
            case "read":
                using (var read = slot.Acquire()) return Verify(read);
            case "hold":
                _held = slot.Acquire();
                return "HELD";
            case "release":
                using (_held) return Verify(_held!);
            case "see":
                _seen = slot.Query().Change;
                return "OK";
            case "clear":
                return slot.Clear(_seen).ToString();
            case "maintain":
            case "collect":
                if (parts[0] == "maintain") slot.CollectInactiveAsync().GetAwaiter().GetResult();
                else slot.Collect();
                using (MusicSlotFiles files = new(_paths))
                    return $"{Directory.GetFiles(files.Data, "*.music").Length}/{Directory.GetFiles(files.Work).Length}";
            case "measure":
                Pause();
                return Measure(parts[1], int.Parse(parts[2]), parts[3] == "sparse", int.Parse(parts[4]));
            default: throw new ArgumentException(command);
        }
    }

    private static string Verify(MusicRead read)
    {
        using var sink = new CheckMusic();
        var layout = read.Decode(sink);
        if (layout.Notes != sink.Notes || layout.BlobBytes != sink.BytesRead || sink.Edges != layout.Edges)
            throw new InvalidDataException("Partial music data.");
        return layout.Label;
    }

    public void Dispose() => _held?.Dispose();

    private string Measure(string label, int count, bool sparse, int blob)
    {
        long start = Stopwatch.GetTimestamp(), first = 0, flushed = 0, verified = 0, committed = 0;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        var sample = new SyntheticMusic(label, count, sparse, blob);
        MusicSlot slot = new(_paths, fixture: true)
        {
            Checkpoint = stage =>
            {
                if (stage == MusicStage.FirstPage) first = Stopwatch.GetTimestamp();
                if (stage == MusicStage.Flushed) flushed = Stopwatch.GetTimestamp();
                if (stage == MusicStage.Verified) verified = Stopwatch.GetTimestamp();
                if (stage == MusicStage.Switched) committed = Stopwatch.GetTimestamp();
            }
        };
        var result = slot.Publish(sample, () => true);
        if (result.Outcome != MusicOutcome.Copied) throw new IOException("Publish failed.", result.Reason);
        long returned = Stopwatch.GetTimestamp();
        using (var read = slot.Acquire())
            if (!Verify(read).StartsWith(label[..3], StringComparison.Ordinal))
                throw new InvalidDataException("Stale snapshot.");
        long end = Stopwatch.GetTimestamp();
        long delta = GC.GetAllocatedBytesForCurrentThread() - allocated;
        using var me = Process.GetCurrentProcess();
        static double Ms(long a, long b) => Stopwatch.GetElapsedTime(a, b).TotalMilliseconds;
        return FormattableString.Invariant(
            $"{MusicCodec.Size(sample.Layout)} {Ms(start, first == 0 ? flushed : first):F2} {Ms(start, flushed):F2} {Ms(flushed, verified):F2} {Ms(verified, committed):F2} {Ms(committed, returned):F2} {Ms(returned, end):F2} {delta} {GC.GetTotalMemory(false)} {me.PrivateMemorySize64} {me.PeakWorkingSet64} {me.HandleCount}");
    }
}

internal sealed class SyntheticMusic(string label, int count = 4097, bool sparse = false, int blob = 0)
    : MusicSource(new(Guid.NewGuid(), 480, 0, 0, long.MaxValue, count, 1, 4098, 4097, blob,
        label + (sparse ? ":S" : ":D")))
{
    internal override MusicEdge EdgeAt(int i) => new(i + 2, 1);
    internal override MusicPoint PointAt(int i) => new(1, 0.5, 2);
    internal override MusicNote NoteAt(int i) => new(sparse ? i * 10000000L : i / 128,
        1, (byte)(i % 128), 127, 61, 4098);
    internal override int ReadBlob(int offset, Span<byte> destination)
    {
        destination.Fill((byte)(offset >> 20));
        return destination.Length;
    }
}

internal sealed class CheckMusic : MusicStaging
{
    internal int Notes, Edges, BytesRead;
    private bool _sparse;
    internal override void Begin(MusicLayout layout) => _sparse = layout.Label.EndsWith(":S", StringComparison.Ordinal);
    internal override void Edge(MusicEdge edge)
    {
        if (edge != new MusicEdge(Edges++ + 2, 1)) throw new InvalidDataException();
    }
    internal override void Note(MusicNote note)
    {
        int i = Notes++;
        if (note != new MusicNote(_sparse ? i * 10000000L : i / 128, 1, (byte)(i % 128), 127, 61, 4098))
            throw new InvalidDataException();
    }
    internal override void Point(MusicPoint point)
    {
        if (point != new MusicPoint(1, 0.5, 2)) throw new InvalidDataException();
    }
    internal override void Bytes(int offset, ReadOnlySpan<byte> bytes)
    {
        if (offset != BytesRead || bytes.IndexOfAnyExcept((byte)(offset >> 20)) >= 0) throw new InvalidDataException();
        BytesRead += bytes.Length;
    }
}
