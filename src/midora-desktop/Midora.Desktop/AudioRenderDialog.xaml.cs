using System.Globalization;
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
        SampleRateBox.Text = AudioRenderSettingsPolicy.DefaultSampleRate.ToString(CultureInfo.InvariantCulture);
        VoicesBox.Text = AudioRenderSettingsPolicy.DefaultSampleVoicesPerUnitStream.ToString(CultureInfo.InvariantCulture);
        StartTickBox.Text = "0";
        EndTickBox.Text = string.Empty;
        SelectedTracksCheck.IsChecked = false;
        TrackRows = TrackSelectionRow.ForExport(project);
        OutputPathBox.Text = Path.Combine(initialDirectory, suggestedWholeMixName);
        DataContext = this;
    }

    public DesktopAudioRenderOptions? Options { get; private set; }
    public IReadOnlyList<TrackSelectionRow> TrackRows { get; }

    private void OnTitleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void OnTrackListPreviewMouseWheel(object sender, MouseWheelEventArgs e) =>
        ListBoxWheelScroll.ScrollOneItemPerNotch(TrackListBox, e);

    private void OnBrowseClick(object sender, RoutedEventArgs e)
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

    private void OnReviewClick(object sender, RoutedEventArgs e)
    {
        ValidationText.Text = string.Empty;
        if (string.IsNullOrWhiteSpace(OutputPathBox.Text))
        {
            ValidationText.Text = "Select a WAV file.";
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
        HashSet<MidoraId>? selectedTrackIds = SelectedTracksCheck.IsChecked == true
            ? TrackRows
                .Where(item => item.IsSelected)
                .Select(item => item.Id)
                .ToHashSet()
            : null;
        if (selectedTrackIds is { Count: 0 })
        {
            ValidationText.Text = "Check at least one Track, or disable explicit Track selection.";
            return;
        }
        Options = new(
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
