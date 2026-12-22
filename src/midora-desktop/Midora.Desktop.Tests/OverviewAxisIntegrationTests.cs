using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

public static partial class TimelineObjectListIntegrationTests
{
    private static void VerifyOverviewAxes(MainWindow window, DesktopSessionController session,
        Segment logical, MidiSegment midi, EventInstrument instrument)
    {
        CurrentTestStage = "W6b: live overview bindings and shared axes";
        var original = session.ActiveWorkspace;
        var arrangement = session.OpenArrangement();
        var revision = session.Document!.PublicationRevision;

        void Check(FrameworkElement host, WorkspaceViewModel owner, OverviewAxis axis,
            long contentEnd, string overviewName, params string[] timelines)
        {
            var saved = axis.Committed;
            host.Resources.MergedDictionaries.Add(window.Resources);
            host.DataContext = owner;
            axis.Set(new(0, 256));
            host.Measure(new(1600, 960));
            host.Arrange(new(0, 0, 1600, 960));
            host.UpdateLayout();
            Pump();
            if (owner is TimelineWorkspaceViewModel { IsSegment: true } or InstrumentWorkspaceViewModel)
            {
                var lanes = Assert.Single(Descendants<LaneTabHost>(host));
                lanes.SelectedIndex = 0;
                host.UpdateLayout();
                Pump();
            }
            var overview = Assert.Single(Descendants<TimelineOverviewSurface>(host),
                bar => bar.Name == overviewName);
            Assert.Null(PresentationSource.FromVisual(host));
            Assert.Same(axis, overview.Axis);
            Assert.Equal(contentEnd, overview.ExtentEndTick);
            Assert.True(overview.ActualWidth > 50);
            var views = timelines.Select(name => Assert.Single(Descendants<TimelineSurface>(host),
                s => s.Name == name)).ToArray();
            var before = views.Select(s => (s.FirstLane, s.LaneHeight, s.EditCursorTick)).ToArray();
            var layout = new OverviewLayout(axis.Committed, contentEnd, overview.ActualWidth, overview.ActualHeight);
            var right = layout.Thumb.Right - 2;
            var start = axis.Committed;
            Assert.True(overview.BeginNavigation(new(right, 10)));
            overview.UpdateNavigation(right - overview.ActualWidth / 8);
            Assert.True(axis.Visible.Span < 256);
            Assert.Equal(start, axis.Committed);
            CheckBoundValues();
            overview.CancelNavigation();
            Assert.Equal(start, axis.Visible);
            CheckBoundValues();
            Assert.True(overview.BeginNavigation(new(2, 8)));
            overview.UpdateNavigation(2 + overview.ActualWidth / 8);
            CheckBoundValues();
            overview.FinishNavigation(true);
            Assert.Equal(256, axis.Committed.Start + axis.Committed.Span);
            Assert.True(axis.Committed.Start > 0);
            CheckBoundValues();
            if (owner is TimelineWorkspaceViewModel { IsSegment: true } or InstrumentWorkspaceViewModel)
            {
                var lanes = Assert.Single(Descendants<LaneTabHost>(host));
                lanes.SetCurrentValue(LaneTabHost.SelectedIndexProperty, 2);
                host.UpdateLayout();
                Pump();
                var points = Assert.Single(Descendants<TimelineSurface>(host),
                    s => s.Name == (owner is InstrumentWorkspaceViewModel ? "SubVoiceEventTimeline" : "SegmentParameterTimeline"));
                Assert.False(points.IsTimeRangeSelectionEnabled);
                Assert.Equal(axis.Committed, new OverviewWindow(points.StartTick, points.TickSpan));
                var selected = axis.Committed;
                var grip = new OverviewLayout(selected, contentEnd, overview.ActualWidth, overview.ActualHeight).Thumb.Right - 2;
                Assert.True(overview.BeginNavigation(new(grip, 10)));
                overview.UpdateNavigation(grip + overview.ActualWidth / 8);
                Assert.True(axis.Visible.Span > selected.Span);
                Assert.Equal(axis.Visible, new OverviewWindow(points.StartTick, points.TickSpan));
                Assert.Equal(axis.Visible, new OverviewWindow(views[0].StartTick, views[0].TickSpan));
                overview.CancelNavigation();
                Assert.Equal(selected, new OverviewWindow(points.StartTick, points.TickSpan));
                Assert.Equal(selected, new OverviewWindow(views[0].StartTick, views[0].TickSpan));
                lanes.SetCurrentValue(LaneTabHost.SelectedIndexProperty, 0);
                host.UpdateLayout();
                Pump();
                CheckBoundValues();
            }
            if (owner is TimelineWorkspaceViewModel editor)
            {
                axis.Set(new(0, 256));
                if (host is ConductorWorkspaceView view)
                    Invoke(window, "OnConductorWorkspaceLoaded", view, new RoutedEventArgs(FrameworkElement.LoadedEvent));
                var primary = Assert.Single(views, s => s.IsTimeRangeSelectionEnabled);
                Assert.All(views.Except([primary]), s => Assert.Null(s.TimeRangeStartTick));
                VerifyRangeCommit(editor, primary);
            }
            else Assert.All(views, s => Assert.False(s.IsTimeRangeSelectionEnabled));
            axis.Set(saved);
            host.DataContext = null;
            host.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));

