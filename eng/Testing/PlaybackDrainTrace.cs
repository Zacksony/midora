using System.Diagnostics;
using Midora.AudioDevice;

namespace Midora.AudioDevice.BassWasapi.Internals;

// Compiled ONLY into the isolated diagnostic Worker. One writer per table;
// no formatting, blocking, heap allocation or file operations on the callback.
internal static class PlaybackDrainTrace
{
    private static readonly Item[] Controls = new Item[4096];
    private static readonly Item[] Blocks = new Item[8192];
    private static int _controls, _blocks;
    private static int _epoch;
    private static long _total;
    private static bool _active;
    public static string? Fault { get; private set; }

    private readonly record struct Item(long Stamp, int Epoch, int Step, long A, long B, long C, long D, long E);

    public static void Begin(long total)
    {
        if (Environment.GetEnvironmentVariable("MIDORA_VI_DRAIN") != "1"
            || !File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "probe-subject.json")))
            throw new InvalidOperationException("Expected an isolated drain experiment.");
        _total = total;
        Fault = Environment.GetEnvironmentVariable("MIDORA_VI_DRAIN_INJECT");
        _epoch = _controls = _blocks = 0;
        _active = true;
    }

    public static void Block(IAudioRenderSource source, int requested, int valid, long submitted, long position)
    {
        if (!_active || source is not AudioFrameRingBuffer ring) return;
        int i = _blocks++;
        if (i < Blocks.Length)
            Blocks[i] = new(Stopwatch.GetTimestamp(), _epoch, 0, requested, valid, submitted, position, ring.ReadPositionFrame);
    }

    public static void Start(IAudioRenderSource source, long position)
    {
        if (!_active || source is not AudioFrameRingBuffer ring) return;
        ++_epoch;
        Mark(1, position, ring.ReadPositionFrame, ring.WritePositionFrame, ring.CapacityFrameCount, _total);
    }

    public static void Queue(bool reset, OutputProgress progress)
    {
        Mark(reset ? 2 : 5, progress.Submitted, progress.LastContentEnd, progress.Content,
            progress.Queued, progress.Drained ? 1 : 0);
    }

    public static void Mark(int step, long a = 0, long b = 0, long c = 0, long d = 0, long e = 0)
    {
        if (!_active) return;
        int i = _controls++;
        if (i < Controls.Length)
            Controls[i] = new(Stopwatch.GetTimestamp(), _epoch, step, a, b, c, d, e);
    }

    public static void Save(long generation)
    {
        if (Environment.GetEnvironmentVariable("MIDORA_VI_DRAIN_FAULTS") == "1") return;
        _active = false;
        if (_controls > Controls.Length || _blocks > Blocks.Length || _blocks == 0)
            throw new InvalidOperationException("Invalid drain experiment sample count.");
        using var log = new StreamWriter(Path.Combine(AppContext.BaseDirectory, "drain.csv"), append: true);
        for (int i = 0; i < _controls + _blocks; i++)
        {
            Item row = i < _controls ? Controls[i] : Blocks[i - _controls];
            log.WriteLine($"{generation},{row.Stamp},{row.Epoch},{row.Step},{row.A},{row.B},{row.C},{row.D},{row.E}");
        }
    }
}
