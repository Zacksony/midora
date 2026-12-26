using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Desktop;

internal enum EditorArea
{
    None, Browser, Headers, Arrangement, Piano, Velocity, Events, InstrumentChanges,
    Objects, Structure, Tempo, Meta, ConductorList, AllTracks, SegmentTracks, SegmentStrip
}

// Non-editor chrome (including a ScrollBar that is a sibling of its surface)
// explicitly names its default editor in the same template namescope.
internal static class CommandAnchor
{
    public static readonly DependencyProperty EditorProperty = DependencyProperty.RegisterAttached(
        "Editor", typeof(FrameworkElement), typeof(CommandAnchor));
    public static FrameworkElement? GetEditor(DependencyObject target) => (FrameworkElement?)target.GetValue(EditorProperty);
    public static void SetEditor(DependencyObject target, FrameworkElement? value) => target.SetValue(EditorProperty, value);

    internal static EditorArea Resolve(EditorArea primary, EditorArea previous, bool horizontal, bool vertical)
    {
        if (vertical && primary == EditorArea.Arrangement && previous == EditorArea.Headers)
            return EditorArea.Headers;
        if (horizontal && (primary == EditorArea.Piano &&
                previous is EditorArea.Velocity or EditorArea.Events or EditorArea.InstrumentChanges
            || primary == EditorArea.Tempo && previous == EditorArea.Meta))
            return previous;
        return primary;
    }
}

internal readonly record struct CommandRegion(EditorArea Area, Kind? Structure = null)
{
    public static CommandRegion Identify(FrameworkElement element, bool headers = false)
    {
        if (element.DataContext is AllTracksWorkspaceViewModel) return new(EditorArea.AllTracks);
        return element switch
        {
            SegmentTrackHeaders => new(EditorArea.SegmentTracks),
            TimelineSurface { SurfaceMode: TimelineSurfaceMode.SegmentStrip } => new(EditorArea.SegmentStrip),
            TimelineSurface { SurfaceMode: TimelineSurfaceMode.Arrangement } =>
                new(headers ? EditorArea.Headers : EditorArea.Arrangement),
            TimelineSurface { Tag: "ConductorTempo" } => new(EditorArea.Tempo),
            TimelineSurface { SurfaceMode: TimelineSurfaceMode.Conductor } => new(EditorArea.Meta),
            TimelineSurface { SurfaceMode: TimelineSurfaceMode.PianoRoll } => new(EditorArea.Piano),
            TimelineSurface { SurfaceMode: TimelineSurfaceMode.Velocity } => new(EditorArea.Velocity),
            TimelineSurface { SurfaceMode: TimelineSurfaceMode.EventLanes } => new(EditorArea.Events),
            InstrumentChangeLane => new(EditorArea.InstrumentChanges),
            TimelineObjectListPane => new(EditorArea.Objects),
            ConductorEventList => new(EditorArea.ConductorList),
            ListBox { DataContext: TimelineWorkspaceViewModel { IsArrangement: true } a } list
                when ReferenceEquals(list.ItemsSource, a.EventInstrumentBrowser) => new(EditorArea.Browser),
            ListBox { DataContext: LibraryWorkspaceViewModel } => new(EditorArea.Browser),
            ListBox { DataContext: InstrumentWorkspaceViewModel instrument } list
                when StructureKind(list, instrument) is { } kind => new(EditorArea.Structure, kind),
            _ => default
        };
    }

    public static Kind? StructureKind(ListBox list, InstrumentWorkspaceViewModel instrument) =>
        list.ItemsSource switch
        {
            var s when ReferenceEquals(s, instrument.SubVoices) => Kind.SubVoice,
            var s when ReferenceEquals(s, instrument.Parameters) => Kind.LogicalParameterDefinition,
            var s when ReferenceEquals(s, instrument.ParameterMappings) => Kind.LogicalParameterMapping,
            var s when ReferenceEquals(s, instrument.MappingChains) => Kind.MappingChain,
            var s when ReferenceEquals(s, instrument.MappingSteps) => Kind.MappingStep,
            var s when ReferenceEquals(s, instrument.Envelopes) => Kind.EnvelopePreset,
            var s when ReferenceEquals(s, instrument.MappingFunctions) => Kind.MappingFunction,
            _ => null
        };
}

// This is a single overlay, never a border in the editor's layout or raster layers.
internal sealed class CommandRegionOutline(FrameworkElement target, EditorArea area) : Adorner(target)
{
    private const double ArmLength = 12;
    private const double StrokePixels = 2;

