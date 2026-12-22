using Midora.Domain;

namespace Midora.Application.MusicClipboard;

internal readonly record struct MusicNote(long Tick, long Gate, byte Key, byte Velocity, byte Release, int Node);
internal readonly record struct MusicPoint(long Tick, double Value, int Node);
internal readonly record struct MusicEdge(int From, int To);

// One closed layout per protocol. With Timeline set, all fixture-only fields
// must be empty, and the descriptor alone determines the complete layout.
internal readonly record struct MusicLayout(Guid Session, int Tpqn, long Anchor, long Start, long End,
    int Notes, int Points = 0, int Nodes = 0, int Edges = 0, int BlobBytes = 0, string Label = "",
    MusicDescriptor? Timeline = null, MusicObjectDescriptor? Objects = null)
{
    internal void Validate()
    {
        if (Timeline is { } music)
        {
            music.Validate();
            if (this != music.Layout) throw new InvalidDataException("Inconsistent timeline descriptor.");
            return;
        }
        if (Objects is { } objects)
        {
            objects.Validate();
            if (this != objects.Layout) throw new InvalidDataException("Inconsistent object descriptor.");
            return;
        }
        if (Session == Guid.Empty || Tpqn is < MidoraProject.MinimumTicksPerQuarterNote
            or > MidoraProject.MaximumTicksPerQuarterNote || Start < 0 || End <= Start
            || Anchor < Start || Anchor >= End || Notes < 0 || Points < 0 || Nodes is < 0 or > 1_000_000
            || Edges is < 0 or > 4_000_000 || Edges > (long)Nodes * (Nodes - 1) / 2
            || BlobBytes is < 0 or > 0x0FFF_FFFF || Label is null || Label.Length > 512)
            throw new InvalidDataException("Invalid music clipboard layout.");
        MusicLimits.Records((long)Notes + Points, (long)Notes + Points);
    }
}

internal abstract class MusicSource(MusicLayout layout)
{
    internal MusicLayout Layout { get; } = layout;
    internal virtual MusicEdge EdgeAt(int index) => throw new InvalidDataException();
    internal virtual MusicNote NoteAt(int index) => throw new InvalidDataException();
    internal virtual MusicPoint PointAt(int index) => throw new InvalidDataException();
    internal virtual int ReadBlob(int offset, Span<byte> destination) => throw new InvalidDataException();
}

internal abstract class FrozenMusicPayload(MusicLayout layout) : MusicSource(layout), IDisposable
{
    internal abstract bool IsCurrent(ProjectDocumentSession document);
    public abstract void Dispose();
}

// Sinks are detached builders only; no project commits from inside the decoder.
internal abstract class MusicStaging : IDisposable
{
    internal MusicProjection? Timing { get; set; }
    internal bool ProjectPoints { get; set; }
    internal virtual void Seal(CancellationToken cancel) { }
    internal virtual void Begin(MusicLayout layout) { }
    internal virtual void Edge(MusicEdge edge) { }
    internal virtual void Note(MusicNote note) { }
    internal virtual void Point(MusicPoint point) { }
    internal virtual void Bytes(int offset, ReadOnlySpan<byte> bytes) { }
    public virtual void Dispose() { }
}

internal static class MusicLimits
{
    internal const int Header = 1024, Entry = 80, Page = 1 << 20, Rows = 4096, Pages = 524_288;
    internal const long Snapshot = 16L << 30, Quota = 32L << 30, Margin = 64L << 20;

    internal static void Records(long candidates, long results)
    {
        if (candidates is < 0 or > 100_000_000 || results is < 0 or > 100_000_000)
            throw new InvalidDataException("Music clipboard record budget exceeded.");
    }

    internal static long Total(long pages, long bytes)
    {
        if (pages is < 0 or > Pages || bytes is < 0 or > Snapshot
            || bytes > pages * Page || bytes > Snapshot - Header - pages * Entry)
            throw new InvalidDataException("Music clipboard byte budget exceeded.");
        return Header + pages * Entry + bytes;
    }
}
