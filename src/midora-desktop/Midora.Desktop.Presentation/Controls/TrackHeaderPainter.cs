using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Midora.Desktop.Presentation.Rendering;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Typography;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Controls;

// No tick axis, music snapshot or input state is retained here.
internal sealed class TrackHeaderLayout
{
    internal static double Zoom(double height, bool zoomIn) =>
        Math.Clamp(height * (zoomIn ? 1.15 : 1 / 1.15), 28, 112);

    private const double ArrangementParentLaneHeightRatio = 0.62;
    private const double MinimumArrangementParentLaneHeight = 22;
    private TrackHeaderRows? _rows;
    private double _height;
    internal double[] Offsets { get; private set; } = [0];
    // Allow a viewport to start halfway through a brace without walking offscreen rows on every paint.
    private (int Start, int End)[]? _groups;
    internal (int Start, int End) GroupAt(int lane) => _groups?[lane] ?? default;

    internal void Update(TrackHeaderRows? rows, double height)
    {
        if (ReferenceEquals(_rows, rows) && height.Equals(_height)) return;
        _rows = rows;
        _height = height;
        int count = rows?.LaneLabels.Count ?? 0;
        double[] offsets = new double[count + 1];
        for (int lane = 0; lane < count; lane++)
        {
            double rowHeight = height;
            if ((uint)lane < (uint)(rows?.ArrangementLanes.Count ?? 0)
                && IsArrangementParentLane(rows!.ArrangementLanes[lane].Kind))
            {
                rowHeight = Math.Clamp(
                    height * ArrangementParentLaneHeightRatio,
                    MinimumArrangementParentLaneHeight,
                    height);
            }
            offsets[lane + 1] = offsets[lane] + rowHeight;
        }
        Offsets = offsets;
        _groups = null;
        if (rows is null) return;
        int length = Math.Min(rows.ArrangementLanes.Count, count);
        for (int start = 0; start < length; start++)
        {
            var first = rows.ArrangementLanes[start];
            if (!first.IsSharedGroupStart || first.SharedGroupId is not { } id) continue;
            int end = start + 1;
            while (end < length && !rows.ArrangementLanes[end - 1].IsSharedGroupEnd
                && rows.ArrangementLanes[end].SharedGroupId == id) end++;
            _groups ??= new (int, int)[length];
            Array.Fill(_groups, (start, end), start, end - start);
            start = end - 1;
        }
    }

    internal static bool IsArrangementParentLane(ArrangementLaneKind kind) =>
        kind is ArrangementLaneKind.EventInstrument
            or ArrangementLaneKind.MidiChannelRoot
            or ArrangementLaneKind.DamagedEventInstrument
            or ArrangementLaneKind.DamagedMidiChannelRoot;

    internal int FindLane(int firstLane, int lastLaneExclusive, double relativeY)
    {
        int count = Math.Max(0, Offsets.Length - 1);
        if (count == 0) return firstLane;
        int first = Math.Clamp(firstLane, 0, count - 1);
        int lastExclusive = Math.Clamp(lastLaneExclusive, first + 1, count);
        double worldY = Offsets[first] + relativeY;
        int low = first;
        int high = lastExclusive;
        while (low + 1 < high)
        {
            int middle = low + (high - low) / 2;
            if (Offsets[middle] <= worldY) low = middle;
            else high = middle;
        }
        return Math.Clamp(low, first, lastExclusive - 1);
    }

    internal int CountVisible(int firstLane, double contentHeight, bool includePartial)
    {
        int total = Math.Max(0, Offsets.Length - 1);
        if (total == 0) return 1;
        int first = Math.Clamp(firstLane, 0, total - 1);
        double limit = Offsets[first] + Math.Max(0, contentHeight);
        int count = 0;
        for (int lane = first; lane < total; lane++)
        {
            double rowBottom = Offsets[lane + 1];
            if (includePartial)
            {
                if (Offsets[lane] >= limit && count != 0) break;
                count++;
                if (rowBottom >= limit) break;
            }
            else
            {
                if (rowBottom > limit) break;
                count++;
            }
        }
        return Math.Max(1, count);
    }

    internal int MaximumFirstLane(double contentHeight)
    {
        int total = Math.Max(0, Offsets.Length - 1);
        if (total <= 1) return 0;
        int first = total - 1;
        while (first > 0
            && Offsets[total] - Offsets[first] < contentHeight)
        {
            first--;
        }
        if (first < total - 1
            && Offsets[total] - Offsets[first] > contentHeight)
        {
            first++;
        }
        return first;
    }
}

