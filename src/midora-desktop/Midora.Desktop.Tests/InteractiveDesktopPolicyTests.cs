using Xunit;

namespace Midora.Desktop.Tests;

public sealed class InteractiveDesktopPolicyTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("true", false)]
    [InlineData(" 1", false)]
    [InlineData("1 ", false)]
    [InlineData("1", true)]
    public void DesktopOptInRequiresAnExactFlag(string? value, bool expected) =>
        Assert.Equal(expected, InteractiveDesktop.IsOptedIn(value));

    [Fact]
    public void FactAndTheoryDiscoveryAgreeWithTheExecutionGuard()
    {
        var fact = new InteractiveFactAttribute();
        var theory = new InteractiveTheoryAttribute();
        var silentTheme = new SilentThemeFactAttribute();
        Assert.Equal(fact.Skip, theory.Skip);
        Assert.Equal(InteractiveDesktop.IsEnabled, fact.Skip is null);
        Assert.NotEqual(fact.Skip is null, silentTheme.Skip is null);
        if (!InteractiveDesktop.IsEnabled)
            Assert.Throws<InvalidOperationException>(InteractiveDesktop.Require);
    }
}
