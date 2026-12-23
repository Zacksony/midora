using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Midora.Application;
using Midora.Domain;
using Xunit;
using static Midora.Application.ProjectDomainEditCommands;

namespace Midora.Desktop.Tests;

public static partial class TimelineObjectListIntegrationTests
{
    private static void VerifyRealTrackProperties()
    {
        InteractiveDesktop.Require();
        CurrentTestStage = "Tracks: modal preview, OK and cancel";
        using var p = new MidoraProject(480);
        CreateLogicalTrack("A").Prepare(p).Apply(p);
        CreatePureMidiTrackWithNewRoot("M").Prepare(p).Apply(p);
        TrackBatchPlan? accepted = null;
        foreach (bool confirm in new[] { false, true })
        {
            var batch = new TrackBatch(p, p.ArrangementTracks.Select(r => r.TrackId));
            var dialog = new TrackPropertiesDialog(p, batch, plan => accepted = plan, _ => []);
            Exception? failure = null;
            dialog.ContentRendered += (_, _) =>
            {
                try
                {
                    var name = dialog.Fields.Children.OfType<Grid>().Single(row => Equals(row.Tag, "Name"));
                    name.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var panel = name.Children.OfType<StackPanel>().Single();
                    Descendants<TextBox>(panel.Children.OfType<UniformGrid>().Single()).First().Text = "Prefix ";
                    dialog.UpdateLayout();
                    Assert.True(dialog.ConfirmButton.IsEnabled);
                    Assert.Equal(2, dialog.Results.Items.Count);
                    Assert.True(dialog.Results.ActualHeight > 0);
                    Assert.Null(accepted);
                    Assert.Equal("A", p.Tracks[0].Name);
                    if (confirm) dialog.ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else dialog.DialogResult = false;
                }
                catch (Exception e) { failure = e; dialog.Close(); }
            };
            bool? result = dialog.ShowDialog();
            Assert.Null(failure);
            Assert.Equal(confirm, result);
            Assert.Equal(confirm, accepted != null);
        }
        Assert.Equal("Prefix A", accepted!.Result[0].Name);
    }

