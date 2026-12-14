namespace Midora.Testing;

internal static class InteractiveAudio
{
    internal const string Variable = "MIDORA_REALTIME_AUDIO_TESTS";
    internal const string DisabledReason =
        "Requires a real audio output device and may play sound. See eng/Testing/README.md.";

    internal static bool IsEnabled => Environment.GetEnvironmentVariable(Variable) is "1";

    internal static void Require()
    {
        if (!IsEnabled)
            throw new InvalidOperationException(DisabledReason);
    }
}