internal readonly record struct TrackHeaderView(
    TrackHeaderRows Rows, TrackHeaderLayout Layout, double Width, double Top, int First, int Count,
    double Height, TimelineSurfaceMode Mode)
{
    public int End => First + Count;
    public double RowTop(int lane) => Top + (Mode == TimelineSurfaceMode.Arrangement
        ? Layout.Offsets[lane] - Layout.Offsets[First] : (lane - First) * Height);
    public double RowHeight(int lane) => Mode == TimelineSurfaceMode.Arrangement
        ? Layout.Offsets[lane + 1] - Layout.Offsets[lane] : Height;
}

internal readonly record struct TrackHeaderInteraction(
    MidoraId? SelectedTrackId, bool ConductorSelected, int? Hovered, int? Pressed,
    int? HoveredChip, MidoraId? HoverGroup, MidoraId? PressedGroup, MidoraId? MenuGroup,
    IReadOnlySet<MidoraId>? Selection = null);

internal sealed class TrackHeaderPainter(FrameworkElement host)
{
    private const int MaximumFormattedTextCacheEntries = 2048;
    private readonly Dictionary<(string Value, double Size, int Weight, Brush Brush), FormattedText>
        _textCache = [];
    private readonly Queue<(string Value, double Size, int Weight, Brush Brush)>
        _textCacheOrder = [];
    private readonly Dictionary<string, SolidColorBrush> _fallbackBrushes =
        new(StringComparer.Ordinal);
    private readonly Dictionary<uint, SolidColorBrush> _rawAccentBrushes = [];
    private double _cachedPixelsPerDip;
    private Pen? _borderPen, _trackSelectionPen, _redPen;
    internal Pen? SourceHoverPen => _redPen;
    private Pen? _muteBorder, _soloBorder, _inactiveBorder;
    private Brush? _penRedSubtleBrush, _penSuccessSubtleBrush;
    private TimelineGlyphCache? _icons;
    private const double TrackIconSize = 20;
    private const double SettingsIconSize = 16;
    private const string SettingsIconKey = "Fluent.Settings20Regular";
    private GeometryGroup? _settingsIcon;
    internal void ClearIcons()
    {
        _icons?.Clear();
        _settingsIcon = null;
    }

