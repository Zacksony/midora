using System.Collections.Frozen;
using System.Windows;
using System.Windows.Input;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop;

// One per project session. No reference back to a tab or to music data.
internal sealed record HeaderSelection(FrozenSet<MidoraId> Ids, MidoraId? Primary, MidoraId? Anchor, bool Conductor)
{
    internal static readonly HeaderSelection Empty = new(FrozenSet<MidoraId>.Empty, null, null, false);
}

public sealed class TrackHeaderState : ObservableObject
{
    private TrackHeaderRows? _rows;
    internal HeaderSelection Selection { get; private set; } = HeaderSelection.Empty;
    public IReadOnlySet<MidoraId> SelectedIds => Selection.Ids;
    private TimelineLaneState[]? _monitoring;
    // Session-only. Neither layout control manipulates the piano viewport or project data.
    private double _sidebarHeight = 56;
    private GridLength _arrangementWidth = new(TimelineSurface.ArrangementLaneHeaderWidth);
    public double SidebarRowHeight
    {
        get => _sidebarHeight;
        set => Set(ref _sidebarHeight, value);
    }
    public GridLength ArrangementColumnWidth
    {
        get => _arrangementWidth;
        set
        {
            if (value.IsAbsolute)
                Set(ref _arrangementWidth, new GridLength(Math.Clamp(value.Value, TimelineWorkspaceViewModel.MinimumTracksWidth,
                    TimelineWorkspaceViewModel.MaximumTracksWidth)));
        }
    }
    internal long SelectionVersion { get; private set; }
    public TrackHeaderRows? Rows
    {
        get => _rows;
        internal set
        {
            if (ReferenceEquals(_rows, value)) return;
            Monitoring = null;
            if (value != null && Selection.Primary.HasValue)
            {
                var live = value.ArrangementLanes.Where(l => l.ObjectId is { } id && SelectedIds.Contains(id)
                    && (IsReal(l) || SelectedIds.Count == 1 && IsDamaged(l))).Select(l => l.ObjectId!.Value).ToArray();
                if (live.Length != SelectedIds.Count || Selection.Anchor is { } a &&
                    !value.ArrangementLanes.Any(l => l.ObjectId == a))
                    Select(live, Selection.Primary, live.Contains(Selection.Anchor ?? default) ? Selection.Anchor : null);
            }
            Set(ref _rows, value);
        }
    }
    // The immutable snapshot contains the initial flags. A monitoring change does
    // not invalidate note/Segment snapshots, track drop targets or their tile keys.
    public TimelineLaneState[]? Monitoring { get => _monitoring; private set => Set(ref _monitoring, value); }
    public MidoraId? SelectedTrackId
    {
        get => Selection.Primary;
        internal set => Restore(value is { } id
            ? new(new[] { id }.ToFrozenSet(), id, id, false) : HeaderSelection.Empty);
    }
    public bool ConductorSelected
    {
        get => Selection.Conductor;
        internal set
        {
            if (value != ConductorSelected) Restore(HeaderSelection.Empty with { Conductor = value });
        }
    }

    private static bool IsReal(ArrangementLaneDescriptor lane) =>
        lane.Kind is ArrangementLaneKind.LogicalTrack or ArrangementLaneKind.PureMidiTrack;
    private static bool IsDamaged(ArrangementLaneDescriptor lane) =>
        lane.Kind is ArrangementLaneKind.DamagedLogicalTrack or ArrangementLaneKind.DamagedPureMidiTrack;

    internal void Restore(HeaderSelection value)
    {
        if (Selection == value || Selection.Primary == value.Primary && Selection.Anchor == value.Anchor
            && Selection.Conductor == value.Conductor && Selection.Ids.SetEquals(value.Ids)) return;
        Selection = value;
        SelectionVersion++;
        Raise(nameof(SelectedIds));
        Raise(nameof(SelectedTrackId));
        Raise(nameof(ConductorSelected));
    }

    internal void Select(IReadOnlyCollection<MidoraId> ordered, MidoraId? primary = null, MidoraId? anchor = null)
    {
        if (ordered.Count == 0) { Restore(HeaderSelection.Empty); return; }
        var ids = ordered.ToFrozenSet();
        if (primary is null || !ids.Contains(primary.Value)) primary = ordered.First();
        Restore(new(ids, primary, anchor ?? primary, false));
    }

    internal void SelectAll()
    {
        if (Rows is not { } rows) return;
        var ids = rows.ArrangementLanes.Where(IsReal).Select(l => l.ObjectId!.Value).ToArray();
        Select(ids, SelectedTrackId);
    }

