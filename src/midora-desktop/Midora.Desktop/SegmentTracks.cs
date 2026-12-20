using System.Windows;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop;

// One per project session. No reference back to a tab or to music data.
public sealed class TrackHeaderState : ObservableObject
{
    private TrackHeaderRows? _rows;
    private MidoraId? _selected;
    private bool _conductor;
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
            Set(ref _rows, value);
        }
    }
    // The immutable snapshot contains the initial flags. A monitoring change does
    // not invalidate note/Segment snapshots, track drop targets or their tile keys.
    public TimelineLaneState[]? Monitoring { get => _monitoring; private set => Set(ref _monitoring, value); }
    public MidoraId? SelectedTrackId
    {
        get => _selected;
        internal set { if (_selected != value) { SelectionVersion++; Set(ref _selected, value); } }
    }
    public bool ConductorSelected
    {
        get => _conductor;
        internal set { if (_conductor != value) { SelectionVersion++; Set(ref _conductor, value); } }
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
