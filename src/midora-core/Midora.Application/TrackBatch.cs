using Midora.Domain;

namespace Midora.Application;

/// <summary>One-based address. Auto does not borrow its last compiled Port/Channel.</summary>
internal readonly record struct TrackRoute(bool Fixed, int Port, int Channel, MidiChannelMode Mode)
{
    internal static TrackRoute Read(MidiChannelRoot root) => new(
        root.RoutingMode == MidiChannelRootRoutingMode.Fixed, root.FixedZeroBasedPort + 1,
        root.FixedZeroBasedChannel + 1, root.ChannelMode);

    public override string ToString() => Fixed ? $"P{Port}.Ch{Channel} · {Mode}" : $"Auto · {Mode}";
}

internal sealed record TrackRow(ArrangementTrackReference Reference, string Name, MidoraColor? Color,
    MidoraId? Group, MidoraId? Definition, string? BoundName, TrackRoute? Route, string? RootName, int SegmentCount)
{
    internal MidoraId Id => Reference.TrackId;
    internal bool Logical => Reference.Kind == ArrangementTrackKind.LogicalTrack;
    internal MidoraId Block => Route is { Fixed: true } ? Id : Group ?? Id;
    internal string Label => string.IsNullOrWhiteSpace(Name) ? (Logical ? "Logical Track" : "MIDI Track") : Name;
    internal string Binding => Route?.ToString() ?? (Group.HasValue ? BoundName ?? "Instrument" : "Unbound");

    internal static TrackRow[] Read(MidoraProject project)
    {
        var logical = project.Tracks.ToDictionary(t => t.Id);
        var midi = project.PureMidiTracks.ToDictionary(t => t.Id);
        var roots = project.MidiChannelRoots.ToDictionary(t => t.Id);
        var usages = project.EventInstrumentUsages.ToDictionary(t => t.Id);
        var definitions = project.EventInstruments.ToDictionary(t => t.Id, t => t.Name);
        var rows = new List<TrackRow>(project.ArrangementTracks.Count);
        foreach (var reference in project.ArrangementTracks)
        {
            if (reference.Kind == ArrangementTrackKind.LogicalTrack &&
                logical.Remove(reference.TrackId, out var track))
            {
                var usage = track.EventInstrumentUsageId is { } owner ? usages.GetValueOrDefault(owner) : null;
                if (track.EventInstrumentUsageId.HasValue && usage == null)
                    throw new InvalidOperationException("Repair the missing Event Instrument Usage before editing these tracks.");
                rows.Add(new(reference, track.Name, track.ColorOverride, usage?.Id, usage?.EventInstrumentId,
                    usage == null ? track.LastBoundEventInstrumentName :
                        definitions.GetValueOrDefault(usage.EventInstrumentId) ?? track.LastBoundEventInstrumentName,
                    null, null, track.Segments.Count));
            }
            else if (reference.Kind == ArrangementTrackKind.PureMidiTrack &&
                midi.Remove(reference.TrackId, out var direct) && roots.TryGetValue(direct.MidiChannelRootId, out var root))
                rows.Add(new(reference, direct.Name, direct.Color, root.Id, null,
                    null, TrackRoute.Read(root), root.Name, direct.Segments.Count));
            else throw new InvalidOperationException("Repair damaged Arrangement tracks before a batch change.");
        }
        if (logical.Count + midi.Count != 0) throw new InvalidOperationException("The Arrangement order is incomplete.");
        return rows.ToArray();
    }
}

internal enum TrackOrderAction { Insert, Reverse, Up, Down }

/// <summary>Frozen input for a single preview/commit. Only metadata is copied, never note or event pages.</summary>
internal sealed partial class TrackBatch
{
    private readonly MidoraProject _project;
    private readonly long _next;
    private readonly TrackRow[] _rows;
    private readonly Dictionary<MidoraId, TrackRow> _byId;
    private readonly Dictionary<MidoraId, int> _position;
    private readonly HashSet<MidoraId> _selected;
    private readonly ILookup<MidoraId, TrackRow> _members;
    internal IReadOnlyList<TrackRow> All => _rows;
    internal IReadOnlyList<TrackRow> Selected { get; }
    internal string Describe(TrackRow row) => $"#{_position[row.Id] + 1} {row.Label}";

