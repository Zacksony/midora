using System.Buffers;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Kind = Midora.Application.ProjectObjectClipboardKind;
using static Midora.Application.MusicClipboard.MusicLimits;

namespace Midora.Application.MusicClipboard;

[SupportedOSPlatform("windows")]
internal sealed partial class MusicSlot
{
    // v3 has one structure root, not one root per track. Only the Segments
    // strip needs a track count for menu availability. Do not take the task
    // slot or hold the directory lock while decoding even a short prefix.
    internal MusicDecision CheckStripSource(MusicCurrent observed, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (observed.Objects is not { Family: Kind.Segments or Kind.MidiSegments or Kind.ArrangementSegments } data)
            return new(MusicArrangement.StripOnly);
        using var files = new MusicSlotFiles(_paths);
        FileStream snapshot;
        using (files.Enter())
        {
            var version = Inspect(files);
            if (MusicCurrent.From(version) != observed) return new("The music clipboard changed. Retry paste.");
            snapshot = files.Open(files.Snapshot(version.Generation));
        }
        using (snapshot)
        using (var scope = BulkEditPreparationContext.Enter(cancel))
        using (ClipboardCaptureScope.Enter())
        {
            var cells = MusicCodec.SegmentPrefix(snapshot, data, scope.Token, PageRead);
            return MusicStructureCodec.ReadSegmentTrackCount(data, cells, scope.Token) == 1
                ? default : new(MusicArrangement.StripOnly);
        }
    }
}

internal static partial class MusicCodec
{
    // Verify each visited page using the normal descriptor. No claim is made
    // about the remaining bytes: Prepare still checks the complete graph,
    // digest, relationships and real source rows under the pinned generation.
    internal static IEnumerable<MusicCell> SegmentPrefix(Stream stream, MusicObjectDescriptor data,
        CancellationToken cancel, Action<int>? pageRead)
    {
        var sections = ObjectSections(data);
        int ordinal = 0;
        stream.Position = Header;
        foreach (var part in sections)
        {
            if (part.Tag == CellTag) break;
            stream.Position += part.Bytes + (long)part.PageCount * Entry;
            ordinal += part.PageCount;
        }
        var section = sections[^1];
        Require(section.Tag == CellTag && section.Count > 0);
        int size = Math.Min(section.Capacity, section.Count) * section.Width;
        using var working = BulkEditPreparationContext.Current!.Resources.ReserveWorking(size);
        var pool = ArrayPool<byte>.Shared;
        byte[] page = pool.Rent(size);
        try
        {
            for (int first = 0; first < section.Count; first += section.Capacity)
            {
                cancel.ThrowIfCancellationRequested();
                int count = Math.Min(section.Capacity, section.Count - first);
                ReadPage(stream, section, ordinal++, first, count, page.AsSpan(0, count * section.Width));
                pageRead?.Invoke(ordinal);
                for (int i = 0; i < count; i++)
                {
                    MusicCell cell = default;
                    page.AsSpan(i * MusicCell.Width, MusicCell.Width).CopyTo(cell[..]);
                    yield return cell;
                }
            }
        }
        finally { pool.Return(page, clearArray: true); }
    }

    private static void ReadPage(Stream stream, Section section, int ordinal, int first, int count, Span<byte> bytes)
    {
        Span<byte> descriptor = stackalloc byte[Entry];
        Span<byte> actual = stackalloc byte[Entry];
        DescribePage(descriptor, section, ordinal, first, count, bytes.Length, stream.Position);
        stream.ReadExactly(actual);
        Require(actual[..48].SequenceEqual(descriptor[..48]));
        stream.ReadExactly(bytes);
        SHA256.HashData(bytes, descriptor[48..]);
        Require(actual.SequenceEqual(descriptor));
    }
}

internal sealed partial class MusicStructureCodec
{
    private MusicStructureCodec(MusicObjectDescriptor data, IEnumerable<MusicCell> cells, CancellationToken token)
    {
        _token = token;
        _index = MusicCell.Width;
        _host = data.Source;
        _remaining = (long)data.Cells * MusicCell.Width;
        _input = cells.GetEnumerator();
    }

    internal static int ReadSegmentTrackCount(MusicObjectDescriptor data, IEnumerable<MusicCell> cells,
        CancellationToken token)
    {
        using var codec = new MusicStructureCodec(data, cells, token);
        codec.ArrangementHeader(data.Type, new(data.Source), data.Anchor);
        // Segment packages carry parameter contracts but no instruments or
        // roots. Consume these through the actual codec, not fixed offsets.
        Require(codec.Count(0) == 0 && codec.Count(0) == 0);
        int count = codec.Count(0);
        ClipboardCaptureScope.ReserveMetadata(count);
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            _ = codec.ParameterContract(null);
        }
        int rows = codec.Count(0);
        Require(rows > 0);
        return rows;
    }
}
