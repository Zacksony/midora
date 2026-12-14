using System.IO;
using Midora.Application;
using Midora.Application.Coordination;
using Xunit;

namespace Midora.Desktop.Tests;

public sealed class DesktopWindowLaunchTests
{
    private const string Root = @"D:\音乐 Portable\Midora";
    private const string Host = @"C:\Program Files\dotnet\dotnet.exe";

    [Theory]
    [InlineData(false, false, false, 1)]
    [InlineData(false, true, true, 1)]
    [InlineData(true, false, true, 0)]
    public void ProjectLocationDependsOnTheActualForegroundWindow(
        bool restoredToForeground, bool activateSucceeded, bool located, int attempts)
    {
        bool foreground = false;
        int activations = 0;
        var result = ProjectWindowActivation.TryActivate(() => true,
            () => foreground = restoredToForeground, () => foreground, () =>
            {
                activations++;
                foreground = activateSucceeded;
            });
        Assert.Equal(located ? LocateStatus.Located : LocateStatus.ForegroundDenied, result);
        Assert.Equal(attempts, activations);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 1, 0)]
    [InlineData(2, 1, 1)]
    public void BusyOrRetiredOwnerDoesNotAcceptLateLocation(int validChecks, int restores, int activations)
    {
        int restoreCount = 0, activationCount = 0;
        var result = ProjectWindowActivation.TryActivate(() => validChecks-- > 0,
            () => restoreCount++, () => activationCount != 0, () => activationCount++);
        Assert.Equal(LocateStatus.Busy, result);
        Assert.Equal(restores, restoreCount);
        Assert.Equal(activations, activationCount);
    }

    [Fact]
    public void NativeHostRelaunchesOnlySameInstallationWithoutArguments()
    {
        var info = new DesktopWindowLaunch(Path.Combine(Root, "Midora.exe"), Root + "\\", "Midora")
            .CreateStartInfo();
        Assert.False(info.UseShellExecute);
        Assert.Equal(Root, info.WorkingDirectory);
        Assert.Equal(Path.Combine(Root, "Midora.exe"), info.FileName);
        Assert.Empty(info.Arguments);
        Assert.Empty(info.ArgumentList);
        Assert.Throws<InvalidOperationException>(() =>
            new DesktopWindowLaunch(Path.Combine(Root, "Midora.Audio.Bass.Worker.exe"), Root, "Midora"));
        Assert.Throws<InvalidOperationException>(() =>
            new DesktopWindowLaunch(@"D:\other\Midora.exe", Root, "Midora"));
    }

    [Fact]
    public void ManagedHostOnlyReceivesTheApplicationAssembly()
    {
        var info = new DesktopWindowLaunch(Host, Root, "Midora").CreateStartInfo();
        Assert.Equal(Host, info.FileName);
        Assert.Equal(Root, info.WorkingDirectory);
        Assert.Equal(Path.Combine(Root, "Midora.dll"), Assert.Single(info.ArgumentList));
        Assert.False(info.UseShellExecute);
    }

    [Fact]
    public void MissingManagedEntryIsRejectedBeforeStartingTheHost()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        var launch = new DesktopWindowLaunch(Host, directory, "Midora");
        var error = Assert.Throws<FileNotFoundException>(() => launch.Start());
        Assert.Equal(Path.Combine(directory, "Midora.dll"), error.FileName);
    }

    [Fact]
    public void IndependentStartupIsEmptyOrExactlyOneProject()
    {
        Assert.Null(DesktopWindowLaunch.ResolveProject(new(Root, [])));
        Assert.Equal(Path.Combine(Root, "作品 1.MIDORA"),
            DesktopWindowLaunch.ResolveProject(new(Root, [@".\作品 1.MIDORA"])));
        foreach (string[] invalid in new string[][] { [""], ["a.mid"], ["a.midi"], ["a.zip"],
            ["--"], ["a.midora", "b.midora"], ["a.mid", "b.midora"], ["a.midora", "x"] })
            Assert.Throws<ArgumentException>(() => DesktopWindowLaunch.ResolveProject(new(Root, invalid)));
    }
}
