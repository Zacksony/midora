using System.Security.Cryptography;
using Midora.Domain;
using static Midora.Application.MusicClipboard.MusicLimits;

namespace Midora.Application.MusicClipboard;

internal static partial class MusicCodec
{
    private const int DirectoryTag = 6, LinkTag = 7, CellTag = 8;
    private static Section[] ObjectSections(MusicObjectDescriptor value) =>
        [new(DirectoryTag, 1, 32), new(LinkTag, 0, 16), new(CellTag, value.Cells, MusicCell.Width)];

    private static byte[] ObjectManifest(ReadOnlySpan<byte> scope, Guid generation,
        MusicObjectDescriptor value, ReadOnlySpan<byte> hash)
    {
        byte[] bytes = new byte[Header];
        Span<byte> p = bytes;
        "MIDORAMS"u8.CopyTo(p);
        Put(p[8..], 3);
        Put(p[12..], 3);
        Put(p[16..], 3);
        Put(p[20..], (int)MusicType.Marker);
        scope.CopyTo(p[24..56]);
        generation.TryWriteBytes(p[56..]);
        value.Session.TryWriteBytes(p[72..]);
        Put(p[88..], value.Tpqn);
        Put(p[92..], value.Count);
        Put(p[96..], value.Anchor);
        Put(p[104..], value.LastOffset);
        Put(p[112..], value.Revision);
        Put(p[124..], value.Count);
        WriteSectionDirectory(p, ObjectSections(value), hash);
        SHA256.HashData(p[..^32], p[^32..]);
        return bytes;
    }

    private static MusicLayout ParseObjects(ReadOnlySpan<byte> p, long length)
    {
        if (I(p[8..]) != 3 || I(p[12..]) != 3 || I(p[16..]) != 3 || I(p[20..]) != (int)MusicType.Marker)
            throw Unsupported();
        for (int i = 0; i < 3; i++)
            if (I(p[(140 + i * 32)..]) != 1) throw Unsupported();
        Require(Total(I(p[120..]), L(p[128..])) == length);
        MusicObjectDescriptor summary = new(new Guid(p[72..88]), L(p[112..]), I(p[88..]), L(p[96..]),
            L(p[104..]), I(p[92..]), I(p[208..]));
        summary.Validate();
        Require(Size(summary.Layout) == length);
        return summary.Layout;
    }

    private const int MaxText = ProjectTextRules.ShortTextMaximumScalars * 4;

    private static void ValidateName(string text)
    {
        try { ProjectTextRules.ValidateShortTextContent(text, nameof(text)); }
        catch (ArgumentException ex) { throw new InvalidDataException("Invalid marker name.", ex); }
    }

    internal static void AppendMarker(MusicCells cells, long tick, int key, int rank, string text, CancellationToken cancel)
    {
        ValidateName(text);
        Span<byte> encoded = stackalloc byte[MaxText];
        int length = Utf8.GetBytes(text, encoded);
        MusicCell first = default;
        Put(first[..], tick);
        Put(first[8..], key);
        Put(first[12..], rank);
        Put(first[16..], length);
        encoded[..Math.Min(12, length)].CopyTo(first[20..]);
        cells.Add(first, cancel);
        for (int start = 12; start < length; start += MusicCell.Width)
        {
            MusicCell next = default;
            encoded.Slice(start, Math.Min(MusicCell.Width, length - start)).CopyTo(next[..]);
            cells.Add(next, cancel);
        }
    }

    // Records may cross arbitrary page boundaries, even inside a UTF-8 scalar.
    internal sealed class MarkerReader(MusicObjectDescriptor value)
    {
        private readonly byte[] _text = new byte[MaxText];
        private int _seen, _rank, _remaining, _filled;
        internal long Tick { get; private set; } = -1;

        internal bool Accept(MusicCell cell, out string? text)
        {
            ReadOnlySpan<byte> data = cell[..];
            if (_remaining == 0)
            {
                long tick = L(data);
                Require(_seen < value.Count && I(data[8..]) == _seen + 1
                    && (_seen == 0 ? tick == 0 : tick >= Tick) && tick <= value.LastOffset);
                _rank = tick == Tick ? _rank + 1 : 0;
                Require(I(data[12..]) == _rank);
                Tick = tick;
                _seen++;
                _remaining = I(data[16..]);
                Require(_remaining is >= 0 and <= MaxText);
                _filled = 0;
                data = data[20..];
            }
            int take = Math.Min(_remaining, data.Length);
            data[..take].CopyTo(_text.AsSpan(_filled));
            Require(data[take..].IndexOfAnyExcept((byte)0) == -1);
            _filled += take;
            _remaining -= take;
            text = null;
            if (_remaining != 0) return false;
            try { text = Utf8.GetString(_text, 0, _filled); }
            catch (ArgumentException ex) { throw new InvalidDataException("Invalid marker UTF-8.", ex); }
            ValidateName(text);
            return true;
        }

        internal void Complete() => Require(_remaining == 0 && _seen == value.Count && Tick == value.LastOffset);
    }

    private sealed class ObjectTransfer : IDisposable
    {
        private readonly MusicObjectDescriptor _value;
        private readonly IEnumerator<MusicCell>? _source;
        private readonly MusicMarkerStaging? _sink;
        private readonly MarkerReader _reader;
        private int _processed;

        internal ObjectTransfer(MusicObjectDescriptor value, MusicSource? source, MusicStaging? sink, CancellationToken cancel)
        {
            _value = value;
            if (source is not null) _source = ((FrozenMarkers)source).Cells(cancel).GetEnumerator();
            _sink = (MusicMarkerStaging?)sink;
            _reader = new(value);
        }

        internal void Process(int tag, Span<byte> bytes, CancellationToken cancel)
        {
            if (tag == DirectoryTag)
            {
                MusicRun run = _value.Roots;
                if (_source != null)
                {
                    Put(bytes, run.First);
                    Put(bytes[4..], run.Count);
                    Put(bytes[8..], (int)run.Type);
                    Put(bytes[12..], run.Owner);
                    Put(bytes[16..], (int)run.Role);
                }
                var actual = new MusicRun(I(bytes), I(bytes[4..]), (MusicType)I(bytes[8..]),
                    I(bytes[12..]), (MusicRole)I(bytes[16..]));
                Require(actual == run && bytes[20..].IndexOfAnyExcept((byte)0) == -1);
                MusicGraph.Validate([actual], [], cancel: cancel);
                return;
            }
            Require(tag == CellTag);
            for (int i = 0; i < bytes.Length; i += MusicCell.Width)
            {
                if (i % (256 * MusicCell.Width) == 0) cancel.ThrowIfCancellationRequested();
                Span<byte> payload = bytes.Slice(i, MusicCell.Width);
                MusicCell cell = default;
                if (_source is not null)
                {
                    Require(_source.MoveNext());
                    cell = _source.Current;
                    cell[..].CopyTo(payload);
                }
                else payload.CopyTo(cell[..]);
                _reader.Accept(cell, out _);
                _sink?.Append(cell, cancel);
            }
            _processed += bytes.Length / MusicCell.Width;
            ReportTransfer(_processed, _value.Cells, _source != null, _sink != null);
        }

        internal void Complete()
        {
            _reader.Complete();
            Require(_source is null || !_source.MoveNext());
        }
        public void Dispose() => _source?.Dispose();
    }
}