    internal void Click(ArrangementLaneDescriptor lane, ModifierKeys modifiers, bool context)
    {
        if (lane.Kind == ArrangementLaneKind.Conductor)
        {
            ConductorSelected = context || !ConductorSelected;
            return;
        }
        if (lane.ObjectId is not { } id || !IsReal(lane) && !IsDamaged(lane)) return;
        if (context && SelectedIds.Contains(id)) return;
        if (!context && IsReal(lane) && Rows is { } rows)
        {
            bool control = modifiers.HasFlag(ModifierKeys.Control);
            var real = rows.ArrangementLanes.Where(IsReal);
            if (modifiers.HasFlag(ModifierKeys.Shift) && Selection.Anchor is { } anchor
                && real.FirstOrDefault(l => l.ObjectId == anchor) is { ObjectId: not null } start)
            {
                int first = Math.Min(start.Lane, lane.Lane), last = Math.Max(start.Lane, lane.Lane);
                Select(real.Where(l => l.Lane >= first && l.Lane <= last ||
                        control && SelectedIds.Contains(l.ObjectId!.Value))
                    .Select(l => l.ObjectId!.Value).ToArray(), id, anchor);
                return;
            }
            if (control)
            {
                bool add = !SelectedIds.Contains(id);
                Select(real.Where(l => l.ObjectId == id ? add : SelectedIds.Contains(l.ObjectId!.Value))
                    .Select(l => l.ObjectId!.Value).ToArray(), add ? id : SelectedTrackId, id);
                return;
            }
        }
        SelectedTrackId = !context && SelectedIds.Count == 1 && SelectedTrackId == id ? null : id;
    }

    internal void RefreshMonitoring(IReadOnlySet<MidoraId> muted, IReadOnlySet<MidoraId> solo)
    {
        if (Rows is not { } rows) return;
        var flags = new TimelineLaneState[rows.ArrangementLanes.Count];
        for (int i = 0; i < flags.Length; i++)
        {
            if (rows.ArrangementLanes[i].ObjectId is not { } id) continue;
            if (muted.Contains(id)) flags[i] |= TimelineLaneState.Muted;
            if (solo.Contains(id)) flags[i] |= TimelineLaneState.Solo;
        }
        Monitoring = flags;
    }
}

public sealed partial class TimelineWorkspaceViewModel
{
    internal const double MinimumTracksWidth = 164;
    internal const double MaximumTracksWidth = 600;
    private bool _temporaryTracks;
    private bool _tracksPreferred = true;
    private double _tracksWidth = TimelineSurface.ArrangementLaneHeaderWidth;
    private MidoraId? _tracksOwner;
    private TrackOnionIndicators _indicators = TrackOnionIndicators.Empty;

    public MidoraId? TracksOwnerId { get => _tracksOwner; private set => Set(ref _tracksOwner, value); }
    public TrackOnionIndicators TrackIndicators { get => _indicators; internal set => Set(ref _indicators, value); }
    internal bool TracksPreferred => _tracksPreferred;
    public GridLength TracksColumnWidth
    {
        get => new(ShowTracks ? TracksWidth : 0);
        set { if (ShowTracks && value.IsAbsolute) TracksWidth = value.Value; }
    }
    public double TracksColumnMinimum => ShowTracks ? MinimumTracksWidth : 0;

    private void NotifyTracksVisibility()
    {
        Raise(nameof(ShowTracks));
        Raise(nameof(TracksColumnMinimum));
        Raise(nameof(TracksColumnWidth));
    }

    public double TracksWidth
    {
        get => _tracksWidth;
        set
        {
            if (IsSegment && double.IsFinite(value)
                && Set(ref _tracksWidth, Math.Clamp(value, MinimumTracksWidth, MaximumTracksWidth)))
                Raise(nameof(TracksColumnWidth));
        }
    }
    public bool ShowTracks
    {
        get => IsSegment && (_temporaryTracks || _tracksPreferred);
        set
        {
            if (!IsSegment) return;
            bool temporary = _temporaryTracks;
            _temporaryTracks = false;
            if (Set(ref _tracksPreferred, value, nameof(TracksPreferred)) || temporary) NotifyTracksVisibility();
        }
    }

    internal void RestoreTracks(bool preferred, double width)
    {
        if (Set(ref _tracksPreferred, preferred, nameof(TracksPreferred))) NotifyTracksVisibility();
        TracksWidth = width;
    }

    internal void RevealTracks()
    {
        if (ShowTracks) return;
        _temporaryTracks = true;
        NotifyTracksVisibility();
    }

    private void ClearTemporaryTracks()
    {
        if (!_temporaryTracks) return;
        _temporaryTracks = false;
        NotifyTracksVisibility();
    }
}
