using System.Windows;
using System.Windows.Threading;

namespace Midora.Desktop;

// A native file offer wins over any accompanying text. Never request converted data:
// plain text and the application's own drag formats must stay on the original route.
internal readonly record struct FileDropOffer(FileOpenRequest? File, string? Error)
{
    internal bool IsFileDrop => File is not null || Error is not null;

    internal static FileDropOffer Read(IDataObject data)
    {
        try
        {
            if (!data.GetDataPresent(DataFormats.FileDrop, autoConvert: false)) return default;
            if (data.GetData(DataFormats.FileDrop, autoConvert: false) is not string[] paths ||
                paths.Length == 0 || string.IsNullOrWhiteSpace(paths[0]))
                return new(null, "Drop a file from a folder.");
            if (paths.Length != 1)
                return new(null, "Drop one file at a time.");
            return new(FileOpenRequest.FromDrop(paths[0]), null);
        }
        catch (ArgumentException ex)
        {
            return new(null, ex.Message);
        }
        catch (Exception)
        {
            // Data may come from another process. A failed transfer must not become a text drop.
            return new(null, "Midora could not read the dragged file list.");
        }
    }

    internal FileDropFeedback Evaluate(DragDropEffects allowed, bool clientArea, bool available, bool hasProject)
    {
        if (!IsFileDrop) return default;
        if (!available) return new(null, "This window is busy. Try again later.");
        if (!clientArea) return new(null, "Drop the file in the workspace, outside the menu and window controls.");
        if ((allowed & DragDropEffects.Copy) == 0)
            return new(null, "The source must allow copying. Midora will not move or link files.");
        if (File is null) return new(null, Error);
        return new(File, File.Kind == FileOpenKind.Midi
            ? hasProject ? "Import MIDI as a new project · Replaces the project in this window"
                         : "Import MIDI as a new project"
            : hasProject ? "Open project in this window · Replaces the current project unless already open"
                         : "Open project or switch to its window");
    }
}

internal readonly record struct FileDropFeedback(FileOpenRequest? File, string? Message)
{
    internal bool Handled => Message is not null;
    internal DragDropEffects Effect => File is null ? DragDropEffects.None : DragDropEffects.Copy;
}

// WPF sends another Enter when the hit-tested child changes. Cache only the
// immutable offer, not DragEventArgs, the OLE IDataObject or its path array.
internal sealed class FileDropGesture
{
    private FileDropOffer? _hover;
    private long _epoch;

    internal FileDropFeedback Route(DragEventArgs e, bool clientArea, bool available, bool hasProject)
    {
        var offer = e.RoutedEvent == DragDrop.PreviewDropEvent
            ? Release(e.Data)
            : Hover(e.Data, e.RoutedEvent == DragDrop.PreviewDragEnterEvent);
        var feedback = offer.Evaluate(e.AllowedEffects, clientArea, available, hasProject);
        if (feedback.Handled)
        {
            e.Handled = true;
            e.Effects = feedback.Effect;
        }
        return feedback;
    }

    internal void Invalidate()
    {
        ++_epoch;
        Leave();
    }

    // Leave can follow an accepted drop; only a window/session barrier revokes it.
    internal async Task<bool> ResumeAfterDropAsync()
    {
        long epoch = _epoch;
        await Dispatcher.Yield(DispatcherPriority.Normal);
        return epoch == _epoch;
    }

    private FileDropOffer Hover(IDataObject data, bool entering)
    {
        if (entering || _hover is null) _hover = FileDropOffer.Read(data);
        return _hover.Value;
    }

    internal bool Leave()
    {
        bool handled = _hover?.IsFileDrop == true;
        _hover = null;
        return handled;
    }

    private FileDropOffer Release(IDataObject data)
    {
        var previous = _hover;
        _hover = null;
        var current = FileDropOffer.Read(data);
        // A changed or withdrawn native offer must not silently replace a different
        // project, or fall through to a child TextBox with the source path.
        if (previous is { IsFileDrop: true } && current != previous && current.Error is null)
            return new(null, "The file list changed. Drop the file again.");
        return current;
    }
}
