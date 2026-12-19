using System.IO;
using Xunit;

namespace Midora.Desktop.Tests;

public sealed class FileOpenWorkflowTests
{
    private readonly FileOpenWorkflow _workflow = new();
    private static FileOpenRequest Pick() =>
        FileOpenRequest.FromWindow(FileOpenSource.MidiPicker, Path.Combine(AppContext.BaseDirectory, "file.mid"));

    [Fact]
    public async Task PickerCancelDoesNotStopOrAskToSave()
    {
        var result = await _workflow.RunAsync(() => null, _ => throw new Exception(),
            _ => throw new Exception(), _ => throw new Exception());
        Assert.Equal(FileOpenOutcome.Cancelled, result);
        Assert.False(_workflow.InProgress);
    }

    [Fact]
    public async Task LocatedOrRejectedFilesNeverReachStopAndSave()
    {
        foreach (var terminal in new[] { FileOpenOutcome.AlreadyHere, FileOpenOutcome.Located,
                     FileOpenOutcome.ForegroundDenied, FileOpenOutcome.Failed, FileOpenOutcome.Busy })
        {
            var result = await _workflow.RunAsync(Pick, _ => Task.FromResult<FileOpenOutcome?>(terminal),
                _ => throw new Exception(), _ => throw new Exception());
            Assert.Equal(terminal, result);
            Assert.False(_workflow.InProgress);
        }
    }

    [Fact]
    public async Task GuardRunsAfterSelectionAndPreflightAndCanAbort()
    {
        var log = new List<string>();
        var result = await _workflow.RunAsync(
            () => { log.Add("picker"); return Pick(); },
            _ => { log.Add("checked"); return Task.FromResult<FileOpenOutcome?>(null); },
            title => { log.Add(title); return Task.FromResult(false); },
            _ => throw new Exception());
        Assert.Equal(FileOpenOutcome.Cancelled, result);
        Assert.Equal(["picker", "checked", "Open MIDI as New Project"], log);
        Assert.False(_workflow.InProgress);
    }

    [Fact]
    public async Task ReentryDuringPickerSaveOrReviewNeverQueuesASecondRequest()
    {
        Task<FileOpenOutcome> Reenter() => _workflow.RunAsync(() => throw new Exception(),
            _ => throw new Exception(), _ => throw new Exception(), _ => throw new Exception());

        Task<FileOpenOutcome>? duringPicker = null;
        int opened = 0;
        var result = await _workflow.RunAsync(
            () => { duringPicker = Reenter(); return Pick(); },
            _ => Task.FromResult<FileOpenOutcome?>(null),
            async _ =>
            {
                Assert.Equal(FileOpenOutcome.Busy, await Reenter());
                return true;
            },
            async _ =>
            {
                await Task.Yield();
                Assert.Equal(FileOpenOutcome.Busy, await Reenter());
                opened++;
                return FileOpenOutcome.OpenedWithWarning;
            });
        Assert.Equal(FileOpenOutcome.OpenedWithWarning, result);
        Assert.Equal(1, opened);
        Assert.Equal(FileOpenOutcome.Busy, await duringPicker!);
        Assert.False(_workflow.InProgress);
    }

    [Fact]
    public async Task ExceptionsReleaseTheRequestForRetry()
    {
        await Assert.ThrowsAsync<IOException>(() => _workflow.RunAsync(Pick,
            _ => throw new IOException(), _ => throw new Exception(), _ => throw new Exception()));
        Assert.False(_workflow.InProgress);
        Assert.Equal(FileOpenOutcome.Opened, await _workflow.RunAsync(Pick,
            _ => Task.FromResult<FileOpenOutcome?>(null), _ => Task.FromResult(true),
            _ => Task.FromResult(FileOpenOutcome.Opened)));
    }
}
