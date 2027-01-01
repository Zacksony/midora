using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Midora.Application;
using Midora.MidiExport;
using Midora.Domain;
using Midora.OutputPlanning;

namespace Midora.Desktop;

public partial class MidiExportDialog : Window
{
    public MidiExportDialog(
        MidoraProject project,
        string? initialDirectory,
        string? currentProjectPath = null)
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
        var names = InitialReleaseOutputNaming.PlanWholeProjectMidi(
            project.Metadata.ProjectName, Path.GetFileNameWithoutExtension(currentProjectPath), includeReadme: false);
        string? name = names.Targets.FirstOrDefault()?.FileName;
        ModeBox.SelectionChanged += (_, _) => ShowTarget();
        OutputDirectoryBox.TextChanged += (_, _) => ShowTarget();
        OutputDirectoryBox.Text = initialDirectory ?? string.Empty;
        ShowTarget();

        void ShowTarget()
        {
            string directory = OutputDirectoryBox.Text;
            string? path = ModeBox.SelectedItem is MidiExportMode.WholeProject && name is not null
                ? Path.Join(directory, name) : null;
            TargetPath.Visibility = path is null ? Visibility.Collapsed : Visibility.Visible;
            TargetPath.Text = path;
            TargetPath.ToolTip = path;
        }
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

    private void OnReviewClick(object sender, RoutedEventArgs e)
    {
        if (TryFreezeOptions()) DialogResult = true;
    }

    internal bool TryFreezeOptions()
    {
        Options = null;
        ValidationText.Text = string.Empty;
        if (!Path.IsPathFullyQualified(OutputDirectoryBox.Text))
        {
            ValidationText.Text = "Enter the full path of an output directory.";
            return false;
        }
        if (!long.TryParse(StartTickBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out long start)
            || start < 0)
        {
            ValidationText.Text = "Start tick must be a non-negative integer.";
            return false;
        }
        long? end = null;
        if (!string.IsNullOrWhiteSpace(EndTickBox.Text))
        {
            if (!long.TryParse(EndTickBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed)
                || parsed < start)
            {
                ValidationText.Text = "End tick must be an integer at or after the start tick.";
                return false;
            }
            end = parsed;
        }
        HashSet<MidoraId>? selectedTrackIds = SelectedTracksCheck.IsChecked == true
            ? TrackRows.Where(item => item.IsSelected).Select(item => item.Id).ToHashSet()
            : null;
        if (selectedTrackIds is { Count: 0 })
        {
            ValidationText.Text = "Check at least one Track, or disable explicit Track selection.";
            return false;
        }
        Options = new(
            (MidiExportMode)ModeBox.SelectedItem,
            (MidiExportRoutingStrategy)RoutingBox.SelectedItem,
            OutputDirectoryBox.Text,
            start,
            end,
            ReadmeCheck.IsChecked == true,
            WarningsCheck.IsChecked == true,
            SelectedTrackIds: selectedTrackIds);
        return true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
