using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Midora.Compiler;
using Midora.Desktop.Presentation.Interaction;
using Midora.MidiExport;

namespace Midora.Desktop;

public partial class MidiExportReviewDialog : Window
{
    private readonly PreparedDesktopMidiExport _prepared;
    private VirtualDiagnosticRows _rows;

    internal MidiExportReviewDialog(PreparedDesktopMidiExport prepared)
    {
        _prepared = prepared;
        var plan = prepared.OutputPlan;
        var compilation = prepared.Compilation;
        _rows = new(new ReviewDiagnostics(plan.Diagnostics, compilation.Diagnostics), isCurrent: true);
        InitializeComponent();
        OutputList.ItemsSource = plan.Targets;
        if (compilation.UnassignedArchiveSourceKey is string key
            && plan.Targets.FirstOrDefault(t => t.SourceKey == key) is { } archive)
        {
            ArchiveDescription.Text = $"Archived in {archive.FileName} only. No Port or Channel assigned.";
            ArchiveList.ItemsSource = compilation.Tracks.Where(t => t.IsUnassigned).ToArray();
        }
        else
        {
            ArchivePanel.Visibility = Visibility.Collapsed;
            ArchiveWidth.Width = new(0);
        }
        foreach (var list in new[] { OutputList, ArchiveList, DiagnosticList })
            ScrollViewerWheelRouter.SetUseSingleItemWheel(list, true);
        var warnings = CompilerDiagnosticList.CountSeverity(compilation.Diagnostics, DiagnosticSeverity.Warning);
        Summary.Text = compilation.BlockedByWarnings
            ? $"Export blocked by the warning policy. {warnings:N0} warning(s). Nothing will be written."
            : !prepared.Succeeded ? "Export blocked. Review the diagnostics below. Nothing will be written."
            : $"{plan.Targets.Count} file(s)   ·   {warnings:N0} warning(s)   ·   {compilation.Routing} routing";
        if (!prepared.Succeeded)
            Summary.Foreground = (System.Windows.Media.Brush)FindResource("Brush.Red.Hover");
        OverwriteBox.Visibility = prepared.Succeeded && plan.RequiresOverwriteAuthorization
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateStart();
        ShowDiagnostics();
    }

    internal DiagnosticRow? SourceRequest { get; private set; }
    internal bool OverwriteAuthorized => _prepared.OutputPlan.RequiresOverwriteAuthorization && OverwriteBox.IsChecked == true;
    private bool MayStart => _prepared.Succeeded
        && (!_prepared.OutputPlan.RequiresOverwriteAuthorization || OverwriteAuthorized);

    private void ShowDiagnostics()
    {
        if (_rows.TotalCount == 0)
        {
            DiagnosticHeight.Height = new(0);
            DiagnosticPanel.Visibility = Visibility.Collapsed;
            return;
        }
        DiagnosticHeader.Text = $"DIAGNOSTICS  ·  {_rows.TotalCount:N0}"
            + (_rows.IsPaged ? $"  ·  {_rows.PageIndex + 1:N0} / {_rows.PageCount:N0}" : "");
        Paging.Visibility = _rows.IsPaged ? Visibility.Visible : Visibility.Collapsed;
        PreviousButton.IsEnabled = _rows.PageIndex > 0;
        NextButton.IsEnabled = _rows.PageIndex + 1 < _rows.PageCount;
        DiagnosticList.ItemsSource = _rows;
        DiagnosticList.SelectedIndex = 0;
        DiagnosticList.ScrollIntoView(_rows[0]);
    }

    private void OnPage(object sender, RoutedEventArgs e)
    {
        _rows = _rows.GetPage(_rows.PageIndex + (sender == NextButton ? 1 : -1));
        ShowDiagnostics();
    }

    private void OnSelected(object sender, SelectionChangedEventArgs e)
    {
        if (DiagnosticList.SelectedItem is not DiagnosticRow row) { GoButton.IsEnabled = false; return; }
        var s = row.SourceReference;
        GoButton.IsEnabled = row.IsProjectState || s.SegmentId != default || s.TrackId != default
            || s.EventInstrumentId != default || s.PureMidiTrackId != default || s.MidiChannelRootId != default
            || s.SourceEventId != default || s.Tick > 0;
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject origin
            && ItemsControl.ContainerFromElement(DiagnosticList, origin) is ListBoxItem)
            OnGoToSource(sender, e);
    }

    private void OnGoToSource(object sender, RoutedEventArgs e)
    {
        if (!GoButton.IsEnabled || DiagnosticList.SelectedItem is not DiagnosticRow row) return;
        SourceRequest = row;
        DialogResult = false;
    }

    private void UpdateStart() => StartButton.IsEnabled = MayStart;
    private void OnAuthorization(object sender, RoutedEventArgs e) => UpdateStart();
    private void OnStart(object sender, RoutedEventArgs e)
    {
        if (MayStart) DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
    private void OnTitleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    // Prefix path errors without copying or truncating a potentially Int64-sized sequence.
    private sealed class ReviewDiagnostics(IReadOnlyList<MidiExportOutputPlanDiagnostic> planning,
        ICompilerDiagnosticSequence compilation) : ICompilerDiagnosticSequence
    {
        public long Count => checked(compilation.Count + planning.Count);
        public CompilerDiagnostic this[long index] => index >= planning.Count ? compilation[index - planning.Count]
            : new(planning[(int)index].Code, DiagnosticSeverity.Error, planning[(int)index].Message, new(Tick: -1));
        public IEnumerator<CompilerDiagnostic> GetEnumerator()
        {
            for (long i = 0; i < Count; i++) yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
