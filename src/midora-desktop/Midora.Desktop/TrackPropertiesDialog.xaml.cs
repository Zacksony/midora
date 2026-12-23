using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Midora.Application;
using Midora.Desktop.Presentation.Controls;
using Midora.Domain;

namespace Midora.Desktop;

public partial class TrackPropertiesDialog : Window
{
    private readonly TrackBatch _batch;
    private readonly Action<TrackBatchPlan> _commit;
    private readonly Func<TrackBatchPlan, string[]> _explain;
    private readonly TrackPropertyDraft? _preset;
    private readonly Dictionary<MidoraId, MidoraColor> _colors;
    private readonly int _seed = Random.Shared.Next();
    private readonly Dictionary<MidoraId, ComboBox> _choices = [];
    private IReadOnlyList<TrackScope> _scopes = [];
    private bool _loading = true;
    private readonly bool _multiple;
    private TrackBatchPlan? _plan;
    private string[] _warnings = [];
    private sealed record PreviewRow(string Label, SolidColorBrush? Swatch = null, bool IsError = false);
    private sealed record ColorChoice(TrackColorStyle Style, string Label);
    private sealed record InstrumentChoice(MidoraId? Id, string Label);

    internal TrackPropertiesDialog(MidoraProject project, TrackBatch batch, Action<TrackBatchPlan> commit,
        Func<TrackBatchPlan, string[]> explain, TrackPropertyDraft? preset = null)
    {
        _batch = batch;
        _commit = commit;
        _explain = explain;
        _preset = preset;
        _colors = project.EventInstruments.ToDictionary(i => i.Id, i => i.Color);
        _multiple = batch.Selected.Count > 1;
        InitializeComponent();
        var tracks = batch.Selected;
        Title = TitleText.Text = preset != null ? "Review Track Changes" :
            _multiple ? $"Track Properties · {tracks.Count:N0} Tracks" :
            tracks[0].Logical ? "Logical Track Properties" : "MIDI Track Properties";
        Instructions.Text = preset != null ? "Check the resulting track and group assignments." :
            _multiple ? "Use + to edit a field for all selected tracks. Restore keeps each original value." :
            batch.Describe(tracks[0]);
        if (preset == null)
        {
            AddAppearance();
            if (tracks.All(t => t.Logical)) AddInstrument(project);
            if (tracks.All(t => !t.Logical)) AddRoute();
        }
        _loading = false;
        RefreshPlan();
    }

    private readonly ComboBox _naming = new(), _coloring = new(), _instrument = new();
    private readonly ComboBox _routing = new(), _port = new(), _channel = new(), _mode = new();
    private readonly TextBox _prefix = new(), _suffix = new(), _start = new(), _digits = new();
    private MidoraColor _color;
    private readonly Button _picker = new();
    private readonly Dictionary<string, Field> _fields = [];

    private sealed record Field(Grid Container, FrameworkElement Inputs, Button Toggle, TextBlock Summary);

    private void AddField(string key, string label, string summary, FrameworkElement inputs, Action reset)
    {
        var row = new Grid { Margin = new(0, 4, 0, 4), Tag = key };
        row.ColumnDefinitions.Add(new() { Width = new(150) });
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var caption = Caption(label);
        row.Children.Add(caption);
        var initial = new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var icon = new FluentIcon { Width = 14, Height = 14 };
        var action = new Button { Width = 30, Height = 30, Padding = new(0), Content = icon, Margin = new(6, 0, 0, 0) };
        action.SetResourceReference(StyleProperty, "Button.Ghost");
        Grid.SetColumn(action, 2);
        Grid.SetColumn(inputs, 1);
        Grid.SetColumn(initial, 1);
        row.Children.Add(initial);
        row.Children.Add(inputs);
        row.Children.Add(action);
        Fields.Children.Add(row);
        _fields.Add(key, new(row, inputs, action, initial));

        void Display(bool edit)
        {
            initial.Visibility = Visible(!edit);
            inputs.Visibility = Visible(edit);
            inputs.IsEnabled = edit;
            icon.SetResourceReference(FluentIcon.DataProperty, edit ? "Fluent.ArrowUndo20Regular" : "Fluent.Add20Regular");
            action.ToolTip = edit ? "Restore original value" : "Edit for all selected tracks";
        }
        reset();
        Display(!_multiple);
        action.Click += (_, _) =>
        {
            _loading = true;
            try { reset(); Display(!_multiple || !inputs.IsEnabled); }
            finally { _loading = false; }
            RefreshPlan();
        };
    }

