using System.Collections.Immutable;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using TypeKey = Midora.Desktop.ObjectListType;

namespace Midora.Desktop;

internal partial class ObjectListFilterDialog : Window
{
    private sealed record Choice<T>(T Value, string Name);
    private readonly Dictionary<string, TextBox> _fields = [];
    internal ObjectListFilter? Result { get; private set; }

    internal ObjectListFilterDialog(MidoraProject project, TimelineObjectListSource source)
    {
        InitializeComponent();
        var filter = source.View.Filter ?? new();
        bool midi = source.OwnerKind == TimelineObjectListOwnerKind.MidiSegment;
        bool voice = source.OwnerKind == TimelineObjectListOwnerKind.SubVoice;
        List<Choice<TypeKey>> types = [new(TypeKey.Note, "Note")];
        if (midi || voice)
        {
            types.AddRange([new(TypeKey.Controller, "Control Change"), new(TypeKey.Program, "Program"),
                new(TypeKey.Bend, "Pitch Bend"), new(TypeKey.Inst, "Inst. · Instrument Change")]);
            if (voice)
                types.AddRange([new(TypeKey.Bank, "Bank"), new(TypeKey.RegisteredParameter, "RPN"),
                    new(TypeKey.NonRegisteredParameter, "NRPN"), new(TypeKey.BendRange, "Pitch Bend Range")]);
            else
                types.AddRange([new(TypeKey.PolyPressure, "Polyphonic Key Pressure"),
                    new(TypeKey.ChannelPressure, "Channel Pressure"), new(TypeKey.NoteOn, "Raw Note On"),
                    new(TypeKey.NoteOff, "Raw Note Off"), new(TypeKey.Meta, "Meta"),
                    new(TypeKey.SysEx, "SysEx"), new(TypeKey.SysExContinuation, "SysEx Continuation")]);
        }
        else types.Add(new(TypeKey.Parameter, "Logical Parameter"));
        Show(Types, types, filter.Types);

        List<Choice<MidoraId>> parameters = [];
        List<Choice<(MidoraId, int)>> enums = [];
        if (!midi && !voice && TimelineWorkspaceViewModel.FindSegment(project, source.OwnerId) is { } owner)
        {
            var present = owner.Segment.ParameterLanes.Select(l => l.ParameterId).ToHashSet();
            foreach (var definition in project.EventInstruments.SelectMany(i => i.LogicalParameters))
            {
                if (!present.Remove(definition.Id)) continue;
                parameters.Add(new(definition.Id, definition.Name));
                if (definition.Type != LogicalParameterType.Enum) continue;
                int n = 0;
                foreach (var entry in definition.EnumItems)
                {
                    int value = definition.UsesExplicitEnumValues ? entry.Value : n;
                    enums.Add(new((definition.Id, value), $"{definition.Name} · {entry.Name} ({value})"));
                    n++;
                }
            }
            foreach (var id in present) parameters.Add(new(id, $"Broken parameter {parameters.Count + 1}"));
            // Keep now-missing conditions until explicitly deselected/reset.
            var known = parameters.Select(c => c.Value).ToHashSet();
            foreach (var id in filter.Parameters)
                if (!known.Contains(id)) parameters.Add(new(id, "Missing parameter"));
            var knownValues = enums.Select(c => c.Value).ToHashSet();
            foreach (var item in filter.EnumValues)
                if (!knownValues.Contains(item)) enums.Add(new(item, $"Missing enum value ({item.Value})"));
        }
        Show(Parameters, parameters, filter.Parameters, ParameterLabel, ParameterRow);
        Show(Enums, enums, filter.EnumValues, EnumLabel, EnumRow);

        Section("TIMING");
        Field("Start tick", filter.Tick?.Text);
        Section("NOTES");
        Field(midi ? "Key / pressure key" : "Key", filter.Key?.Text, "Key");
        Field("Gate", filter.Gate?.Text);
        Field("Velocity", filter.Velocity?.Text);
        if (midi) Field("Note Off velocity", filter.NoteOff?.Text);
        Section(midi || voice ? "EVENTS" : "PARAMETERS");
        if (midi || voice) Field("CC number", filter.Controller?.Text);
        if (voice) Field("RPN / NRPN number", filter.ParameterNumber?.Text);
        Field("Display value", filter.Value?.Text);
        if (midi || voice)
        {
            Field("Bank MSB", filter.BankMsb?.Text);
            Field("Bank LSB", filter.BankLsb?.Text);
            Field("Program", filter.Program?.Text);
        }
        if (voice)
        {
            Field("Bend semitones", filter.Semitones?.Text);
            Field("Bend cents", filter.Cents?.Text);
        }
    }

