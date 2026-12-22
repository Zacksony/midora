using System.Windows.Media;

namespace Midora.Desktop.Presentation.Rendering;

/// <summary>default disables tinting (including on read-only surfaces).</summary>
public readonly record struct PianoNoteLight
{
    public PianoNoteLight(int minimum, int maximum)
    {
        if (minimum is < 10 or > 100) throw new ArgumentOutOfRangeException(nameof(minimum));
        if (maximum < minimum || maximum > 100) throw new ArgumentOutOfRangeException(nameof(maximum));
        Minimum = (byte)minimum;
        Maximum = (byte)maximum;
    }

    public byte Minimum { get; }
    public byte Maximum { get; }
    public bool Enabled => Maximum != 0;
}

internal sealed class PianoVelocityPalette
{
    [ThreadStatic] private static PianoVelocityPalette? _recent;
    private readonly PianoNoteLight _range;
    private readonly Color _fill, _outline;
    public readonly Color[] Fill = new Color[128], Outline = new Color[128];

    internal static PianoVelocityPalette Get(PianoNoteLight range, Color fill, Color outline)
    {
        if (_recent is { } palette && palette._range == range && palette._fill == fill && palette._outline == outline)
            return palette;
        return _recent = new(range, fill, outline);
    }

    private PianoVelocityPalette(PianoNoteLight range, Color fill, Color outline)
    {
        _range = range;
        _fill = fill;
        _outline = outline;
        for (int v = 0; v <= 127; v++)
        {
            int factor = range.Minimum * 126 + (Math.Max(v, 1) - 1) * (range.Maximum - range.Minimum);
            Fill[v] = Scale(fill, factor);
            Outline[v] = Scale(outline, factor);
        }
    }

    private static Color Scale(Color color, int factor) => Color.FromArgb(color.A,
        (byte)((color.R * factor + 6300) / 12600), (byte)((color.G * factor + 6300) / 12600),
        (byte)((color.B * factor + 6300) / 12600));
}
