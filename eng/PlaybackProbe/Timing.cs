using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.ComponentModel;
using Midora.Application;
using Midora.Desktop;
using static Sample;
sealed class Timing : IDisposable
{
    readonly DesktopSessionController s;
    readonly Dispatcher d;
    readonly PlaybackController pb;
    readonly ProjectCompilationSession compilation;
    readonly BassWasapiChildPlaybackBackend b;
    readonly Process child;
    readonly Process app = Process.GetCurrentProcess();
    readonly List<(double at, long tick)> frames = new(20000);
    readonly List<(double at, long tick)> moves = new(20000);
    readonly List<(double at, double ms)> queue = new(20000);
    // Dispatcher samples may be inspected while the observer is still running.
    // Publish a fixed prefix rather than enumerating a concurrently growing List.
    readonly (double at, long tick)[] pcm;
    int pcmCount;
    Exception? error;
    readonly int buffer, rate;
    long alloc1, alloc2;
    bool disposed;
    volatile bool done;
    long lastStamp = -1; int waiting;
    double posted; readonly Action complete;
    readonly Thread thread; readonly SharedAudioWorkerControl control;
    public double Last, Terminal, Stopping, Stopped, FirstFrame, FirstInput, Reply, Unlocked;
    public int LayoutCount, Buffers;
    public double BufferMs, StartBuffer;
    public long MaxUnder, MaxFrame, MaxRender;
    public double LastRendered, LastValid;
    readonly FrameworkElement root;
    long initial;
    readonly List<(long key, double at, long f)> generation = new();
    readonly bool loop;
    readonly List<(double at, PlaybackState state)> trans = new();
    public int Repeats => trans.Count(x => x.state == PlaybackState.Stopping);
    public double T0;
    readonly Snapshot a0, b0;
    readonly long Total;
    public Timing(DesktopSessionController session, FrameworkElement el, long total, bool loop = false)
    {
        InteractiveDesktop.Require();
        InteractiveAudio.Require();
        this.loop = loop;
        pcm = new (double, long)[checked((int)(total / 48 + 65000))];
        Total = total;
        s = session; root = el; d = root.Dispatcher;
        var context = Field<object>(s, "_context");
        pb = (PlaybackController)context.GetType().GetProperty("Playback")!.GetValue(context)!;
        compilation = (ProjectCompilationSession)context.GetType().GetProperty("Compilation")!.GetValue(context)!;
        b = Field<BassWasapiChildPlaybackBackend>(pb, "_backend");
        buffer = b.ActualDeviceBufferFrameCount;
        rate = b.ActualSampleRate;
        Require(rate == 48000, "Historical window clock requires 48kHz");
        child = Worker(b);
        var orig = Field<SharedAudioWorkerControl>(Field<object>(b, "_host"), "_control");
        control = SharedAudioWorkerControl.Open(orig.Name);
        initial = control.ReadStatus().PersistentPlaybackAcceptedGeneration;
        Require(initial > 0, "No accepted playback");
        root.LayoutUpdated += Layout;
        CompositionTarget.Rendering += Rendering;
        s.PropertyChanged += Changed;
        pb.StateChanged += State;
        complete = Dispatch;
        thread = new Thread(() => { try { Watch(); } catch (Exception ex) { error = ex; } }) { IsBackground = true };
        a0 = Snapshot.Of(app); b0 = Snapshot.Of(child); T0 = Now;
        thread.Start();
    }
    void Layout(object? a, EventArgs e) => LayoutCount++;
    void Watch()
    {
        long last = -1;
        var end = Total;
        while (!done)
        {
            var status = control.ReadStatus(); double t = Now;
            alloc1 = Math.Max(alloc1, status.CallbackAllocatedBytes);
            alloc2 = Math.Max(alloc2, status.RenderingAllocatedBytes);
            if (status.State == AudioWorkerState.Completed && Terminal == 0) Terminal = t;
            if (status.State == AudioWorkerState.Buffering) { if (StartBuffer == 0) { StartBuffer = t; Buffers++; } }
            else if (StartBuffer > 0) { BufferMs += t - StartBuffer; StartBuffer = 0; }
            MaxUnder = Math.Max(MaxUnder, status.UnderrunCount);
            if (status.PositionFrame >= end && LastValid == 0) LastValid = t;
            if (status.RenderPositionFrame >= end && LastRendered == 0) LastRendered = t;
            MaxFrame = Math.Max(MaxFrame, status.PositionFrame); MaxRender = Math.Max(MaxRender, status.RenderPositionFrame);
            if (loop && (status.State is AudioWorkerState.Playing or AudioWorkerState.Completed) && status.PositionFrame != last) generation.Add((status.PersistentPlaybackAcceptedGeneration, t, status.PositionFrame));
            if (status.PositionFrame != last)
            {
                int idx = pcmCount;
                if (idx >= pcm.Length) throw new InvalidDataException("PCM timing array full");
                pcm[idx] = (t, status.PositionFrame);
                Volatile.Write(ref pcmCount, idx + 1); Last = t; last = status.PositionFrame;
            }
            if (status.PersistentResponseGeneration >= initial && Reply == 0) Reply = t;
            if (Volatile.Read(ref Stopped) > 0 && !compilation.EditsLocked && Unlocked == 0) Unlocked = t;
            if (Interlocked.CompareExchange(ref waiting, 1, 0) == 0)
            {
                posted = t;
                d.BeginInvoke(DispatcherPriority.Input, complete);
            }
            Thread.Sleep(4);
        }
    }
    void Dispatch()
    {
        if (disposed) return;
        double t = Now;
        queue.Add((t, t - posted));
        if (Stopped > 0 && FirstInput == 0 && !compilation.EditsLocked) FirstInput = t;
        Volatile.Write(ref waiting, 0);
    }
    void Rendering(object? o, EventArgs e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime.Ticks; if (t == lastStamp) return;
        lastStamp = t;
        double now = Now; frames.Add((now, s.CurrentTick));
        if (Stopped > 0 && FirstFrame == 0 && !compilation.EditsLocked) FirstFrame = now;
    }
    void Changed(object? o, PropertyChangedEventArgs e) { if (e.PropertyName == "CurrentTick") moves.Add((Now, s.CurrentTick)); }
    void State(object? o, EventArgs e)
    {
        trans.Add((Now, pb.State));
        if (pb.State == PlaybackState.Stopping) Stopping = Now;
        if (pb.State == PlaybackState.Stopped) Volatile.Write(ref Stopped, Now);
    }
    public object Window(double lo, double hi)
    {
        static object Stats(IEnumerable<double> vals)
        {
            var v = vals.Order().ToArray();
            double? At(double q) => v.Length == 0 ? null : Math.Round(v[(int)Math.Ceiling(q * v.Length) - 1], 3);
            return new { count = v.Length, p50 = At(.5), p95 = At(.95), p99 = At(.99), max = At(1) };
        }
        static IEnumerable<double> Gaps(IReadOnlyList<(double at, long tick)> events, double lo, double hi, bool changes = false, int? count = null)
        {
            double prev = 0; long old = long.MinValue;
            int n = count ?? events.Count;
            for (int i = 0; i < n; i++)
            {
                var (t, tick) = events[i];
                if (changes && tick == old) continue;
                if (t >= lo && prev < hi && prev != 0) yield return t - prev;
                old = tick; prev = t;
            }
        }
        return new
        {
            frame = Stats(Gaps(frames, lo, hi)),
            cursor = Stats(Gaps(frames, lo, hi, true)),
            tick = Stats(Gaps(moves, lo, hi)),
            input = Stats(queue.Where(e => e.at >= lo && e.at - e.ms < hi).Select(e => e.ms)),
            audio = Stats(Gaps(pcm, lo, hi, count: Volatile.Read(ref pcmCount)))
        };
    }
    public void Loops(string name, double enter)
    {
        End();
        Log(new
        {
            test = "uiloop",
            name,
            enter,
            released = !compilation.EditsLocked,
            Total,
            MaxUnder,
            Buffers,
            g = generation.GroupBy(x => x.key).Select(t => new { key = t.Key, a = t.First().at, b = t.Last().at, first = t.First().f, last = t.Last().f }).ToArray(),
            states = trans.Select(x => new { x.at, state = x.state.ToString() }).ToArray(),
            all = Window(T0, Stopped),
            resets = moves.Where((x, i) => i > 0 && x.tick < moves[i - 1].tick).Select(x => new { x.at, x.tick }).ToArray(),
            alloc1,
            alloc2,
            Repeats
        });
        Require(Repeats >= 5 && !compilation.EditsLocked, "Missing window wraps or locked project");
        CheckHealth(MaxUnder == 0 && Buffers == 0 && alloc1 == 0 && alloc2 == 0, name, "Unexpected loop underrun or allocation");
    }
    public void Report(string name, bool manual)
    {
        End();
        var a1 = Snapshot.Of(app); var b1 = Snapshot.Of(child);
        Log(new
        {
            test = "ui",
            name,
            manual,
            T0,
            command = initial,
            Terminal = Seen(Terminal),
            Stopping,
            Stopped,
            Reply = Seen(Reply),
            Unlocked = Seen(Unlocked),
            FirstFrame = Seen(FirstFrame),
            FirstInput = Seen(FirstInput),
            Last,
            afterReply = FirstInput == 0 || Reply == 0 ? (double?)null : FirstInput - Reply,
            LayoutCount,
            Buffers,
            BufferMs,
            MaxUnder,
            MaxFrame,
            MaxRender,
            Total,
            LastRendered = Seen(LastRendered),
            LastValid = Seen(LastValid),
            s.CurrentTick,
            editable = s.CanEditProject,
            released = !compilation.EditsLocked,
            pb.State,
            b.UnderrunCount,
            alloc1,
            alloc2,
            during = Window(T0 + 350, Stopping - 180),
            end = Window(Stopping - 30, FirstInput + 40),
            ui = a1.Minus(a0),
            worker = b1.Minus(b0),
            buffer,
            rate
        });
        Require(s.CanEditProject && !compilation.EditsLocked && pb.State == PlaybackState.Stopped && Stopping > 0 && Stopped >= Stopping && FirstInput > 0, "UI did not recover");
        CheckHealth(manual ? MaxFrame > 0 && MaxFrame < Total : MaxFrame == Total && MaxRender == Total, name, "Frame delivery not fully observed");
        CheckHealth(MaxUnder == 0 && Buffers == 0 && alloc1 == 0 && alloc2 == 0, name, "Unexpected underrun or audio allocation");
    }
    static double? Seen(double v) => v == 0 ? null : v;
    void End() { done = true; thread.Join(); if (error != null) throw new InvalidOperationException("Window observer failed", error); }
    public void Dispose()
    {
        disposed = true; done = true; thread.Join();
        root.LayoutUpdated -= Layout; CompositionTarget.Rendering -= Rendering; s.PropertyChanged -= Changed; pb.StateChanged -= State;
        control.Dispose(); app.Dispose();
    }
}
