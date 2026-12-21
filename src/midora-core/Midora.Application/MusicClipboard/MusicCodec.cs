using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using static Midora.Application.MusicClipboard.MusicLimits;

namespace Midora.Application.MusicClipboard;

internal readonly record struct MusicVersion(Guid Change, Guid Generation, long Length, byte[] Digest)
{
    internal MusicDescriptor? Timeline { get; init; }
    internal MusicObjectDescriptor? Objects { get; init; }
    internal bool Empty => Generation == Guid.Empty;
    internal static MusicVersion Cleared() => new(Guid.NewGuid(), Guid.Empty, 0, new byte[32]);
}

internal static partial class MusicCodec
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal const int IndexBytes = 192;
    internal const int SingleTimelineItemBytes = Header + Entry + TimelineWidth;
    private static int I(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadInt32LittleEndian(p);
    private static long L(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadInt64LittleEndian(p);
    private static void Put(Span<byte> p, int value) => BinaryPrimitives.WriteInt32LittleEndian(p, value);
    private static void Put(Span<byte> p, long value) => BinaryPrimitives.WriteInt64LittleEndian(p, value);
    private static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException("Invalid music clipboard snapshot.");
    }

    internal static byte[] Index(ReadOnlySpan<byte> scope, MusicVersion version)
    {
        byte[] bytes = new byte[IndexBytes];
        Span<byte> p = bytes;
        "MIDORACI"u8.CopyTo(p);
        Put(p[8..], 1);
        Put(p[12..], version.Empty ? 0 : 1);
        scope.CopyTo(p[16..48]);
        version.Change.TryWriteBytes(p[48..]);
        version.Generation.TryWriteBytes(p[64..]);
        Put(p[80..], version.Length);
        version.Digest.CopyTo(p[88..120]);
        SHA256.HashData(p[..^32], p[^32..]);
        return bytes;
    }

    internal static MusicVersion ReadIndex(Stream file, ReadOnlySpan<byte> scope)
    {
        Span<byte> p = stackalloc byte[IndexBytes];
        Require(file.Length == p.Length);
        file.ReadExactly(p);
        Require(p[..8].SequenceEqual("MIDORACI"u8) && scope.SequenceEqual(p[16..48]));
        if (I(p[8..]) != 1) throw Unsupported();
        var version = new MusicVersion(new Guid(p[48..64]), new Guid(p[64..80]), L(p[80..]), p[88..120].ToArray());
        Require(version.Change != Guid.Empty && (version.Empty
            ? version.Length == 0 && p[88..120].IndexOfAnyExcept((byte)0) == -1
            : version.Length is >= Header and <= Snapshot));
        Require(p.SequenceEqual(Index(scope, version)));
        return version;
    }

    private static NotSupportedException Unsupported() =>
        new("Unsupported music clipboard version or capabilities. Use a compatible version to replace the clipboard.");

    // Each section is contiguous and has exactly the prescribed split, even at page boundaries.
    private readonly record struct Section(int Tag, int Count, int Width)
    {
        internal int Capacity => Tag == 4 ? Page : Rows;
        internal int PageCount => (Count + Capacity - 1) / Capacity;
        internal long Bytes => (long)Width * Count;
    }

    private static Section[] Sections(MusicLayout layout) =>
        layout.Objects is { } objects ? ObjectSections(objects) :
        layout.Timeline is { } music ? [new(TimelineTag, music.Count, TimelineWidth)] :
        [new(1, layout.Edges, 8), new(2, layout.Notes, 24), new(3, layout.Points, 20), new(4, layout.BlobBytes, 1)];

    internal static long Size(MusicLayout layout)
    {
        layout.Validate();
        Section[] sections = Sections(layout);
        return Total(sections.Sum(s => s.PageCount), sections.Sum(s => s.Bytes));
    }

    private static void WriteSectionDirectory(Span<byte> p, Section[] sections, ReadOnlySpan<byte> orderedHash)
    {
        Put(p[120..], sections.Sum(s => s.PageCount));
        Put(p[128..], sections.Sum(s => s.Bytes));
        long offset = Header;
        int index = 0;
        foreach (Section section in sections)
        {
            Span<byte> d = p.Slice(136 + index++ * 32, 32);
            Put(d, section.Tag);
            Put(d[4..], 1);
            Put(d[8..], section.Count);
            Put(d[12..], section.PageCount);
            Put(d[16..], offset);
            long length = section.Bytes + (long)section.PageCount * Entry;
            Put(d[24..], length);
            offset += length;
        }
        Put(p[264..], offset);
        orderedHash.CopyTo(p[272..304]);
    }

    private static byte[] Manifest(ReadOnlySpan<byte> scope, Guid generation, MusicLayout layout,
        ReadOnlySpan<byte> orderedHash)
    {
        if (layout.Objects is { } objects) return ObjectManifest(scope, generation, objects, orderedHash);
        if (layout.Timeline is { } music) return TimelineManifest(scope, generation, music, orderedHash);
        byte[] bytes = new byte[Header];
        Span<byte> p = bytes;
        "MIDORAMS"u8.CopyTo(p);
        Put(p[8..], 1);   // Protocol
        Put(p[12..], 1);  // Numeric contract (LE integers, IEEE binary64)
        Put(p[16..], 1);  // Required capability: typed fixture only, no expression ABI
        Put(p[20..], 0x1001);
        scope.CopyTo(p[24..56]);
        generation.TryWriteBytes(p[56..]);
        layout.Session.TryWriteBytes(p[72..]);
        Put(p[88..], layout.Tpqn);
        Put(p[92..], layout.Nodes);
        Put(p[96..], layout.Anchor);
        Put(p[104..], layout.Start);
        Put(p[112..], layout.End);
        Section[] sections = Sections(layout);
        Put(p[124..], layout.Notes + layout.Points);
        WriteSectionDirectory(p, sections, orderedHash);
        int n = Utf8.GetByteCount(layout.Label);
        Require(n <= 512);
        Put(p[304..], n);
        Utf8.GetBytes(layout.Label, p[308..]);
        SHA256.HashData(p[..^32], p[^32..]);
        return bytes;
    }

    internal static MusicLayout ReadManifest(Stream file, ReadOnlySpan<byte> scope, Guid generation,
        out byte[] orderedHash, out byte[] digest, bool fixture)
    {
        Span<byte> p = stackalloc byte[Header];
        Require(generation != Guid.Empty && file.Length is >= Header and <= Snapshot);
        file.Position = 0;
        file.ReadExactly(p);
        Require(p[..8].SequenceEqual("MIDORAMS"u8) && scope.SequenceEqual(p[24..56])
            && generation == new Guid(p[56..72]));
        if (!fixture)
        {
            orderedHash = p[272..304].ToArray();
            MusicLayout formal = I(p[8..]) == 3 ? ParseObjects(p, file.Length) : ParseTimeline(p, file.Length);
            Require(p.SequenceEqual(Manifest(scope, generation, formal, orderedHash)));
            digest = SHA256.HashData(p);
            return formal;
        }
        if (I(p[8..]) != 1 || I(p[12..]) != 1 || I(p[16..]) != 1 || I(p[20..]) != 0x1001)
            throw Unsupported();
        for (int i = 0; i < 4; i++)
            if (I(p[(140 + i * 32)..]) != 1) throw Unsupported();
        Require(Total(I(p[120..]), L(p[128..])) == file.Length);
        int n = I(p[304..]);
        Require(n is >= 0 and <= 512);
        string label;
        try { label = Utf8.GetString(p.Slice(308, n)); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("Invalid music label.", ex); }
        var layout = new MusicLayout(new Guid(p[72..88]), I(p[88..]), L(p[96..]), L(p[104..]), L(p[112..]),
            I(p[176..]), I(p[208..]), I(p[92..]), I(p[144..]), I(p[240..]), label);
        Require(Size(layout) == file.Length);
        orderedHash = p[272..304].ToArray();
        Require(p.SequenceEqual(Manifest(scope, generation, layout, orderedHash)));
        digest = SHA256.HashData(p);
        return layout;
    }

    internal static MusicVersion Write(Stream output, byte[] scope, Guid generation, MusicSource source,
        CancellationToken cancel, Action? firstPage = null)
    {
        long size = Size(source.Layout);
        output.Position = Header;
        byte[] hash = Transfer(output, source.Layout, source, null, cancel, firstPage);
        Require(output.Position == size && output.Length == size);
        byte[] header = Manifest(scope, generation, source.Layout, hash);
        output.Position = 0;
        output.Write(header);
        return new(Guid.NewGuid(), generation, size, SHA256.HashData(header));
    }

    internal static MusicLayout Read(Stream file, byte[] scope, MusicVersion version,
        MusicStaging? staging, CancellationToken cancel, bool fixture = false, Action<int>? pageRead = null)
    {
        cancel.ThrowIfCancellationRequested();
        var layout = ReadManifest(file, scope, version.Generation, out var hash, out var digest, fixture);
        Require(file.Length == version.Length && digest.AsSpan().SequenceEqual(version.Digest));
        using var validation = layout.Objects is { IsStructure: true } && BulkEditPreparationContext.Current == null
            ? BulkEditPreparationContext.Enter(cancel) : null;
        staging?.Begin(layout);
        Require(Transfer(file, layout, null, staging, cancel, null, pageRead).AsSpan().SequenceEqual(hash)
            && file.Position == file.Length);
        cancel.ThrowIfCancellationRequested();
        return layout;
    }

    private static void DescribePage(Span<byte> descriptor, Section section, int ordinal,
        int first, int count, int length, long position)
    {
        descriptor.Clear();
        Put(descriptor, section.Tag);
        Put(descriptor[4..], ordinal);
        Put(descriptor[8..], first);
        Put(descriptor[12..], count);
        Put(descriptor[16..], 1); // Uncompressed
        Put(descriptor[20..], length);
        Put(descriptor[24..], length);
        Put(descriptor[28..], position + Entry);
    }

    private static byte[] Transfer(Stream stream, MusicLayout layout, MusicSource? source,
        MusicStaging? staging, CancellationToken cancel, Action? firstPage, Action<int>? pageRead = null)
    {
        bool writing = source is not null;
        var pool = System.Buffers.ArrayPool<byte>.Shared;
        using var ordered = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> descriptor = stackalloc byte[Entry];
        Span<byte> actual = stackalloc byte[Entry];
        using var timeline = layout.Timeline is { } music ? new TimelineTransfer(music, source, staging, cancel) : null;
        using var objects = layout.Objects is { } data ? new ObjectTransfer(data, source, staging, cancel) : null;
        Section[] sections = Sections(layout);
        int pageBytes = sections.Max(s => Math.Min(s.Count, s.Capacity) * s.Width);
        using var working = BulkEditPreparationContext.Current?.Resources.ReserveWorking(pageBytes);
        byte[] page = pool.Rent(pageBytes);
        byte[]? depths = null;
        try
        {
            if (layout.Edges != 0)
            {
                depths = pool.Rent(1_000_001);
                depths.AsSpan(0, layout.Nodes + 1).Fill(1);
            }
            MusicEdge last = default;
            int ordinal = 0;
            foreach (var section in sections)
            {
                for (int first = 0; first < section.Count; first += section.Capacity)
                {
                    cancel.ThrowIfCancellationRequested();
                    int count = Math.Min(section.Capacity, section.Count - first);
                    Span<byte> bytes = page.AsSpan(0, count * section.Width);
                    DescribePage(descriptor, section, ordinal++, first, count, bytes.Length, stream.Position);
                    if (writing)
                    {
                        bytes.Clear();
                        if (objects != null) objects.Process(section.Tag, bytes, cancel);
                        else if (timeline is null) Encode(section, first, count, bytes, source!, cancel);
                        else timeline.Process(bytes, cancel);
                    }
                    else
                    {
                        stream.ReadExactly(actual);
                        Require(actual[..48].SequenceEqual(descriptor[..48]));
                        stream.ReadExactly(bytes);
                    }
                    SHA256.HashData(bytes, descriptor[48..]);
                    ordered.AppendData(descriptor);
                    if (writing)
                    {
                        stream.Write(descriptor);
                        stream.Write(bytes);
                        if (ordinal == 1) firstPage?.Invoke();
                    }
                    else
                    {
                        Require(actual[48..].SequenceEqual(descriptor[48..]));
                        if (objects != null) objects.Process(section.Tag, bytes, cancel);
                        else if (timeline is null) Decode(layout, section, first, count, bytes, depths, ref last, staging, cancel);
                        else timeline.Process(bytes, cancel);
                        pageRead?.Invoke(ordinal);
                    }
                }
            }
            cancel.ThrowIfCancellationRequested();
            timeline?.Complete();
            objects?.Complete();
            return ordered.GetHashAndReset();
        }
        finally
        {
            pool.Return(page, clearArray: true);
            if (depths is not null) pool.Return(depths, clearArray: true);
        }
    }

    private static void Encode(Section section, int first, int count, Span<byte> bytes,
        MusicSource source, CancellationToken cancel)
    {
        if (section.Tag == 4)
        {
            Require(source.ReadBlob(first, bytes) == count);
            return;
        }
        for (int i = 0; i < count; i++)
        {
            if ((i & 255) == 0) cancel.ThrowIfCancellationRequested();
            Span<byte> row = bytes[(i * section.Width)..];
            switch (section.Tag)
            {
                case 1:
                    var edge = source.EdgeAt(first + i);
                    Put(row, edge.From);
                    Put(row[4..], edge.To);
                    break;
                case 2:
                    var note = source.NoteAt(first + i);
                    Put(row, note.Tick);
                    Put(row[8..], note.Gate);
                    row[16] = note.Key;
                    row[17] = note.Velocity;
                    row[18] = note.Release;
                    Put(row[20..], note.Node);
                    break;
                case 3:
                    var point = source.PointAt(first + i);
                    Put(row, point.Tick);
                    BinaryPrimitives.WriteDoubleLittleEndian(row[8..], point.Value);
                    Put(row[16..], point.Node);
                    break;
            }
        }
    }

    private static void Decode(MusicLayout layout, Section section, int first, int count, ReadOnlySpan<byte> bytes,
        byte[]? depths, ref MusicEdge last, MusicStaging? staging, CancellationToken cancel)
    {
        if (section.Tag == 4)
        {
            staging?.Bytes(first, bytes);
            return;
        }
        for (int i = 0; i < count; i++)
        {
            if ((i & 255) == 0) cancel.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> row = bytes[(i * section.Width)..];
            if (section.Tag == 1)
            {
                var edge = new MusicEdge(I(row), I(row[4..]));
                Require(edge.To > 0 && edge.To < edge.From && edge.From <= layout.Nodes
                    && (edge.From > last.From || (edge.From == last.From && edge.To > last.To)));
                int depth = Math.Max(depths![edge.From], depths[edge.To] + 1);
                Require(depth <= 64);
                depths[edge.From] = (byte)depth;
                last = edge;
                staging?.Edge(edge);
                continue;
            }
            long tick = L(row);
            int node = I(row[(section.Width - 4)..]);
            Require(tick >= layout.Start && tick < layout.End && node >= 0 && node <= layout.Nodes);
            if (section.Tag == 2)
            {
                long gate = L(row[8..]);
                Require(gate > 0 && gate <= layout.End - tick && row[16] < 128 && row[17] is > 0 and < 128
                    && row[18] < 128 && row[19] == 0);
                staging?.Note(new(tick, gate, row[16], row[17], row[18], node));
            }
            else
            {
                double value = BinaryPrimitives.ReadDoubleLittleEndian(row[8..]);
                Require(double.IsFinite(value));
                staging?.Point(new(tick, value, node));
            }
        }
    }
}