    internal void Draw(DrawingContext context, TrackHeaderView view, TrackHeaderInteraction input,
        Brush text, Brush border, Brush red, Brush success, Brush redSubtle, Brush successSubtle, IReadOnlyList<TimelineLaneState>? monitoring = null)
    {
        double stroke = 1 / VisualTreeHelper.GetDpi(host).DpiScaleX;
        if (!ReferenceEquals(_redPen?.Brush, red) || !ReferenceEquals(_borderPen?.Brush, border)
            || !ReferenceEquals(_soloBorder?.Brush, success) || _soloBorder?.Thickness != stroke)
        {
            _redPen = FrozenPen(red, 1);
            _borderPen = FrozenPen(border, 1);
            _muteBorder = FrozenPen(red, stroke);
            _soloBorder = FrozenPen(success, stroke);
            _inactiveBorder = FrozenPen(border, stroke);
            Brush outline = red.Clone();
            outline.Opacity *= .6;
            _trackSelectionPen = FrozenPen(outline, 1);
        }
        _penRedSubtleBrush = redSubtle;
        _penSuccessSubtleBrush = successSubtle;
        double laneHeaderWidth = view.Width;
        IReadOnlyList<string> labels = view.Rows.LaneLabels;
        IReadOnlyList<string> secondaryLabels = view.Rows.LaneSecondaryLabels;
        IReadOnlyList<TimelineLaneState> states = monitoring ?? view.Rows.LaneStates;
        IReadOnlyList<uint> laneColors = view.Rows.LaneColors;
        Brush secondaryText = Brush("Brush.Text.Tertiary", Color.FromRgb(103, 113, 128));
        Brush hoverBackground = Brush("Brush.Surface.2", Color.FromRgb(20, 24, 30));
        Brush pressedBackground = Brush("Brush.Surface.0", Color.FromRgb(9, 11, 14));
        Brush parentBackground = Brush("Brush.Surface.2", Color.FromRgb(20, 24, 30));
        Brush selectedTrackBackground = Brush("Brush.Red.Subtle", Color.FromRgb(44, 17, 20));
        Brush selectedTrackHoverBackground = Brush(
            "Brush.Red.Subtle.Hover",
            Color.FromRgb(58, 28, 32));
        for (int relativeLane = 0; relativeLane < view.Count; relativeLane++)
        {
            int lane = view.First + relativeLane;
            if ((uint)lane >= (uint)labels.Count || string.IsNullOrWhiteSpace(labels[lane]))
            {
                continue;
            }
            double laneTop = view.RowTop(lane);
            ArrangementLaneDescriptor? arrangementLane = view.Mode == TimelineSurfaceMode.Arrangement
                && (uint)lane < (uint)view.Rows.ArrangementLanes.Count
                    ? view.Rows.ArrangementLanes[lane]
                    : null;
            double headerVisualHeight = view.RowHeight(lane);
            if (view.Mode == TimelineSurfaceMode.Arrangement
                && arrangementLane is ArrangementLaneDescriptor parentDescriptor
                && TrackHeaderLayout.IsArrangementParentLane(parentDescriptor.Kind))
            {
                context.DrawRectangle(
                    parentBackground,
                    null,
                    new Rect(0, laneTop, laneHeaderWidth, headerVisualHeight));
            }
            bool selectedArrangementTrack = view.Mode == TimelineSurfaceMode.Arrangement
                && arrangementLane is ArrangementLaneDescriptor selectedDescriptor
                && IsSelectedArrangementTrackLane(selectedDescriptor, input);
            Rect selectedBounds = new(
                0.5,
                laneTop + 0.5,
                Math.Max(0, laneHeaderWidth - 1),
                Math.Max(0, headerVisualHeight - 1));
            if (selectedArrangementTrack)
            {
                context.DrawRectangle(selectedTrackBackground, null, selectedBounds);
            }
            if (view.Mode == TimelineSurfaceMode.Arrangement
                && (input.Hovered == lane
                    || input.Pressed == lane && input.PressedGroup == null))
            {
                context.DrawRectangle(
                    input.Pressed == lane
                        ? pressedBackground
                        : selectedArrangementTrack
                            ? selectedTrackHoverBackground
                            : hoverBackground,
                    null,
                    new Rect(0, laneTop, laneHeaderWidth, headerVisualHeight));
            }
            if (selectedArrangementTrack)
            {
                context.DrawRectangle(null, _trackSelectionPen, selectedBounds);
            }
            if (view.Mode == TimelineSurfaceMode.Arrangement
                && (uint)lane < (uint)laneColors.Count
                && laneColors[lane] != 0)
            {
                context.DrawRectangle(
                    GetRawAccentBrush(laneColors[lane]),
                    null,
                    new Rect(0, laneTop, 3, headerVisualHeight));
            }
            double contentIndent = arrangementLane?.Depth == 1 ? 23 : 0;
            if (arrangementLane is
                { Kind: ArrangementLaneKind.EventInstrument or ArrangementLaneKind.MidiChannelRoot })
            {
                DrawArrangementDisclosure(
                    context,
                    laneTop,
                    arrangementLane.Value.IsExpanded,
                    arrangementLane.Value.HasChildren,
                    headerVisualHeight,
                    text);
                contentIndent = 13;
            }
            else if (arrangementLane?.Kind is ArrangementLaneKind.PureMidiTrack
                or ArrangementLaneKind.DamagedPureMidiTrack)
            {
                double iconLeft = arrangementLane?.IsSharedGroup == true ? 15 : 5;
                DrawMidiTrackIcon(context, laneTop, headerVisualHeight, secondaryText, iconLeft);
                contentIndent = arrangementLane?.IsSharedGroup == true ? 33 : 23;
            }
            else if (arrangementLane?.Kind is ArrangementLaneKind.LogicalTrack
                or ArrangementLaneKind.DamagedLogicalTrack)
            {
                double iconLeft = arrangementLane?.IsSharedGroup == true ? 15 : 5;
                DrawLogicalTrackIcon(context, laneTop, headerVisualHeight, secondaryText, iconLeft);
                contentIndent = arrangementLane?.IsSharedGroup == true ? 33 : 23;
            }
            else if (arrangementLane?.Kind == ArrangementLaneKind.Conductor)
            {
                DrawConductorTrackIcon(context, laneTop, headerVisualHeight, secondaryText);
                contentIndent = 23;
            }
            FormattedText formatted = GetFormattedText(labels[lane], text, 11,
                arrangementLane is ArrangementLaneDescriptor labelDescriptor
                    && TrackHeaderLayout.IsArrangementParentLane(labelDescriptor.Kind)
                    ? FontWeights.SemiBold
                    : FontWeights.Normal);
            string secondaryLabel = (uint)lane < (uint)secondaryLabels.Count
                ? secondaryLabels[lane]
                : string.Empty;
            bool secondaryLinkHovered = input.HoveredChip == lane;
            FormattedText? secondaryFormatted = secondaryLabel.Length == 0
                ? null
                : GetFormattedText(
                    secondaryLabel,
                    secondaryLinkHovered
                        ? Brush("Brush.Red.Hover", Color.FromRgb(237, 72, 84))
                        : secondaryText,
                    9,
                    FontWeights.Normal);
            double combinedHeight = formatted.Height + (secondaryFormatted?.Height ?? 0) + (secondaryFormatted is null ? 0 : 1);
            if (secondaryFormatted is not null && combinedHeight > headerVisualHeight - 2)
            {
                secondaryFormatted = null;
                combinedHeight = formatted.Height;
            }
            double y = laneTop + Math.Max(0, (headerVisualHeight - combinedHeight) / 2);
            if (arrangementLane is ArrangementLaneDescriptor
                && TryGetArrangementSecondaryChipBounds(
                    view,
                    lane,
                    out _,
                    out Rect chipBounds))
            {
                context.DrawRoundedRectangle(
                    secondaryLinkHovered ? hoverBackground : null,
                    secondaryLinkHovered ? _redPen : _borderPen,
                    chipBounds,
                    2,
                    2);
            }
            double labelRightInset = view.Mode == TimelineSurfaceMode.Conductor ? 14 :
                arrangementLane is { CanContainSegments: true } ? 71 : 52;
            context.PushClip(new RectangleGeometry(new Rect(6 + contentIndent, laneTop, Math.Max(0, laneHeaderWidth - labelRightInset - contentIndent), headerVisualHeight)));
            context.DrawText(formatted, new Point(8 + contentIndent, y));
            if (secondaryFormatted is not null)
            {
                Point secondaryOrigin = new(8 + contentIndent, y + formatted.Height + 2);
                context.DrawText(secondaryFormatted, secondaryOrigin);
            }
            context.Pop();
            if (view.Mode == TimelineSurfaceMode.Arrangement
                && arrangementLane is ArrangementLaneDescriptor commandDescriptor
                && IsMonitorableArrangementLane(commandDescriptor.Kind))
            {
                TimelineLaneState state = (uint)lane < (uint)states.Count
                    ? states[lane]
                    : TimelineLaneState.None;
                double commandY = laneTop + Math.Max(0, (headerVisualHeight - 16) / 2);
                if (commandDescriptor.CanContainSegments)
                    DrawFluentTrackIcon(context, SettingsIconKey, laneTop, headerVisualHeight,
                        secondaryText, laneHeaderWidth - 50 - TrackIconSize / 2);
                DrawArrangementLaneCommand(
                    context,
                    "M",
                    laneHeaderWidth - 39,
                    commandY,
                    state.HasFlag(TimelineLaneState.Muted),
                    text);
                DrawArrangementLaneCommand(
                    context,
                    "S",
                    laneHeaderWidth - 20,
                    commandY,
                    state.HasFlag(TimelineLaneState.Solo),
                    text);
            }
        }
        if (view.Mode == TimelineSurfaceMode.Arrangement)
            DrawArrangementSharedGroupBraces(context, view, input);
    }

