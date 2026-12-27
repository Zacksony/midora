sealed class Tap(BassWasapiChildPlaybackBackend b) : IRealtimePlaybackBackend, ICancellableRealtimePlaybackPreparationBackend, IRealtimePlaybackCacheBackend, IRealtimePlaybackSoundFontBackend, IBufferingRecoveryRealtimePlaybackBackend
{
    public readonly BassWasapiChildPlaybackBackend Device = b;
    public int ActualSampleRate => Device.ActualSampleRate;
    public long PositionFrames => Device.PositionFrames;
    public long RenderPositionFrames => Device.RenderPositionFrames;
    public bool IsBuffering => Device.IsBuffering;
    public bool IsCompleted { get { var done = Device.IsCompleted; if (done && Completed == 0) Completed = Sample.Now; return done; } }
    public bool IsFaulted => Device.IsFaulted;
    public string? FaultDescription => Device.FaultDescription;
    public bool SyntheticDisconnect { get; set; }
    public bool OutputDeviceSelectionRequired => SyntheticDisconnect || Device.OutputDeviceSelectionRequired;
    public Func<MidiRenderPlan, MidiRenderPlan>? Transform { get; set; }
    public int Starts, Stops;
    public long Allocation, Underruns;
    public string? OutputDeviceSelectionReason => Device.OutputDeviceSelectionReason;
    public int Prepare() => Device.Prepare();
    public int Prepare(CancellationToken c) => Device.Prepare(c);
    public MidiRenderPlan Plan = null!;
    public double EnterStart, LeaveStart, Completed, EnterStop, LeaveStop;
    public long LastFrame, Rendered, Under, Alloc1, Alloc2;

    public RealtimePlaybackCacheMode Mode;

    public MidiRenderEventProducerSnapshot? ProducerAtStop;

    public void Start(MidiRenderPlan plan, string path, PlaybackMasterConfiguration config)
    {
        if (Transform != null) plan = Transform(plan);
        Starts++; Completed = 0; Plan = plan; EnterStart = Sample.Now; Device.Start(plan, path, config); LeaveStart = Sample.Now;
    }
    public Action? BeforeStop { get; set; }
    public void Stop(bool flush)
    {
        BeforeStop?.Invoke();
        EnterStop = Sample.Now;
        LastFrame = PositionFrames; Rendered = RenderPositionFrames;
        Under = Device.UnderrunCount; Alloc1 = Device.CallbackAllocatedBytes; Alloc2 = Device.ChildRenderingAllocatedBytes;
        var session = Sample.Field<object?>(Device, "_session");
        ProducerAtStop = session == null ? null : Sample.Field<MidiRenderEventStreamProducer?>(session, "_eventStreamProducer")?.Snapshot;
        Stops++;
        Underruns += Under;
        Allocation += Alloc1 + Alloc2;
        Device.Stop(flush);
        LeaveStop = Sample.Now;
    }
    public void ApplyMonitoringCommands(ReadOnlySpan<MidiMonitoringCommand> c) => Device.ApplyMonitoringCommands(c);
    public void Reset() => Device.Reset();
    public void SelectOutputDevice(string? id) => Device.SelectOutputDevice(id);
    public void Dispose() => Device.Dispose();
    public void SetAudioCacheStore(IRealtimePlaybackCacheStore s) => Device.SetAudioCacheStore(s);
    public void SetNextPlaybackCacheMode(RealtimePlaybackCacheMode m) => Device.SetNextPlaybackCacheMode(Mode = m);
    public void SetSoundFontSet(IReadOnlyList<SoundFontConfiguration> f, string? id) => Device.SetSoundFontSet(f, id);
    public void SetNextBufferingRecoveryStorage(AudioCacheSessionStore.AudioRecoverySpool? spool, long cap) => Device.SetNextBufferingRecoveryStorage(spool, cap);
    public bool HasBufferingRecoveryStorage => Device.HasBufferingRecoveryStorage;
    public BufferingRecoveryStatus? CurrentRecovery => Device.CurrentRecovery;
    public void BeginBufferingRecovery(long end, long count) => Device.BeginBufferingRecovery(end, count);
}
