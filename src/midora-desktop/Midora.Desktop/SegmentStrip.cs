using System.Windows;
using System.Windows.Input;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop;

internal sealed record SegmentStripView(bool Expanded, double Height, long StartTick, long TickSpan, long EditCursor);
internal sealed record StripBookmark(object Lifetime, CompressedMidoraIdSet Ids, MidoraId? Primary, MidoraId? Anchor);

/// <summary>Session view for the segment owning this tab. Only a visible, active
/// strip may borrow the current Arrangement snapshot; the bookmark never does.</summary>
public sealed class SegmentStrip : ObservableObject
{
    internal const double MinHeight = 64, MaxHeight = 240;
    // Keep the remembered canvas height independent of the overview below it.
    internal const double MinimumRowHeight = MinHeight + TimelineOverviewSurface.BarHeight;
    internal const double MaximumRowHeight = MaxHeight + TimelineOverviewSurface.BarHeight;
    private readonly TimelineWorkspaceViewModel _owner;
    private bool _expanded;
    private double _height = 96;
    public OverviewAxis HorizontalAxis { get; }
    private long? _editCursorTick;
    private string _pointerPositionText = string.Empty;
    private long _playbackTick;
    private long _timelineExtentEndTick = 1;
    private MidoraId? _track;
    private object? _lifetime;
    private TimelineRenderSnapshot? _snapshot;
    private TimelineSelectionSnapshot _selectionSnapshot = new(0, [], null);
    private StripBookmark? _bookmark;
    private SegmentStripGuide? _guide;
    private TimelineWorkspaceViewModel? _arrangement;

    internal SegmentStrip(TimelineWorkspaceViewModel owner)
    {
        _owner = owner;
        HorizontalAxis = new(PianoEditorDefaults.TickSpan, OnViewportChanged);
    }

    private void OnViewportChanged(bool moved, bool zoomed)
    {
        if (moved) Raise(nameof(StartTick));
        if (zoomed) Raise(nameof(TickSpan));
        if (!HorizontalAxis.Previewing) SaveView();
    }
    internal TimelineWorkspaceViewModel? Arrangement { set => _arrangement = value; }
    public TimelineEditorSettings? ArrangementSettings => _arrangement?.EditorSettings;
    private SegmentEditContext? _editing;
    public SegmentEditContext? Editing => _editing;
    internal long Publication { get; set; } = -1;
    // Lighter than an editor/snapshot, and unlike the history bookmark it
    // expires even when a tab is only suspended and then reactivated.
    internal object? PresentationToken { get; private set; }

    private void UpdateEditing()
    {
        if (_owner.IsPresentationSuspended || _owner.IsDisposed || _owner.ObjectId is not { } id
            || _owner.TracksOwnerId is not { } track || _arrangement?.Snapshot is not { } arrangement
            || !arrangement.TryGetSegmentWindow(id, out var window)
            || !arrangement.ItemsById.TryGetValue(id, out var item)
            || _arrangement.GetArrangementLane(item.Lane) is not { CanContainSegments: true } lane
            || lane.ObjectId != track || window.Offset != _owner.RangeStartTick || window.LocalEnd != _owner.RangeEndTick
            || window.Start - window.Offset != _owner.ProjectTickOffset)
        {
            Set(ref _editing, null, nameof(Editing));
            return;
        }
        bool midi = lane.Kind == ArrangementLaneKind.PureMidiTrack;
        if (_editing is not null && _editing.Publication == Publication && _editing.TrackId == track
            && _editing.Midi == midi && _editing.Owner == window) return;
        Set(ref _editing, new(Publication, track, midi, window), nameof(Editing));
    }

    internal WorkspaceSelection Selection { get; } = new();
    public TimelineSelectionSnapshot SelectionSnapshot => _selectionSnapshot;
    public TimelineRenderSnapshot? Snapshot => _snapshot;
    public long TimelineExtentEndTick => _timelineExtentEndTick;
    public SegmentStripGuide? Guide => _guide;
    public bool IsPresented => Snapshot is not null;
    public string PointerPositionText { get => _pointerPositionText; internal set => Set(ref _pointerPositionText, value); }
    public long PlaybackTick { get => _playbackTick; internal set => Set(ref _playbackTick, value); }

    public bool Expanded
    {
        get => _expanded;
        set
        {
            if (!_owner.IsSegment || _owner.IsDisposed || !Set(ref _expanded, value)) return;
            Refresh();
            Raise(nameof(RowHeight));
            Raise(nameof(MinimumHeight));
            SaveView();
        }
    }