    internal TrackBatch(MidoraProject project, IEnumerable<MidoraId> ids)
    {
        _project = project;
        _next = project.NextStableId;
        _rows = TrackRow.Read(project);
        _byId = _rows.ToDictionary(t => t.Id);
        _position = _rows.Select((row, index) => (row.Id, index)).ToDictionary(x => x.Id, x => x.index);
        _members = _rows.ToLookup(t => t.Group ?? t.Id);
        _selected = ids.ToHashSet();
        Selected = _rows.Where(t => _selected.Contains(t.Id)).ToArray();
        if (Selected.Count == 0 || Selected.Count != _selected.Count)
            throw new InvalidOperationException("The selected tracks are no longer available.");
    }

    internal TrackBatchPlan Delete() =>
        Plan("Delete Tracks", _rows.Where(t => !_selected.Contains(t.Id)), _next, []);

    internal TrackBatchPlan Share(MidoraId targetId)
    {
        if (!_byId.TryGetValue(targetId, out var target) || target.Group == null ||
            Selected.Any(t => t.Logical != target.Logical))
            throw new InvalidOperationException("Share requires a bound target and tracks of the same type.");
        var instrument = target.Logical ? _project.EventInstruments.Find(i => i.Id == target.Definition) : null;
        if (target.Logical && instrument == null)
            throw new InvalidOperationException("The target Event Instrument is unavailable.");
        var joining = Selected.Where(t => t.Group != target.Group).ToArray();
        if (joining.Length == 0) return Plan("Share State", _rows, _next, []);
        var moved = joining.Select(t => t.Id).ToHashSet();
        var result = _rows.Where(t => !moved.Contains(t.Id)).ToList();
        int last = result.FindLastIndex(t => target.Route is { Fixed: true }
            ? t.Id == targetId : t.Group == target.Group);
        result.InsertRange(last + 1, joining.Select(t => t with
        {
            Group = target.Group, Definition = target.Definition, BoundName = instrument?.Name,
            Route = target.Route, RootName = target.RootName
        }));
        return Plan("Share Track State", result, _next,
            [$"Join {Describe(target)} ({target.Binding}). The members will share channel state and lifetimes."]);
    }

