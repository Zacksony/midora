using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Midora.Application;
using Midora.Desktop;
using Midora.Desktop.Presentation.Controls;
using Midora.Domain;
using Midora.Persistence;
using Midora.Testing;
using static Midora.Application.ProjectDomainEditCommands;

namespace Midora.WindowProbe;

internal static partial class Verification
{
    internal static async Task<int> TrackAsync()
    {
        InteractiveDesktop.Require();
        string parent = Path.Combine(AppContext.BaseDirectory, ".tmp");
        string root = Directory.CreateDirectory(Path.Combine(parent, $"Track-{Guid.NewGuid():N}")).FullName;
        try
        {
            DeployTestRoot(root, null);
            var paths = new[] { Path.Combine(root, "A.midora"), Path.Combine(root, "B.midora") };
            var packages = new MidoraProjectPackageV1("1.0.0");
            for (int i = 0; i < paths.Length; i++)
            {
                using var project = new MidoraProject(i == 0 ? 480 : 960);
                void Apply(IProjectEditCommand edit) => edit.Prepare(project).Apply(project);
                Apply(CreatePureMidiTrackWithNewRoot("Target"));
                var track = project.PureMidiTracks.Single();
                Apply(CreateMidiSegment(track.Id, 0, 960));
                Apply(CreateDirectMidiNote(track.Segments.Single().Id, 12, 120, 64, 80));
                if (i == 0) Apply(CreateMidiSegment(track.Id, 1200, 480));
                Apply(CreatePureMidiTrackWithNewRoot("Other"));
                await packages.SaveCopyAsync(project, paths[i]);
            }
            using var a = new Peer(root, paths[0]);
            using var b = new Peer(root, paths[1], appHost: true);
            await Task.WhenAll(a.Expect("OPEN"), b.Expect("OPEN"));
            await b.Send("strip-target");
            await a.Send("strip-source");
            await b.Send("strip-paste");
            await a.Send("state", "2:False:Normal");
            await a.Close();
            await b.Send("strip-history");
            await b.Close();
            using var reopened = new Peer(root, paths[1], appHost: true);
            await reopened.Expect("OPEN");
            await reopened.Send("strip-reopen");
            await reopened.Close();
            Console.WriteLine("PASS TRACK: two WPF processes, strip context menu -> Edit / off-grid Paste Here, " +
                "480 -> 960, keep ticks, isolated history, split here + at cursor, clean Save and fresh process restoration");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            if (Path.GetDirectoryName(root) == Path.TrimEndingDirectorySeparator(parent)
                && (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0)
                Directory.Delete(root, recursive: true);
        }
    }
}

internal static partial class Participant
{
    private static async Task StripAsync(MainWindow window, DesktopSessionController session, string command)
    {
        InteractiveDesktop.Require();
        static IEnumerable<T> Visuals<T>(DependencyObject parent) where T : FrameworkElement
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T control && control.IsVisible) yield return control;
                foreach (var desc in Visuals<T>(child)) yield return desc;
            }
        }
        async Task Until(Func<bool> done, string where)
        {
            var timer = Stopwatch.StartNew();
            while (!done())
            {
                if (timer.Elapsed > TimeSpan.FromSeconds(8))
                    throw new TimeoutException($"TRACK {where}: {session.StatusMessage} ({session.Notice})");
                await Task.Delay(20);
            }
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }

        var track = session.Project!.PureMidiTracks[0];
        var page = command == "strip-reopen"
            ? session.ActiveWorkspace as TimelineWorkspaceViewModel ?? throw new IOException("Did not restore an editor.")
            : session.OpenSegment(track.Segments[0].Id);
        if (command != "strip-reopen") page.Strip.Expanded = true;
        await Until(() => Visuals<TimelineSurface>(window).Any(t => t.Name == "SegmentStripTimeline"
            && ReferenceEquals(t.DataContext, page) && t.Snapshot != null), "bind");
        var surface = Visuals<TimelineSurface>(window).Single(t => t.Name == "SegmentStripTimeline");
        void Locate() => Visuals<Button>(window).Single(b => b.Name == "LocateStrip")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Check(bool keepTicks, long first = 4301)
        {
            var segments = session.Project!.PureMidiTracks[0].Segments;
            long scale = keepTicks ? 1 : 2;
            if (segments.Count != 3 || segments[1].ProjectStartTick != first ||
                segments[2].ProjectStartTick != first + scale * 1200 ||
                segments[1].Notes.Single().StartTick != 12 * scale ||
                !page.Strip.Selection.IdSet.SetEquals(segments.Skip(1).Select(s => s.Id)) ||
                session.Project.PureMidiTracks[1].Segments.Count != 0 || page.Selection.Ids.Count != 0 ||
                !ReferenceEquals(session.ActiveWorkspace, page))
                throw new InvalidOperationException($"Bad paste projection: {session.StatusMessage}");
        }

        async Task<MenuItem> RightClickAt(long tick, string caption)
        {
            Locate();
            page.EditorSettings.SnapEnabled = true;
            page.Strip.StartTick = 0;
            page.Strip.TickSpan = 8192;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            // Exercise delayed menu and off-grid coordinates without injecting desktop input.
            var method = typeof(TimelineSurface).GetMethod("PrepareDelayedContextMenuQuery",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? throw new MissingMethodException("PrepareDelayedContextMenuQuery");
            method.Invoke(surface, [new Point(surface.ActualWidth * ((tick + .5) / 8192), 36),
                System.Windows.Input.ModifierKeys.None, true, false]);
            var menu = surface.ContextMenu!;
            MenuItem? Here() => menu.Items.OfType<MenuItem>().SingleOrDefault(i => i.Header as string == caption);
            await Until(() => menu.IsOpen && Here()?.IsEnabled == true, caption);
            var item = Here()!;
            menu.IsOpen = false;
            return item;
        }

        async Task PasteHere()
        {
            var paste = await RightClickAt(5117, "Paste Here");
            paste.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, paste));
            await Until(() => !session.IsForegroundTaskRunning && session.Project!.PureMidiTracks[0].Segments.Count == 3,
                "off-grid paste");
            Check(false, 5117);
        }

        async Task Paste(bool keep)
        {
            Locate();
            window.EditMenu.IsSubmenuOpen = true;
            await Until(() => window.EditPaste.IsEnabled, "Edit Paste");
            var paste = keep
                ? window.EditMenu.Items.OfType<MenuItem>().Single(i => i.Name == "MusicKeepTicks")
                : window.EditPaste;
            if (paste.Visibility != Visibility.Visible || !paste.IsEnabled) throw new IOException("Missing TPQN choice.");
            window.EditMenu.IsSubmenuOpen = false;
            paste.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, paste));
            await Until(() => !session.IsForegroundTaskRunning && session.Project!.PureMidiTracks[0].Segments.Count == 3,
                keep ? "keep ticks" : "preserve beats");
            Check(keep);
        }

        switch (command)
        {
            case "strip-source":
                Locate();
                var menu = surface.ContextMenu!;
                menu.PlacementTarget = surface;
                menu.IsOpen = true;
                var select = menu.Items.OfType<MenuItem>().Single(i => i.Header is "Select All");
                menu.IsOpen = false;
                select.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, select));
                if (page.Strip.Selection.Ids.Count != 2) throw new IOException("Upper selection missing.");
                menu.IsOpen = true;
                var copy = menu.Items.OfType<MenuItem>().Single(i => i.Header is "Copy");
                if (!copy.IsEnabled) throw new IOException("Copy disabled.");
                menu.IsOpen = false;
                copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, copy));
                await Until(() => !session.IsForegroundTaskRunning &&
                    session.StatusMessage == "Copied to the music clipboard.", "copy");
                break;
            case "strip-target":
                page.Strip.EditCursorTick = 4301;
                Locate();
                break;
            case "strip-paste":
                await PasteHere();
                session.Undo();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await Paste(false);
                session.Undo();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await Paste(true);
                break;
            case "strip-history":
                session.Undo();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                session.Redo();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(true);
                // Both pasted siblings are selected, but the segment under
                // the pointer is not. Right-down must replace that selection
                // without invalidating the delayed menu or moving the blue line.
                page.EditorSettings.OperationSubdivision = new(1, 16, "1/16");
                page.Strip.EditCursorTick = 5607;
                var original = track.Segments[0].Id;
                var here = await RightClickAt(511, "Split Here");
                if (page.Strip.Selection.Ids.Count != 1 || page.Strip.Selection.Primary != original ||
                    page.Strip.EditCursorTick != 5607 || page.EditorSettings.SnapAbsolute(511) != 480)
                    throw new IOException("Right-click modified the wrong selection, grid or cursor.");
                here.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, here));
                await Until(() => !session.IsForegroundTaskRunning && track.Segments.Count == 4, "split here");
                var right = track.Segments.Single(s => s.ProjectStartTick == 480);
                if (right.LengthTicks != 480 || page.ObjectId != original || page.Strip.Selection.Ids.Count != 1 ||
                    page.Strip.Selection.Primary != right.Id || !ReferenceEquals(session.ActiveWorkspace, page))
                    throw new IOException("Split Here did not retain the original page and select the new right segment.");
                session.Undo();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (track.Segments.Count != 3 || page.Strip.Selection.Ids.Count != 1 ||
                    page.Strip.Selection.Primary != original || page.Strip.EditCursorTick != 5607)
                    throw new IOException("Undo must restore the selection made by right-click, not the pasted siblings.");

                var split = await RightClickAt(5401, "Split at Edit Cursor · [5501, 5981) · Tick 5607");
                split.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, split));
                await Until(() => !session.IsForegroundTaskRunning && track.Segments.Count == 4, "cursor split");
                if (track.Segments[3].ProjectStartTick != 5607 || page.Strip.Selection.Ids.Count != 1 ||
                    page.Strip.Selection.Primary != track.Segments[3].Id || !ReferenceEquals(session.ActiveWorkspace, page))
                    throw new IOException("Split selected the wrong segment.");
                session.Undo();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                session.Undo();
                if (session.Document!.IsModified) throw new IOException("Undo did not restore the original project.");
                page.TracksWidth = 313;
                page.Strip.RowHeight = new(152 + page.Strip.RowHeight.Value - page.Strip.View!.Height);
                page.Strip.StartTick = 120;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await session.SaveProjectAsync();
                break;
            case "strip-reopen":
                if (!page.IsSegment || page.ObjectId != track.Segments.Single().Id ||
                    page.Strip.View != new SegmentStripView(true, 152, 120, 8192, 5607) ||
                    page.TracksWidth != 313 || page.Strip.Selection.Ids.Count != 0 ||
                    session.Document!.History.Count != 0 || session.Document.IsModified)
                    throw new IOException($"Wrong restored view: {page.Strip.View}, width: {page.TracksWidth}.");
                break;
        }
    }
}
