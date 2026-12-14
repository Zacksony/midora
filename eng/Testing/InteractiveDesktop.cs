namespace Midora.Testing;

// Shared only by test hosts and probes. Never enable desktop access in product code.
internal static class InteractiveDesktop
{
    internal const string Variable = "MIDORA_INTERACTIVE_TESTS";
    internal const string DisabledReason =
        "Requires an interactive desktop (real windows, popups, focus or mouse capture). See eng/Testing/README.md.";

    internal static bool IsEnabled => IsOptedIn(Environment.GetEnvironmentVariable(Variable));

    internal static bool IsOptedIn(string? value) => value is "1";

    // Check at execution as well as discovery: a runner may cache test cases.
    internal static void Require()
    {
        if (!IsEnabled)
            throw new InvalidOperationException(DisabledReason);
    }
}
