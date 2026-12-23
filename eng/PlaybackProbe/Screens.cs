using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Controls;
using static Sample;
static class Screens
{
    [StructLayout(LayoutKind.Sequential)]
    struct Screen { public int left, top, right, bottom; }
    delegate bool Visit(IntPtr monitor, IntPtr dc, ref Screen screen, IntPtr param);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, Visit visitor, IntPtr data);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    public static void Compare(Window root)
    {
        InteractiveDesktop.Require();
        var handle = new WindowInteropHelper(root).Handle;
        var set = new List<Screen>();
        bool VisitScreen(IntPtr h, IntPtr c, ref Screen s, IntPtr p) { set.Add(s); return true; }
        if (!EnumDisplayMonitors(0, 0, VisitScreen, 0)) throw new Exception("no monitor");
        stored = set;
        Log(new { test = "monitors", count = set.Count, scale = GetDpiForWindow(handle), sizes = set.Select(x => new { x.left, x.top, x.right, x.bottom }) });
    }
    static List<Screen> stored = [];
    public static async Task MoveTo(Window root, int n)
    {
        InteractiveDesktop.Require();
        if (stored.Count <= n) { Log(new { test = "skip-monitor", n }); return; }
        var dst = stored[n];
        IntPtr handle = new WindowInteropHelper(root).Handle;
        if (!SetWindowPos(handle, 0, dst.left + 20, dst.top + 20, 1440, 860, 20)) throw new Exception("Failed to place test window");
        await Task.Delay(300);
        Log(new { test = "screen", n, dpi = GetDpiForWindow(handle), d = VisualTreeHelper.GetDpi(root).DpiScaleX, w = root.ActualWidth, h = root.ActualHeight });
    }
}
