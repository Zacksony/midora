using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Xunit;

namespace Midora.Desktop.Tests;

public sealed partial class WpfInteractionRegressionTests
{
    private static DragEventArgs OfferEvent(IDataObject data, UIElement target, RoutedEvent action,
        DragDropEffects allowed = DragDropEffects.Copy | DragDropEffects.Move) =>
        TimelineObjectListIntegrationTests.CreateDragEvent(data, target, default, action, allowed);

    [Theory]
    [InlineData(@"D:\乐谱 项目\A.midora", false)]
    [InlineData(@"D:\乐谱 项目\B.ZIP", false)]
    [InlineData(@"D:\乐谱 项目\C.Mid", true)]
    [InlineData(@"D:\乐谱 项目\D.MIDI", true)]
    [InlineData(@"D:\乐谱 项目\E.mid.txt", null)]
    public void FileDropPreviewTakesPrecedenceOverTextAndChildHandlers(string path, bool? midi) => RunOnSta(() =>
    {
        var root = new Grid { AllowDrop = true };
        var caption = new StackPanel();
        var captionLabel = new TextBlock { Text = "Close" };
        caption.Children.Add(captionLabel);
        var menu = new Menu();
        var editor = new TextBox { Text = "Unsaved text" };
        var list = new ListBox { AllowDrop = true };
        var surface = new Border();
        foreach (var element in new UIElement[] { caption, menu, editor, list, surface })
            root.Children.Add(element);
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, path);
        data.SetData(DataFormats.FileDrop, new[] { path }, false);
        var gesture = new FileDropGesture();
        FileDropFeedback feedback = default;
        bool available = true;
        int transferred = 0;
        void Route(object sender, DragEventArgs e)
        {
            var hit = (DependencyObject)e.OriginalSource;
            feedback = gesture.Route(e, MainWindow.IsFileDropArea(hit, caption), available, true);
            if (e.RoutedEvent == DragDrop.PreviewDropEvent && feedback.File is not null) transferred++;
        }
        root.PreviewDragEnter += Route;
        root.PreviewDragOver += Route;
        root.PreviewDrop += Route;
        int leaked = 0;
        list.PreviewDrop += (_, _) => leaked++;
        editor.PreviewDrop += (_, _) => leaked++;
        surface.PreviewDrop += (_, _) => leaked++;
        var focus = Keyboard.FocusedElement;
        void Send(UIElement hit, RoutedEvent action, bool accept)
        {
            Assert.True(hit.AllowDrop);
            var e = OfferEvent(data, hit, action);
            hit.RaiseEvent(e);
            Assert.True(e.Handled);
            Assert.Equal(accept ? DragDropEffects.Copy : DragDropEffects.None, e.Effects);
            Assert.False(string.IsNullOrWhiteSpace(feedback.Message));
        }

        Send(surface, DragDrop.PreviewDragEnterEvent, midi.HasValue);
        Send(captionLabel, DragDrop.PreviewDragOverEvent, false);
        Send(menu, DragDrop.PreviewDragOverEvent, false);
        Send(list, DragDrop.PreviewDragEnterEvent, midi.HasValue);
        available = false;
        Send(list, DragDrop.PreviewDropEvent, false);
        Assert.Equal(0, transferred);
        available = true;
        Send(editor, DragDrop.PreviewDragEnterEvent, midi.HasValue);
        Send(editor, DragDrop.PreviewDropEvent, midi.HasValue);
        if (midi is { } isMidi)
        {
            Assert.Equal(FileOpenSource.Drop, feedback.File!.Source);
            Assert.Equal(path, feedback.File.FullPath);
            Assert.Equal(isMidi ? FileOpenKind.Midi : FileOpenKind.Project, feedback.File.Kind);
            Assert.Contains("Replaces", feedback.Message);
            Assert.Equal(1, transferred);
        }
        else Assert.Equal(0, transferred);
        Assert.Equal("Unsaved text", editor.Text);
        Assert.Same(focus, Keyboard.FocusedElement);
        Assert.Equal(0, leaked);
    });

    [Fact]
    public void FileDropLeavesInternalFormatsAndPlainTextOnTheChildRoute() => RunOnSta(() =>
    {
        var root = new Grid { AllowDrop = true };
        var child = new Border { AllowDrop = true };
        root.Children.Add(child);
        var gesture = new FileDropGesture();
        root.PreviewDrop += (_, e) => Assert.False(gesture.Route(e, true, false, true).Handled);
        int handled = 0;
        child.PreviewDrop += (_, e) => { handled++; e.Handled = true; };
        foreach (string format in new[] { "Midora.LaneTab", "Midora.WorkspaceTab", "Midora.ProjectTreeNode",
                     "Midora.EventInstrumentId", DataFormats.Text, DataFormats.UnicodeText, DataFormats.Html })
        {
            var data = new DataObject(format, @"D:\text.midora");
            var args = OfferEvent(data, child, DragDrop.PreviewDropEvent);
            args.Effects = DragDropEffects.Move;
            child.RaiseEvent(args);
            Assert.Equal(DragDropEffects.Move, args.Effects);
        }
        Assert.Equal(7, handled);
    });

    [Fact]
    public void FileDropRoutesOnlySingleAbsoluteFilesAndCopySources() => RunOnSta(() =>
    {
        var hit = new Border();
        var gesture = new FileDropGesture();
        foreach (string[] paths in new string[][]
                 {
                     [], [""], [@"D:\A.mid", @"D:\A.mid"], [@"D:\A.mid", @"D:\folder"],
                     ["relative.mid"], ["file:///D:/A.mid"], [@"D:\A.txt:X.mid"], [@"D:\A.zip.bak"]
                 })
        {
            var data = new DataObject(DataFormats.FileDrop, paths);
            var feedback = gesture.Route(OfferEvent(data, hit, DragDrop.PreviewDropEvent), true, true, false);
            Assert.True(feedback.Handled);
            Assert.Null(feedback.File);
        }
        var single = new DataObject(DataFormats.FileDrop, new[] { @"D:\A.mid" });
        foreach (var effect in new[] { DragDropEffects.Move, DragDropEffects.Link, DragDropEffects.None })
        {
            var args = OfferEvent(single, hit, DragDrop.PreviewDropEvent, effect);
            Assert.Null(gesture.Route(args, true, true, false).File);
            Assert.True(args.Handled);
            Assert.Equal(DragDropEffects.None, args.Effects);
        }
    });

    private sealed class MutableFileData : IDataObject
    {
        internal int Reads;
        internal int Queries;
        internal bool Advertise = true;
        internal bool Fail;
        internal string[] Paths = [@"D:\before.mid"];

        public bool GetDataPresent(string format, bool autoConvert)
        {
            ++Queries;
            return !autoConvert && format == DataFormats.FileDrop && Advertise;
        }

        public object GetData(string format, bool autoConvert)
        {
            ++Reads;
            if (Fail || autoConvert || format != DataFormats.FileDrop) throw new InvalidOperationException();
            return Paths;
        }

        public object GetData(string format) => throw new NotSupportedException();
        public object GetData(Type format) => throw new NotSupportedException();
        public bool GetDataPresent(string format) => throw new NotSupportedException();
        public bool GetDataPresent(Type format) => throw new NotSupportedException();
        public string[] GetFormats() => throw new NotSupportedException();
        public string[] GetFormats(bool autoConvert) => throw new NotSupportedException();
        public void SetData(object data) => throw new NotSupportedException();
        public void SetData(string format, object data) => throw new NotSupportedException();
        public void SetData(Type format, object data) => throw new NotSupportedException();
        public void SetData(string format, object data, bool autoConvert) => throw new NotSupportedException();
    }

    [Fact]
    public void FileDropHoverCachesOnlyTheValueAndChecksLiveConditions() => RunOnSta(() =>
    {
        var a = new FileDropGesture();
        var b = new FileDropGesture();
        var source = new MutableFileData();
        var target = new Border();
        var hover = OfferEvent(source, target, DragDrop.PreviewDragOverEvent);
        var first = a.Route(OfferEvent(source, target, DragDrop.PreviewDragEnterEvent), true, true, false);
        Assert.NotNull(first.File);
        Assert.DoesNotContain("Replaces", first.Message);
        long MeasureHover()
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10_000; i++) a.Route(hover, true, true, false);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        _ = MeasureHover(); // Warm up WPF routed-event tracing and tiered JIT.
        Assert.Equal(0L, MeasureHover());
        Assert.Null(a.Route(hover, false, true, false).File);
        Assert.Null(a.Route(hover, true, false, false).File);
        Assert.Same(first.File, a.Route(hover, true, true, false).File);
        Assert.Equal(1, source.Queries);
        Assert.Equal(1, source.Reads);
        Assert.True(a.Leave());
        Assert.False(a.Leave());
        b.Route(OfferEvent(source, target, DragDrop.PreviewDragEnterEvent), true, true, false);
        var drop = b.Route(OfferEvent(source, target, DragDrop.PreviewDropEvent), true, true, false);
        Assert.Equal(first.File, drop.File);
        source.Paths[0] = @"D:\other.mid";
        Assert.Equal(@"D:\before.mid", drop.File!.FullPath);
        Assert.False(b.Leave());
        Assert.Equal(3, source.Reads);
    });

    [Fact]
    public void FileDropCannotSwitchFilesOrLeakToEditorsWhenTheSourceChanges() => RunOnSta(() =>
    {
        var target = new TextBox();
        var gesture = new FileDropGesture();
        foreach (var change in new Action<MutableFileData>[]
                 {
                     d => d.Paths[0] = @"D:\after.mid",
                     d => d.Paths = [@"D:\before.mid", @"D:\after.mid"],
                     d => d.Fail = true, d => d.Advertise = false
                 })
        {
            var source = new MutableFileData();
            var enter = OfferEvent(source, target, DragDrop.PreviewDragEnterEvent);
            Assert.NotNull(gesture.Route(enter, true, true, false).File);
            change(source);
            var result = gesture.Route(OfferEvent(source, target, DragDrop.PreviewDropEvent), true, true, false);
            Assert.True(result.Handled);
            Assert.Null(result.File);
            Assert.False(gesture.Leave());
        }
    });

    [Fact]
    public void FileDropReservesWindowBeforeReturningAndNeverQueuesOrReplays() => RunOnSta(() =>
    {
        // This STA has no window. Install the same dispatcher context as a WPF drop callback.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var gesture = new FileDropGesture();
        var workflow = new FileOpenWorkflow();
        int switches = 0;
        int commits = 0;
        Task<FileOpenOutcome> Drop() => workflow.RunAsync(() => FileOpenRequest.FromDrop(@"D:\example.mid"),
            async _ => await gesture.ResumeAfterDropAsync() ? null : FileOpenOutcome.Cancelled,
            _ => { switches++; return Task.FromResult(true); },
            _ => { commits++; return Task.FromResult(FileOpenOutcome.Opened); });

        var first = Drop();
        Assert.True(workflow.InProgress);
        Assert.False(first.IsCompleted);
        Assert.Equal(FileOpenOutcome.Busy, Drop().GetAwaiter().GetResult());
        gesture.Invalidate();
        DrainDispatcher();
        Assert.True(first.IsCompleted);
        Assert.Equal(FileOpenOutcome.Cancelled, first.GetAwaiter().GetResult());
        Assert.Equal(0, switches);
        Assert.Equal(0, commits);
        Assert.False(workflow.InProgress);
        var next = Drop();
        gesture.Leave();
        Assert.Equal(0, commits);
        DrainDispatcher();
        Assert.True(next.IsCompleted);
        Assert.Equal(FileOpenOutcome.Opened, next.GetAwaiter().GetResult());
        Assert.Equal(1, switches);
        Assert.Equal(1, commits);
        Assert.False(workflow.InProgress);
    });
}
