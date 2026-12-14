namespace Midora.Audio.Bass.Tests;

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
