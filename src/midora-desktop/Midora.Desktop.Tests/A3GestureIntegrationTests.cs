using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

public static partial class TimelineObjectListIntegrationTests
{
    // Use the real workspace, selection, and command builders without attaching
    // a window or opening a Popup. Native placement/capture is a separate gate.
    private static void VerifyClosedMenus(MainWindow window, DesktopSessionController session,
        Segment logical, MidiSegment midi, EventInstrument instrument)
    {
        Check(session.OpenSegment(logical.Id), new(WorkspaceTimelineSelectionKind.LogicalNote, logical.Id),
            logical.Notes[0].Id, logical.Notes[1].Id, logical.ParameterLanes[0].Points[0].Id);
        Check(session.OpenSegment(midi.Id), new(WorkspaceTimelineSelectionKind.DirectMidiNote, midi.Id),
            midi.Notes[0].Id, midi.Notes[1].Id, midi.ChannelEvents[0].Id);
        var workspace = session.OpenInstrument(instrument.Id);
        workspace.ActiveSectionIndex = 1;
        var voice = instrument.SubVoices[0];
        var notes = voice.Events.Where(e => e.Kind == TemplateEventKind.Note).Take(2).ToArray();
        Check(workspace, new(WorkspaceTimelineSelectionKind.TemplateNote, instrument.Id, voice.Id),
            notes[0].Id, notes[1].Id, voice.Events.Single(e => e.Kind == TemplateEventKind.ControlChange).Id);
        Assert.Empty(session.Document!.History);
        Assert.False(session.Document.IsModified);

        void Check(WorkspaceViewModel owner, WorkspaceTimelineSelectionSource source,
            MidoraId first, MidoraId second, MidoraId point)
        {
            CurrentTestStage = $"A3 detached menu: {source}";
            var piano = new TimelineSurface { SurfaceMode = TimelineSurfaceMode.PianoRoll, DataContext = owner };
            if (owner is InstrumentWorkspaceViewModel) piano.Tag = "SubVoiceNotes";
            VerifyDetachedLaneHeader(window, owner, piano, source.Kind != WorkspaceTimelineSelectionKind.LogicalNote);
            Set(piano, "<ContextTargetPosition>k__BackingField", new Point(piano.LaneHeaderWidth + 20, piano.TimelineRulerHeight + 20));
            Set(piano, "<ContextTargetHasObject>k__BackingField", false);
            foreach (bool mixed in new[] { false, true })
            {
                if (mixed) owner.Selection.AdoptMaterialized([first, second, point]);
                else owner.Selection.ApplyRange([first, second], WorkspaceSelectionRangeMode.Replace, source);
                var ids = owner.Selection.SharedIds;
                if (!mixed)
                {
                    // C3g: preserve the selection, but don't route it through an
                    // unrelated point lane. Velocity edits the same notes.
                    var events = new TimelineSurface { SurfaceMode = TimelineSurfaceMode.EventLanes, DataContext = owner };
                    var velocity = new TimelineSurface { SurfaceMode = TimelineSurfaceMode.Velocity, DataContext = owner,
                        Tag = owner is InstrumentWorkspaceViewModel ? "SubVoiceVelocity" : "Velocity" };
                    Invoke(window, "EnterRegion", events, false);
                    foreach (var key in new[] { Key.C, Key.X, Key.Delete, Key.P, Key.Q, Key.E, Key.T })
                        Assert.Equal(false, Invoke(window, "AllowsRegionSelection", owner, key));
                    Invoke(window, "EnterRegion", velocity, false);
                    Assert.Equal(true, Invoke(window, "AllowsRegionSelection", owner, Key.C));
                    var item = new TimelineRenderItem(first, TimelineItemKind.Velocity, 100, 100, 2, .5, 0, TimelineItemState.None);
                    velocity.SelectionSnapshot = new(1, [first], first, [item]);
                    var button = new Button { Name = "SelectionToolsButton", DataContext = owner, Focusable = false };
                    _ = new Border { Name = "EditorTools", Child = button };
                    var originalMode = owner is TimelineWorkspaceViewModel t ? t.ToolMode : ((InstrumentWorkspaceViewModel)owner).ToolMode;
                    void SetMode(TimelineToolMode mode)
                    {
                        if (owner is TimelineWorkspaceViewModel timeline) timeline.ToolMode = mode;
                        else ((InstrumentWorkspaceViewModel)owner).ToolMode = mode;
                        velocity.ToolMode = mode;
                    }
                    SetMode(TimelineToolMode.Draw);
                    Assert.True(owner.SelectionTools.CanToggle);
                    Assert.False(owner.SelectionTools.IsActive);
                    Invoke(window, "TrackCommandInput", button, null);
                    Invoke(window, "OnToggleSelectionToolsClick", button, new RoutedEventArgs(Button.ClickEvent, button));
                    Assert.True(owner.SelectionTools.ShouldShow(velocity.ToolMode, velocity.SelectionToolToken, false));
                    Assert.False(owner.SelectionTools.ShouldShow(velocity.ToolMode, piano.SelectionToolToken, false));
                    var zoom = new Button { Tag = "Out", DataContext = owner };
                    _ = new Border { Name = "EditorTools", Child = zoom, DataContext = owner };
                    Invoke(window, "TrackCommandInput", zoom, ClickZoom());
                    static MouseButtonEventArgs ClickZoom() => new(Mouse.PrimaryDevice, 0, MouseButton.Left)
                        { RoutedEvent = UIElement.PreviewMouseDownEvent };
                    Assert.True(owner.SelectionTools.IsActive);
                    Assert.Equal(true, Invoke(window, "TryToggleSelectionTools"));
                    Assert.False(owner.SelectionTools.IsActive);
                    Assert.Equal(true, Invoke(window, "TryToggleSelectionTools"));
                    Invoke(window, "EnterRegion", events, false);
                    Assert.False(owner.SelectionTools.CanToggle);
                    Assert.Equal(false, Invoke(window, "TryToggleSelectionTools"));
                    Invoke(window, "EnterRegion", velocity, false);
                    Assert.False(owner.SelectionTools.IsActive);
                    SetMode(TimelineToolMode.Select);
                    Assert.True(owner.SelectionTools.IsActive);
                    SetMode(originalMode);
                    Invoke(window, "EnterRegion", piano, false);
                    Assert.Equal(true, Invoke(window, "AllowsRegionSelection", owner, Key.Delete));
                    Assert.Same(ids, owner.Selection.SharedIds);
                }
                var available = Complete((Task<IReadOnlySet<TimelineSelectionAction>>)Invoke(window,
                    "ReadSelectionActionAvailabilityAsync", piano, CancellationToken.None)!);
                foreach (var command in TimelineSelectionActions.All) Assert.Contains(command.Action, available);
                var menu = new ContextMenu { PlacementTarget = piano };
                if (mixed)
                    PopulateBySelection(menu);
                else
                {
                    Invoke(window, "OnTimelineContextMenuOpened", menu, new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
                    // A right-click on a sibling event lane resolves against the note
                    // selection too. Call the async builder without waiting for Opened.
                    var sibling = new TimelineSurface { SurfaceMode = TimelineSurfaceMode.EventLanes, DataContext = owner };
                    var siblingMenu = new ContextMenu { PlacementTarget = sibling };
                    PopulateBySelection(siblingMenu);
                    AssertSiblingCommands(siblingMenu);
                    Assert.False(siblingMenu.IsOpen);
                }
                AssertSelectionMenu(menu, mixed);
                Assert.Equal("Ctrl+Shift+A", menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Deselect All")).InputGestureText);
                Assert.False(menu.IsOpen);
                Assert.Null(PresentationSource.FromVisual(menu));
                Assert.Same(ids, owner.Selection.SharedIds);
                Invoke(window, "EnterRegion", piano, false);
                const ModifierKeys chord = ModifierKeys.Control | ModifierKeys.Shift;
                bool TryClear(ModifierKeys modifiers, bool repeat, DependencyObject focus) =>
                    (bool)Invoke(window, "TryDeselectAllShortcut", Key.A, modifiers, repeat, focus)!;
                foreach (var control in new DependencyObject[] { new TextBox(), new PasswordBox(), new ComboBox(), new MenuItem(), new Popup() })
                    Assert.False(TryClear(chord, false, control));
                Assert.False(TryClear(ModifierKeys.None, false, piano));
                Assert.False(TryClear(ModifierKeys.Control, false, piano));
                Assert.False(TryClear(chord | ModifierKeys.Alt, false, piano));
                Assert.False(TryClear(chord, true, piano));
                Assert.Same(ids, owner.Selection.SharedIds);
                var modeBefore = piano.ToolMode;
                Assert.True(TryClear(chord, false, piano));
                Assert.Empty(owner.Selection.Ids);
                Assert.Equal(modeBefore, piano.ToolMode);
                long revision = owner.Selection.Revision;
                Assert.False(TryClear(chord, false, piano));
                Assert.Equal(revision, owner.Selection.Revision);
            }
            var blank = new ContextMenu { PlacementTarget = piano };
            Invoke(window, "OnTimelineContextMenuOpened", blank, new RoutedEventArgs(ContextMenu.OpenedEvent, blank));
            Assert.Contains(blank.Items.OfType<MenuItem>(), i => Equals(i.Header, "Paste"));
            Assert.DoesNotContain(blank.Items.OfType<MenuItem>(), i => Equals(i.Header, "Copy") || ((string)i.Header).StartsWith("Scale"));
            Assert.False(blank.IsOpen);
            if (owner is InstrumentWorkspaceViewModel || source.Kind == WorkspaceTimelineSelectionKind.DirectMidiNote)
            {
                // "Selected" must describe the actual workspace: Cut and Copy
                // now capture the real member IDs, not just a menu flag.
                var group = (owner is InstrumentWorkspaceViewModel
                    ? instrument.SubVoices[0].InstrumentChanges : midi.InstrumentChanges).Values.Single();
                foreach (bool selected in new[] { true, false })
                {
                    owner.Selection.AdoptMaterialized(selected ? group.MemberIds.ToArray() : []);
                    var inst = window.InstrumentMenu(owner, selected);
                    AssertInstrumentCommands(inst, selected);
                    Assert.False(inst.IsOpen);
                }
            }

            void PopulateBySelection(ContextMenu menu) =>
                Complete((Task)Invoke(window, "PopulateObjectListMenuAsync", menu, owner, null, false, CancellationToken.None)!);
        }
    }

    private static void AssertSiblingCommands(ContextMenu menu)
    {
        foreach (string command in new[] { "Copy", "Scale…", "Transpose…", "Humanize…", "Properties…" })
            Assert.True(menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, command)).IsEnabled);
    }

