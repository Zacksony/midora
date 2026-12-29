namespace Midora.Audio.Bass.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class DualEndpointFactAttribute : FactAttribute
{
    internal const string OptIn = "MIDORA_TEST_DUAL_OUTPUTS";

    public DualEndpointFactAttribute()
    {
        if (!InteractiveAudio.IsEnabled || Environment.GetEnvironmentVariable(OptIn) != "1")
            Skip = "Requires explicit opt-in to open two real output devices with silent plans.";
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class RealtimeAudioFactAttribute : FactAttribute
{
    public RealtimeAudioFactAttribute()
    {
        if (!InteractiveAudio.IsEnabled)
            Skip = InteractiveAudio.DisabledReason;
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class RealtimeAudioTheoryAttribute : TheoryAttribute
{
    public RealtimeAudioTheoryAttribute()
    {
        if (!InteractiveAudio.IsEnabled)
            Skip = InteractiveAudio.DisabledReason;
    }
}
