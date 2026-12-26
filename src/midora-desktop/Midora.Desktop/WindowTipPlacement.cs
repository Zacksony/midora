using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Midora.Desktop;

/// <summary>All rectangles are expressed in the main window overlay's DIPs.</summary>
internal static class WindowTipPlacement
{
    private const double Margin = 6;
    private const double Gap = 5;

    internal static Rect Available(Size client, Rect workArea)
    {
        Rect bounds = Rect.Intersect(new Rect(client), workArea);
        if (bounds.Width <= 2 * Margin || bounds.Height <= 2 * Margin) return Rect.Empty;
        bounds.Inflate(-Margin, -Margin);
        return bounds;
    }

    internal static bool Layout(ContentControl tip, TextBlock label, string text, Rect available, Rect target)
    {
        if (available.Width <= 24 || available.Height <= 16) return false;
        label.Text = text;

        // TextBlock invalidation reaches its ancestors on the next layout pass.
        // Measure only this branch now, even if neither MaxWidth nor X/Y changed.
        for (Visual? node = label; node is UIElement part; node = VisualTreeHelper.GetParent(node) as Visual)
        {
            part.InvalidateMeasure();
            if (part == tip) break;
        }
        tip.InvalidateMeasure();
        tip.MaxWidth = Math.Min(480, available.Width);
        Size unlimited = new(double.PositiveInfinity, double.PositiveInfinity);
        tip.Measure(unlimited);
        if (!TryPlace(available, target, tip.DesiredSize, out Point origin))
        {
            if (tip.MaxWidth >= available.Width) return false;
            tip.MaxWidth = available.Width;
            tip.Measure(unlimited);
            if (!TryPlace(available, target, tip.DesiredSize, out origin)) return false;
        }

        Canvas.SetLeft(tip, origin.X);
        Canvas.SetTop(tip, origin.Y);
        tip.Arrange(new Rect(origin, tip.DesiredSize));
        return true;
    }

    internal static bool TryPlace(Rect available, Rect target, Size tip, out Point origin)
    {
        origin = default;
        if (target.Width <= 0 || target.Height <= 0 || !target.IntersectsWith(available)
            || !(tip.Width > 0 && tip.Width <= available.Width && tip.Height > 0 && tip.Height <= available.Height))
            return false;

        // Subtract lengths before adding the fractional monitor offset. An
        // exact fit must yield [left, left], even when (left + w) - w < left.
        double x = Math.Clamp(target.Left, available.Left, available.Left + (available.Width - tip.Width));
        double y = Math.Clamp(target.Top, available.Top, available.Top + (available.Height - tip.Height));
        if (target.Bottom + Gap + tip.Height <= available.Bottom)
            origin = new(x, target.Bottom + Gap);
        else if (target.Top - Gap - tip.Height >= available.Top)
            origin = new(x, target.Top - Gap - tip.Height);
        else if (target.Right + Gap + tip.Width <= available.Right)
            origin = new(target.Right + Gap, y);
        else if (target.Left - Gap - tip.Width >= available.Left)
            origin = new(target.Left - Gap - tip.Width, y);
        else
            return false;
        return true;
    }
}
