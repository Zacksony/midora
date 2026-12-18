using Midora.Desktop;

namespace Midora.C2Candidate;

// Separate, non-publishable apphost, same generated WPF entry point as Midora.
// The entry assembly still identifies this installation for File > New Window.
internal static class Program
{
    [STAThread]
    private static void Main() => App.Main();
}
