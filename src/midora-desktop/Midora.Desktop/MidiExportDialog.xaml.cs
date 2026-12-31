using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Midora.Application;
using Midora.MidiExport;
using Midora.Domain;

namespace Midora.Desktop;

public partial class MidiExportDialog : Window
{
    public MidiExportDialog(
        MidoraProject project,
        string? initialDirectory)
    {
        ArgumentNullException.ThrowIfNull(project);
        InitializeComponent();
        ModeBox.ItemsSource = Enum.GetValues<MidiExportMode>();
        RoutingBox.ItemsSource = Enum.GetValues<MidiExportRoutingStrategy>();
        ModeBox.SelectedItem = MidiExportMode.WholeProject;
        RoutingBox.SelectedItem = MidiExportRoutingStrategy.Compact;
        StartTickBox.Text = "0";
        EndTickBox.Text = string.Empty;
        ReadmeCheck.IsChecked = true;
        WarningsCheck.IsChecked = false;
        SelectedTracksCheck.IsChecked = false;
        TrackRows = TrackSelectionRow.ForExport(project);
        OutputDirectoryBox.Text = initialDirectory ?? string.Empty;
        DataContext = this;
    }

    public DesktopMidiExportOptions? Options { get; private set; }
    public IReadOnlyList<TrackSelectionRow> TrackRows { get; }

    private void OnTitleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void OnTrackListPreviewMouseWheel(object sender, MouseWheelEventArgs e) =>
        ListBoxWheelScroll.ScrollOneItemPerNotch(TrackListBox, e);

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        FilePicker dialog = new(FilePickerPurpose.MidiExport, PickerKind.Folder)
        {
            Title = "Select MIDI Export Directory",
            FallbackDirectory = OutputDirectoryBox.Text
        };
        if (dialog.Pick(this)) OutputDirectoryBox.Text = dialog.FileName;
    }

    private void OnModeChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (RoutingBox is not null)
        {
            RoutingBox.IsEnabled = ModeBox.SelectedItem is not MidiExportMode.PerPort;
        }
    }

    private void OnReviewClick(object sender, RoutedEventArgs e)
    {
        ValidationText.Text = string.Empty;
        if (!Directory.Exists(OutputDirectoryBox.Text))
        {
            ValidationText.Text = "Select an existing output directory.";
            return;
        }
        if (!long.TryParse(StartTickBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out long start)
            || start < 0)
        {
            ValidationText.Text = "Start tick must be a non-negative integer.";
            return;
        }
        long? end = null;
        if (!string.IsNullOrWhiteSpace(EndTickBox.Text))
        {
            if (!long.TryParse(EndTickBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed)
                || parsed <= start)
            {
                ValidationText.Text = "End tick must be an integer greater than the start tick.";
                return;
            }
            end = parsed;
        }
        HashSet<MidoraId>? selectedTrackIds = SelectedTracksCheck.IsChecked == true
            ? TrackRows.Where(item => item.IsSelected).Select(item => item.Id).ToHashSet()
            : null;
        if (selectedTrackIds is { Count: 0 })
        {
            ValidationText.Text = "Check at least one Track, or disable explicit Track selection.";
            return;
        }
        Options = new(
            (MidiExportMode)ModeBox.SelectedItem,
            ModeBox.SelectedItem is MidiExportMode.PerPort
                ? MidiExportRoutingStrategy.Preserve
                : (MidiExportRoutingStrategy)RoutingBox.SelectedItem,
            OutputDirectoryBox.Text,
            start,
            end,
            ReadmeCheck.IsChecked == true,
            WarningsCheck.IsChecked == true,
            SelectedTrackIds: selectedTrackIds);
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