    internal static Rect Bounds(Size size, EditorArea area, double header)
    {
        double split = Math.Clamp(header, 0, size.Width);
        return area switch
        {
            EditorArea.Headers => new(0, 0, split, size.Height),
            EditorArea.Arrangement => new(split, 0, size.Width - split, size.Height),
            _ => new(size)
        };
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var surface = AdornedElement as TimelineSurface;
        double split = surface?.LaneHeaderWidth ?? 0;
        if (area == EditorArea.Headers && surface != null) split -= surface.HeaderSeparatorWidth;
        var size = AdornedElement.RenderSize;
        if (area == EditorArea.Arrangement && surface != null) size.Height = surface.TimelineBodyBottom;
        var rect = Bounds(size, area, split);
        DrawCorners(drawingContext, rect, VisualTreeHelper.GetDpi(this));
    }

    internal void DrawCorners(DrawingContext drawingContext, Rect region, DpiScale dpi)
    {
        double strokeX = StrokePixels / dpi.DpiScaleX, strokeY = StrokePixels / dpi.DpiScaleY;
        // Leave the middle third clear even when a panel is very narrow.
        double armX = Math.Min(ArmLength, region.Width / 3), armY = Math.Min(ArmLength, region.Height / 3);
        if (armX <= strokeX || armY <= strokeY) return;

        var brush = target.TryFindResource("Brush.Red") as Brush ?? Brushes.Red;
        DrawPair(region.Top, region.Top + strokeY);
        DrawPair(region.Bottom - strokeY, region.Bottom - armY);

        void DrawPair(double horizontalTop, double verticalTop)
        {
            drawingContext.DrawRectangle(brush, null, new Rect(region.Left, horizontalTop, armX, strokeY));
            drawingContext.DrawRectangle(brush, null, new Rect(region.Right - armX, horizontalTop, armX, strokeY));
            drawingContext.DrawRectangle(brush, null, new Rect(region.Left, verticalTop, strokeX, armY - strokeY));
            drawingContext.DrawRectangle(brush, null, new Rect(region.Right - strokeX, verticalTop, strokeX, armY - strokeY));
        }
    }
}

public partial class MainWindow
{
    private sealed class RegionHint { internal CommandRegion Region; }

    private readonly ConditionalWeakTable<WorkspaceViewModel, RegionHint> _regionHints = new();
    private WeakReference<FrameworkElement>? _regionElement;
    private CommandRegion _region;
    private CommandRegionOutline? _regionOutline;
    private long _regionVersion;
    private long _inputVersion;
    private (long Version, long Input)? _pendingRecovery;
    private (long Version, long Input, MouseButton Button)? _chromeInput;
    internal long InputVersion => _inputVersion;

    internal void ActivateCommandLane(FrameworkElement target, long input)
    {
        if (InputVersion != input || !IsActive || !target.IsVisible || _session.IsMainWindowTaskLocked ||
            !ReferenceEquals(target.DataContext, _session.ActiveWorkspace)) return;
        EnterRegion(target);
        FocusCommandElement(target);
    }

    private FrameworkElement? CommandElement =>
        _regionElement?.TryGetTarget(out var element) == true
        && element.DataContext is WorkspaceViewModel { IsDisposed: false, IsPresentationSuspended: false } workspace
        && ReferenceEquals(workspace, _session.ActiveWorkspace)
        && (!IsLoaded || element.IsVisible)
            ? element : null;

    private EditorArea ActiveArea => CommandElement is null ? EditorArea.None : _region.Area;
    private TimelineSurface? CommandSurface => CommandElement as TimelineSurface;

    private void OnModalStateChanged(object? sender, EventArgs e)
    {
        _windowTips.Cancel();
        InvalidateFileDrop();
        UpdateOutline();
    }

