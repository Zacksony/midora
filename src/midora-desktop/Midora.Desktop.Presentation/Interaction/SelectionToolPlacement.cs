using System.Windows;

namespace Midora.Desktop.Presentation.Interaction;

// Choose once for the selection, then follow the same corner while panning.
// No scan of the selected object set and no dependence on live pointer motion.
public struct SelectionToolPlacement
{
    private int? _corner;
    private Point? _release;

    public void Reconsider(Point? release)
    {
        _corner = null;
        _release = release;
    }

    public Point Follow(Rect area, Size size, Rect selection)
    {
        if (_corner is { } chosen) return Position(chosen, area, size, selection);
        double best = double.PositiveInfinity;
        Point result = default;
        var avoid = _release is { } p ? new Rect(p.X - 12, p.Y - 12, 24, 24) : Rect.Empty;
        for (int i = 0; i < 4; i++)
        {
            Point location = Position(i, area, size, selection);
            var box = new Rect(location, size);
            var intersection = Rect.Intersect(box, selection);
            double cost = intersection.IsEmpty ? 0 : (intersection.Width + 1) * (intersection.Height + 1);
            if (box.IntersectsWith(avoid)) cost += (size.Width + 2) * (size.Height + 2);
            if (cost >= best) continue;
            best = cost;
            result = location;
            _corner = i;
        }
        return result;
    }

    private static Point Position(int corner, Rect area, Size size, Rect selection)
    {
        double x = corner < 2 ? selection.Left - size.Width - 8 : selection.Right + 8;
        double y = corner % 2 == 0 ? selection.Top - size.Height - 6 : selection.Bottom + 6;
        return new(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - size.Width)),
            Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - size.Height)));
    }
}
