namespace Midora.Audio.Bass;

internal interface IBassMidiAudioWorkerSession : IDisposable
{
    AudioWorkerStatus Status { get; }
    int? ExitCode { get; }
    string? StandardError { get; }
    void EnqueueMonitoringCommands(ReadOnlySpan<MidiMonitoringCommand> commands);
    long PauseHeldPreviewAtProducerFrontier(TimeSpan timeout);
    void ReplaceHeldPreviewFutureAndResume(
        MidiRenderPlan plan,
        long producerFrontierFrame,
        TimeSpan timeout);
    void ResumeHeldPreviewFromProducerFrontier(TimeSpan timeout);
    void BeginBufferingRecovery(long recoveryEndFrame, long underrunCount);
    void Stop(bool flush, TimeSpan timeout);
}

internal static class HeldPreviewWorker
{
    internal static AudioWorkerStatus WaitForAcknowledgement(
        IBassMidiAudioWorkerSession session,
        Func<AudioWorkerStatus, bool> predicate,
        TimeSpan timeout,
        string operation,
        long? playbackGeneration = null)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
        long deadline = Environment.TickCount64 + checked((long)Math.Ceiling(timeout.TotalMilliseconds));
        while (true)
        {
            AudioWorkerStatus status = session.Status;
            if (playbackGeneration.HasValue && status.PersistentPlaybackAcceptedGeneration != playbackGeneration)
                throw new MidoraAudioException("The held Preview playback generation has changed.");
            // A short accepted replacement can already be Completed. Check
            // its acknowledgement before rejecting any unfinished command.
            if (predicate(status))
            {
                return status;
            }
            if (status.State is AudioWorkerState.Faulted
                or AudioWorkerState.OutputDeviceUnavailable or AudioWorkerState.Completed
                or AudioWorkerState.Stopping or AudioWorkerState.Stopped
                || session.ExitCode is not null)
            {
                throw new MidoraAudioException(
                    $"The audio worker could not {operation} held Preview; state={status.State}; "
                    + $"fault={status.FaultCode}; exitCode={session.ExitCode}; stderr={session.StandardError}");
            }
            if (Environment.TickCount64 >= deadline)
            {
                throw new TimeoutException(
                    $"The audio worker did not {operation} held Preview within the requested timeout.");
            }
            Thread.Sleep(1);
        }
    }
}
