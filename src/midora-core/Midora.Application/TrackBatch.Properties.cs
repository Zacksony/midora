using System.Globalization;
using Midora.Domain;

namespace Midora.Application;

internal enum TrackNameStyle { Replace, Affixes, Numbered }
internal enum TrackColorStyle { Set, Inherit, RandomTrack, RandomGroup }
internal enum TrackRouting { Preserve, Auto, Fixed, Consecutive }

internal sealed record TrackNaming(TrackNameStyle Style, string Text, string Suffix = "", long Start = 1, int Digits = 2);
internal sealed record TrackColoring(TrackColorStyle Style, MidoraColor Value = default, int Seed = 0);
internal sealed record TrackBinding(MidoraId? Definition);
internal sealed record TrackScope(MidoraId Group, string Description, bool AllowSubset, bool AllowWhole);

internal sealed record TrackRoutingChange(TrackRouting Routing, int? Port, int? Channel, MidiChannelMode? Mode)
{
    internal TrackRoute Resolve(TrackRoute source, int offset)
    {
        if (!Enum.IsDefined(Routing) || Mode is { } mode && !Enum.IsDefined(mode)
            || Port is < 1 or > 16 || Channel is < 1 or > 16)
            throw new InvalidOperationException("Select a valid routing, Port (1–16), Channel (1–16) and Channel Mode.");
        var desired = source with { Mode = Mode ?? source.Mode };
        if (Routing == TrackRouting.Auto)
        {
            if (Port != null || Channel != null)
                throw new InvalidOperationException("Auto routing does not take a fixed address.");
            return desired with { Fixed = false };
        }
        if (Routing == TrackRouting.Preserve && Port == null && Channel == null) return desired;
        if ((!source.Fixed || Routing == TrackRouting.Consecutive) && (Port == null || Channel == null))
            throw new InvalidOperationException("An Auto track or consecutive allocation needs both Port and Channel.");
        int address = ((Port ?? source.Port) - 1) * 16 + (Channel ?? source.Channel) - 1;
        if (Routing == TrackRouting.Consecutive)
        {
            address += offset;
            if (address >= 256)
                throw new InvalidOperationException("Consecutive allocation would exceed Port 16, Channel 16.");
        }
        return new(true, address / 16 + 1, address % 16 + 1, desired.Mode);
    }
}

internal sealed record TrackPropertyDraft(TrackNaming? Naming = null, TrackColoring? Coloring = null,
    TrackBinding? Binding = null, TrackRoutingChange? Routing = null);

internal sealed partial class TrackBatch
{
    private IEnumerable<IGrouping<MidoraId, TrackRow>> Sources =>
        Selected.GroupBy(t => t.Group ?? t.Id);

    internal IReadOnlyList<TrackScope> Scopes(TrackPropertyDraft change)
    {
        List<TrackScope> result = [];
        if (change.Binding == null && change.Routing == null) return result;
        if (change.Binding != null && (change.Routing != null || Selected.Any(t => !t.Logical))
            || change.Routing != null && Selected.Any(t => t.Logical))
            throw new InvalidOperationException("Only tracks of the same type can change binding together.");
        if (change.Binding?.Definition is { } id && !_project.EventInstruments.Any(d => d.Id == id))
            throw new InvalidOperationException("The selected Event Instrument is no longer available.");
        if (change.Binding is { Definition: null } && Selected.Any(t => t.SegmentCount != 0))
            throw new InvalidOperationException("Remove all Segments (even empty ones) before unbinding.");
        foreach (var source in Sources)
        {
            var first = source.First();
            var members = _members[source.Key];
            bool forced = false;
            bool whole = true;
            if (change.Binding is { } binding)
            {
                if (first.Definition == binding.Definition) continue;
                whole = binding.Definition.HasValue || members.All(t => t.SegmentCount == 0);
            }
            else
            {
                var route = first.Route!.Value;
                var future = change.Routing!.Resolve(route, 0);
                if (change.Routing.Routing != TrackRouting.Consecutive)
                {
                    if (future == route) continue;
                    forced = UnchangedAddress(route, future);
                }
            }
            if (source.Count() == members.Count()) continue;
            string label = $"{first.Binding}  ·  {source.Count()}/{members.Count()} selected. " +
                "Other members: " + string.Join(", ", members.Where(t => !_selected.Contains(t.Id)).Select(Describe));
            result.Add(new(source.Key, label, !forced, whole));
        }
        return result;
    }

    private static bool UnchangedAddress(TrackRoute a, TrackRoute b) =>
        a.Fixed && b.Fixed && a.Port == b.Port && a.Channel == b.Channel;

