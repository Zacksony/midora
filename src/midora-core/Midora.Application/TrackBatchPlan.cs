using Midora.Domain;

namespace Midora.Application;

/// <summary>
/// An immutable difference between two validated track topologies. The history
/// entry retains only changed fields/owners and the removed objects, never a
/// second copy of their content. Repository order is independent of row order.
/// </summary>
internal sealed class TrackBatchPlan : IProjectEditCommand
{
    private readonly MidoraProject _source;
    private readonly long _start, _end;
    private readonly TrackRow[] _before;
    private readonly TrackRow[] _after;
    private readonly ProjectChangeSet _changes;
    internal IReadOnlyList<TrackRow> Result => _after;
    internal IReadOnlyList<string> Warnings { get; }
    internal IReadOnlyDictionary<MidoraId, string> RetiringGroups { get; }
    internal IReadOnlySet<MidoraId> Direct { get; }
    internal bool Changed { get; }
    internal bool Reordered { get; }
    public string Name { get; }

    internal TrackBatchPlan(string name, MidoraProject source, long start, long end,
        TrackRow[] before, TrackRow[] after, HashSet<MidoraId> direct,
        IReadOnlyDictionary<MidoraId, string> retiring, IReadOnlyList<string> warnings)
    {
        Name = name;
        _source = source;
        _start = start;
        _end = end;
        _before = before;
        _after = after;
        Direct = direct;
        RetiringGroups = retiring;
        Warnings = warnings;
        Changed = !before.SequenceEqual(after);
        Reordered = before.Length == after.Length
            && !before.Select(t => t.Id).SequenceEqual(after.Select(t => t.Id));
        Validate(after);
        bool topology = Reordered || before.Length != after.Length;
        _changes = new();
        for (int i = 0; !topology && i < after.Length; i++)
        {
            var a = before[i];
            var b = after[i];
            topology = a.Group != b.Group || a.Definition != b.Definition || a.Route != b.Route
                || a.BoundName != b.BoundName || a.RootName != b.RootName;
            if (a.Name != b.Name) (a.Logical ? _changes.TrackIds : _changes.PureMidiTrackIds).Add(a.Id);
            if (a.Color != b.Color) _changes.PresentationTrackIds.Add(a.Id);
        }
        if (topology) _changes = new() { AffectsEverything = true };
    }

    private static void Validate(TrackRow[] rows)
    {
        var blocks = new HashSet<MidoraId>();
        var groups = new Dictionary<MidoraId, TrackRow>();
        var addresses = new HashSet<(int, int)>();
        MidoraId? last = null;
        foreach (var t in rows)
        {
            if (t.Block != last && !blocks.Add(t.Block))
                throw new InvalidOperationException("The change would split a shared track group.");
            last = t.Block;
            if (t.Group is not { } id)
            {
                if (!t.Logical || t.SegmentCount != 0 || t.Definition != null)
                    throw new InvalidOperationException("Unbinding requires an empty track without any Segments.");
                continue;
            }
            if (groups.TryGetValue(id, out var first))
            {
                if (first.Definition != t.Definition || first.Route != t.Route || first.Logical != t.Logical)
                    throw new InvalidOperationException("A shared group must use a single instrument or route.");
                continue;
            }
            groups.Add(id, t);
            if (t.Route is { Fixed: true } route && !addresses.Add((route.Port, route.Channel)))
                throw new InvalidOperationException("Fixed tracks at the same address must share a MIDI Channel.");
        }
    }

    internal IReadOnlyList<string> Summarize() => Preview().Select(p => p.Text).ToArray();