    private void DrawArrangementLaneCommand(
        DrawingContext context,
        string label,
        double x,
        double top,
        bool active,
        Brush text)
    {
        // Center a one-device-pixel stroke on pixel centers on both renderers.
        double pixel = _inactiveBorder!.Thickness;
        double edge = 0.5 * pixel;
        double side = (Math.Round(16 / pixel) - 1) * pixel;
        Rect bounds = new(Math.Round(x / pixel) * pixel + edge, Math.Round(top / pixel) * pixel + edge, side, side);
        bool solo = label == "S";
        context.DrawRectangle(
            active ? solo ? _penSuccessSubtleBrush : _penRedSubtleBrush : null,
            active ? solo ? _soloBorder : _muteBorder : _inactiveBorder,
            bounds);
        FormattedText formatted = GetFormattedText(label, text, 9, FontWeights.SemiBold);
        context.DrawText(
            formatted,
            new Point(
                bounds.X + (bounds.Width - formatted.Width) / 2,
                bounds.Y + (bounds.Height - formatted.Height) / 2));
    }

    internal static bool TryGetArrangementLaneCommand(
        TrackHeaderRows? rows, double width, double x,
        int lane,
        out TimelineLaneHeaderCommand command)
    {
        ArrangementLaneDescriptor? descriptor = rows is not null
            && (uint)lane < (uint)rows.ArrangementLanes.Count
                ? rows.ArrangementLanes[lane]
                : null;
        if (x >= 0 && x < 20
            && descriptor is
            { Kind: ArrangementLaneKind.EventInstrument or ArrangementLaneKind.MidiChannelRoot })
        {
            command = TimelineLaneHeaderCommand.ToggleExpanded;
            return true;
        }
        if (descriptor is { CanContainSegments: true } && x >= width - 60 && x < width - 41)
        {
            command = TimelineLaneHeaderCommand.Properties;
            return true;
        }
        if (descriptor is not null
            && IsMonitorableArrangementLane(descriptor.Value.Kind)
            && x >= width - 41 && x < width - 21)
        {
            command = TimelineLaneHeaderCommand.ToggleMute;
            return true;
        }
        if (descriptor is not null
            && IsMonitorableArrangementLane(descriptor.Value.Kind)
            && x >= width - 21 && x < width)
        {
            command = TimelineLaneHeaderCommand.ToggleSolo;
            return true;
        }
        command = default;
        return false;
    }