    private static void AssertInstrumentCommands(ContextMenu menu, bool selected)
    {
        foreach (string command in new[] { "Copy", "Cut", "Delete", "Flip Horizontal", "Scale…", "Quantize…", "Properties…" })
        {
            var item = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, command));
            Assert.True(item.IsEnabled == selected, $"Inst. {command} selected={selected}: {item.ToolTip}");
        }
    }

    private static void AssertSelectionMenu(ContextMenu menu, bool mixed)
    {
        string[] headers = menu.Items.OfType<MenuItem>().Select(item => (string)item.Header).ToArray();
        Assert.Contains("Paste", headers);
        Assert.Contains("Copy", headers); Assert.Contains("Cut", headers);
        if (mixed)
        {
            Assert.Contains("For Notes", headers); Assert.Contains("For Events", headers);
            Assert.Contains("Delete All Selected", headers);
            Assert.False(menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Copy")).IsEnabled);
        }
        else
        {
            Assert.Contains(headers, h => h.StartsWith("Delete"));
            Assert.Contains(headers, h => h.StartsWith("Scale"));
            Assert.Contains(headers, h => h.StartsWith("Properties"));
        }
        var noteCommands = mixed
            ? menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "For Notes")).Items : menu.Items;
        foreach (string command in new[] { "Copy", "Cut", "Flip Horizontal", "Flip Vertical", "Scale", "Transpose", "Batch Edit", "Humanize", "Split", "Join", "Quantize", "Properties" })
        {
            var action = Assert.Single(noteCommands.OfType<MenuItem>(), item => ((string)item.Header).StartsWith(command));
            Assert.True(action.IsEnabled, $"{CurrentTestStage} / {command}: {action.ToolTip}");
        }
    }

    private static void VerifyA3Commands(MainWindow window, DesktopSessionController session,
        FrameworkElement content, WorkspaceViewModel workspace, TimelineSurface piano, bool mixed)
    {
        CurrentTestStage = $"A3 {workspace.GetType().Name} mixed={mixed}: capabilities";
        long revision = session.Document!.PublicationRevision;
        var ids = workspace.Selection.SharedIds;
        var available = Complete((Task<IReadOnlySet<TimelineSelectionAction>>)Invoke(window,
            "ReadSelectionActionAvailabilityAsync", piano, CancellationToken.None)!);
        foreach (var descriptor in TimelineSelectionActions.All)
        {
            Assert.Contains(descriptor.Action, available);
            Assert.IsAssignableFrom<Geometry>(piano.FindResource("Fluent." + descriptor.Icon));
        }
        Assert.Same(ids, workspace.Selection.SharedIds);
        Assert.Equal(revision, session.Document.PublicationRevision);

        var menu = new ContextMenu { PlacementTarget = piano, Tag = TimelineSelectionAction.Scale };
        if (mixed) Complete((Task)Invoke(window, "PopulateObjectListMenuAsync", menu, workspace, null, false, CancellationToken.None)!);
        else Invoke(window, "OnTimelineContextMenuOpened", menu, new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
        MainWindow.FilterSelectionActionMenu(menu.Items, "Scale");
        var targets = menu.Items.OfType<MenuItem>().ToArray();
        Assert.NotEmpty(targets);
        if (mixed)
        {
            Assert.Equal(2, targets.Length);
            Assert.All(targets, target =>
            {
                Assert.StartsWith("For ", Assert.IsType<string>(target.Header));
                Assert.StartsWith("Scale", Assert.IsType<string>(Assert.Single(target.Items.OfType<MenuItem>()).Header));
            });
        }
        else Assert.StartsWith("Scale", Assert.IsType<string>(Assert.Single(targets).Header));

        // A blank hit preserves selection and offers the same full commands.
        // Mixed selections keep explicit type submenus rather than dropping types.
        Set(piano, "<ContextTargetPosition>k__BackingField", new Point(piano.LaneHeaderWidth + 20, piano.TimelineRulerHeight + 20));
        Set(piano, "<ContextTargetHasObject>k__BackingField", false);
        try
        {
            CurrentTestStage = $"A3 mixed={mixed}: blank menu open";
            menu = new() { PlacementTarget = piano, Placement = PlacementMode.RelativePoint };
            menu.Opened += (sender, args) => Invoke(window, "OnTimelineContextMenuOpened", sender, args);
            menu.IsOpen = true;
            CurrentTestStage = $"A3 mixed={mixed}: blank menu wait";
            PumpUntil(() => menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Deselect All")));
            AssertSelectionMenu(menu, mixed);
            Assert.Same(ids, workspace.Selection.SharedIds);
        }
        finally
        {
            CurrentTestStage = $"A3 mixed={mixed}: blank menu close";
            menu.IsOpen = false; Pump();
            Set(piano, "<ContextTargetPosition>k__BackingField", null);
            Set(piano, "<ContextTargetHasObject>k__BackingField", null);
        }
        if (!mixed)
        {
            CurrentTestStage = "A3 note selection: blank sibling event surface";
            var host = Descendants<LaneTabHost>(content).Single(control => control.IsVisible && ReferenceEquals(control.DataContext, workspace));
            var header = host.Header!;
            var state = (LaneTabSession)Field(header, "_state")!;
            var originalLane = state.Active;
            state.Show(state.Descriptors.First(lane => lane.Key.Type >= 2).Key);
            header.Refresh(); Layout(content); // The inactive content is deliberately not realized.
            var events = Descendants<TimelineSurface>(content).First(surface => ReferenceEquals(surface.DataContext, workspace)
                && surface.SurfaceMode == TimelineSurfaceMode.EventLanes);
            Set(events, "<ContextTargetPosition>k__BackingField", new Point(events.LaneHeaderWidth + 20, events.TimelineRulerHeight + 20));
            Set(events, "<ContextTargetHasObject>k__BackingField", false);
            menu = new() { PlacementTarget = events, Placement = PlacementMode.RelativePoint };
            menu.Opened += (sender, args) => Invoke(window, "OnTimelineContextMenuOpened", sender, args);
            try
            {
                menu.IsOpen = true;
                PumpUntil(() => menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Deselect All")));
                AssertSiblingCommands(menu);
                Assert.Same(ids, workspace.Selection.SharedIds);
            }
            finally
            {
                menu.IsOpen = false; Pump();
                Set(events, "<ContextTargetPosition>k__BackingField", null);
                Set(events, "<ContextTargetHasObject>k__BackingField", null);
                state.Show(originalLane); header.Refresh(); Layout(content);
            }
        }
        var source = workspace.Selection.HomogeneousTimelineSource;
        CurrentTestStage = $"A3 mixed={mixed}: deselect";
        int history = session.Document.History.Count;
        Invoke(window, "OnSelectionActionRequested", piano,
            new TimelineSelectionActionEventArgs(TimelineSelectionAction.DeselectAll, new Point())
            { RoutedEvent = TimelineSurface.SelectionActionRequestedEvent, Source = piano });
        Assert.Empty(workspace.Selection.Ids);
        Assert.Equal(history, session.Document.History.Count);
        Assert.Equal(revision, session.Document.PublicationRevision);
        // With nothing selected, a blank content target still has no editing commands.
        Set(piano, "<ContextTargetHasObject>k__BackingField", false);
        Set(piano, "<ContextTargetPosition>k__BackingField", new Point(piano.LaneHeaderWidth + 20, piano.TimelineRulerHeight + 20));
        try
        {
            menu = new() { PlacementTarget = piano };
            Invoke(window, "OnTimelineContextMenuOpened", menu, new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Paste"));
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => ((string)item.Header).StartsWith("Scale") || Equals(item.Header, "Copy"));
        }
        finally
        {
            Set(piano, "<ContextTargetHasObject>k__BackingField", null);
            Set(piano, "<ContextTargetPosition>k__BackingField", null);
        }
        if (source is { } homogeneous) workspace.Selection.ApplyRange(ids, WorkspaceSelectionRangeMode.Replace, homogeneous);
        else workspace.Selection.AdoptMaterialized(ids);
        session.RefreshWorkspaceSelection(workspace);
        CurrentTestStage = $"A3 mixed={mixed}: restore layout";
        Layout(content);
        CurrentTestStage = $"A3 mixed={mixed}: complete";
    }

    private static void VerifyInstrumentToolbarLayout(InstrumentChangeLane lane, WorkspaceViewModel workspace)
    {
        var oldAnchor = Field(lane, "_floatingAnchor");
        var oldRevision = Field(lane, "_floatingSelectionRevision");
        try
        {
            Set(lane, "_floatingAnchor", new InstrumentChangeValue(new(1), 1000, 0, 0, 0));
            Set(lane, "_floatingSelectionRevision", workspace.Selection.Revision);
            Invoke(lane, "UpdateInstrumentToolbar");
            var toolbar = (Border)Field(lane, "_instrumentToolbar")!;
            if (PresentationSource.FromVisual(lane) == null)
            {
                var state = workspace.SelectionTools;
                state.Activate(lane.SelectionToolToken, lane.HasSelectionToolTarget);
                if (!state.IsActive) Assert.True(state.Toggle(lane.SelectionToolToken));
                Invoke(lane, "UpdateInstrumentToolbar");
                Assert.Equal(Visibility.Visible, toolbar.Visibility);
                Assert.True(state.Toggle(lane.SelectionToolToken));
                Invoke(lane, "UpdateInstrumentToolbar");
                Assert.Equal(Visibility.Collapsed, toolbar.Visibility);
                Assert.True(state.Toggle(lane.SelectionToolToken));
                Set(lane, "_pressedHit", Field(lane, "_floatingAnchor"));
                Set(lane, "_dragging", true);
                Invoke(lane, "UpdateInstrumentToolbar");
                Assert.Equal(Visibility.Collapsed, toolbar.Visibility);
                Set(lane, "_dragging", false);
                Set(lane, "_pressedHit", null);
                Invoke(lane, "UpdateInstrumentToolbar");
                Assert.Equal(Visibility.Visible, toolbar.Visibility);
            }
            Assert.Same(lane.FindResource("Brush.Surface.2"), toolbar.Background);
            Assert.Same(lane.FindResource("Brush.Border"), toolbar.BorderBrush);
            var location = toolbar.Margin;
            toolbar.Margin = default;
            toolbar.Measure(new Size(toolbar.Width, toolbar.MaxHeight));
            toolbar.Arrange(new Rect(new Point(), toolbar.DesiredSize)); toolbar.UpdateLayout();
            var grip = Descendants<Thumb>(toolbar).Single(t => t.Cursor == Cursors.SizeAll);
            Assert.Equal(3, Descendants<System.Windows.Shapes.Ellipse>(grip).Count());
            var groups = (StackPanel)Field(lane, "_instrumentToolbarGroups")!;
            Assert.Equal(3, groups.Children.Count);
            var buttons = (Dictionary<Button, string>)Field(lane, "_instrumentToolbarButtons")!;
            Assert.Equal(16, buttons.Count);
            Assert.Equal(TimelineSelectionAction.DeselectAll, ((WrapPanel)groups.Children[0]).Children.OfType<Button>().Last().Tag);
            var caption = (TextBlock)Field(lane, "_instrumentToolbarName")!;
            var scroll = Descendants<ScrollViewer>(toolbar).Single();
            foreach (var pair in buttons)
            {
                Assert.Null(pair.Key.ToolTip);
                Assert.Equal(27, pair.Key.ActualWidth); Assert.Equal(27, pair.Key.ActualHeight);
                var cell = Assert.IsType<Border>(pair.Key.Template.FindName("Cell", pair.Key));
                Assert.Equal(Brushes.Transparent.Color, Assert.IsType<SolidColorBrush>(cell.Background).Color);
                Assert.Equal(new CornerRadius(3), cell.CornerRadius);
                var image = Assert.IsType<ContentPresenter>(pair.Key.Template.FindName("Icon", pair.Key));
                Assert.Equal(pair.Key.IsEnabled ? 1d : .32, image.Opacity);
                var icon = Assert.IsType<FluentIcon>(pair.Key.Content);
                Assert.Equal(15, icon.ActualWidth); Assert.Equal(15, icon.ActualHeight);
                Point iconOrigin = icon.TranslatePoint(new Point(), pair.Key);
                Assert.InRange(Math.Abs(iconOrigin.X + 7.5 - 13.5), 0, .51);
                Assert.InRange(Math.Abs(iconOrigin.Y + 7.5 - 13.5), 0, .51);
                Assert.NotNull(icon.Data);
                if (pair.Key.Tag is TimelineSelectionAction action)
                    Assert.Same(lane.FindResource("Fluent." + TimelineSelectionActions.All[(int)action].ToolbarIcon), icon.Data);
                Point position = pair.Key.TranslatePoint(new Point(14, 14), groups);
                scroll.ScrollToVerticalOffset(position.Y - 14); toolbar.UpdateLayout();
                Invoke(lane, "UpdateInstrumentToolbarHover", pair.Key.TranslatePoint(new Point(14, 14), toolbar));
                Assert.Equal(pair.Value, caption.Text); // Includes disabled Humanize, Split, etc.
            }
            if (PresentationSource.FromVisual(toolbar) == null)
            {
                Assert.Equal(0, scroll.ScrollableHeight);
                var width = toolbar.Width;
                toolbar.MaxHeight = TimelineSelectionActions.HeaderHeight + TimelineSelectionActions.ButtonSize;
                toolbar.Measure(new Size(width, toolbar.MaxHeight));
                toolbar.Arrange(new Rect(0, 0, width, toolbar.MaxHeight));
                toolbar.UpdateLayout();
                Assert.Equal(Visibility.Visible, scroll.ComputedVerticalScrollBarVisibility);
                // The per-cell hover checks above deliberately scrolled to the last
                // row. WPF retains that requested offset when the viewport shrinks.
                scroll.ScrollToTop();
                toolbar.UpdateLayout();
                Assert.Equal(0, scroll.VerticalOffset);
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
                scroll.RaiseEvent(wheel);
                toolbar.UpdateLayout();
                Assert.True(wheel.Handled);
                Assert.Equal(TimelineSelectionActions.ButtonSize, scroll.VerticalOffset);
                scroll.ScrollToEnd();
                toolbar.UpdateLayout();
                Assert.Equal(scroll.ScrollableHeight, scroll.VerticalOffset);
                Assert.Equal(width, toolbar.ActualWidth);
            }
            toolbar.Margin = location;
        }
        finally
        {
            Set(lane, "_floatingAnchor", oldAnchor); Set(lane, "_floatingSelectionRevision", oldRevision);
            Invoke(lane, "UpdateInstrumentToolbar");
        }
    }

    private static void VerifyInstrumentBlankSelectionMenu(FrameworkElement content, WorkspaceViewModel workspace, InstrumentChangeLane lane)
    {
        var originalIds = workspace.Selection.SharedIds;
        var originalSource = workspace.Selection.HomogeneousTimelineSource;
        var originalProjection = Field(lane, "_latest")!;
        // A detached projection fixture: no musical data, history or project
        // commands are changed just to test whether a blank click enables tools.
        var group = new InstrumentChange(new(100001), new(100002), null, new(100003));
        var root = InstrumentChangeSet.Empty.Add(group, directMidi: false);
        try
        {
            foreach (bool selected in new[] { true, false })
            {
                workspace.Selection.AdoptMaterialized(selected ? group.MemberIds.ToArray() : []);
                var ids = workspace.Selection.SharedIds;
                var projection = originalProjection.GetType().GetMethod("<Clone>$")!.Invoke(originalProjection, null)!;
                projection.GetType().GetProperty("Root")!.SetValue(projection, root);
                Set(lane, "_latest", projection);
                Invoke(lane, "ResetInteractionLifetime"); Invoke(lane, "ResetGesture");
                Set(lane, "_pressButton", MouseButton.Right); Set(lane, "_pressPoint", new Point(210, 30));
                Set(lane, "_pressSelectionRevision", workspace.Selection.Revision); Set(lane, "_pressedHit", null);
                Set(lane, "_pressWork", Task.CompletedTask); Set(lane, "_rightPressError", null);
                Invoke(lane, "OnContextClick", lane, new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                    { RoutedEvent = Mouse.MouseUpEvent });
                PumpUntil(() => lane.ContextMenu?.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Scale…")) == true);
                AssertInstrumentCommands(lane.ContextMenu, selected);
                Assert.Same(ids, workspace.Selection.SharedIds);
                lane.ContextMenu.IsOpen = false; Pump();
            }
        }
        finally
        {
            if (lane.ContextMenu is { } menu) menu.IsOpen = false;
            Invoke(lane, "ResetInteractionLifetime"); Invoke(lane, "ResetGesture");
            if (originalSource is { } source) workspace.Selection.ApplyRange(originalIds, WorkspaceSelectionRangeMode.Replace, source);
            else workspace.Selection.AdoptMaterialized(originalIds);
            Set(lane, "_latest", originalProjection);
            Layout(content);
        }
    }

    private static void VerifyA3ShapeBindings(FrameworkElement content, WorkspaceViewModel workspace)
    {
        var shape = Descendants<ValueTraceShapeSelector>(content).First(s => s.IsVisible && ReferenceEquals(s.DataContext, workspace));
        var before = workspace.ValueTraceShape;
        var tool = workspace is TimelineWorkspaceViewModel t ? t.ToolMode : ((InstrumentWorkspaceViewModel)workspace).ToolMode;
        try
        {
            foreach (var selected in Enum.GetValues<TimelineValueTraceShape>())
            {
                SetTool(TimelineToolMode.Draw);
                var button = Assert.IsType<ToggleButton>(shape.FindName(selected.ToString()));
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                Layout(content);
                Assert.Equal(selected, workspace.ValueTraceShape);
                Assert.Equal(selected, shape.Shape); Assert.True(shape.IsEnabled); Assert.True(button.IsChecked);
                var surface = Descendants<TimelineSurface>(content).Single(s => s.IsVisible && ReferenceEquals(s.DataContext, workspace)
                    && s.SurfaceMode == TimelineSurfaceMode.Velocity);
                Assert.Equal(selected, surface.ValueTraceShape);
                SetTool(TimelineToolMode.Select); Layout(content);
                Assert.False(shape.IsEnabled);
                SetTool(TimelineToolMode.Draw); Layout(content);
                Assert.Equal(selected, shape.Shape); Assert.True(shape.IsEnabled);
            }
        }
        finally { workspace.ValueTraceShape = before; SetTool(tool); Layout(content); }
        void SetTool(TimelineToolMode value)
        { if (workspace is TimelineWorkspaceViewModel timeline) timeline.ToolMode = value; else ((InstrumentWorkspaceViewModel)workspace).ToolMode = value; }
    }

    private static void VerifyCopyPitchDesktopAdapters(MainWindow window, DesktopSessionController session, FrameworkElement content)
    {
        var project = session.Project!;
        var logical = project.Tracks[0].Segments[0];
        var midi = project.PureMidiTracks[0].Segments[0];
        var instrument = project.EventInstruments[0];
        foreach (int kind in new[] { 0, 1, 2 })
        {
            WorkspaceViewModel workspace = kind switch
            {
                0 => session.OpenSegment(midi.Id),
                1 => session.OpenSegment(logical.Id),
                _ => session.OpenInstrument(instrument.Id)
            };
            if (workspace is InstrumentWorkspaceViewModel iv) { iv.ActiveSectionIndex = 1; iv.EditorSettings.SnapEnabled = false; }
            else ((TimelineWorkspaceViewModel)workspace).EditorSettings.SnapEnabled = false;
            Layout(content);
            var piano = Descendants<TimelineSurface>(content).Single(s => s.IsVisible && ReferenceEquals(s.DataContext, workspace)
                && s.SurfaceMode == TimelineSurfaceMode.PianoRoll);
            typeof(MainWindow).GetProperty("_lastTimelineCommandSurface", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(window, piano);
            var before = Read();
            var chosen = new[] { before.First(v => v.Key == 60), before.First(v => v.Key == 71) };
            var ids = CompressedMidoraIdSet.Create(chosen.Select(v => v.Id));
            var source = kind switch
            {
                0 => new WorkspaceTimelineSelectionSource(WorkspaceTimelineSelectionKind.DirectMidiNote, midi.Id),
                1 => new WorkspaceTimelineSelectionSource(WorkspaceTimelineSelectionKind.LogicalNote, logical.Id),
                _ => new WorkspaceTimelineSelectionSource(WorkspaceTimelineSelectionKind.TemplateNote, instrument.Id, instrument.SubVoices[0].Id)
            };
            foreach (int delta in new[] { 60, -64, 128, -128 })
            foreach (var modifiers in new[] { ModifierKeys.Control, ModifierKeys.Control | ModifierKeys.Alt })
            {
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                Console.WriteLine($"A3 desktop copy begin kind={kind}, delta={delta}, modifiers={modifiers}");
                workspace.Selection.ApplyRange(ids, WorkspaceSelectionRangeMode.Replace, source);
                session.RefreshWorkspaceSelection(workspace); Layout(content);
                long firstId = project.NextStableId;
                var item = new TimelineRenderItem(chosen[0].Id, kind switch
                { 0 => TimelineItemKind.DirectMidiNote, 1 => TimelineItemKind.LogicalNote, _ => TimelineItemKind.TemplateNote },
                    chosen[0].Tick, chosen[0].Tick + 4, 127 - chosen[0].Key, 100d / 127, 0, TimelineItemState.None);
                var edit = new TimelineItemEditEventArgs(item, TimelineItemEditKind.Move, 8192, -delta, 0, modifiers, true);
                Task task = kind switch
                {
                    0 => (Task)Invoke(window, "EditDirectMidiNotes", midi.Id, edit, ids, 8192L)!,
                    1 => (Task)Invoke(window, "EditLogicalNotes", logical.Id, edit, ids, 8192L)!,
                    _ => (Task)Invoke(window, "EditTemplateEvent", workspace, edit)!
                };
                Complete(task); Layout(content);
                var after = Read();
                var copies = after.Where(v => v.Id.Value >= firstId).ToArray();
                var expected = chosen.Where(v => v.Key + delta is >= 0 and <= 127)
                    .Select(v => (Tick: v.Tick + 8192, Key: v.Key + delta)).ToArray();
                Assert.Equal(expected, copies.Select(v => (v.Tick, v.Key)));
                Assert.Equal(before, after.Where(v => v.Id.Value < firstId));
                Assert.True(workspace.Selection.SharedIds.SetEquals(copies.Select(v => v.Id)));
                if (copies.Length != 0) { session.Undo(); Layout(content); Assert.Equal(before, Read()); }
                Console.WriteLine($"A3 desktop copy completed kind={kind}, delta={delta}, copies={copies.Length}, {elapsed.Elapsed.TotalMilliseconds:F1} ms");
            }
            (MidoraId Id, long Tick, int Key)[] Read() => kind switch
            {
                0 => project.PureMidiTracks[0].Segments[0].Notes.Select(v => (v.Id, v.StartTick, v.Key)).ToArray(),
                1 => project.Tracks[0].Segments[0].Notes.Select(v => (v.Id, v.StartTick, v.Note)).ToArray(),
                _ => instrument.SubVoices[0].Events.Where(v => v.Kind == TemplateEventKind.Note).Select(v => (v.Id, v.Tick, v.Number)).ToArray()
            };
        }
    }
}
