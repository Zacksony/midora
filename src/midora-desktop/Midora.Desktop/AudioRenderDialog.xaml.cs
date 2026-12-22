using System.Globalization;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Midora.Application;
using Midora.Domain;

namespace Midora.Desktop;

public partial class AudioRenderDialog : Window
{
    private readonly string _suggestedWholeMixName;

    public AudioRenderDialog(
        MidoraProject project,
        string initialDirectory,
        string suggestedWholeMixName)
    {
        ArgumentNullException.ThrowIfNull(project);
        InitializeComponent();
        _suggestedWholeMixName = suggestedWholeMixName;
        ModeBox.ItemsSource = Enum.GetValues<AudioRenderMode>();
        ModeBox.SelectedItem = AudioRenderMode.WholeMix;
        SampleRateBox.Text = AudioRenderSettingsPolicy.DefaultSampleRate.ToString(CultureInfo.InvariantCulture);
        VoicesBox.Text = AudioRenderSettingsPolicy.DefaultSampleVoicesPerUnitStream.ToString(CultureInfo.InvariantCulture);
        StartTickBox.Text = "0";
        EndTickBox.Text = string.Empty;
        SelectedTracksCheck.IsChecked = false;
        LogicalTrack[] trackArray = project.LogicalTracksInArrangementOrder().ToArray();
        for (int index = 0; index < trackArray.Length; index++)
        {
            LogicalTrack track = trackArray[index];
            TrackRows.Add(new(
                track.Id,
                "Logical · " + (string.IsNullOrWhiteSpace(track.Name) ? $"Logical Track {index + 1}" : track.Name),
                isSelected: true,
                isPureMidi: false));
        }
        PureMidiTrack[] midiTrackArray = project.PureMidiTracksInArrangementOrder().ToArray();
        for (int index = 0; index < midiTrackArray.Length; index++)
        {
            PureMidiTrack track = midiTrackArray[index];
            TrackRows.Add(new(
                track.Id,
                "MIDI · " + (string.IsNullOrWhiteSpace(track.Name) ? $"MIDI Track {index + 1}" : track.Name),
                isSelected: true,
                isPureMidi: true));
        }
        OutputPathBox.Text = Path.Combine(initialDirectory, suggestedWholeMixName);
        DataContext = this;
    }

    public DesktopAudioRenderOptions? Options { get; private set; }
    public ObservableCollection<TrackSelectionRow> TrackRows { get; } = [];

    private void OnTitleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void OnTrackListPreviewMouseWheel(object sender, MouseWheelEventArgs e) =>
        ListBoxWheelScroll.ScrollOneItemPerNotch(TrackListBox, e);

    private void OnModeChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (OutputPathBox is null || ModeBox.SelectedItem is not AudioRenderMode mode) return;
        System.ComponentModel.ICollectionView trackView =
            System.Windows.Data.CollectionViewSource.GetDefaultView(TrackRows);
        trackView.Filter = value => value is TrackSelectionRow row
            && (mode == AudioRenderMode.WholeMix || !row.IsPureMidi);
        trackView.Refresh();
        // The suggested file need not exist yet. Switching between file and
        // directory targets must not treat its filename as a folder.
        string current = OutputPathBox.Text;
        if (current.Length == 0) return;
        OutputPathBox.Text = mode == AudioRenderMode.WholeMix
            ? Path.Combine(current, _suggestedWholeMixName)
            : Path.GetDirectoryName(current) ?? string.Empty;
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        if (ModeBox.SelectedItem is AudioRenderMode.WholeMix)
        {
            FilePicker dialog = new(FilePickerPurpose.AudioRender, PickerKind.Save)
            {
                Title = "Select Whole Mix WAVE Target",
                Filter = "WAVE audio (*.wav)|*.wav",
                DefaultExt = ".wav",
                SuggestedName = _suggestedWholeMixName,
                FallbackDirectory = Path.GetDirectoryName(OutputPathBox.Text)
            };
            if (dialog.Pick(this)) OutputPathBox.Text = dialog.FileName;
        }
        else
        {
            FilePicker dialog = new(FilePickerPurpose.AudioRender, PickerKind.Folder)
            {
                Title = "Select Per Logical Track Audio Directory",
                Multiselect = false,
                FallbackDirectory = OutputPathBox.Text
            };
            if (dialog.Pick(this)) OutputPathBox.Text = dialog.FileName;
        }
    }

    private void OnReviewClick(object sender, RoutedEventArgs e)
    {
        ValidationText.Text = string.Empty;
        if (string.IsNullOrWhiteSpace(OutputPathBox.Text))
        {
            ValidationText.Text = "Select an output target.";
            return;
        }
        if (!long.TryParse(StartTickBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out long start) || start < 0)
        {
            ValidationText.Text = "Start tick must be a non-negative integer.";
            return;
        }
        long? end = null;
        if (!string.IsNullOrWhiteSpace(EndTickBox.Text))
        {
            if (!long.TryParse(EndTickBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) || value <= start)
            {
                ValidationText.Text = "End tick must be an integer greater than start tick.";
                return;
            }
            end = value;
        }
        if (!int.TryParse(SampleRateBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int sampleRate)
            || sampleRate is < AudioRenderSettingsPolicy.MinimumSampleRate or > AudioRenderSettingsPolicy.MaximumSampleRate)
        {
            ValidationText.Text = "Sample rate must be an integer from 8,000 through 192,000 Hz.";
            return;
        }
        if (!int.TryParse(VoicesBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int voices)
            || voices is < AudioRenderSettingsPolicy.MinimumSampleVoicesPerUnitStream or > AudioRenderSettingsPolicy.MaximumSampleVoicesPerUnitStreamLimit)
        {
            ValidationText.Text = "Maximum sample voices must be an integer from 1 through 16,777,216.";
            return;
        }
        AudioRenderMode mode = (AudioRenderMode)ModeBox.SelectedItem;
        HashSet<MidoraId>? selectedTrackIds = SelectedTracksCheck.IsChecked == true
            ? TrackRows
                .Where(item => item.IsSelected && (mode == AudioRenderMode.WholeMix || !item.IsPureMidi))
                .Select(item => item.Id)
                .ToHashSet()
            : null;
        if (selectedTrackIds is { Count: 0 })
        {
            ValidationText.Text = mode == AudioRenderMode.WholeMix
                ? "Check at least one Logical or Pure MIDI Track, or disable explicit Track selection."
                : "Check at least one Logical Track, or disable explicit Track selection.";
            return;
        }
        Options = new(
            mode,
            OutputPathBox.Text,
            start,
            end,
            sampleRate,
            voices,
            WarningsCheck.IsChecked == true,
            SelectedTrackIds: selectedTrackIds);
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