    internal bool TryGetArrangementSecondaryChipBounds(
        TrackHeaderView view,
        int lane,
        out ArrangementLaneDescriptor descriptor,
        out Rect bounds)
    {
        descriptor = default;
        bounds = Rect.Empty;
        var snapshot = view.Rows;
        if ((uint)lane >= (uint)snapshot.ArrangementLanes.Count
            || (uint)lane >= (uint)snapshot.LaneLabels.Count
            || (uint)lane >= (uint)snapshot.LaneSecondaryLabels.Count)
        {
            return false;
        }
        descriptor = snapshot.ArrangementLanes[lane];
        if (descriptor.ParentId is null
            || descriptor.Kind is not (ArrangementLaneKind.LogicalTrack
                or ArrangementLaneKind.PureMidiTrack)
            || string.IsNullOrWhiteSpace(snapshot.LaneSecondaryLabels[lane]))
        {
            return false;
        }

        double laneTop = view.RowTop(lane);
        double headerHeight = view.RowHeight(lane);
        FormattedText primary = GetFormattedText(
            snapshot.LaneLabels[lane],
            Brush("Brush.Text.Primary", Color.FromRgb(241, 243, 245)),
            11,
            FontWeights.Normal);
        FormattedText secondary = GetFormattedText(
            snapshot.LaneSecondaryLabels[lane],
            Brush("Brush.Text.Tertiary", Color.FromRgb(103, 113, 128)),
            9,
            FontWeights.Normal);
        double combinedHeight = primary.Height + secondary.Height + 1;
        if (combinedHeight > headerHeight - 2) return false;

        double contentIndent = descriptor.IsSharedGroup ? 33 : 23;
        double textX = 8 + contentIndent;
        double maximumRight = view.Width - 65;
        double width = Math.Min(secondary.Width + 6, maximumRight - textX + 3);
        if (width <= 4) return false;
        double primaryY = laneTop + Math.Max(0, (headerHeight - combinedHeight) / 2);
        bounds = new(
            textX - 3,
            primaryY + primary.Height,
            width,
            secondary.Height + 3);
        return true;
    }

    private static bool IsMonitorableArrangementLane(ArrangementLaneKind kind) =>
        kind is ArrangementLaneKind.EventInstrument
            or ArrangementLaneKind.MidiChannelRoot
            or ArrangementLaneKind.LogicalTrack
            or ArrangementLaneKind.PureMidiTrack;