    private static void Show<T>(ListBox box, List<Choice<T>> options, ImmutableHashSet<T> selected,
        TextBlock? label = null, RowDefinition? row = null)
    {
        if (options.Count == 0 && label != null)
        {
            label.Visibility = box.Visibility = Visibility.Collapsed;
            return;
        }
        if (row != null) row.Height = new(1, GridUnitType.Star);
        ScrollViewer.SetCanContentScroll(box, true);
        ScrollViewerWheelRouter.SetUseSingleItemWheel(box, true);
        box.ItemsSource = options;
        foreach (var choice in options)
            if (selected.Contains(choice.Value)) box.SelectedItems.Add(choice);
    }

    private void Section(string label) =>
        Fields.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("Text.Caption"),
            Margin = new(0, Fields.Children.Count == 0 ? 0 : 10, 0, 5) });

    private void Field(string label, string? text, string? key = null)
    {
        var row = new DockPanel { Margin = new(0, 0, 0, 6) };
        row.Children.Add(new TextBlock { Text = label, Width = 143, VerticalAlignment = VerticalAlignment.Center });
        TextBox field = new() { MaxLength = 4096, Text = text ?? "", MinWidth = 100 };
        _fields.Add(key ?? label, field);
        row.Children.Add(field);
        Fields.Children.Add(row);
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        foreach (var field in _fields.Values) field.Clear();
        Types.UnselectAll(); Parameters.UnselectAll(); Enums.UnselectAll();
        Error.Text = "";
    }

    internal ObjectListFilter Parse()
    {
        string? Text(string key) => _fields.GetValueOrDefault(key)?.Text;
        ListIntervals<int>? Seven(string key) => ListIntervals<int>.Parse(Text(key), key, 0, 127);
        static ImmutableHashSet<T> Selected<T>(ListBox box) =>
            box.SelectedItems.Cast<Choice<T>>().Select(item => item.Value).ToImmutableHashSet();
        return new()
        {
            Types = Selected<TypeKey>(Types), Parameters = Selected<MidoraId>(Parameters),
            EnumValues = Selected<(MidoraId, int)>(Enums),
            Tick = ListIntervals<long>.Parse(Text("Start tick"), "Start tick", 0, long.MaxValue),
            Gate = ListIntervals<long>.Parse(Text("Gate"), "Gate", 0, long.MaxValue),
            Key = Seven("Key"), Velocity = Seven("Velocity"), NoteOff = Seven("Note Off velocity"),
            Controller = Seven("CC number"), ParameterNumber = ListIntervals<int>.Parse(
                Text("RPN / NRPN number"), "RPN / NRPN number", 0, 16383),
            Value = ListIntervals<double>.Parse(Text("Display value"), "Display value", double.MinValue, double.MaxValue),
            BankMsb = Seven("Bank MSB"), BankLsb = Seven("Bank LSB"), Program = Seven("Program"),
            Semitones = Seven("Bend semitones"), Cents = ListIntervals<int>.Parse(Text("Bend cents"), "Bend cents", 0, 99)
        };
    }

    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        try { Result = Parse(); DialogResult = true; }
        catch (FormatException ex) { Error.Text = ex.Message; Error.ToolTip = ex.Message; }
    }
    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
    private void OnTitleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
