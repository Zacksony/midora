using System.IO;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;
using Xunit;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class EditingFeedbackTests
{
    private sealed class Clock : TimeProvider
    {
        internal long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(499, false)]
    [InlineData(500, true)]
    [InlineData(501, true)]
    public void ThresholdIsPerEditAndDoesNotResetBetweenPhases(int elapsed, bool visible)
    {
        var clock = new Clock();
        using var task = new DesktopTaskViewModel("Edit", true, DesktopTaskLockLevel.MainWindow, TaskPresentation.Edit, clock);
        task.Report("Phase 1", .05);
        clock.Milliseconds = elapsed;
        task.Report("Phase 2", .6);
        task.RefreshProgress();
        Assert.Equal(visible, task.IsMainProgressVisible);
        Assert.Equal("Phase 2", task.Detail);
        Assert.Equal(.6, task.Progress);
        task.SealCancellationBeforePublication();
        Assert.False(task.CanRequestCancel);
        task.Complete("Succeeded");
        Assert.False(task.IsProgressVisible);
    }

    [Fact]
    public void SynchronousCancellationContinuationCannotOverwriteATerminalResult()
    {
        using var task = new DesktopTaskViewModel("Read", true, DesktopTaskLockLevel.MainWindow);
        using var callback = task.CancellationToken.Register(() => task.Complete("Cancelled"));
        task.RequestCancel();
        Assert.False(task.IsRunning);
        Assert.False(task.CanRequestCancel);
        Assert.False(task.IsProgressVisible);
        Assert.Equal("Cancelled", task.Status);
    }

    [Fact]
    public void MainLockAndPropertyDialogPresentationHaveDifferentOwners()
    {
        var clock = new Clock();
        using var task = new DesktopTaskViewModel("Apply", true, DesktopTaskLockLevel.MainWindow, TaskPresentation.Properties, clock);
        clock.Milliseconds = 500;
        task.RefreshProgress();
        Assert.True(task.IsProgressVisible);
        Assert.False(task.IsMainProgressVisible);
        using var save = new DesktopTaskViewModel("Save", false, DesktopTaskLockLevel.MainWindow);
        Assert.True(save.IsMainProgressVisible);
        using var compile = new DesktopTaskViewModel("Compile", true, DesktopTaskLockLevel.ProjectEdit);
        Assert.False(compile.IsProgressVisible);
    }

    [Fact]
    public void SlowObservationExposesOnlyTheStatusUntilANonemptyGenerationIsAccepted()
    {
        var clock = new Clock();
        using var task = new DesktopTaskViewModel("Paste", true, DesktopTaskLockLevel.MainWindow, TaskPresentation.ObservePaste, clock);
        clock.Milliseconds = 5000;
        task.RefreshProgress();
        Assert.True(task.IsCheckingMusic);
        Assert.True(task.CanRequestCancel);
        Assert.False(task.IsProgressVisible);
        task.BeginNonemptyPaste();
        Assert.False(task.IsCheckingMusic);
        Assert.True(task.IsProgressVisible);
        using (task.SuspendForConfirmation())
        {
            using (task.SuspendForConfirmation()) task.RefreshProgress();
            Assert.False(task.IsProgressVisible);
        }
        Assert.True(task.IsProgressVisible);
        using (task.SuspendForConfirmation()) task.RequestCancel();
        Assert.False(task.IsProgressVisible);
        Assert.ThrowsAny<OperationCanceledException>(task.SealCancellationBeforePublication);
    }

    [Theory]
    [InlineData("Failed")]
    [InlineData("Succeeded")]
    [InlineData("Cancelled")]
    public void LateCallbacksDoNotResurrectProgressOrReleaseANewerTask(string outcome)
    {
        var clock = new Clock();
        using var task = new DesktopTaskViewModel("Edit", true, DesktopTaskLockLevel.MainWindow, TaskPresentation.Edit, clock);
        using (task.SuspendForConfirmation())
        {
            clock.Milliseconds = 500;
            if (outcome == "Cancelled") task.RequestCancel();
            task.Complete(outcome);
        }
        task.RefreshProgress();
        Assert.False(task.IsProgressVisible);
        Assert.False(task.CanRequestCancel);
    }

    [Fact]
    public async Task DelayDoesNotDeferMutualExclusionOrAllowOldTaskCallbacks()
    {
        await using var session = new DesktopSessionController(ApplicationPreferences.Default);
        var first = session.BeginTask("Read", true, DesktopTaskLockLevel.MainWindow, TaskPresentation.Edit);
        Assert.True(session.IsMainWindowTaskLocked);
        Assert.False(session.CanUseContextMenus);
        Assert.False(first.IsProgressVisible);
        Assert.Throws<InvalidOperationException>(() => session.BeginTask("Again", false));
        session.CompleteTask(first, "Succeeded");
        var second = session.BeginTask("Apply", true, DesktopTaskLockLevel.MainWindow, TaskPresentation.Edit);
        session.ReportTask(first, "stale", 1);
        session.CompleteTask(first, "Failed", "stale");
        first.RefreshProgress();
        Assert.Same(second, session.ActiveForegroundTask);
        Assert.Empty(second.Detail);
        Assert.False(first.IsProgressVisible);
        Assert.False(session.StatusMessageIsError);
        session.CompleteTask(second, "Failed", "Cannot apply");
        Assert.False(session.IsMainWindowTaskLocked);
        Assert.True(session.StatusMessageIsError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MidiOrderFeedbackOnlyForPublishedChanges(bool staged)
    {
        await using var session = new DesktopSessionController(ApplicationPreferences.Default);
        await session.CreateProjectAsync(new NewProjectCreationRequest
            { ProjectName = "Order feedback", PersistenceMode = NewProjectPersistenceMode.CreateUnsaved });
        Assert.False(session.HasEnabledSoundFonts);
        var project = session.Project!;
        session.Execute(CreatePureMidiTrackWithNewRoot("MIDI"));
        session.Execute(CreateMidiSegment(project.PureMidiTracks.Single().Id, 0, 1920));
        var segment = project.PureMidiTracks.Single().Segments.Single();
        // Legacy attack before another key's release: no safe slot for CC64.
        foreach (long tick in new long[] { 192, 768 })
        {
            segment.Notes.Add(new(project) { StartTick = tick, LengthTicks = 48, Key = 61,
                NoteOnVelocity = 100, NoteOnOrder = 1, NoteOffOrder = 3 });
            segment.Notes.Add(new(project) { StartTick = tick - 1, LengthTicks = 1, Key = 62,
                NoteOnVelocity = 100, NoteOnOrder = 0, NoteOffOrder = 2 });
        }
        var workspace = session.OpenSegment(segment.Id);
        var warnings = new List<string>();
        session.MidiPlacementWarning += warnings.Add;
        IProjectEditCommand Draw() => UpsertDirectMidiEventPoints(segment.Id, DirectMidiChannelEventKind.ControlChange,
            64, [new(192, 64, 127), new(768, 64, 0)]);
        using (session.Document!.PrepareEdit(Draw())) { }
        Assert.Empty(warnings);
        Assert.Empty(segment.ChannelEvents);
        if (staged)
        {
            using var edit = session.Document.PrepareEdit(Draw());
            Assert.Empty(warnings);
            session.ExecutePreparedPreservingWorkspaceSelection(edit, workspace);
        }
        else session.Execute(Draw());
        var warning = Assert.Single(warnings);
        Assert.Contains("2 position", warning);
        Assert.Contains("tick 192", warning);
        Assert.Contains("tick 768", warning);
        session.Undo();
        Assert.Single(warnings);
        session.Redo();
        Assert.Equal([warning, warning], warnings);
    }

    [Fact]
    public void ClipboardDistinguishesDenialPartialSuccessAndNoChange()
    {
        var denied = new UnauthorizedAccessException("private storage detail");
        var uncertain = MainWindow.MusicCompletion(new(MusicOutcome.PublicationUncertain, Guid.Empty, denied), false);
        var partial = MainWindow.MusicCompletion(new(MusicOutcome.CopiedNotCut, Guid.Empty, denied), false);
        var refresh = MainWindow.MusicCompletion(new(MusicOutcome.Cut, Guid.Empty, new IOException()), false);
        Assert.True(uncertain.Error && partial.Error && refresh.Error);
        Assert.Contains("not be confirmed", uncertain.Message);
        Assert.Contains("not cut", partial.Message);
        Assert.Contains("permissions", partial.Message);
        Assert.DoesNotContain(denied.Message, partial.Message);
        Assert.Contains("Cut succeeded", refresh.Message);
        Assert.False(MainWindow.MusicCompletion(new(MusicOutcome.Copied, Guid.Empty), false).Error);
        Assert.False(MainWindow.MusicCompletion(null, false).Error);
        Assert.False(MainWindow.MusicCompletion(null, true).Error);
    }
}
