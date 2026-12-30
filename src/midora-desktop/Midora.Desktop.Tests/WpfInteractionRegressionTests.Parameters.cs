using System.Windows;
using System.Windows.Controls;
using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

public sealed partial class WpfInteractionRegressionTests
{
    // Construct the actual BAML and exercise selection changes, without
    // showing windows, opening a drop-down, or pulling keyboard focus.
    private static void AssertAdvancedParameterHints()
    {
        using var project = new MidoraProject(480);
        var instrument = new EventInstrument(project) { Name = "Bindings", TemplateLengthTicks = 480 };
        var v = new SubVoice(project) { Name = "Main" };
        instrument.SubVoices.Add(v);
        project.EventInstruments.Add(instrument);
        var mapping = new ParameterMappingPropertiesDialog(instrument);
        var binding = new LogicalParameterEventBindingDialog(instrument, v.Id);
        var target = new MidiTargetDialog();
        var entry = new MidiStateEntryDialog();
        Inspect(mapping, "BendHint", "RpnBox");
        Inspect(binding, "OperationHelpText", "RpnBox");
        Inspect(target, "TargetHint", "NumberBox");
        Inspect(entry, "EntryHint", "NumberBox");

        static void Inspect(Window dialog, string hintName, string numberName)
        {
            ComboBox kind = Assert.IsType<ComboBox>(dialog.FindName("KindBox"));
            TextBlock hint = Assert.IsType<TextBlock>(dialog.FindName(hintName));
            TextBox number = Assert.IsType<TextBox>(dialog.FindName(numberName));
            kind.SelectedItem = MidiValueKind.RegisteredParameter;
            number.Text = "0";
            Assert.Equal(Visibility.Visible, hint.Visibility);
            Assert.Contains("RPN 0", hint.Text);
            number.Text = "16383";
            Assert.False(hint.Visibility == Visibility.Visible && hint.Text.Contains("RPN 0", StringComparison.Ordinal));
            kind.SelectedItem = MidiValueKind.NonRegisteredParameter;
            number.Text = "0";
            Assert.False(hint.Visibility == Visibility.Visible && hint.Text.Contains("RPN 0", StringComparison.Ordinal));
            if (dialog is not MidiStateEntryDialog)
            {
                kind.SelectedItem = MidiValueKind.PitchBendRangeCents;
                Assert.Equal(Visibility.Visible, hint.Visibility);
                Assert.Contains(MidiParameterInput.BendOrderHint, hint.Text);
            }
            Assert.False(dialog.IsVisible);
            dialog.Close();
        }
    }
}
