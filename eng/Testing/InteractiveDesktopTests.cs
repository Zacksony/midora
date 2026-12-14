using Xunit;

namespace Midora.Testing;

[AttributeUsage(AttributeTargets.Method)]
public sealed class InteractiveFactAttribute : FactAttribute
{
    public InteractiveFactAttribute()
    {
        if (!InteractiveDesktop.IsEnabled)
            Skip = InteractiveDesktop.DisabledReason;
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class InteractiveTheoryAttribute : TheoryAttribute
{
    public InteractiveTheoryAttribute()
    {
        if (!InteractiveDesktop.IsEnabled)
            Skip = InteractiveDesktop.DisabledReason;
    }
}

// The WPF theme fixture owns the one Application allowed in a test host. Its
// interactive variant includes all the silent assertions, not a second Application.
[AttributeUsage(AttributeTargets.Method)]
public sealed class SilentThemeFactAttribute : FactAttribute
{
    public SilentThemeFactAttribute()
    {
        if (InteractiveDesktop.IsEnabled)
            Skip = "Covered by the interactive WPF theme fixture in this host.";
    }
}
