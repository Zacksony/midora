using System.Collections.Immutable;

namespace Midora.Domain;

/// <summary>
/// Opaque identity for read-only projection reuse. Reference equality is a
/// sufficient, not necessary, proof of unchanged lane records and order.
/// Never holds a snapshot, participates in music equality or gets persisted.
/// </summary>
public sealed class TimelineLaneRevision;

/// <summary>One shared seed plus only the targets changed since this tree
/// was published. Branches/Undo can share immutable stamps, never a counter
/// that could alias another project or two edits off the same generation.</summary>
internal sealed class TimelineLaneRevisions<TKey> where TKey : notnull
{
    private readonly TimelineLaneRevision _seed;
    private readonly ImmutableDictionary<TKey, TimelineLaneRevision> _overrides;

    internal TimelineLaneRevisions() : this(new(), ImmutableDictionary<TKey, TimelineLaneRevision>.Empty) { }
    private TimelineLaneRevisions(TimelineLaneRevision seed, ImmutableDictionary<TKey, TimelineLaneRevision> overrides)
        => (_seed, _overrides) = (seed, overrides);

    public TimelineLaneRevision this[TKey key] => _overrides.GetValueOrDefault(key, _seed);

    public TimelineLaneRevisions<TKey> Changed(IEnumerable<TKey> keys)
    {
        ImmutableDictionary<TKey, TimelineLaneRevision>.Builder? next = null;
        foreach (TKey key in keys)
            (next ??= _overrides.ToBuilder())[key] = new();
        return next is null ? this : new(_seed, next.ToImmutable());
    }
}
