using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Midora.Desktop;

public partial class MainWindow
{
    private readonly FileDropGesture _fileDrag = new();

    internal static bool IsFileDropArea(DependencyObject? hit, DependencyObject captionButtons)
    {
        for (var current = hit; current is not null; current = GetUiParent(current))
            if (current is Menu or MenuItem or System.Windows.Controls.ContextMenu || ReferenceEquals(current, captionButtons))
                return false;
        return true;
    }

    private FileDropFeedback RouteDrop(DragEventArgs e) =>
        _fileDrag.Route(e, IsFileDropArea(e.OriginalSource as DependencyObject, CaptionButtons),
            CanReceiveWindowRequest() && _session.CanReceiveFileDrop, _session.HasProject);

    private void OnFileDrag(object sender, DragEventArgs e)
    {
        var feedback = RouteDrop(e);
        if (!feedback.Handled)
        {
            if (FileDropHint.Visibility == Visibility.Visible) FileDropHint.Visibility = Visibility.Collapsed;
            return;
        }
        if (FileDropHintText.Text == feedback.Message && FileDropHint.Visibility == Visibility.Visible) return;
        FileDropHintText.Text = feedback.Message;
        FileDropHint.SetResourceReference(Border.BorderBrushProperty,
            feedback.File is null ? "Brush.Red.Hover" : "Brush.Success");
        FileDropHint.Visibility = Visibility.Visible;
    }

    private void OnFileDragLeave(object sender, DragEventArgs e)
    {
        if (_fileDrag.Leave()) e.Handled = true;
        FileDropHint.Visibility = Visibility.Collapsed;
    }

    private void OnFileDrop(object sender, DragEventArgs e)
    {
        FileDropHint.Visibility = Visibility.Collapsed;
        var feedback = RouteDrop(e);
        if (!feedback.Handled) return;
        if (feedback.File is not { } file)
        {
            // Do not enter a nested modal dispatcher inside the native drop callback.
            string reason = feedback.Message ?? "Drop one supported project or MIDI file at a time.";
            Dispatcher.InvokeAsync(() => ShowError("Open File", reason));
            return;
        }

        // RunAsync claims the window synchronously. Only the frozen file request,
        // never e or its data object, crosses the dispatcher boundary.
        _ = RequestFileOpenAsync(() => file);
    }

    private void InvalidateFileDrop()
    {
        _fileDrag.Invalidate();
        FileDropHint.Visibility = Visibility.Collapsed;
    }

    private async Task<bool> FinishDropAsync()
    {
        var previous = _session.Persistence;
        if (!await _fileDrag.ResumeAfterDropAsync() || !WindowAvailableForFileOpen()
            || !ReferenceEquals(previous, _session.Persistence) || !_session.CanReceiveFileDrop)
            return false;
        if (CommitFileDropEditor()) return true;
        ShowError("Open File", "The pending field could not be committed. Check its value and drop the file again.");
        return false;
    }

    // A task lock disables the editor and its CanEditProject guard. Commit through
    // the existing loss-of-focus handlers first, while edits are still permitted.
    private bool _endingDropEdit;
    private bool _dropEditRejected;

    private bool CommitFileDropEditor()
    {
        if (!_session.CanEditProject) return true;
        var editor = Keyboard.FocusedElement as DependencyObject;
        if (editor is null || !IsInputMethodTextTarget(editor) || Window.GetWindow(editor) != this)
            return true;

        _endingDropEdit = true;
        _dropEditRejected = false;
        try
        {
            Keyboard.ClearFocus();
            return !_dropEditRejected && !ReferenceEquals(Keyboard.FocusedElement, editor);
        }
        finally { _endingDropEdit = false; }
    }
}