    public double MinimumHeight => Expanded ? MinimumRowHeight : 0;
    public GridLength RowHeight
    {
        get => new(Expanded ? _height + TimelineOverviewSurface.BarHeight : 0);
        set
        {
            if (Expanded && value.IsAbsolute && value.Value > 0
                && Set(ref _height, Math.Clamp(value.Value - TimelineOverviewSurface.BarHeight, MinHeight, MaxHeight))) SaveView();
        }
    }

    public long StartTick
    {
        get => HorizontalAxis.Visible.Start;
        set => HorizontalAxis.Set(HorizontalAxis.Committed with
            { Start = Math.Clamp(value, 0, long.MaxValue - HorizontalAxis.Committed.Span) });
    }

    public long TickSpan
    {
        get => HorizontalAxis.Visible.Span;
        set
        {
            long span = Math.Clamp(value, TimelineTickMath.MinimumSpan, TimelineTickMath.MaximumSpan);
            HorizontalAxis.Set(new(Math.Min(HorizontalAxis.Committed.Start, long.MaxValue - span), span));
        }
    }

    public long? EditCursorTick
    {
        get => _editCursorTick;
        internal set { if (value is long tick && Set(ref _editCursorTick, Math.Max(0, tick))) SaveView(); }
    }

    internal SegmentStripView? View => _editCursorTick is long cursor
        ? new(Expanded, _height, HorizontalAxis.Committed.Start, HorizontalAxis.Committed.Span, cursor) : null;

    private void SaveView() => _owner.EditorState?.CaptureLocal();

    internal void Restore(SegmentStripView? state)
    {
        if (state is null) return;
        _height = state.Height;
        TickSpan = state.TickSpan;
        StartTick = state.StartTick;
        EditCursorTick = state.EditCursor;
        _expanded = state.Expanded;
        Raise(nameof(Expanded));
        Raise(nameof(MinimumHeight));
        Raise(nameof(RowHeight));
    }

    internal void Locate()
    {
        if (Guide is { } guide) StartTick = guide.LocateStart(TickSpan);
    }

    internal void LocatePiano()
    {
        if (!IsPresented || Editing is not { Owner: var window } || Guide is not { } guide
            || window.SegmentId != _owner.ObjectId || window.Start != guide.Start || window.End != guide.End)
            return;
        _owner.CenterViewportOnTick(guide.LocatePianoTick(StartTick, StartTick + TickSpan, window.Offset));
    }

    internal void Zoom(double factor)
    {
        long center = StartTick + TickSpan / 2;
        TickSpan = TimelineTickMath.ScaleSpan(TickSpan, factor);
        StartTick = center - TickSpan / 2;
    }

    internal void UpdateGuide()
    {
        if (!IsPresented || _owner.RangeStartTick is not long offset || _owner.RangeEndTick is not long end)
            return;
        var guide = SegmentStripGuide.Project(offset + _owner.ProjectTickOffset, offset,
            end - offset, _owner.StartTick, _owner.TickSpan);
        Set(ref _guide, guide, nameof(Guide));
    }

    internal void ReconcileAfterRefresh()
    {
        UpdateEditing();
        // An unrelated edit can replace the shared Arrangement projection without
        // rebuilding this editor. Undo can also restore only our upper selection.
        if (Snapshot is not { } projection) return;
        if (!projection.ProjectsArrangement(_arrangement?.Snapshot)) Refresh();
        else if (!SelectionSnapshot.MetricsAreComplete) PublishSelection();
    }

    internal void Refresh()
    {
        UpdateEditing();
        if (!Expanded || _owner.IsDisposed || _owner.TracksOwnerId is not { } track || _owner.ObjectId is not { } owner)
        {
            ReleaseSelection();
            HideProjection();
            return;
        }
        if (_track != track)
        {
            ReleaseSelection();
            _track = track;
            _lifetime = new();
        }
        if (_owner.IsPresentationSuspended) return;
        var projection = _arrangement?.Snapshot?.ProjectSegmentStrip(track, owner);
        if (projection is null)
        {
            Suspend();
            return;
        }
        PresentationToken ??= new object();
        bool wasVisible = IsPresented;
        Set(ref _snapshot, projection, nameof(Snapshot));
        UpdateGuide();
        if (_editCursorTick is null && Guide is { } guide && _owner.RangeStartTick is long offset)
        {
            TickSpan = _owner.EditorSettings.InitialSegmentTimelineSpan(guide);
            Locate();
            EditCursorTick = guide.MapEditorTick(_owner.EditCursorTick, offset);
        }
        // As in Arrangement, freeze the content extent on publication. Panning
        // only moves the thumb; it must not rescan the track on every frame.
        Set(ref _timelineExtentEndTick, TimelineWorkspaceViewModel.OverviewExtent(
            projection.MaximumEndTick, _owner.EditorSettings.TicksPerQuarterNote, StartTick, TickSpan),
            nameof(TimelineExtentEndTick));
        PublishSelection();
        if (!wasVisible) Raise(nameof(IsPresented));
    }