            void CheckBoundValues()
            {
                Assert.Equal(axis.Visible, new OverviewWindow(overview.StartTick, overview.TickSpan));
                Assert.All(views, s => Assert.Equal(axis.Visible, new OverviewWindow(s.StartTick, s.TickSpan)));
                Assert.Equal(before, views.Select(s => (s.FirstLane, s.LaneHeight, s.EditCursorTick)).ToArray());
            }
        }

        void VerifyRangeCommit(TimelineWorkspaceViewModel editor, TimelineSurface surface)
        {
            CurrentTestStage = "W6c: ruler to loop commit " + surface.SurfaceMode;
            Assert.Same(editor, session.ActiveWorkspace);
            surface.SetCurrentValue(TimelineSurface.OperationUsesBarsProperty, false);
            surface.SetCurrentValue(TimelineSurface.OperationStepTicksProperty, 1L);
            var before = (editor.EditCursorTick, editor.PlaybackCursorTick, editor.SelectionSnapshot);
            editor.SetTimeRange(40, 120);
            session.SetLoopEnabled(true);
            Pump();
            Assert.Equal(40, surface.TimeRangeStartTick);
            Assert.Equal(120, surface.TimeRangeEndTick);
            int commits = 0;
            editor.TimeRangeCommitted += Count;
            void Count(TimelineWorkspaceViewModel _) => commits++;
            void Send(string method, int tick)
            {
                double x = surface.LaneHeaderWidth + tick * (surface.ActualWidth - surface.LaneHeaderWidth) / 256;
                Set(surface, "_replayingConductorPosition", new Point(x, editor.IsArrangement ? 28 : 20));
                Set(surface, "_replayingConductorModifiers", ModifierKeys.None);
                Invoke(surface, "HandleTimelineMouse" + method,
                    new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseUpEvent });
            }
            Send("Down", 80);
            Send("Move", 100);
            Assert.True(surface.IsEditingTimeRange);
            Assert.Equal(new TickRange(40, 120), session.ProjectLoopRange);
            Assert.Equal(0, commits);
            surface.CancelRulerDrag();
            Send("Up", 100);
            Assert.Equal(new TickRange(40, 120), session.ProjectLoopRange);
            Assert.Equal(0, commits);
            Send("Down", 80);
            Send("Move", 96);
            Send("Up", 100);
            Assert.Equal(1, commits);
            Assert.Equal(new TickRange(60, 140), session.ProjectLoopRange);
            Assert.Equal(before, (editor.EditCursorTick, editor.PlaybackCursorTick, editor.SelectionSnapshot));
            editor.TimeRangeCommitted -= Count;
            editor.ClearTimeRange();
            Assert.Null(session.ProjectLoopRange);
            CurrentTestStage = "W6b: live overview bindings and shared axes";
        }

        FrameworkElement Template(WorkspaceViewModel owner) =>
            (FrameworkElement)((DataTemplate)window.FindResource(new DataTemplateKey(owner.GetType()))).LoadContent();

        Check(Template(arrangement), arrangement, arrangement.HorizontalAxis, arrangement.TimelineExtentEndTick, "", "Timeline");
        foreach (var id in new[] { logical.Id, midi.Id })
        {
            var view = session.OpenSegment(id);
            view.IsLowerEditorVisible = true;
            Check(Template(view), view, view.HorizontalAxis, view.TimelineExtentEndTick,
                "", "Timeline", "SegmentVelocityTimeline");
        }

        var voice = session.OpenInstrument(instrument.Id);
        voice.ActiveSectionIndex = 0;
        voice.IsLowerEditorVisible = true;
        Assert.True(voice.SubVoiceExtent >= instrument.TemplateLengthTicks);
        Check(Template(voice), voice, voice.HorizontalAxis, voice.SubVoiceExtent,
            "", "SubVoiceNoteTimeline", "SubVoiceVelocityTimeline");
        var conductor = Assert.IsType<TimelineWorkspaceViewModel>(session.OpenWorkspace(
            session.ProjectTree.Single(node => node.Kind == ProjectTreeNodeKind.Conductor)));
        Check(new ConductorWorkspaceView(), conductor, conductor.HorizontalAxis, conductor.TimelineExtentEndTick,
            "Overview", "TempoTimeline", "MetaTimeline");
        var all = session.OpenAllTracks();
        Check(new AllTracksView(), all, all.HorizontalAxis, all.ExtentEndTick, "Overview", "Timeline");
        Assert.Equal(revision, session.Document.PublicationRevision);
        session.ActiveWorkspace = original;
    }
}
