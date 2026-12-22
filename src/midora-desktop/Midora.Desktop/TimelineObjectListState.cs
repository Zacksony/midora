using System.Windows;
using Midora.Domain;

namespace Midora.Desktop;

// Separate from the serializable workspace registry snapshot. A filtered
// row ordinal must not become the saved position of the unfiltered editor.
internal sealed class ObjectListSessionFilters
{
    private readonly Dictionary<EditorStateOwner, Entry> _filters = [];
    private long _cost;
    internal sealed class Entry(ObjectListFilter filter, int original, long cost)
    {
        public ObjectListFilter Filter { get; } = filter;
        public int Original { get; } = original;
        public int First { get; set; }
        public long Cost { get; } = cost;
    }

    internal Entry? Get(EditorStateOwner key) => _filters.GetValueOrDefault(key);
    internal void Set(EditorStateOwner key, ObjectListFilter? filter, int original)
    {
        long charge = filter?.SessionBytes ?? 0;
        long next = _cost - (Get(key)?.Cost ?? 0) + charge;
        if (next > 16L * 1024 * 1024)
            throw new InvalidOperationException("The project reached its List filter memory limit. Reset another filter first.");
        if (filter == null) _filters.Remove(key);
        else _filters[key] = new(filter, original, charge);
        _cost = next;
    }
    internal void Prune(Func<EditorStateOwner, bool> exists)
    {
        foreach (var key in _filters.Keys.Where(key => !exists(key)).ToArray()) Set(key, null, 0);
    }
    internal void Clear() { _filters.Clear(); _cost = 0; }
}

/// <summary>Workspace-only layout and lazy source lifetime. Never Project presentation.</summary>
public sealed class TimelineObjectListState : ObservableObject
{
    private bool _isVisible;
    private bool _isActive;
    internal const double DefaultWidth = 400;
    private double _width = DefaultWidth;
    private int _firstRow;
    private Func<TimelineObjectListSource?>? _factory;
    private TimelineObjectListSource? _source;
    private string _errorText = "";
    internal ObjectListSessionFilters Filters { get; set; } = new();
    private EditorStateOwner? _currentOwner;
    private static EditorStateOwner Owner(TimelineObjectListSource source) =>
        source.OwnerKind == TimelineObjectListOwnerKind.SubVoice
            ? new(EditorStateOwnerKind.SubVoice, source.OwnerId, source.InstrumentId)
            : new(EditorStateOwnerKind.Segment, source.OwnerId);
    internal void RestorePosition(EditorStateOwner owner, int first)
    {
        _currentOwner = owner;
        FirstRow = Filters.Get(owner)?.First ?? first;
    }
    internal int SavedPosition(EditorStateOwner owner) => Filters.Get(owner)?.Original ?? FirstRow;
    private string _status = "";
    private string _notice = "";
    public string Status
    {
        get => _notice.Length == 0 ? _status : _status + Environment.NewLine + _notice;
        internal set => Set(ref _status, value);
    }
    internal string Notice
    {
        set { if (Set(ref _notice, value)) Raise(nameof(Status)); }
    }
    public bool HasFilter => Source?.View.Filter != null;
    internal MidoraId? TopRowId { get; set; }

    internal void ApplyFilter(ObjectListFilter? filter)
    {
        if (Source is not { IsDisposed: false } source) return;
        if (filter?.IsEmpty == true) filter = null;
        if (ReferenceEquals(filter, source.View.Filter)) return;
        var owner = Owner(source);
        int original = SavedPosition(owner);
        Filters.Set(owner, filter, original);
        TopRowId = null;
        Notice = "";
        source.ApplyFilter(filter);
        FirstRow = filter == null ? original : 0;
        Raise(nameof(HasFilter));
    }

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (!Set(ref _isVisible, value)) return;
            Raise(nameof(ColumnWidth));
            if (!value) SetActive(false);
        }
    }

    public GridLength ColumnWidth
    {
        get => new(IsVisible ? _width : 0);
        set
        {
            if (!IsVisible || !value.IsAbsolute || !double.IsFinite(value.Value)) return;
            LayoutWidth = value.Value;
        }
    }

    internal double LayoutWidth
    {
        get => _width;
        set
        {
            if (!double.IsFinite(value) || !Set(ref _width, Math.Clamp(value, 240, 700))) return;
            Raise(nameof(ColumnWidth));
        }
    }

    public int FirstRow
    {
        get => _firstRow;
        set
        {
            if (_currentOwner is { } key && Filters.Get(key) is { } entry) entry.First = Math.Max(0, value);
            Set(ref _firstRow, Math.Max(0, value));
        }
    }
    public TimelineObjectListSource? Source { get => _source; private set => Set(ref _source, value); }
    public string ErrorText { get => _errorText; private set => Set(ref _errorText, value); }

    internal void SetFactory(Func<TimelineObjectListSource?>? factory)
    {
        _factory = factory;
        if (_isActive) RefreshSource();
    }

    internal void SetActive(bool active)
    {
        _isActive = active && IsVisible;
        if (_isActive) RefreshSource();
        else ReleaseSource();
    }

    private void RefreshSource()
    {
        TimelineObjectListSource? next;
        try { next = _factory?.Invoke(); ErrorText = ""; }
        catch (Exception ex) { ReleaseSource(); ErrorText = ex.Message; return; }
        if (Source is not null && next is not null && Source.IsSameContent(next))
        {
            (next as IDisposable)?.Dispose();
            return;
        }
        bool anchor = Source != null && next != null && Source.OwnerId == next.OwnerId && HasFilter;
        ReleaseSource();
        if (!anchor) TopRowId = null;
        if (next != null)
        {
            _currentOwner = Owner(next);
            if (Filters.Get(_currentOwner.Value) is { } filter) next.ApplyFilter(filter.Filter);
        }
        Source = next;
        Raise(nameof(HasFilter));
    }

    private void ReleaseSource()
    {
        TimelineObjectListSource? previous = Source;
        Source = null;
        Notice = "";
        Status = "";
        Raise(nameof(HasFilter));
        (previous as IDisposable)?.Dispose();
    }
}