    internal TrackBatchPlan Properties(TrackPropertyDraft change, IReadOnlyDictionary<MidoraId, bool>? scopes = null)
    {
        var reviews = new List<string>();
        var whole = new HashSet<MidoraId>();
        foreach (var scope in Scopes(change))
        {
            if (!scope.AllowSubset) whole.Add(scope.Group);
            else if (scope.AllowWhole)
            {
                if (scopes == null || !scopes.TryGetValue(scope.Group, out bool all))
                    throw new InvalidOperationException("Choose the scope for each partial group.");
                if (all) whole.Add(scope.Group);
            }
            if (!scope.AllowWhole && scopes != null && scopes.GetValueOrDefault(scope.Group))
                throw new InvalidOperationException("The group contains Segments and cannot be unbound.");
            if (whole.Contains(scope.Group)) reviews.Add($"Change the entire group: {scope.Description}");
            else reviews.Add($"Detach only the selected tracks: {scope.Description}");
        }

        long next = _next;
        var result = _rows.ToArray();
        if (change.Binding is { } binding)
        {
            var definition = _project.EventInstruments.SingleOrDefault(i => i.Id == binding.Definition);
            foreach (var source in Sources)
            {
                if (source.First().Definition == binding.Definition) continue;
                bool all = whole.Contains(source.Key) || source.Count() == _members[source.Key].Count();
                MidoraId? group = definition == null ? null :
                    all && source.First().Group.HasValue ? source.Key : Reserve(ref next);
                foreach (var member in all ? _members[source.Key] : source)
                    result[_position[member.Id]] = member with
                    {
                        Group = group, Definition = definition?.Id,
                        BoundName = definition?.Name ?? member.BoundName
                    };
            }
        }
        else if (change.Routing is { } routing)
            Route(result, routing, whole, reviews, ref next);
        if (change.Binding != null || change.Routing != null)
        {
            RepairOrder(result);
            if (!result.Select(t => t.Id).SequenceEqual(_rows.Select(t => t.Id)))
                reviews.Add("Tracks must move to keep shared groups together. Same-tick event order may change.");
        }
        ApplyDisplayEdits(result, change);
        return Plan("Track Properties", result, next, reviews);
    }

    private static MidoraId Reserve(ref long next)
    {
        if (next >= long.MaxValue) throw new InvalidOperationException("The project has no stable IDs remaining.");
        return MidoraId.FromSequence(next++);
    }

    private sealed record Migration(TrackRow[] Members, bool Whole, TrackRoute Target)
    {
        internal TrackRow Source => Members[0];
        internal MidoraId Group => Source.Group!.Value;
    }

    private void Route(TrackRow[] result, TrackRoutingChange change, HashSet<MidoraId> whole,
        List<string> warnings, ref long next)
    {
        // Decide which members participate before allocating. Taking a whole
        // group can move its first member ahead of a different selected group.
        var moves = Sources.Select(s => (whole.Contains(s.Key) ? _members[s.Key] : s).ToArray())
            .OrderBy(m => _position[m[0].Id])
            .Select((members, index) => new Migration(members, members.Length == _members[members[0].Group!.Value].Count(),
                change.Resolve(members[0].Route!.Value, index))).ToArray();

        var staying = moves.Where(m => !m.Whole || UnchangedAddress(m.Source.Route!.Value, m.Target))
            .Select(m => m.Group).ToHashSet();
        var participating = moves.Select(m => m.Group).ToHashSet();
        var occupied = _rows.Where(r => r.Route is { Fixed: true } && r.Group is { } id
            && (!participating.Contains(id) || staying.Contains(id))).DistinctBy(t => t.Group)
            .ToDictionary(t => (t.Route!.Value.Port, t.Route.Value.Channel));
        foreach (var move in moves.Where(m => !m.Target.Fixed))
        {
            if (move.Target == move.Source.Route) continue;
            var group = move.Whole ? move.Group : Reserve(ref next);
            SetRoute(result, move, group, move.Target, move.Source.Route!.Value.Fixed ? "MIDI Channel" : move.Source.RootName!);
        }
        foreach (var address in moves.Where(m => m.Target.Fixed).GroupBy(m => (m.Target.Port, m.Target.Channel)))
        {
            var (port, channel) = address.Key;
            var at = occupied.GetValueOrDefault(address.Key);
            var same = address.FirstOrDefault(m => m.Group == at?.Group);
            string label = $"P{port}.Ch{channel}";
            if (change.Routing == TrackRouting.Consecutive && at != null && same is not { Whole: true })
                throw new InvalidOperationException($"{label} is still occupied by a track outside this allocation.");
            int count = address.Count();
            var source = address.First();
            TrackRoute route = same?.Target ?? at?.Route ?? source.Target;
            MidoraId group;
            if (at != null)
                group = at.Group!.Value;
            else if (count == 1 && source.Whole)
                group = source.Group;
            else
                group = Reserve(ref next);

            if (at == null && address.Any(m => m.Target.Mode != route.Mode))
                throw new InvalidOperationException($"Choose a single Channel Mode before merging into {label}.");
            if (same != null && same.Target.Mode != at!.Route!.Value.Mode && _members[group].Count() > 1)
                warnings.Add($"Change {label} from {at.Route.Value.Mode} to {route.Mode} for all members: " +
                    string.Join(", ", _members[group].Select(Describe)));
            if (count > 1 || at != null && same == null)
            {
                string original = at == null ? "new channel" : "existing: " + string.Join(", ", _members[group]
                    .Where(t => !_selected.Contains(t.Id) || same != null).Select(Describe));
                string incoming = string.Join(", ", address.Where(m => m != same)
                    .SelectMany(m => m.Members).Select(t => $"{Describe(t)} ({t.Binding})"));
                string accept = address.Any(m => m.Target.Mode != route.Mode)
                    ? $" Accept the destination mode ({route.Mode}) instead of the requested or original mode." : "";
                warnings.Add($"Merge at {label} · {route.Mode} ({original}). Incoming: {incoming}. " +
                    "Program, controllers and channel state will be shared." + accept);
            }
            foreach (var move in address)
                SetRoute(result, move, group, route, at?.RootName ?? $"Port {port} Channel {channel}");
        }
    }