    internal void Suspend()
    {
        Set(ref _editing, null, nameof(Editing));
        HideProjection();
    }

    private void HideProjection()
    {
        HorizontalAxis.Cancel();
        PointerPositionText = string.Empty;
        PresentationToken = null;
        Set(ref _guide, null, nameof(Guide));
        if (Set(ref _snapshot, null, nameof(Snapshot))) Raise(nameof(IsPresented));
    }

    internal void Release()
    {
        _arrangement = null;
        Suspend();
        ReleaseSelection();
    }

    private void ReleaseSelection()
    {
        if (_lifetime is null) return;
        _track = null;
        _lifetime = null;
        Deselect();
    }

    internal void Select(MidoraId id, ModifierKeys modifiers, bool context = false)
    {
        if (Snapshot?.TryGetItem(id, out _) != true) return;
        if (context && Selection.IdSet.Contains(id)) return;
        if (!context && modifiers.HasFlag(ModifierKeys.Control)) Selection.Toggle(id);
        else if (!context && modifiers.HasFlag(ModifierKeys.Shift)) Selection.Add(id);
        else Selection.Replace(id);
        PublishSelection();
    }

    internal void SelectAll()
    {
        if (Snapshot is not { } snapshot) return;
        Apply(snapshot.MaterializeRangeSelection(0, long.MaxValue, 0, 1, 0, 1, false,
            SelectionSnapshot, WorkspaceSelectionRangeMode.Replace));
    }

    internal void Deselect()
    {
        Selection.Clear();
        PublishSelection();
    }

    internal void SelectCreated(CompressedMidoraIdSet ids, MidoraId? first, TimelineRenderSnapshot before)
    {
        Selection.AdoptMaterialized(ids, first);
        // With a Dispatcher the old immutable snapshot can still be bound here.
        // The pending rebuild will validate and publish metrics against the new one.
        PublishSelection(validate: !ReferenceEquals(Snapshot, before));
    }

    internal void Apply(TimelineMaterializedSelection result)
    {
        if (!IsPresented || !result.IsCurrent(Selection.Revision) || result.IsUnchanged) return;
        Selection.AdoptMaterialized(result.Ids, result.Primary, result.Anchor);
        PublishSelection();
    }

    internal StripBookmark? Bookmark => _lifetime is null ? null :
        _bookmark ??= new(_lifetime, Selection.SharedIds, Selection.Primary, Selection.Anchor);

    internal void RestoreSelection(StripBookmark? bookmark)
    {
        if (bookmark is null || !ReferenceEquals(_lifetime, bookmark.Lifetime) || ReferenceEquals(bookmark, _bookmark))
            return;
        Selection.AdoptMaterialized(bookmark.Ids, bookmark.Primary, bookmark.Anchor);
        // Undo restores before rebuilding the projection, which may not yet contain a restored segment.
        PublishSelection(validate: false);
    }

    private void PublishSelection(bool validate = true)
    {
        // Segment highlighting uses visible rectangles, not a retained copy of all selected geometry.
        Dictionary<TimelineItemKind, TimelineSelectionMetrics>? metrics = null;
        if (validate && Snapshot is { } snapshot && Selection.Ids.Count != 0)
        {
            TimelineRenderItem first = default;
            long end = 0;
            int found = 0;
            foreach (var id in Selection.Ids)
            {
                if (!snapshot.TryGetItem(id, out var item)) continue;
                if (found++ == 0 || item.StartTick < first.StartTick) first = item;
                end = Math.Max(end, item.EndTick);
            }
            if (found != Selection.Ids.Count)
            {
                var retained = CompressedMidoraIdSet.Create(Selection.Ids.Where(id => snapshot.TryGetItem(id, out _)));
                Selection.AdoptPrepared(Selection.PrepareRetained(retained));
            }
            if (found > 0) metrics = new()
            {
                [TimelineItemKind.Segment] = new(found, first.StartTick, end, 0, 0, 0, 0, first)
            };
        }

        if (_selectionSnapshot.Revision != Selection.Revision) _bookmark = null;
        _selectionSnapshot = TimelineSelectionSnapshot.FromWorkspaceSelection(Selection,
            metrics: metrics, metricsAreComplete: metrics is not null);
        Raise(nameof(SelectionSnapshot));
    }
}
