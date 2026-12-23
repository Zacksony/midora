using static Sample;
sealed class Watch : IDisposable
{
    readonly SharedAudioWorkerControl ctl;
    public double LastRender, LastPlay, Complete, Reply, First, FirstRender;
    public long Pos, Total, LastDraw; public int Buffers; public double Buffered;
    public double MaxStall;
    public long Initial, Seq;
    volatile bool done;
    readonly Thread wt;
    private Exception? failure;
    public Watch(Tap t, long total)
    {
        var orig = Field<SharedAudioWorkerControl>(Field<object>(t.Device, "_host"), "_control");
        ctl = SharedAudioWorkerControl.Open(orig.Name);
        var status = ctl.ReadStatus();
        Initial = status.PersistentPlaybackAcceptedGeneration;
        Total = total;
        wt = new Thread(() => { try { Run(); } catch (Exception e) { failure = e; } }) { IsBackground = true }; wt.Start();
    }
    void Run()
    {
        double startBuf = 0, changed = 0;
        while (!done)
        {
            var s = ctl.ReadStatus();
            double n = Now;
            if (s.State == AudioWorkerState.Buffering)
            {
                if (startBuf == 0) { startBuf = n; Buffers++; }
            }
            else if (startBuf > 0) { Buffered += n - startBuf; startBuf = 0; }
            if (s.PositionFrame > 0 && First == 0) First = n;
            if (s.RenderPositionFrame > 0 && FirstRender == 0) FirstRender = n;
            if (s.PositionFrame >= Total && LastPlay == 0) LastPlay = n;
            if (s.RenderPositionFrame >= Total && LastRender == 0) LastRender = n;
            if (s.State == AudioWorkerState.Completed && Complete == 0) Complete = n;
            if (s.PersistentResponseGeneration >= Initial && Initial > 0 && Reply == 0) { Reply = n; Seq = s.PersistentResponseGeneration; }
            if (Pos != s.PositionFrame)
            {
                if (changed > 0) MaxStall = Math.Max(n - changed, MaxStall);
                Pos = s.PositionFrame; changed = n;
            }
            LastDraw = s.RenderPositionFrame;
            Thread.Sleep(Pos > Total - 30000 || Complete != 0 ? 1 : 6);
        }
    }
    public void Finish()
    {
        done = true; wt.Join();
        if (failure is not null) throw new InvalidOperationException("Observation failed", failure);
    }
    public void Dispose() { done = true; wt.Join(); ctl.Dispose(); }
}