    private static TextBlock Caption(string value)
    {
        var text = new TextBlock { Text = value, Margin = new(0, 0, 8, 0),
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(StyleProperty, "Text.Caption");
        return text;
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private static string Summary(IEnumerable<string> values) =>
        values.Distinct().Take(2).ToArray() is [var value] ? value : "Mixed";

    private void Listen(params ComboBox[] controls)
    {
        foreach (var box in controls) box.SelectionChanged += (_, _) => RefreshPlan();
    }

    private bool Editing(string field) => _fields.TryGetValue(field, out var row) && row.Inputs.IsEnabled;
    private static SolidColorBrush Swatch(MidoraColor c) => new(Color.FromRgb(c.Red, c.Green, c.Blue));
    private MidoraColor Resolve(TrackRow t) => t.Color ??
        (t.Definition is { } id ? _colors.GetValueOrDefault(id, MidoraColor.DefaultInstrument) : MidoraColor.DefaultInstrument);

    private void AddAppearance()
    {
        var tracks = _batch.Selected;
        var first = tracks[0];
        var names = new StackPanel();
        _naming.ItemsSource = new[] { "Replace", "Prefix + original name + suffix", "Base + number + suffix" };
        _naming.Margin = new(0, 0, 0, 4);
        _naming.Visibility = Visible(_multiple);
        names.Children.Add(_naming);
        var numbers = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 4, 0, 4) };
        _start.Width = 90;
        _start.Margin = new(0, 0, 14, 0);
        _digits.Width = 60;
        numbers.Children.Add(Caption("Start"));
        numbers.Children.Add(_start);
        numbers.Children.Add(Caption("Min. digits"));
        numbers.Children.Add(_digits);
        var textLabel = Caption("");
        var suffixLabel = Caption("Suffix");
        var nameParts = new UniformGrid { Rows = 1 };
        var suffix = new StackPanel { Margin = new(8, 0, 0, 0), Children = { suffixLabel, _suffix } };
        nameParts.Children.Add(new StackPanel { Children = { textLabel, _prefix } });
        nameParts.Children.Add(suffix);
        names.Children.Add(nameParts);
        names.Children.Add(numbers);
        _suffix.ToolTip = "Suffix";
        foreach (var box in new[] { _prefix, _suffix, _start, _digits }) box.TextChanged += (_, _) => RefreshPlan();
        _naming.SelectionChanged += (_, _) =>
        {
            numbers.Visibility = Visible(_naming.SelectedIndex == 2);
            textLabel.Visibility = suffix.Visibility = Visible(_naming.SelectedIndex > 0);
            textLabel.Text = _naming.SelectedIndex == 2 ? "Base name" : "Prefix";
            _prefix.ToolTip = _naming.SelectedIndex switch { 1 => "Prefix", 2 => "Base name", _ => "Name" };
            RefreshPlan();
        };
        AddField("Name", "NAME", Summary(tracks.Select(t => t.Name)), names, () =>
        {
            _prefix.Text = _multiple ? "" : first.Name;
            _suffix.Text = "";
            _start.Text = "1";
            _digits.Text = "2";
            _naming.SelectedIndex = _multiple ? 1 : 0;
        });

        var colors = new DockPanel();
        _coloring.DisplayMemberPath = nameof(ColorChoice.Label);
        _coloring.Items.Add(new ColorChoice(TrackColorStyle.Set, "Set color"));
        bool inherit = tracks.All(t => t.Logical);
        if (inherit) _coloring.Items.Add(new ColorChoice(TrackColorStyle.Inherit, "Use instrument color"));
        if (_multiple)
        {
            _coloring.Items.Add(new ColorChoice(TrackColorStyle.RandomTrack, "Random per track"));
            _coloring.Items.Add(new ColorChoice(TrackColorStyle.RandomGroup, "Random per instrument / channel"));
        }
        _picker.Margin = new(6, 0, 0, 0);
        DockPanel.SetDock(_picker, Dock.Right);
        colors.Children.Add(_picker);
        colors.Children.Add(_coloring);
        void PaintPicker()
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new Border { Width = 14, Height = 14, Background = Swatch(_color), Margin = new(0, 0, 6, 0) });
            content.Children.Add(new TextBlock { Text = $"#{_color.Red:X2}{_color.Green:X2}{_color.Blue:X2}" });
            _picker.Content = content;
        }
        _picker.Click += (_, _) =>
        {
            var picker = new ColorPickerDialog(_color.Red, _color.Green, _color.Blue) { Owner = this };
            if (picker.ShowDialog() != true) return;
            _color = new(picker.Red, picker.Green, picker.Blue);
            _pickedColor = true;
            PaintPicker();
            RefreshPlan();
        };
        _coloring.SelectionChanged += (_, _) =>
        {
            _picker.Visibility = Visible(_coloring.SelectedIndex == 0);
            RefreshPlan();
        };
        AddField("Color", "COLOR", Summary(tracks.Select(t => t.Color is { } c
            ? $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}" : t.Logical ? "Inherited" : "Default")), colors, () =>
        {
            _color = Resolve(first);
            _pickedColor = false;
            _coloring.SelectedIndex = !_multiple && inherit && first.Color == null ? 1 : 0;
            PaintPicker();
        });
    }

    private bool _pickedColor;
    private void AddInstrument(MidoraProject project)
    {
        var choices = project.EventInstruments.Select((i, index) =>
            new InstrumentChoice(i.Id, $"{index + 1}. {(string.IsNullOrWhiteSpace(i.Name) ? "Unnamed Event Instrument" : i.Name)}"))
            .ToList();
        choices.Insert(0, new(null, "Unbound"));
        _instrument.ItemsSource = choices;
        _instrument.DisplayMemberPath = nameof(InstrumentChoice.Label);
        var names = choices.Skip(1).ToDictionary(c => c.Id!.Value, c => c.Label);
        var definitions = _batch.Selected.Select(t => t.Definition).Distinct().ToArray();
        MidoraId? initial = definitions.Length == 1 ? definitions[0] : null;
        AddField("Binding", "EVENT INSTRUMENT",
            definitions.Length > 1 ? "Mixed" : initial is { } id ? names.GetValueOrDefault(id, "Missing") : "Unbound",
            _instrument, () => _instrument.SelectedIndex = definitions.Length != 1 ? -1 : choices.FindIndex(c => c.Id == initial));
        Listen(_instrument);
    }

    private void AddRoute()
    {
        var routes = _batch.Selected.Select(t => t.Route!.Value).ToArray();
        _routing.ItemsSource = _multiple ? new[] { "Auto", "Fixed", "Consecutive from Port / Channel" } : new[] { "Auto", "Fixed" };
        _mode.ItemsSource = Enum.GetValues<MidiChannelMode>();
        _port.ItemsSource = _channel.ItemsSource = Enumerable.Range(1, 16).ToArray();
        string SummaryPart(Func<TrackRoute, int> read) =>
            Summary(routes.Select(r => r.Fixed ? read(r).ToString(CultureInfo.InvariantCulture) : "Auto"));
        AddField("Routing", "ROUTING", Summary(routes.Select(r => r.Fixed ? "Fixed" : "Auto")), _routing,
            () => _routing.SelectedIndex = routes.All(r => r.Fixed) ? 1 : 0);
        AddField("Port", "PORT", SummaryPart(r => r.Port), _port,
            () => _port.SelectedItem = routes.All(r => r.Fixed && r.Port == routes[0].Port) ? routes[0].Port : 1);
        AddField("Channel", "CHANNEL", SummaryPart(r => r.Channel), _channel,
            () => _channel.SelectedItem = routes.All(r => r.Fixed && r.Channel == routes[0].Channel) ? routes[0].Channel : 1);
        AddField("Mode", "CHANNEL MODE", Summary(routes.Select(r => r.Mode.ToString())), _mode,
            () => _mode.SelectedItem = routes[0].Mode);
        Listen(_routing, _port, _channel, _mode);
        if (_multiple && routes.Any(r => !r.Fixed))
            Fields.Children.Add(Caption("Selection includes Auto. To assign Fixed channels, enable both Port and Channel."));
    }

    internal TrackPropertyDraft Draft()
    {
        if (_preset != null) return _preset;
        TrackNaming? name = null;
        TrackColoring? color = null;
        TrackBinding? bind = null;
        TrackRoutingChange? route = null;
        var first = _batch.Selected[0];
        if (Editing("Name") && (_multiple || _prefix.Text != first.Name))
        {
            long start = 1;
            int digits = 2;
            if (_naming.SelectedIndex == 2 && (!long.TryParse(_start.Text, out start) || !int.TryParse(_digits.Text, out digits)))
                throw new InvalidOperationException("Enter an integer start number and digit count.");
            name = new((TrackNameStyle)_naming.SelectedIndex, _prefix.Text, _suffix.Text, start, digits);
        }
        if (Editing("Color"))
        {
            if (_coloring.SelectedItem is not ColorChoice choice)
                throw new InvalidOperationException("Choose a color option.");
            var style = choice.Style;
            if (_multiple || _pickedColor || first.Logical && (style == TrackColorStyle.Inherit) != (first.Color == null))
                color = new(style, _color, _seed);
        }
        if (Editing("Binding"))
        {
            if (_instrument.SelectedItem is not InstrumentChoice instrument)
                throw new InvalidOperationException("Select an Event Instrument or Unbound.");
            if (_multiple || instrument.Id != first.Definition) bind = new(instrument.Id);
        }
        if (_fields.ContainsKey("Routing"))
        {
            var routing = !Editing("Routing") ? TrackRouting.Preserve : _routing.SelectedIndex switch
            {
                0 => TrackRouting.Auto, 1 => TrackRouting.Fixed, _ => TrackRouting.Consecutive
            };
            bool address = routing != TrackRouting.Auto;
            foreach (var key in new[] { "Port", "Channel" }) _fields[key].Container.Visibility = Visible(address);
            int? port = address && Editing("Port") ? (int?)_port.SelectedItem : null;
            int? channel = address && Editing("Channel") ? (int?)_channel.SelectedItem : null;
            MidiChannelMode? mode = Editing("Mode") ? (MidiChannelMode?)_mode.SelectedItem : null;
            if (routing != TrackRouting.Preserve || port.HasValue || channel.HasValue || mode.HasValue)
            {
                var change = new TrackRoutingChange(routing, port, channel, mode);
                if (_multiple || change.Resolve(first.Route!.Value, 0) != first.Route.Value) route = change;
            }
        }
        return new(name, color, bind, route);
    }

    private void UpdateScopes(IReadOnlyList<TrackScope> scopes)
    {
        if (_scopes.SequenceEqual(scopes)) return;
        _scopes = scopes;
        _choices.Clear();
        Scopes.Children.Clear();
        ScopePanel.Visibility = Visible(scopes.Count > 0);
        foreach (var scope in scopes)
        {
            var label = Caption(scope.Description);
            label.Margin = new(0, 8, 0, 3);
            Scopes.Children.Add(label);
            if (!scope.AllowWhole || !scope.AllowSubset)
            {
                Scopes.Children.Add(Caption(scope.AllowWhole
                    ? "Entire group required: one Fixed channel cannot have different modes."
                    : "Selected only: one or more other members have Segments."));
                continue;
            }
            var combo = new ComboBox { ItemsSource = new[] { "Choose scope…", "Detach selected members only", "Change entire group" },
                SelectedIndex = 0 };
            _choices.Add(scope.Group, combo);
            Scopes.Children.Add(combo);
            Listen(combo);
        }
        ScopeActions.Visibility = Visible(_choices.Count > 1);
    }

    private void OnAllSubset(object sender, RoutedEventArgs e) => ApplyAll(false);
    private void OnAllWhole(object sender, RoutedEventArgs e) => ApplyAll(true);
    private void ApplyAll(bool whole)
    {
        _loading = true;
        try { foreach (var box in _choices.Values) box.SelectedIndex = whole ? 2 : 1; }
        finally { _loading = false; }
        RefreshPlan();
    }

    internal TrackBatchPlan? PreviewPlan => _plan;

    private void OnBodySizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Even an arbitrarily long list of partial groups must leave room to review the result.
        const double previewReserve = 136; // Gap, frame, heading and two rows.
        EditorScroll.MaxHeight = Math.Max(0, e.NewSize.Height - previewReserve);
    }

    private void ShowPreview(IEnumerable<PreviewRow> rows)
    {
        Results.ItemsSource = rows.ToArray();
        if (Results.Template.FindName("PreviewScroll", Results) is ScrollViewer viewer)
            viewer.ScrollToTop();
    }

    private void RefreshPlan()
    {
        if (_loading) return;
        _plan = null;
        ConfirmButton.IsEnabled = false;
        try
        {
            var draft = Draft();
            UpdateScopes(_batch.Scopes(draft));
            if (_choices.Values.Any(c => c.SelectedIndex < 1))
            {
                ShowPreview([new("Choose the affected members of each partial group.")]);
                return;
            }
            var plan = _batch.Properties(draft, _choices.ToDictionary(k => k.Key, k => k.Value.SelectedIndex == 2));
            _warnings = _explain(plan);
            ShowPreview(_warnings.Select(text => new PreviewRow(text))
                .Concat(plan.Preview().Select(p => new PreviewRow(p.Text, Swatch(Resolve(p.Row))))));
            _plan = plan;
            ConfirmButton.IsEnabled = true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            ShowPreview([new(ex.Message, IsError: true)]);
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (_plan is not { } plan) return;
        try
        {
            if (plan.Changed)
            {
                if (_warnings.Length != 0 && MessageDialog.Show(this,
                    string.Join("\n", _warnings) + "\n\nApply all previewed changes?", "Confirm Track Changes",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                _commit(plan);
            }
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ShowPreview(Results.Items.OfType<PreviewRow>().Where(row => !row.IsError)
                .Prepend(new(ex.Message, IsError: true)));
            MessageDialog.ReportFailure(this, Title, ex.Message);
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
    private void OnTitleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