    private static bool IsSelectableArrangementTrackLane(ArrangementLaneKind kind) =>
        kind is ArrangementLaneKind.LogicalTrack
            or ArrangementLaneKind.PureMidiTrack
            or ArrangementLaneKind.DamagedLogicalTrack
            or ArrangementLaneKind.DamagedPureMidiTrack;

    private static bool IsSelectedArrangementTrackLane(ArrangementLaneDescriptor descriptor, TrackHeaderInteraction input) =>
        descriptor.Kind == ArrangementLaneKind.Conductor
            ? input.ConductorSelected
            : descriptor.ObjectId is MidoraId id
                && (input.Selection?.Contains(id) ?? input.SelectedTrackId == id)
                && IsSelectableArrangementTrackLane(descriptor.Kind);

    private void DrawArrangementDisclosure(
        DrawingContext context,
        double laneTop,
        bool expanded,
        bool hasChildren,
        double visualHeight,
        Brush brush)
    {
        if (!hasChildren) return;
        double centerY = laneTop + visualHeight / 2;
        StreamGeometry geometry = new();
        using (StreamGeometryContext value = geometry.Open())
        {
            if (expanded)
            {
                value.BeginFigure(new Point(7, centerY - 2), false, false);
                value.LineTo(new Point(11, centerY + 2), true, false);
                value.LineTo(new Point(15, centerY - 2), true, false);
            }
            else
            {
                value.BeginFigure(new Point(9, centerY - 4), false, false);
                value.LineTo(new Point(13, centerY), true, false);
                value.LineTo(new Point(9, centerY + 4), true, false);
            }
        }
        geometry.Freeze();
        Pen pen = new(brush, 1.2);
        if (pen.CanFreeze) pen.Freeze();
        context.DrawGeometry(null, pen, geometry);
    }

    private void DrawArrangementSharedGroupBraces(
        DrawingContext context,
        TrackHeaderView view,
        TrackHeaderInteraction input)
    {
        var snapshot = view.Rows;
        int end = Math.Min(view.End, Math.Min(snapshot.LaneLabels.Count, snapshot.ArrangementLanes.Count));
        for (int index = view.First; index < end; index++)
        {
            var group = view.Layout.GroupAt(index);
            if (group.End == 0) continue;
            var first = snapshot.ArrangementLanes[group.Start];
            var last = snapshot.ArrangementLanes[group.End - 1];
            index = group.End - 1;
            if (first.SharedGroupId is not MidoraId groupId) continue;
            double top = view.RowTop(first.Lane) + 3;
            double bottom = view.RowTop(last.Lane)
                + view.RowHeight(last.Lane) - 3;
            if (bottom <= top) continue;
            double middle = (top + bottom) / 2;
            StreamGeometry geometry = new();
            using (StreamGeometryContext value = geometry.Open())
            {
                value.BeginFigure(new Point(11, top), false, false);
                value.BezierTo(
                    new Point(7, top),
                    new Point(7, middle - 5),
                    new Point(4, middle - 3),
                    true,
                    false);
                value.BezierTo(
                    new Point(2, middle - 1),
                    new Point(2, middle + 1),
                    new Point(4, middle + 3),
                    true,
                    false);
                value.BezierTo(
                    new Point(7, middle + 5),
                    new Point(7, bottom),
                    new Point(11, bottom),
                    true,
                    false);
            }
            geometry.Freeze();
            bool highlighted = input.HoverGroup == groupId
                || input.PressedGroup == groupId
                || input.MenuGroup == groupId;
            if (highlighted)
            {
                context.DrawRectangle(
                    Brush("Brush.Red.Subtle", Color.FromRgb(44, 17, 20)),
                    null,
                    new Rect(0, top - 3, 13, bottom - top + 6));
            }
            context.DrawGeometry(null, highlighted ? _redPen : _borderPen, geometry);
        }
    }

    private void DrawMidiTrackIcon(
        DrawingContext context,
        double laneTop,
        double laneHeight,
        Brush brush,
        double iconLeft = 5)
    {
        DrawFluentTrackIcon(
            context,
            "Fluent.Midi20Regular",
            laneTop,
            laneHeight,
            brush,
            iconLeft);
    }

    private void DrawLogicalTrackIcon(
        DrawingContext context,
        double laneTop,
        double laneHeight,
        Brush brush,
        double iconLeft = 5)
    {
        DrawFluentTrackIcon(
            context,
            "Fluent.MusicNote220Regular",
            laneTop,
            laneHeight,
            brush,
            iconLeft);
    }

