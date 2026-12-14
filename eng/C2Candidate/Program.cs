using Midora.Desktop;

namespace Midora.C2Candidate;

// Separate, non-publishable apphost for manual acceptance. No test transport,
// hidden switches, session variables or alternate startup modes in the main app.
internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var app = new App(DesktopWindowLaunch.Current());
        app.InitializeComponent();
        return app.Run();
    }
}
