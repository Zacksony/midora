using Midora.Domain;

namespace Midora.Application.MusicClipboard;

// Assigned wire codes, independent of ProjectObjectClipboardKind ordinals.
internal enum MusicType
{
    Marker = 0x3001, Conductor = 0x3002, Opaque = 0x3003, Instrument = 0x3004,
    ParameterPoints = 0x3005, ParameterLane = 0x3006, RawChannel = 0x3007,
    ParameterSeries = 0x3008, // Standalone Step points with explicit source domains (EP-02)
    Definition = 0x3101, Step = 0x3102, Function = 0x3103,
    EventInstrument = 0x3201,
    SubVoice = 0x3202,
    LogicalParameterDefinition = 0x3203,
    LogicalParameterMapping = 0x3204,
    MappingChain = 0x3205,
    MappingStep = 0x3206,
    MappingFunction = 0x3207,
    ValueCurveContent = 0x3208,
    EnvelopePreset = 0x3209,
    Segments = 0x3301, MidiSegments = 0x3302, ArrangementSegments = 0x3303, LogicalTrack = 0x3304, PureMidiTrack = 0x3305,
    SegmentsWithLanes = 0x3306, ArrangementSegmentsWithLanes = 0x3307, MixedTracks = 0x3308
}
internal enum MusicRole { Root = 1, Owned = 2, Dependency = 3, Missing = 4 }
internal enum MusicField { Function = 1 }
internal readonly record struct MusicRun(int First, int Count, MusicType Type, int Owner, MusicRole Role);
internal readonly record struct MusicLink(int From, MusicField Field, int To, MusicType Expected);
internal readonly record struct MusicIdentity(Guid Session, MusicType Type, MidoraId Owner, MidoraId Id);

// No caller-supplied allocation instructions. Local addresses are dense and
// one-based. Resolve only after the typed reader has verified the entire snapshot.
internal readonly record struct MusicAllocation
{
    private readonly long _first;
    private readonly int _count;
    internal MusicAllocation(long first, int count)
    {
        if (count <= 0 || first <= 0 || first > long.MaxValue - count)
            throw new InvalidOperationException("Not enough destination IDs.");
        _first = first;
        _count = count;
    }

    internal MidoraId Resolve(int key) => key > 0 && key <= _count
        ? new(_first + (key - 1)) : throw new InvalidDataException("Unknown music identity.");
    internal long Next => _first + _count;
}

internal readonly record struct MusicGraph(int Roots, int Identities, int Missing)
{
    internal MusicAllocation Plan(long first) => new(first, Identities);

    // Structural runs are small. Leaves (including millions of markers) never
    // appear in a per-record hash table. A typed reader must still constrain the
    // permitted root/field set, including eligibility for repairable references.
    internal static MusicGraph Validate(ReadOnlySpan<MusicRun> runs, ReadOnlySpan<MusicLink> links,
        BoundedEditResources? resources = null, CancellationToken cancel = default)
    {
        if (runs.Length is 0 or > 65536 || links.Length > 262144)
            throw Invalid();
        using var memory = resources?.ReserveWorking(runs.Length);
        Span<bool> reached = runs.Length <= 128 ? stackalloc bool[runs.Length] : new bool[runs.Length];
        reached.Clear();
        int roots = 0, count = 0, missing = 0;
        for (int i = 0; i < runs.Length; i++)
        {
            if ((i & 255) == 0) cancel.ThrowIfCancellationRequested();
            var run = runs[i];
            if (run.First != count + 1 || run.Count <= 0 || run.Count > 100_000_000 - count
                || (!MusicObjectDescriptor.IsStandalone(run.Type) && run.Count != 1)) throw Invalid();
            switch (run.Role)
            {
                case MusicRole.Root when run.Owner == 0 && count == roots
                    && (MusicObjectDescriptor.IsStandalone(run.Type) || run.Type is MusicType.Definition or MusicType.Step):
                    roots += run.Count;
                    reached[i] = true;
                    break;
                case MusicRole.Owned when run.Type == MusicType.ParameterPoints:
                    if (Find(runs[..i], run.Owner, MusicType.ParameterLane) < 0) throw Invalid();
                    reached[i] = true;
                    break;
                case MusicRole.Owned when run.Type is MusicType.Step or MusicType.Function:
                    if (Find(runs[..i], run.Owner, MusicType.Definition) < 0) throw Invalid();
                    reached[i] = true; // A root definition owns even its unused contents.
                    break;
                case MusicRole.Dependency when run.Owner == 0 && run.Type == MusicType.Function:
                    break;
                case MusicRole.Missing when run.Owner == 0 && run.Type == MusicType.Function:
                    missing++;
                    break;
                default: throw Invalid();
            }
            count += run.Count;
        }

        int previous = 0;
        for (int i = 0; i < links.Length; i++)
        {
            if ((i & 255) == 0) cancel.ThrowIfCancellationRequested();
            var link = links[i];
            // Only this acyclic edge is defined so far. An absent target is
            // always corruption; a reserved Missing identity is an actual node.
            if (link.From <= previous || link.Field != MusicField.Function || link.Expected != MusicType.Function)
                throw Invalid();
            int source = Find(runs, link.From, MusicType.Step);
            int target = Find(runs, link.To, link.Expected);
            if (source < 0 || target < 0 || (runs[target].Role == MusicRole.Owned
                && runs[source].Owner != runs[target].Owner)) throw Invalid();
            if (runs[target].Role == MusicRole.Missing && runs[source].Role != MusicRole.Owned) throw Invalid();
            reached[target] = true;
            previous = link.From;
        }
        if (roots == 0 || reached.Contains(false)) throw Invalid();
        return new(roots, count, missing);
    }

    private static int Find(ReadOnlySpan<MusicRun> runs, int key, MusicType type)
    {
        int lo = 0, hi = runs.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            var run = runs[mid];
            if (key < run.First) hi = mid - 1;
            else if (key >= run.First + run.Count) lo = mid + 1;
            else return run.Type == type ? mid : -1;
        }
        return -1;
    }

    private static InvalidDataException Invalid() => new("Invalid music object ownership or reference.");
}