    private void DrawConductorTrackIcon(
        DrawingContext context,
        double laneTop,
        double laneHeight,
        Brush brush)
    {
        DrawFluentTrackIcon(
            context,
            "Fluent.Wrench20Regular",
            laneTop,
            laneHeight,
            brush,
            5);
    }

    private void DrawFluentTrackIcon(
        DrawingContext context,
        string resourceKey,
        double laneTop,
        double laneHeight,
        Brush brush,
        double iconLeft)
    {
        if (host.TryFindResource(resourceKey) is not Geometry geometry || geometry.Bounds.IsEmpty) return;
        if (resourceKey == SettingsIconKey)
        {
            // Scale the vector inside the existing cell before either renderer rasterizes it.
            if (_settingsIcon is null || !ReferenceEquals(_settingsIcon.Children[0], geometry))
            {
                const double scale = SettingsIconSize / TrackIconSize;
                _settingsIcon = new GeometryGroup
                {
                    Children = new GeometryCollection { geometry },
                    Transform = new ScaleTransform(scale, scale, TrackIconSize / 2, TrackIconSize / 2)
                };
                if (geometry.IsFrozen) _settingsIcon.Freeze();
            }
            geometry = _settingsIcon;
        }
        double translateY = Math.Round(laneTop + (laneHeight - TrackIconSize) / 2);
        if (RenderOptions.GetEdgeMode(host) == EdgeMode.Aliased)
        {
            _icons ??= new(host.InvalidateVisual, TrackIconSize, fitInk: false);
            var dpi = VisualTreeHelper.GetDpi(host);
            var image = _icons.Get(resourceKey, geometry, brush, dpi);
            var cell = new Rect(iconLeft, translateY, TrackIconSize, TrackIconSize);
            context.DrawImage(image, TimelineGlyphCache.Destination(image, cell, dpi, TrackIconSize));
            return;
        }
        context.PushTransform(new TranslateTransform(iconLeft, translateY));
        context.DrawGeometry(brush, null, geometry);
        context.Pop();
    }

    private SolidColorBrush GetRawAccentBrush(uint color)
    {
        if (_rawAccentBrushes.TryGetValue(color, out SolidColorBrush? existing)) return existing;
        if (_rawAccentBrushes.Count >= 256) _rawAccentBrushes.Clear();
        SolidColorBrush created = FreezeBrush(Color.FromArgb(
            (byte)(color >> 24),
            (byte)(color >> 16),
            (byte)(color >> 8),
            (byte)color));
        _rawAccentBrushes.Add(color, created);
        return created;
    }

    private static SolidColorBrush FreezeBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    internal Brush Brush(string key, Color fallback)
    {
        if (host.TryFindResource(key) is SolidColorBrush resource)
        {
            return resource;
        }
        if (_fallbackBrushes.TryGetValue(key, out SolidColorBrush? cached))
        {
            return cached;
        }
        SolidColorBrush brush = new(fallback);
        brush.Freeze();
        _fallbackBrushes.Add(key, brush);
        return brush;
    }

    internal FormattedText GetFormattedText(string value, Brush brush, double size, FontWeight weight)
    {
        double pixelsPerDip = VisualTreeHelper.GetDpi(host).PixelsPerDip;
        if (_cachedPixelsPerDip != pixelsPerDip)
        {
            _cachedPixelsPerDip = pixelsPerDip;
            _textCache.Clear();
            _textCacheOrder.Clear();
        }
        var key = (value, size, weight.ToOpenTypeWeight(), brush);
        if (_textCache.TryGetValue(key, out FormattedText? cached))
        {
            return cached;
        }
        FormattedText created = new(
            value,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(EmbeddedFontFamilies.Ui, FontStyles.Normal, weight, FontStretches.Normal),
            size,
            brush,
            pixelsPerDip);
        _textCache.Add(key, created);
        _textCacheOrder.Enqueue(key);
        while (_textCache.Count > MaximumFormattedTextCacheEntries
            && _textCacheOrder.TryDequeue(out var oldest))
        {
            _textCache.Remove(oldest);
        }
        return created;
    }

    private static Pen FrozenPen(Brush brush, double thickness, DashStyle? dashStyle = null)
    {
        Pen pen = new(brush, thickness) { DashStyle = dashStyle ?? DashStyles.Solid };
        pen.Freeze();
        return pen;
    }
}
