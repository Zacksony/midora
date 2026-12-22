using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Midora.Application;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

public static partial class TimelineObjectListIntegrationTests
{
    private static void VerifyFilters(MainWindow window, DesktopSessionController session, MidoraId logical,
        MidoraId midi, MidoraId instrument)
    {
        foreach (bool allowScaling in new[] { true, false })
        {
            var picker = MainWindow.CreatePointPolicyDialog(new(new string('x', 900), new string('y', 256), 3, allowScaling));
            var root = (FrameworkElement)picker.Content;
            picker.Content = null;
            root.DataContext = picker;
            Pump();
            var size = new Size(picker.MinWidth - 2, picker.MinHeight - 2);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            Pump();
            var prompt = (TextBlock)picker.PromptArea.Content;
            Assert.NotEmpty(prompt.Text);
            Assert.True(picker.PromptArea.ScrollableHeight > 0,
                $"Area: {picker.PromptArea.ActualHeight}, extent: {picker.PromptArea.ExtentHeight}, text: {prompt.ActualHeight}");
            Assert.True(picker.OptionsList.ActualHeight > 140);
            Assert.Equal(allowScaling ? 3 : 2, picker.Options.Count);
            Assert.Null(picker.OptionsList.SelectedItem);
            picker.Close();
        }
        Check(session.OpenSegment(logical));
        Check(session.OpenSegment(midi));
        var voice = session.OpenInstrument(instrument);
        voice.ActiveSectionIndex = 1;
        Check(voice);

        void Check(WorkspaceViewModel owner)
        {
            CurrentTestStage = $"List filters and modal construction {owner.Key}";
            var state = owner.ObjectList;
            state.IsVisible = true;
            state.SetActive(true);
            var directory = Assert.IsType<TimelineObjectListSource>(state.Source);
            var pane = new TimelineObjectListPane { DataContext = owner, Source = directory, IsActive = true };
            var toolbar = new ContentControl { Template = (ControlTemplate)window.FindResource("ObjectListCommands"), DataContext = owner };
            toolbar.ApplyTemplate();
            Assert.Equal(3, Descendants<Button>(toolbar).Count());
            var dialog = new ObjectListFilterDialog(session.Project!, directory);
            Assert.True(dialog.Parse().IsEmpty);
            dialog.Close();
            void EnterList() => Invoke(window, "EnterRegion", pane, false);
            void Select(int first, int last, ModifierKeys modifiers = ModifierKeys.None) =>
                Complete((Task)Invoke(window, "SelectObjectListRangeAsync", pane,
                    new TimelineObjectListSelectionEventArgs(first, last, modifiers, null))!);
            TimelineObjectSelection Read() =>
                Assert.IsType<TimelineObjectSelection>(Complete((Task<TimelineObjectSelection?>)Invoke(window,
                    "ReadObjectListSelectionAsync", owner, CancellationToken.None)!));
            EnterList();
            var rows = Complete(directory.ReadRowsAsync(0, directory.Count));
            if (rows.Any(x => x.IsInstrumentChange))
            {
                var wrapper = rows.Single(x => x.IsInstrumentChange);
                var bank = wrapper.InstrumentChange.BankEventId;
                owner.Selection.Replace(bank);
                var group = new ObjectListFilter { Types = [ObjectListType.Inst], BankMsb = ListIntervals<int>.Parse("1", "bank", 0, 127),
                    BankLsb = ListIntervals<int>.Parse("2", "bank", 0, 127), Program = ListIntervals<int>.Parse("3", "program", 0, 127) };
                state.ApplyFilter(group);
                var result = Complete(pane.LocateSelectionAsync(owner, default));
                Assert.Equal(wrapper.Id, result?.Id);
                Assert.Equal(0, result?.Index);
                Assert.Equal(bank, Assert.Single(owner.Selection.Ids));
                Assert.Empty(Read().Ids);
                Select(0, 0, ModifierKeys.Control);
                Assert.True(Read().InstrumentMembers.SetEquals(wrapper.SelectionIds));
                Select(0, 0, ModifierKeys.Control);
                Assert.Empty(owner.Selection.Ids);
            }

            var hundred = rows.Where(r => r.IsNote).Take(100).Select(r => r.Id).ToArray();
            var ids = CompressedMidoraIdSet.Create(hundred);
            owner.Selection.AdoptMaterialized(ids, hundred[^1]);
            var filter = new ObjectListFilter { Types = [ObjectListType.Note], Tick = ListIntervals<long>.Parse("128..360", "tick", 0, long.MaxValue) };
            state.ApplyFilter(filter);
            var selection = Read();
            Assert.Same(ids, owner.Selection.SharedIds);
            Assert.Equal(30, selection.Ids.Count);
            Assert.Equal(70, selection.Hidden.Count);
            Assert.True(Complete(pane.LocateSelectionAsync(owner, default))?.Filtered);
            Assert.Contains("hidden by this filter", state.Status, StringComparison.Ordinal);
            Assert.Same(ids, owner.Selection.SharedIds);
            var menu = new ContextMenu { PlacementTarget = pane };
            Complete((Task)Invoke(window, "PopulateObjectListMenuAsync", menu, owner, null, false, CancellationToken.None)!);
            Assert.False(menu.IsOpen);
            Assert.Contains(menu.Items.OfType<MenuItem>(), i => Equals(i.Header, "30 selected here · 70 hidden"));
            Assert.Contains(menu.Items.OfType<MenuItem>(), i => Equals(i.Header, "Delete") && i.IsEnabled);
            var context = Assert.IsType<MusicCommandContext>(Invoke(window, "MusicContext", null, true));
            Assert.True(context.Copy(session.Document!, owner, false, false, out _, selection).Allowed);
            Select(1, 3, ModifierKeys.Shift);
            Assert.Equal(73, owner.Selection.Ids.Count);
            Select(10, 15, ModifierKeys.Shift | ModifierKeys.Control);
            Assert.Equal(79, owner.Selection.Ids.Count);
            Select(12, 14, ModifierKeys.Control);
            Assert.Equal(76, owner.Selection.Ids.Count);
            Select(-1, -1);
            Assert.True(owner.Selection.IdSet.SetEquals(hundred.Skip(30)));
            Assert.False((bool)Invoke(window, "AllowsRegionSelection", owner, Key.Delete)!);
            Invoke(window, "SelectAllInFocusedScope");
            PumpUntil(() => owner.Selection.Ids.Count == 100);
            Assert.True(owner.Selection.IdSet.SetEquals(hundred));
            var piano = new TimelineSurface { DataContext = owner, SurfaceMode = TimelineSurfaceMode.PianoRoll };
            Invoke(window, "EnterRegion", piano, false);
            Assert.Equal(100, Read().Ids.Count);
            EnterList();
            var actual = Read();
            Assert.Equal(30, actual.Ids.Count);
            Assert.True(actual.Ids.SetEquals(hundred.Take(30)));
            var stale = Assert.IsType<MusicCommandContext>(Invoke(window, "MusicContext", null, true));
            state.ApplyFilter(null);
            Assert.DoesNotContain("hidden by this filter", state.Status, StringComparison.Ordinal);
            Assert.False(stale.Matches(session.Document!, owner));
            Assert.Equal(100, Read().Ids.Count);
            var unfiltered = Assert.IsType<MusicCommandContext>(Invoke(window, "MusicContext", null, true));
            Assert.True(unfiltered.Matches(session.Document!, owner));
            state.ApplyFilter(filter);
            Assert.False(unfiltered.Matches(session.Document!, owner));
            Assert.False(stale.Matches(session.Document!, owner));
            selection = Read();
            var condition = new ObjectListFilterDialog(session.Project!, directory);
            Assert.Equal("128..360", condition.Parse().Tick?.Text);
            condition.Close();
            pane.Source = null;
            pane.IsActive = false;
            state.IsVisible = false;
            Assert.True(directory.IsDisposed);
            state.IsVisible = true;
            state.SetActive(true);
            Assert.Same(filter, state.Source!.View.Filter);
            Assert.Equal(30, Read().Ids.Count);
            state.ApplyFilter(null);
            state.IsVisible = false;
            owner.Selection.Clear();
        }
    }
}