    // Changing the split doesn't change the size of the adorned TimelineSurface.
    private void OnArrangementHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && ActiveArea is EditorArea.Headers or EditorArea.Arrangement)
            _regionOutline?.InvalidateVisual();
    }

    private void UpdateOutline()
    {
        if (_regionOutline is not null)
            _regionOutline.Opacity = _session.IsMainWindowTaskLocked || !IsEnabled || ComponentDispatcher.IsThreadModal
                || IsTextEditingFocus()
                ? 0 : IsActive ? .9 : .35;
    }

    private static void CancelTrackHeaderGesture(FrameworkElement target)
    {
        if (target is SegmentTrackHeaders pane) pane.CancelTrackHeaderGesture();
        else if (target is TimelineSurface surface) surface.CancelTrackHeaderGesture();
    }

    private void ResetRegion()
    {
        _chromeInput = null;
        _braceTarget = false;
        _regionVersion++;
        _pendingRecovery = null;
        if (_regionElement?.TryGetTarget(out var element) == true)
        {
            CancelTrackHeaderGesture(element);
            element.IsVisibleChanged -= OnRegionVisibilityChanged;
            element.Unloaded -= OnRegionUnloaded;
            if (element.DataContext is WorkspaceViewModel workspace)
                workspace.SelectionTools.Activate(null, false);
        }
        if (_regionOutline is { } outline && VisualTreeHelper.GetParent(outline) is AdornerLayer layer)
            layer.Remove(outline);
        _regionOutline = null;
        _regionElement = null;
        _region = default;
    }

    private void OnRegionVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false && IsVisible) OnRegionUnloaded(sender, null);
    }

    private void OnRegionUnloaded(object sender, RoutedEventArgs? e)
    {
        if (_regionElement?.TryGetTarget(out var target) != true || target != sender) return;
        if (_region.Area == EditorArea.SegmentStrip &&
            _session.ActiveWorkspace is TimelineWorkspaceViewModel { IsSegment: true, Strip.Expanded: false } owner)
            _regionHints.GetOrCreateValue(owner).Region = new(EditorArea.Piano);
        ResetRegion();
        QueueRegionRecovery();
    }

    private void EnterRegion(FrameworkElement target, bool headers = false)
    {
        if (target.DataContext is not WorkspaceViewModel { IsDisposed: false } workspace
            || !ReferenceEquals(workspace, _session.ActiveWorkspace) || IsLoaded && !target.IsVisible) return;
        var region = CommandRegion.Identify(target, headers);
        if (region == default) return;
        if (_region == region && ReferenceEquals(CommandElement, target)) return;
        ResetRegion();
        _region = region;
        _regionHints.GetOrCreateValue(workspace).Region = region;
        _regionElement = new(target);
        target.IsVisibleChanged += OnRegionVisibilityChanged;
        target.Unloaded += OnRegionUnloaded;
        if (target is TimelineSurface surface) _lastTimelineCommandSurface = surface;
        if (!headers && target is ISelectionToolTarget tools && region.Area != EditorArea.AllTracks)
            workspace.SelectionTools.Activate(tools.SelectionToolToken, tools.HasSelectionToolTarget,
                manualOnly: region.Area == EditorArea.SegmentStrip);
        else
            workspace.SelectionTools.Activate(null, false);
        // Focus and shortcuts belong to the editor. Outline the complete pane,
        // including its command strip and scroll bar but not its resize grip.
        FrameworkElement framed = region.Area switch
        {
            EditorArea.Browser when FindVisualAncestor<Border>(GetUiParent(target)) is { Name: "BrowserRegion" } browser => browser,
            EditorArea.SegmentTracks when target.Parent is Grid { Name: "TracksPane" } tracks => tracks,
            EditorArea.SegmentStrip when target.Parent is Grid { Parent: Grid { Name: "StripPane" } strip } => strip,
            _ => target
        };
        if (AdornerLayer.GetAdornerLayer(framed) is { } layer)
        {
            _regionOutline = new(framed, region.Area)
            {
                IsHitTestVisible = false, Focusable = false, IsClipEnabled = true,
                SnapsToDevicePixels = true
            };
            layer.Add(_regionOutline);
            UpdateOutline();
        }
    }

    private void ActivateBrowserBlank(ListBox list)
    {
        if (list.DataContext is not TimelineWorkspaceViewModel { IsArrangement: true } browser ||
            !ReferenceEquals(_session.ActiveWorkspace, browser)) return;
        EnterRegion(list);
        list.SetCurrentValue(Selector.SelectedIndexProperty, -1);
        browser.SelectedBrowserInstrumentId = null;
        FocusCommandElement(list);
    }

    private void EnterChrome(FrameworkElement target, MouseButtonEventArgs? mouse, bool headers = false)
    {
        EnterRegion(target, headers);
        if (mouse != null && ReferenceEquals(CommandElement, target))
            _chromeInput = (_regionVersion, InputVersion, mouse.ChangedButton);
    }

    private void FinishChromeInput(object sender, MouseEventArgs e)
    {
        // A Thumb, RepeatButton or overview can capture/focus itself *after*
        // PreviewMouseDown. Never interrupt scrolling or replay a canvas click.
        if (_chromeInput is not { } pending ||
            e is MouseButtonEventArgs up && up.ChangedButton != pending.Button) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_chromeInput != pending || Mouse.Captured != null) return;
            _chromeInput = null;
            if (pending.Version == _regionVersion && pending.Input == InputVersion && !ComponentDispatcher.IsThreadModal
                && !IsTransientInputSurfaceOpen() && CommandElement is { } target)
                FocusCommandElement(target);
        }));
    }

    private void TrackCommandInput(DependencyObject? source, MouseButtonEventArgs? mouse = null)
    {
        if (_session.ActiveWorkspace is not { } workspace || _session.IsMainWindowTaskLocked) return;
        // WPF may focus the first focusable child of a newly attached TabItem
        // before the saved target has been realized. A real click/Tab wins.
        if (mouse == null && _pendingRecovery == (_regionVersion, InputVersion)) return;
        bool insideLaneHeader = false;
        bool interactiveChild = false;
        bool scroll = false;
        for (var node = source; node != null; node = GetUiParent(node))
        {
            if (node is GridSplitter or ComboBox or TextBoxBase or PasswordBox or MappingFunctionCodeEditor) return;
            if (node is ScrollBar or TimelineOverviewSurface)
            {
                if (node is not FrameworkElement { IsEnabled: true, Visibility: Visibility.Visible, IsHitTestVisible: true }) return;
                scroll = true;
            }
            if (node is FrameworkElement chrome && CommandAnchor.GetEditor(chrome) is { } owner)
            {
                if (interactiveChild && !scroll || !ReferenceEquals(owner.DataContext, workspace)) return;
                var primary = CommandRegion.Identify(owner).Area;
                var area = chrome.Name == "ArrangementHeader" ? EditorArea.Headers
                    : CommandAnchor.Resolve(primary, ActiveArea, node is TimelineOverviewSurface, node is ScrollBar);
                EnterChrome(area != primary && area != EditorArea.Headers ? CommandElement ?? owner : owner,
                    mouse, area == EditorArea.Headers);
                return;
            }
            // These buttons either address the current surface or zoom the shared
            // time axis. The enclosing EditorTools strip must not select the piano.
            if (node is Button { Name: "SelectionToolsButton" } or Button { Tag: "In" or "Out" }) return;
            if (node is ToggleButton { Name: "SegmentsToggle" }) return;
            // These are shared by the piano and its segment strip. Changing
            // tool or snap must not redirect the strip's next shortcut.
            if (node is ToggleButton { Tag: "Draw" or "Select" or "Erase" } or ToggleButton { Name: "EditorSnap" }
                && ActiveArea == EditorArea.SegmentStrip) return;
            if (node is MenuBase or Popup || node == WorkspaceTabs) break;
            if (node is LaneTabHeader) insideLaneHeader = true;
            if (node is ListBoxItem or ButtonBase or TextBoxBase or ComboBox or Thumb or ScrollBar)
                interactiveChild = true;
            if (node is not FrameworkElement element || !ReferenceEquals(element.DataContext, workspace)) continue;
            if (element is Border { Name: "BrowserRegion" } browser)
            {
                if (FindVisualAncestor<ButtonBase>(source) == null && FindDescendant<ListBox>(browser, _ => true) is { } list)
                {
                    EnterRegion(list);
                    if (mouse != null && IsActive) browser.Focus();
                }
                return;
            }
            // The strip's ListBox is a navigation control, not an editor. Continue to
            // its host instead of swallowing clicks after the last visible tab.
            if (element is ListBox { Name: "Tabs" } && FindVisualAncestor<LaneTabHeader>(element) != null) continue;
            if (element is Grid { Name: "StripPane" } stripPane)
            {
                if (FindDescendant<TimelineSurface>(stripPane, _ => true) is { } strip)
                    EnterChrome(strip, interactiveChild ? null : mouse);
                return;
            }
            if (element is Grid { Name: "TracksPane" } panel)
            {
                if (FindDescendant<SegmentTrackHeaders>(panel, _ => true) is { } tracks)
                    EnterChrome(tracks, interactiveChild && !scroll ? null : mouse);
                return;
            }
            if (element is SegmentTrackHeaders or TimelineSurface or InstrumentChangeLane or TimelineObjectListPane or ConductorEventList or ListBox)
            {
                var headers = element is TimelineSurface { SurfaceMode: TimelineSurfaceMode.Arrangement } surface
                    && (mouse == null ? ActiveArea == EditorArea.Headers : mouse.GetPosition(surface).X < surface.LaneHeaderWidth);
                if (scroll || !interactiveChild && element is ListBox or TimelineObjectListPane or ConductorEventList)
                    EnterChrome(element, mouse, headers);
                else EnterRegion(element, headers);
                return;
            }
            if (element is LaneTabHost lanes)
            {
                if (lanes.ActiveEditor is { } editor)
                {
                    EnterRegion(editor);
                    if (scroll) EnterChrome(editor, mouse);
                    else if (insideLaneHeader && !interactiveChild && mouse is { ChangedButton: MouseButton.Left })
                    {
                        FocusCommandElement(editor);
                        mouse.Handled = true;
                    }
                }
                return;
            }
            if (element is TabControl { Name: "InstrumentSections" or "SubVoiceSections" } tabs)
            {
                if (tabs.SelectedItem is TabItem { Header: "Configurations" or "Initial State" }
                    || FindVisualAncestor<TabItem>(source) is { } tab && ItemsControl.ItemsControlFromItemContainer(tab) == tabs)
                {
                    _regionHints.Remove(workspace);
                    ResetRegion();
                    QueueRegionRecovery();
                }
                return;
            }
            if (element is Border { Name: "EditorTools" })
            {
                if (FindDescendant<TimelineSurface>(WorkspaceTabs, t => t.IsVisible && ReferenceEquals(t.DataContext, workspace)
                    && t.SurfaceMode is TimelineSurfaceMode.PianoRoll or TimelineSurfaceMode.Arrangement) is { } main)
                    EnterChrome(main, interactiveChild ? null : mouse);
                return;
            }
        }
    }

    private void QueueRegionRecovery()
    {
        if (!IsLoaded || _session.ActiveWorkspace is not (TimelineWorkspaceViewModel or InstrumentWorkspaceViewModel
            or LibraryWorkspaceViewModel or AllTracksWorkspaceViewModel)) return;
        long version = _regionVersion;
        var input = InputVersion;
        _pendingRecovery = (version, input);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (version != _regionVersion || !IsLoaded || _session.ActiveWorkspace is not { } workspace
                || workspace.IsDisposed || CommandElement != null) return;
            _pendingRecovery = null;
            if (input != InputVersion) return;
            var hint = _regionHints.TryGetValue(workspace, out var value) ? value.Region : default;
            FrameworkElement? fallback = null;
            var target = FindDescendant<FrameworkElement>(WorkspaceTabs, candidate =>
            {
                if (candidate is not (TimelineSurface or SegmentTrackHeaders or InstrumentChangeLane or TimelineObjectListPane
                    or ConductorEventList or ListBox) || !candidate.IsVisible
                    || !ReferenceEquals(candidate.DataContext, workspace)) return false;
                var region = CommandRegion.Identify(candidate, hint.Area == EditorArea.Headers);
                if (region == default) return false;
                if (candidate is TimelineSurface { SurfaceMode: not TimelineSurfaceMode.SegmentStrip } || workspace is LibraryWorkspaceViewModel)
                    fallback ??= candidate;
                return region == hint || hint == default && fallback != null;
            }) ?? fallback;
            if (target == null) return;
            EnterRegion(target, hint.Area == EditorArea.Headers);
            if (ActiveArea == EditorArea.Headers) RefreshMusicSelectionTargets();
            if (input == InputVersion && !IsTextEditingFocus() && !IsTransientInputSurfaceOpen())
                FocusCommandElement(target);
        }));
    }

    private void FocusCommandElement(FrameworkElement element)
    {
        if (!IsActive || !IsEnabled || !element.IsVisible || !element.IsEnabled || _session.IsMainWindowTaskLocked
            || !ReferenceEquals(_session.ActiveWorkspace, element.DataContext) || element.IsKeyboardFocusWithin) return;
        if (element is ListBox { SelectedItem: null } && FindVisualAncestor<Border>(GetUiParent(element))
            is { Name: "BrowserRegion" } parent)
            parent.Focus();
        else if (element.Focusable) element.Focus();
    }

    private void RestoreRegionLater()
    {
        var version = _regionVersion;
        var input = InputVersion;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (version == _regionVersion && input == InputVersion && CommandElement is { } element
                && !IsTextEditingFocus() && !IsTransientInputSurfaceOpen()) FocusCommandElement(element);
        }));
    }
}