    private static void VerifyTrackDraftControls()
    {
        CurrentTestStage = "Tracks: unified Properties initialization, review and restore";
        using var p = new MidoraProject(480);
        var piano = EventInstrumentLibrary.Create(p, "Piano");
        var other = EventInstrumentLibrary.Create(p, "Piano B");
        // The library disallows new duplicates. Use an ambiguous legacy/draft display
        // name to exercise identity-based targeting even outside that create path.
        other.Name = piano.Name;
        CreateLogicalTrack("A", piano.Id).Prepare(p).Apply(p);
        var first = p.Tracks[0].Id;
        DuplicateLogicalTrackAndShareState(first, "B").Prepare(p).Apply(p);
        CreatePureMidiTrackWithNewRoot("M").Prepare(p).Apply(p);
        CreatePureMidiTrackWithNewRoot("N").Prepare(p).Apply(p);
        var midi = p.PureMidiTracks[0].Id;
        var mid2 = p.PureMidiTracks[1].Id;
        var snapshot = TrackRow.Read(p);
        var dialog = Open(first, midi);
        Grid FieldRow(string name) => dialog.Fields.Children.OfType<Grid>().Single(g => Equals(name, g.Tag));
        void Toggle(string name) => FieldRow(name).Children.OfType<Button>().Single()
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ComboBox Combo(string name) => FieldRow(name).Children.OfType<ComboBox>().Single();
        void Resize(double height)
        {
            var content = Assert.IsAssignableFrom<FrameworkElement>(dialog.Content);
            var size = new Size(dialog.MinWidth, height);
            content.Measure(size);
            content.Arrange(new Rect(size));
            content.UpdateLayout();
            Assert.InRange(dialog.PreviewPanel.TranslatePoint(new Point(0, dialog.PreviewPanel.ActualHeight), content).Y,
                height - 76, height - 74);
            Assert.True(dialog.Results.ActualHeight >= 60);
            Assert.True(dialog.EditorScroll.ScrollableHeight == 0,
                $"Form height {dialog.EditorScroll.ExtentHeight}, available {dialog.EditorScroll.ViewportHeight}");
        }

        TrackPropertiesDialog Open(params MidoraId[] ids)
        {
            var target = new TrackPropertiesDialog(p, new TrackBatch(p, ids),
                _ => throw new InvalidOperationException("No write before OK."), plan => plan.Warnings.ToArray());
            var content = Assert.IsAssignableFrom<FrameworkElement>(target.Content);
            content.Measure(new(630, 640));
            content.Arrange(new Rect(0, 0, 630, 640));
            Assert.False(target.PreviewPlan!.Changed);
            return target;
        }

        Assert.Equal(2, dialog.Fields.Children.Count);
        Assert.Null(dialog.Draft().Coloring);
        Assert.Null(dialog.Draft().Naming);
        Toggle("Name");
        var panel = FieldRow("Name").Children.OfType<StackPanel>().Single();
        panel.Children.OfType<ComboBox>().Single().SelectedIndex = 2;
        Descendants<TextBox>(panel.Children.OfType<UniformGrid>().Single()).First().Text = "P";
        Assert.Equal("P01", dialog.PreviewPlan!.Result[0].Name);
        Assert.Equal("P02", dialog.PreviewPlan.Result[2].Name);
        Toggle("Name");
        Assert.False(dialog.PreviewPlan!.Changed);
        Toggle("Color");
        Assert.NotNull(dialog.Draft().Coloring);
        Toggle("Color");
        Assert.False(dialog.PreviewPlan!.Changed);

        // Preview rows have no selection container. A long result still scrolls independently.
        var results = Assert.IsType<ItemsControl>(dialog.Results);
        Assert.False(results.Focusable);
        Resize(dialog.MinHeight);
        double smallHeight = results.ActualHeight;
        Resize(dialog.MinHeight + 300);
        Assert.InRange(results.ActualHeight - smallHeight, 299, 301);
        results.ItemsSource = Enumerable.Repeat(results.Items[0], 100).ToArray();
        Resize(dialog.MinHeight);
        results.UpdateLayout();
        var scroll = Assert.Single(Descendants<ScrollViewer>(results));
        Assert.True(scroll.ScrollableHeight > 0);
        var row = Assert.IsType<ContentPresenter>(results.ItemContainerGenerator.ContainerFromIndex(0));
        Assert.False(Assert.Single(Descendants<DockPanel>(row)).IsHitTestVisible);
        Assert.Null(results.ItemContainerGenerator.ContainerFromIndex(99));
        scroll.ScrollToEnd();
        results.UpdateLayout();
        Assert.True(scroll.VerticalOffset > 0);
        Assert.NotNull(results.ItemContainerGenerator.ContainerFromIndex(99));
        dialog.Close();

        dialog = Open(first);
        Resize(dialog.MinHeight);
        Assert.Equal(new TrackPropertyDraft(), dialog.Draft());
        Combo("Binding").SelectedIndex = 2;
        Assert.Null(dialog.PreviewPlan);
        dialog.Scopes.Children.OfType<ComboBox>().Single().SelectedIndex = 2;
        Assert.Equal(other.Id, dialog.PreviewPlan!.Result[1].Definition);
        dialog.Scopes.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        Assert.Equal(piano.Id, dialog.PreviewPlan!.Result[1].Definition);
        Toggle("Binding");
        Assert.False(dialog.PreviewPlan!.Changed);
        dialog.Close();

        dialog = Open(midi);
        Assert.Equal(new TrackPropertyDraft(), dialog.Draft());
        Combo("Routing").SelectedIndex = 1;
        Resize(dialog.MinHeight);
        Assert.True(dialog.Draft().Routing!.Routing == TrackRouting.Fixed);
        Toggle("Routing");
        Assert.Equal(new TrackPropertyDraft(), dialog.Draft());
        dialog.Close();

        dialog = Open(midi, mid2);
        Resize(dialog.MinHeight);
        double normalHeight = dialog.Results.ActualHeight;
        Toggle("Name");
        FieldRow("Name").Children.OfType<StackPanel>().Single().Children.OfType<ComboBox>().Single().SelectedIndex = 2;
        Resize(dialog.MinHeight);
        Assert.True(dialog.Results.ActualHeight < normalHeight);
        Toggle("Name");
        Resize(dialog.MinHeight);
        Assert.Equal(normalHeight, dialog.Results.ActualHeight);
        Toggle("Port");
        Assert.Null(dialog.PreviewPlan);
        Toggle("Channel");
        Assert.NotNull(dialog.PreviewPlan);
        Toggle("Routing");
        Combo("Routing").SelectedIndex = 2;
        Combo("Channel").SelectedItem = 16;
        Assert.Equal(2, dialog.PreviewPlan!.Result[3].Route!.Value.Port);
        Toggle("Channel");
        Assert.Null(dialog.PreviewPlan);
        Toggle("Port");
        Toggle("Routing");
        Assert.False(dialog.PreviewPlan!.Changed);
        dialog.Close();
        Assert.Equal(snapshot, TrackRow.Read(p));

        // Partial groups are unbounded. They may scroll above the preview, never around it.
        var members = new List<MidoraId>();
        for (int i = 0; i < 16; i++)
        {
            CreateLogicalTrack($"Member {i}", piano.Id).Prepare(p).Apply(p);
            members.Add(p.Tracks[^1].Id);
            DuplicateLogicalTrackAndShareState(members[^1], $"Peer {i}").Prepare(p).Apply(p);
        }
        dialog = Open(members.ToArray());
        Toggle("Binding");
        Combo("Binding").SelectedIndex = 2;
        dialog.ScopeActions.Children.OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog.EditorScroll.UpdateLayout();
        Assert.Equal(16, dialog.Scopes.Children.OfType<ComboBox>().Count());
        Assert.NotNull(dialog.PreviewPlan);
        Assert.True(dialog.EditorScroll.ScrollableHeight > 0);
        Assert.True(dialog.Results.ActualHeight >= 60);
        var preview = Assert.Single(Descendants<ScrollViewer>(dialog.Results));
        Assert.True(preview.ScrollableHeight > 0);
        dialog.EditorScroll.ScrollToEnd();
        dialog.EditorScroll.UpdateLayout();
        Assert.True(dialog.EditorScroll.VerticalOffset > 0);
        Assert.Equal(0, preview.VerticalOffset);
        preview.ScrollToEnd();
        preview.UpdateLayout();
        Assert.NotNull(dialog.Results.ItemContainerGenerator.ContainerFromIndex(dialog.Results.Items.Count - 1));
        dialog.Close();
    }
}
