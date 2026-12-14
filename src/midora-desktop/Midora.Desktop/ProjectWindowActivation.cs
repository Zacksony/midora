using System.Runtime.InteropServices;
using Midora.Application;
using Midora.Application.Coordination;

namespace Midora.Desktop;

internal static class ProjectWindowActivation
{
    internal static Task CheckAvailabilityAsync(string path, CancellationToken token) =>
        ProjectOpenCoordinator.CheckAvailabilityAsync(path, token, OfferForeground);

    // Best effort: Windows can decline or withdraw the grant, e.g. after
    // another user input. The existing owner can still already be foreground.
    internal static void OfferForeground(uint processId) => _ = AllowSetForegroundWindow(processId);

    internal static bool IsForeground(IntPtr window) => window != IntPtr.Zero && GetForegroundWindow() == window;

    internal static LocateStatus TryActivate(Func<bool> stillAvailable, Action restoreIfMinimized,
        Func<bool> isForeground, Action activate)
    {
        if (!stillAvailable()) return LocateStatus.Busy;
        restoreIfMinimized();
        if (!stillAvailable()) return LocateStatus.Busy;
        if (!isForeground()) activate();
        if (!stillAvailable()) return LocateStatus.Busy;
        return isForeground() ? LocateStatus.Located : LocateStatus.ForegroundDenied;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetForegroundWindow();
}
