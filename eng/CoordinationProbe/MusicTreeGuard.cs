using System.Diagnostics;

namespace Midora.CoordinationProbe;

// Only watch the controller and the exact Process handles returned by its own Start calls.
// None of the music participants launches a desktop or an audio worker.
internal sealed class MusicTreeGuard : IDisposable
{
    private const long Limit = 6L << 30;
    private readonly Process _controller = Process.GetCurrentProcess();
    private readonly List<Peer> _children = [];
    private readonly ManualResetEventSlim _done = new();
    private readonly Thread _monitor;
    private Exception? _failure;
    private long _limit = Limit;
    private long _peakWorking, _peakPrivate, _samples;
    private int _peakHandles, _peakThreads;
    private ulong _available = ulong.MaxValue;
    private long _lastSample, _lastPrivate;
    private int _rises;
    private volatile string _operation = "starting";

    internal MusicTreeGuard()
    {
        _monitor = new(Watch) { IsBackground = true, Name = "Clipboard resource stop" };
        _monitor.Start();
    }

    internal void Register(Peer peer)
    {
        lock (_children)
        {
            Check();
            _children.Add(peer);
        }
    }

    internal void Unregister(Peer peer)
    {
        lock (_children) _children.Remove(peer);
    }

    internal void Check(string? operation = null)
    {
        if (Volatile.Read(ref _failure) is { } failure)
            throw new InvalidOperationException("Load stopped: " + _operation, failure);
        if (operation is not null) _operation = operation;
    }

    internal void TripForTest() => Interlocked.Exchange(ref _limit, 1);

    internal void VerifyTrip()
    {
        if (!_monitor.Join(TimeSpan.FromSeconds(2)) || _limit != 1 ||
            _failure is not IOException { Message: "Tree budget exceeded." })
            throw new InvalidOperationException("Guard failed to trip.", _failure);
        _failure = null;
    }

    private void Watch()
    {
        try
        {
            do
            {
                lock (_children) Sample();
            } while (!_done.Wait(40));
        }
        catch (Exception ex)
        {
            lock (_children)
            {
                Volatile.Write(ref _failure, ex);
                Console.Error.WriteLine($"STOP {_operation}: {ex.Message}");
                foreach (Peer child in _children)
                {
                    try { child.Terminate(); }
                    catch (Exception e) { Console.Error.WriteLine(e.Message); }
                }
            }
        }
    }

    private (long Working, long Private, int Handles, int Threads) Sample()
    {
        long working = 0, allocated = 0;
        int handles = 0, threads = 0;
        void Count(Process p)
        {
            p.Refresh();
            if (p.HasExited) return;
            working += p.WorkingSet64;
            allocated += p.PrivateMemorySize64;
            handles += p.HandleCount;
            threads += p.Threads.Count;
        }
        Count(_controller);
        foreach (var child in _children) Count(child.Child);
        _samples++;
        _peakWorking = Math.Max(_peakWorking, working);
        _peakPrivate = Math.Max(_peakPrivate, allocated);
        _peakHandles = Math.Max(_peakHandles, handles);
        _peakThreads = Math.Max(_peakThreads, threads);
        ulong available = MusicLoadProbe.AvailableBytes();
        _available = Math.Min(_available, available);
        if (available < 2UL << 30) throw new IOException("Low physical memory.");
        if (Math.Max(working, allocated) >= Interlocked.Read(ref _limit))
            throw new IOException("Tree budget exceeded.");
        // Also stop sustained growth: twelve consecutive five-second increases of at least 32 MiB.
        long now = Environment.TickCount64;
        if (_lastSample == 0 || now - _lastSample >= 5000)
        {
            _rises = _lastSample != 0 && allocated - _lastPrivate >= 32L << 20 ? _rises + 1 : 0;
            if (_rises >= 12) throw new IOException("Sustained private byte growth.");
            _lastSample = now;
            _lastPrivate = allocated;
        }
        return (working, allocated, handles, threads);
    }

    internal void Report(string phase)
    {
        lock (_children)
        {
            Check();
            Console.WriteLine($"tree {phase} children={_children.Count} working/private/handles/threads={Sample()}");
        }
    }

    public void Dispose()
    {
        _done.Set();
        _monitor.Join();
        _done.Dispose();
        _controller.Dispose();
        Console.WriteLine($"samples={_samples} peakWorking={_peakWorking} peakPrivate={_peakPrivate} minAvailable={_available} handles={_peakHandles} threads={_peakThreads} audioWorkers=0");
        Check();
    }
}