    // Gap is in the original, unfiltered order. Only an explicit inside drop can
    // split the list of members into rows; exterior gaps always sort whole blocks.
    internal TrackBatchPlan Order(TrackOrderAction action, int gap = 0, bool inside = false)
    {
        if ((uint)gap > (uint)_rows.Length) throw new ArgumentOutOfRangeException(nameof(gap));
        bool same = Selected.All(t => t.Block == Selected[0].Block);
        bool internalOrder = same && (action switch
        {
            TrackOrderAction.Insert => inside,
            TrackOrderAction.Up or TrackOrderAction.Down => _members[Selected[0].Block].Count() > Selected.Count,
            _ => true
        });
        if (inside && !same) throw new InvalidOperationException("Cannot move different groups into a member gap.");
        var blocks = _rows.GroupBy(t => internalOrder && t.Block == Selected[0].Block ? t.Id : t.Block)
            .Select(g => new Block(g.ToArray(), g.Any(t => _selected.Contains(t.Id)))).ToList();
        var review = new List<string>();
        var extra = blocks.Where(b => b.Selected).SelectMany(b => b.Rows)
            .Where(t => !_selected.Contains(t.Id)).ToArray();
        if (extra.Length > 0)
            review.Add("Keep groups together. Also move: " + string.Join(", ", extra.Select(Describe)));
        switch (action)
        {
            case TrackOrderAction.Reverse:
                var reversed = new Stack<Block>(blocks.Where(b => b.Selected));
                for (int i = 0; i < blocks.Count; i++)
                    if (blocks[i].Selected) blocks[i] = reversed.Pop();
                break;
            case TrackOrderAction.Up:
            case TrackOrderAction.Down:
                bool down = action == TrackOrderAction.Down;
                if (down) blocks.Reverse();
                for (int i = 1; i < blocks.Count; i++)
                {
                    if (blocks[i].Selected && !blocks[i - 1].Selected &&
                        (!internalOrder || blocks[i - 1].Rows[0].Block == Selected[0].Block))
                        (blocks[i], blocks[i - 1]) = (blocks[i - 1], blocks[i]);
                }
                if (down) blocks.Reverse();
                break;
            case TrackOrderAction.Insert:
                var moving = blocks.Where(b => b.Selected).ToArray();
                blocks.RemoveAll(b => b.Selected);
                int before = blocks.TakeWhile(b => _position[b.Rows[^1].Id] < gap).Count();
                if (before < blocks.Count && _position[blocks[before].Rows[0].Id] < gap)
                    throw new InvalidOperationException("The insertion gap would split a shared group.");
                blocks.InsertRange(before, moving);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
        return Plan(action == TrackOrderAction.Reverse ? "Reverse Track Order" : "Move Tracks",
            blocks.SelectMany(b => b.Rows), _next, review);
    }

    private sealed record Block(TrackRow[] Rows, bool Selected);

    private TrackBatchPlan Plan(string name, IEnumerable<TrackRow> result, long next, List<string> review)
    {
        var after = result.ToArray();
        var oldMembership = _rows.Where(t => t.Group.HasValue).ToLookup(t => t.Group!.Value);
        var newMembership = after.Where(t => t.Group.HasValue).ToLookup(t => t.Group!.Value);
        var retiring = new Dictionary<MidoraId, string>();
        var affected = new HashSet<MidoraId>();
        foreach (var group in oldMembership)
        {
            var finalMembers = newMembership[group.Key];
            if (group.Select(t => t.Id).SequenceEqual(finalMembers.Select(t => t.Id))) continue;
            if (group.Count() > 1 && finalMembers.Count() < 2)
                retiring.Add(group.Key, string.Join(", ", group.Select(Describe)));
            foreach (var member in group.Concat(finalMembers))
                if (!_selected.Contains(member.Id)) affected.Add(member.Id);
        }
        if (affected.Count > 0)
            review.Add("Also affected by shared state or order: " +
                string.Join(", ", _rows.Where(r => affected.Contains(r.Id)).Select(Describe)));
        if (after.Any(t => t.Logical && _byId[t.Id].Definition != t.Definition))
            DescribeParameterLoss(after, review);
        return new(name, _project, _next, next, _rows, after, _selected, retiring, review);
    }

    private void DescribeParameterLoss(TrackRow[] rows, List<string> review)
    {
        var tracks = _project.Tracks.ToDictionary(t => t.Id);
        var parameters = _project.EventInstruments.SelectMany(i => i.LogicalParameters.Select(p => (i.Id, Parameter: p)))
            .ToDictionary(x => x.Parameter.Id);
        foreach (var row in rows)
        {
            if (!row.Logical || _byId[row.Id].Definition == row.Definition) continue;
            foreach (var segment in tracks[row.Id].Segments)
            foreach (var lane in segment.ParameterLanes)
            {
                var parameter = parameters.GetValueOrDefault(lane.ParameterId);
                if (parameter.Parameter != null && parameter.Id == row.Definition) continue;
                review.Add($"{Describe(_byId[row.Id])}, segment at {segment.ProjectStartTick}: " +
                    $"{parameter.Parameter?.Name ?? "unavailable parameter"} ({lane.Points.Count} points) " +
                    "will be kept but ignored during playback and export. Repair in the Segment parameter lane.");
            }
        }
    }
}