    private void SetRoute(TrackRow[] result, Migration move, MidoraId group, TrackRoute route, string rootName)
    {
        if (move.Source.Group == group && move.Source.Route == route) return;
        foreach (var member in move.Members)
            result[_position[member.Id]] = member with { Group = group, Route = route, RootName = rootName };
    }

    private void RepairOrder(TrackRow[] rows)
    {
        // Repair only old blocks actually split by this edit. An already valid
        // leading or trailing subset stays exactly where the user placed it.
        var oldBlocks = _rows.GroupBy(r => r.Block);
        foreach (var block in oldBlocks)
        {
            if (block.Count() < 2) continue;
            int start = _position[block.First().Id], length = block.Count();
            var blockRows = rows.AsSpan(start, length);
            int partitions = 1;
            for (int j = 1; j < length; j++)
                if (blockRows[j].Block != blockRows[j - 1].Block) partitions++;
            if (partitions <= 2) continue;
            // Unbound and Fixed members may disperse, but the remainder may not.
            var slice = blockRows.ToArray();
            bool split = slice.GroupBy(t => t.Block).Any(g =>
                _position[g.Last().Id] - _position[g.First().Id] + 1 != g.Count());
            if (split) slice.OrderBy(t => t.Group != block.Key).ToArray().CopyTo(blockRows);
        }
        // A Fixed group made Auto may span any number of intervening blocks.
        int i = 0;
        foreach (var t in rows.GroupBy(r => r.Block).SelectMany(g => g).ToArray()) rows[i++] = t;
    }

    private void ApplyDisplayEdits(TrackRow[] rows, TrackPropertyDraft change)
    {
        var naming = change.Naming;
        var coloring = change.Coloring;
        if (naming is { Style: TrackNameStyle.Numbered } && (naming.Start < 0 || naming.Digits is < 0 or > 19))
            throw new InvalidOperationException("Numbering requires a non-negative start and 0–19 digits.");
        if (coloring is { Style: TrackColorStyle.Inherit } && Selected.Any(t => !t.Logical))
            throw new InvalidOperationException("Only logical tracks can inherit an instrument color.");

        long index = 0;
        Dictionary<MidoraId, MidoraColor> colors = [];
        Random? random = coloring == null ? null : new Random(coloring.Seed);
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (!_selected.Contains(row.Id)) continue;
            if (naming != null)
            {
                string name = naming.Style switch
                {
                    TrackNameStyle.Replace => naming.Text,
                    TrackNameStyle.Affixes => naming.Text + row.Name + naming.Suffix,
                    TrackNameStyle.Numbered => naming.Text +
                        checked(naming.Start + index).ToString($"D{naming.Digits}", CultureInfo.InvariantCulture) + naming.Suffix,
                    _ => throw new ArgumentOutOfRangeException(nameof(change))
                };
                row = row with { Name = ProjectTextRules.NormalizeShortText(name, true, "name") };
            }
            if (coloring != null)
            {
                MidoraId key = coloring.Style == TrackColorStyle.RandomGroup
                    ? row.Definition ?? row.Group ?? row.Id : row.Id;
                MidoraColor? color = coloring.Style switch
                {
                    TrackColorStyle.Set => coloring.Value,
                    TrackColorStyle.Inherit => null,
                    TrackColorStyle.RandomGroup or TrackColorStyle.RandomTrack => ColorFor(key),
                    _ => throw new ArgumentOutOfRangeException(nameof(change))
                };
                row = row with { Color = color };
            }
            rows[i] = row;
            index++;
        }
        MidoraColor ColorFor(MidoraId key)
        {
            if (colors.TryGetValue(key, out var c)) return c;
            var palette = ProjectTrackColorPolicy.PureMidiTrackPalette;
            return colors[key] = palette[random!.Next(palette.Count)];
        }
    }
}
