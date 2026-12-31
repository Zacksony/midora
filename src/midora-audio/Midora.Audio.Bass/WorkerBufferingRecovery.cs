using Midora.AudioDevice;
using System.Runtime.Versioning;

namespace Midora.Audio.Bass;

/// <summary>
/// Runs on the Worker control thread. The callback only latches underruns;
/// the single control thread alone resets, publishes or releases them.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WorkerBufferingRecovery
{
    private readonly SharedAudioWorkerControl _control;
    private readonly AudioFrameRingBuffer _ring;
    private readonly AudioRenderAheadWorker _producer;
    private readonly BufferingRecoveryRenderSource? _source;
    private readonly Exception? _storageFailure;
    private readonly BassMidiRenderer? _renderer;
    private readonly bool _monitoringReplacesFuture;
    private readonly Func<bool> _superseded;

    public WorkerBufferingRecovery(
        SharedAudioWorkerControl control,
        AudioFrameRingBuffer ring,
        AudioRenderAheadWorker producer,
        BufferingRecoveryRenderSource? source,
        Exception? storageFailure,
        bool monitoringReplacesFuture,
        BassMidiRenderer? renderer = null)
    {
        _control = control;
        _ring = ring;
        _producer = producer;
        _source = source;
        _storageFailure = storageFailure;
        _renderer = renderer;
        _monitoringReplacesFuture = monitoringReplacesFuture;
        _superseded = IsSuperseded;
    }

    private bool IsSuperseded() => _control.HasPendingStopCommand()
        || (_monitoringReplacesFuture && _control.HasPendingMonitoringCommand(
            _renderer is null ? default : _renderer.NoteFreeSources));

    // False leaves Stop / Monitoring in the command ring for the usual
    // cancellation path. A stale request cannot unlock a subsequent latch.
    public bool TryRecover(AudioWorkerControlCommand command, bool heldPreviewPaused)
    {
        if (!_ring.IsBuffering || command.RecoveryUnderrunCount < _ring.UnderrunCount)
        {
            return true;
        }
        if (command.RecoveryUnderrunCount != _ring.UnderrunCount || heldPreviewPaused)
        {
            throw new InvalidDataException("The recovery command does not match the active underrun.");
        }
        if (_source is null)
        {
            throw new AudioRecoveryStorageUnavailableException(
                "The complete Buffering recovery interval has neither a disk spool nor an in-memory reservation.",
                _storageFailure ?? new OutOfMemoryException("The Worker could not reserve the in-memory fallback."));
        }

        if (!_producer.TryPauseAtProducerFrontier(TimeSpan.FromSeconds(5), _superseded))
        {
            return false;
        }
        try
        {
            if (!_source.TryPrepareRecovery(_ring, command.Payload, _superseded))
            {
                return false;
            }
        }
        finally
        {
            _producer.ResumeFromProducerFrontier();
        }

        // A delayed callback may have made a one-off request larger than
        // the ring. The next callback has its own size. Fill the whole ring
        // in that case; do not wait for an impossible level or fault playback.
        int threshold = Math.Clamp(
            _ring.UnderrunRequestFrames, _ring.PrefillFrameCount, _ring.CapacityFrameCount);
        while (_ring.AvailableFrameCount < threshold && !_ring.ProducerCompleted && !_ring.ProducerFaulted)
        {
            if (IsSuperseded()) return false;
            Thread.Sleep(1);
        }
        if (IsSuperseded()) return false;
        if (_ring.ProducerFaulted)
        {
            throw new MidoraAudioException(
                "The render-ahead producer faulted while publishing the recovery span; "
                + $"producer={_producer.FaultDescription ?? "unspecified"}; renderer={_renderer?.Fault}.");
        }
        _ring.ReleaseBuffering();
        return true;
    }
}
