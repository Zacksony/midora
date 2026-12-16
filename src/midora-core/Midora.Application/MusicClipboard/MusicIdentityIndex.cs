namespace Midora.Application.MusicClipboard;

// For sparse structure references only. Dense leaves use the run ordinal and
// never need a second copy of the event stream or a dictionary of stable IDs.
internal readonly record struct MusicSymbol(MusicIdentity Identity, int Key, bool Missing = false);
internal readonly record struct MusicResolution(int Ordinal, int Key, bool Missing);

internal static class MusicIdentityIndex
{
    private readonly record struct Entry(MusicSymbol Symbol, int Ordinal);

    // A declaration has its key from the ordered directory. Lookup entries
    // have no keys of their own. Repeated lookups share one declaration, even
    // for a missing symbol; no matching by name, raw number or target ID.
    internal static BoundedEditRecordStore<MusicResolution> Resolve(Guid session,
        IEnumerable<MusicSymbol> declarations, IEnumerable<MusicIdentity> references,
        BoundedEditResources resources, CancellationToken cancel = default)
    {
        if (session == Guid.Empty) throw new InvalidDataException("Missing source session.");
        using var ordered = BoundedEditSort.Sort(Inputs(), ByIdentity, resources, cancel);
        return BoundedEditSort.Sort(Join(), Comparer<MusicResolution>.Create(
            static (a, b) => a.Ordinal.CompareTo(b.Ordinal)), resources, cancel);

        IEnumerable<Entry> Inputs()
        {
            int last = 0;
            foreach (var symbol in declarations)
            {
                Validate(symbol.Identity);
                if (symbol.Key <= last || symbol.Key > 100_000_000
                    || symbol.Missing && symbol.Identity.Type != MusicType.Function)
                    throw new InvalidDataException("Invalid music symbol declaration.");
                last = symbol.Key;
                yield return new(symbol, -1);
            }
            int ordinal = 0;
            foreach (var reference in references)
            {
                Validate(reference);
                yield return new(new(reference, 0), ordinal++);
            }
        }

        void Validate(MusicIdentity identity)
        {
            if (identity.Session != session || identity.Id == default || !Enum.IsDefined(identity.Type))
                throw new InvalidDataException("Invalid music symbol identity.");
        }

        IEnumerable<MusicResolution> Join()
        {
            MusicSymbol current = default;
            foreach (var entry in ordered.ReadValues(cancel))
            {
                if (entry.Ordinal < 0)
                {
                    if (current.Identity == entry.Symbol.Identity)
                        throw new InvalidDataException("Duplicate music symbol.");
                    current = entry.Symbol;
                    continue;
                }
                if (entry.Symbol.Identity != current.Identity)
                    throw new InvalidDataException("Undeclared music reference.");
                yield return new(entry.Ordinal, current.Key, current.Missing);
            }
        }
    }

    private static readonly IComparer<Entry> ByIdentity = Comparer<Entry>.Create(static (a, b) =>
    {
        var x = a.Symbol.Identity;
        var y = b.Symbol.Identity;
        int order = ((int)x.Type).CompareTo((int)y.Type);
        if (order == 0) order = x.Owner.CompareTo(y.Owner);
        if (order == 0) order = x.Id.CompareTo(y.Id);
        return order != 0 ? order : a.Ordinal.CompareTo(b.Ordinal);
    });
}
