using System.Windows.Threading;

namespace Midora.Desktop;

internal enum TaskPresentation { Immediate, Edit, ObservePaste, Properties }

public sealed partial class DesktopTaskViewModel
{
    private static readonly TimeSpan EditDelay = TimeSpan.FromMilliseconds(500);
    private readonly TaskPresentation _presentation;
    private readonly TimeProvider _clock;
    private readonly long _started;
    private DispatcherTimer? _progressTimer;
    private int _confirmations;
    private bool _progressVisible;
    private bool _checkingMusic;

    internal DesktopTaskViewModel(string name, bool canCancel, DesktopTaskLockLevel lockLevel,
        TaskPresentation presentation, TimeProvider clock)
    {
        Name = name;
        CanCancel = canCancel;
        LockLevel = lockLevel;
        _presentation = presentation;
        _clock = clock;
        _started = clock.GetTimestamp();
        StartedAt = clock.GetLocalNow();
        _checkingMusic = presentation == TaskPresentation.ObservePaste;
        _progressVisible = presentation == TaskPresentation.Immediate && lockLevel >= DesktopTaskLockLevel.MainWindow;
    }

    public bool IsCheckingMusic => _checkingMusic && IsRunning;
    public bool IsProgressVisible => _progressVisible;
    public bool IsMainProgressVisible => _progressVisible && _presentation != TaskPresentation.Properties;

    // The command lock and cancellation token exist throughout. Only the UI
    // dispatcher schedules presentation; it never starts, delays or queues work.
    internal void ScheduleProgress(Dispatcher dispatcher)
    {
        if (_presentation == TaskPresentation.Immediate || !IsRunning) return;
        _progressTimer = new(DispatcherPriority.Input, dispatcher);
        _progressTimer.Tick += OnDelayElapsed;
        RefreshProgress();
    }

    private void OnDelayElapsed(object? sender, EventArgs e) => RefreshProgress();

    internal void RefreshProgress()
    {
        _progressTimer?.Stop();
        if (!IsRunning) return;
        if (_checkingMusic || _confirmations != 0 || LockLevel < DesktopTaskLockLevel.MainWindow ||
            _cancellation.IsCancellationRequested) return;
        var remaining = (_presentation == TaskPresentation.Immediate ? TimeSpan.Zero : EditDelay) - _clock.GetElapsedTime(_started);
        if (remaining <= TimeSpan.Zero)
            SetProgressVisibility(true);
        else if (_progressTimer != null)
        {
            _progressTimer.Interval = remaining < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : remaining;
            _progressTimer.Start();
        }
    }

    internal void BeginNonemptyPaste()
    {
        if (!IsCheckingMusic) return;
        _checkingMusic = false;
        Raise(nameof(IsCheckingMusic));
        RefreshProgress();
    }

    internal IDisposable SuspendForConfirmation()
    {
        _confirmations++;
        _progressTimer?.Stop();
        SetProgressVisibility(false);
        return new Confirmation(this);
    }

    private sealed class Confirmation(DesktopTaskViewModel task) : IDisposable
    {
        private DesktopTaskViewModel? _owner = task;

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            if (owner != null && --owner._confirmations == 0)
                owner.RefreshProgress();
        }
    }

    private void SetProgressVisibility(bool value)
    {
        if (Set(ref _progressVisible, value, nameof(IsProgressVisible)))
            Raise(nameof(IsMainProgressVisible));
    }

    private void EndProgress()
    {
        if (_progressTimer != null)
        {
            _progressTimer.Stop();
            _progressTimer.Tick -= OnDelayElapsed;
            _progressTimer = null;
        }
        SetProgressVisibility(false);
        if (_checkingMusic)
        {
            _checkingMusic = false;
            Raise(nameof(IsCheckingMusic));
        }
    }
}
