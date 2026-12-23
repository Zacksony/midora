using Midora.Domain;

namespace Midora.Application.MusicClipboard;

internal sealed partial record MusicArrangement
{
    // Check directory closure before a command can ask for confirmation. Only
    // explicitly declared missing references are repairable. A bad key isn't.
    internal (long Last, int Missing) Validate(CancellationToken token)
    {
        static void Check(bool ok)
        {
            if (!ok) throw new InvalidDataException("Inconsistent Arrangement clipboard structure.");
        }

        Check(Tracks.Length > 0 && (!Whole || Anchor == 0));
        if (Type == MusicType.MixedTracks)
            Check(Tracks.Any(t => t.Direct) && Tracks.Any(t => !t.Direct));
        if (Type is MusicType.SegmentsWithLanes or MusicType.ArrangementSegmentsWithLanes)
            Check(Parameters.Length != 0);
        HashSet<MidoraId> owned = [];
        Dictionary<MidoraId, MidoraId> usages = [];
        Dictionary<(MidoraId Definition, MidoraId Parameter), LogicalParameterClipboardSnapshot?> contracts = [];
        HashSet<(MidoraId, MidoraId)> declared = [];
        HashSet<MusicReference> missing = [];
        foreach (var item in Instruments)
        {
            Check(Type is MusicType.LogicalTrack or MusicType.MixedTracks && owned.Add(item.Id));
            foreach (var value in item.Instrument.Resources()) Check(owned.Add(value.Id));
            foreach (var p in item.Instrument.Parameters) contracts.Add((item.Id, p.SourceId), p);
            missing.UnionWith(item.Instrument.Missing());
        }
        HashSet<(byte, byte)> fixedRoutes = [];
        foreach (var item in Roots)
        {
            token.ThrowIfCancellationRequested();
            var r = item.Route;
            Check(Type is MusicType.PureMidiTrack or MusicType.MixedTracks && owned.Add(item.Id)
                && r.Name == r.Name.Trim() && r.FixedZeroBasedPort < 16 && r.FixedZeroBasedChannel < 16
                && (r.RoutingMode != MidiChannelRootRoutingMode.Fixed || fixedRoutes.Add((r.FixedZeroBasedPort, r.FixedZeroBasedChannel))));
        }
        foreach (var p in Parameters)
        {
            token.ThrowIfCancellationRequested();
            var key = (p.Definition, p.Parameter);
            Check(contracts.TryAdd(key, p.Contract) && declared.Add(key));
            if (p.Contract != null) Check(!Whole && owned.Add(p.Parameter));
            else missing.Add(new(MusicDependency.Parameter, p.Parameter));
        }

        HashSet<MidoraId> definitions = [], roots = [];
        HashSet<(MidoraId, MidoraId)> used = [];
        long first = long.MaxValue, last = 0;
        bool primary = false;
        int? previous = null;
        for (int i = 0; i < Tracks.Length; ++i)
        {
            token.ThrowIfCancellationRequested();
            var row = Tracks[i];
            Check(owned.Add(row.Id) && (Whole ? row.Offset == i
                : row.Segments.Length != 0 && (previous == null || previous < row.Offset)));
            previous = row.Offset;
            Check(Type is MusicType.ArrangementSegments or MusicType.ArrangementSegmentsWithLanes or MusicType.MixedTracks
                || row.Direct == (Type is MusicType.MidiSegments or MusicType.PureMidiTrack));
            if (row.Direct) Check(row.Definition == null && row.LastBound == null);
            if (Whole && row.Id == Primary) primary = true;
            if (row.Direct)
            {
                Check(!Whole || row.UsageOrRoot.HasValue);
                if (row.UsageOrRoot is { } root) roots.Add(root);
            }
            else
            {
                Check(row.Definition != null || row.Segments.Length == 0);
                if (row.Definition is { } definition) definitions.Add(definition);
                if (Whole)
                {
                    Check(row.UsageOrRoot.HasValue == row.Definition.HasValue);
                    if (row.UsageOrRoot is { } usage)
                    {
                        if (usages.TryAdd(usage, row.Definition!.Value)) Check(owned.Add(usage));
                        else Check(usages[usage] == row.Definition);
                    }
                }
            }
            long end = 0;
            foreach (var s in row.Segments)
            {
                token.ThrowIfCancellationRequested();
                Check(owned.Add(s.SourceId) && s.StartOffset >= end && s.TrackOffset == row.Offset);
                Check(row.Direct == (s.Direct != null) && row.Direct == (s.Logical == null));
                first = Math.Min(first, s.StartOffset);
                end = checked(s.StartOffset + s.LengthTicks);
                _ = checked(Anchor + end);
                last = Math.Max(last, end);
                if (!Whole && s.SourceId == Primary && row.Offset == 0) primary = true;
                if (s.Logical == null) continue;
                HashSet<MidoraId> lanes = [];
                foreach (var lane in s.Logical.ParameterLanes)
                {
                    token.ThrowIfCancellationRequested();
                    var key = (row.Definition!.Value, lane.ParameterId);
                    Check(lanes.Add(lane.ParameterId) && contracts.ContainsKey(key));
                    if (declared.Contains(key)) used.Add(key);
                }
            }
        }
        Check(primary && (Whole || first == 0) && declared.SetEquals(used));
        if (Whole) Check(definitions.SetEquals(Instruments.Select(i => i.Id)));
        else foreach (var id in definitions) Check(owned.Add(id));
        Check(roots.SetEquals(Roots.Select(i => i.Id)));
        return (last, missing.Count);
    }
}