    internal IEnumerable<(TrackRow Row, string Text)> Preview()
    {
        var previous = _before.Select((row, i) => (row, i)).ToDictionary(p => p.row.Id);
        static Dictionary<MidoraId, int> Anchors(TrackRow[] rows) =>
            rows.Select((row, i) => (row.Group, i)).Where(pair => pair.Group.HasValue)
                .GroupBy(pair => pair.Group!.Value).Where(g => g.Count() > 1)
                .ToDictionary(g => g.Key, g => g.First().i + 1);
        var original = Anchors(_before);
        var final = Anchors(_after);
        var names = _source.EventInstruments.Select((d, index) => (d.Id, index)).ToDictionary(p => p.Id, p => p.index + 1);
        string Binding(TrackRow t, Dictionary<MidoraId, int> groups)
        {
            string label = t.Definition is { } id && names.TryGetValue(id, out var ordinal)
                ? $"{ordinal}. {t.Binding}" : t.Binding;
            return t.Group is { } group && groups.TryGetValue(group, out var start)
                ? $"{label} (group at #{start})" : label;
        }
        for (int i = 0; i < _after.Length; i++)
        {
            var row = _after[i];
            var (old, index) = previous[row.Id];
            string prior = Binding(old, original), current = Binding(row, final);
            if (!Direct.Contains(row.Id) && old == row && i == index && prior == current) continue;
            string label = old.Name == row.Name ? row.Label : $"{old.Label} → {row.Label}";
            string number = i == index ? $"#{i + 1}" : $"#{index + 1} → #{i + 1}";
            string target = prior == current && old.Group == row.Group ? current : $"{prior} → {current}";
            string color = row.Color is { } c ? $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}" :
                row.Logical ? "Inherited" : "Default";
            yield return (row, $"{number}   {label}   /   {target}   /   {color}" + (Direct.Contains(row.Id) ? "" : "   (not selected)"));
        }
    }

    public IPreparedProjectEdit Prepare(MidoraProject project)
    {
        if (!ReferenceEquals(_source, project) || project.NextStableId != _start
            || !_before.SequenceEqual(TrackRow.Read(project)))
            throw new InvalidOperationException("The tracks changed after the preview. Reopen the command.");
        return new Edit(project, _before, _after, _end, Changed, _changes);
    }

    private sealed class Edit : IPreparedProjectEdit
    {
        private readonly List<(LogicalTrack Track, TrackRow Original, TrackRow Final)> _logical = [];
        private readonly List<(PureMidiTrack Track, TrackRow Original, TrackRow Final)> _midi = [];
        private readonly List<(MidiChannelRoot Root, TrackRow Original, TrackRow Final)> _roots = [];
        private readonly List<(EventInstrumentUsage Usage, MidoraId Original, MidoraId Final)> _usages = [];
        private readonly RepositoryEdit<ArrangementTrackReference>? _order;
        private readonly RepositoryEdit<LogicalTrack>? _logicalList;
        private readonly RepositoryEdit<PureMidiTrack>? _midiList;
        private readonly RepositoryEdit<EventInstrumentUsage>? _usageList;
        private readonly RepositoryEdit<MidiChannelRoot>? _rootList;
        private readonly long _end;
        public bool HasChanges { get; }
        public ProjectChangeSet Changes { get; }

        internal Edit(MidoraProject project, TrackRow[] before, TrackRow[] after, long end,
            bool changed, ProjectChangeSet changes)
        {
            HasChanges = changed;
            Changes = changes;
            _end = end;
            if (!changed) return;
            var old = before.ToDictionary(t => t.Id);
            var final = after.ToDictionary(t => t.Id);
            foreach (var track in project.Tracks)
                if (final.TryGetValue(track.Id, out var row) && row != old[track.Id])
                {
                    // The live name is for preview. A file opened from disk need not have a
                    // LastBound name, so do not synthesize it on rename/colour changes or Undo.
                    var previous = old[track.Id] with { BoundName = track.LastBoundEventInstrumentName };
                    _logical.Add((track, previous, row.Definition == previous.Definition
                        ? row with { BoundName = previous.BoundName } : row));
                }
            foreach (var track in project.PureMidiTracks)
                if (final.TryGetValue(track.Id, out var row) && row != old[track.Id])
                    _midi.Add((track, old[track.Id], row));
            if (!changes.AffectsEverything) return;
            _order = RepositoryEdit<ArrangementTrackReference>.Diff(project.ArrangementTracks, after.Select(t => t.Reference));
            if (before.Length != after.Length)
            {
                _logicalList = RepositoryEdit<LogicalTrack>.Diff(project.Tracks,
                    project.Tracks.Where(t => final.ContainsKey(t.Id)));
                _midiList = RepositoryEdit<PureMidiTrack>.Diff(project.PureMidiTracks,
                    project.PureMidiTracks.Where(t => final.ContainsKey(t.Id)));
            }
            var prior = before.Where(t => t.Group.HasValue).DistinctBy(t => t.Group).ToDictionary(t => t.Group!.Value);
            var groups = after.Where(t => t.Group.HasValue).DistinctBy(t => t.Group).ToDictionary(t => t.Group!.Value);
            List<EventInstrumentUsage> usages = [];
            List<MidiChannelRoot> roots = [];
            foreach (var usage in project.EventInstrumentUsages)
            {
                if (!groups.TryGetValue(usage.Id, out var row))
                {
                    if (!prior.ContainsKey(usage.Id)) usages.Add(usage);
                    continue;
                }
                usages.Add(usage);
                if (usage.EventInstrumentId != row.Definition)
                    _usages.Add((usage, usage.EventInstrumentId, row.Definition!.Value));
            }
            foreach (var root in project.MidiChannelRoots)
            {
                if (!groups.TryGetValue(root.Id, out var row))
                {
                    if (!prior.ContainsKey(root.Id)) roots.Add(root);
                    continue;
                }
                roots.Add(root);
                var original = prior[root.Id];
                if (row.Route != original.Route || row.RootName != original.RootName)
                    _roots.Add((root, original, row));
            }
            foreach (var (id, row) in groups)
            {
                if (prior.ContainsKey(id)) continue;
                if (row.Logical)
                    usages.Add(new(project, id) { EventInstrumentId = row.Definition!.Value });
                else
                {
                    var root = new MidiChannelRoot(project, id) { Name = row.RootName! };
                    SetRoute(root, row);
                    roots.Add(root);
                }
            }
            _usageList = RepositoryEdit<EventInstrumentUsage>.Diff(project.EventInstrumentUsages, usages);
            _rootList = RepositoryEdit<MidiChannelRoot>.Diff(project.MidiChannelRoots, roots);
        }

        private static void SetRoute(MidiChannelRoot root, TrackRow row)
        {
            TrackRoute value = row.Route!.Value;
            root.Name = row.RootName!;
            root.RoutingMode = value.Fixed ? MidiChannelRootRoutingMode.Fixed : MidiChannelRootRoutingMode.Auto;
            root.FixedZeroBasedPort = (byte)(value.Port - 1);
            root.FixedZeroBasedChannel = (byte)(value.Channel - 1);
            root.ChannelMode = value.Mode;
        }

        public void Apply(MidoraProject project) => Write(project, true);
        public void Undo(MidoraProject project) => Write(project, false);

        private void Write(MidoraProject p, bool forward)
        {
            _usageList?.Reserve(p.EventInstrumentUsages, forward);
            _rootList?.Reserve(p.MidiChannelRoots, forward);
            if (forward) p.AdvanceNextStableId(_end);
            foreach (var (track, old, updated) in _logical)
            {
                var t = forward ? updated : old;
                track.Name = t.Name;
                track.ColorOverride = t.Color;
                track.EventInstrumentUsageId = t.Group;
                track.LastBoundEventInstrumentName = t.BoundName;
            }
            foreach (var (track, old, updated) in _midi)
            {
                var t = forward ? updated : old;
                track.Name = t.Name;
                track.Color = t.Color;
                track.MidiChannelRootId = t.Group!.Value;
            }
            foreach (var (root, old, updated) in _roots) SetRoute(root, forward ? updated : old);
            foreach (var (usage, old, updated) in _usages) usage.EventInstrumentId = forward ? updated : old;
            _order?.Write(p.ArrangementTracks, forward);
            _logicalList?.Write(p.Tracks, forward);
            _midiList?.Write(p.PureMidiTracks, forward);
            _usageList?.Write(p.EventInstrumentUsages, forward);
            _rootList?.Write(p.MidiChannelRoots, forward);
        }

        private sealed record RepositoryEdit<T>(T[] Before, T[] After)
        {
            internal static RepositoryEdit<T>? Diff(List<T> original, IEnumerable<T> target)
            {
                T[] values = target.ToArray();
                return original.SequenceEqual(values) ? null : new(original.ToArray(), values);
            }
            internal void Reserve(List<T> list, bool forward) => list.EnsureCapacity((forward ? After : Before).Length);

            internal void Write(List<T> list, bool forward)
            {
                list.Clear();
                list.AddRange(forward ? After : Before);
            }
        }
    }
}
