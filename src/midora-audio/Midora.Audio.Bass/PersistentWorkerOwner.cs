using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Midora.Audio.Bass;

// Some hosts cannot be put in our kill-on-close job. Retain one handle to
// the original owner (not to whichever process later reuses its PID). Only
// the worker control thread polls it; never the output callback.
[SupportedOSPlatform("windows")]
internal sealed partial class PersistentWorkerOwner : IDisposable
{
    private readonly Process _process;
    private readonly SafeProcessHandle _handle;
    private long _nextPoll;

    public PersistentWorkerOwner(int id, long creationUtcTicks)
    {
        _process = Process.GetProcessById(id);
        try
        {
            _handle = _process.SafeHandle;
            if (_process.StartTime.ToUniversalTime().Ticks != creationUtcTicks)
                throw new InvalidDataException("The persistent worker owner changed before startup.");
            ThrowIfExited();
        }
        catch
        {
            _process.Dispose();
            throw;
        }
    }

    public bool HasExited(bool force = false)
    {
        long now = Environment.TickCount64;
        if (!force && now < _nextPoll) return false;
        switch (WaitForSingleObject(_handle, 0))
        {
            case 0: return true;
            case 258: // WAIT_TIMEOUT: the pinned process is still running.
                _nextPoll = now + 100;
                return false;
            default: throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    public void ThrowIfExited(bool force = false)
    {
        if (HasExited(force))
            throw new OperationCanceledException("The persistent worker owner exited.");
    }

    public void Dispose() => _process.Dispose();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
}
