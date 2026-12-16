using System.Buffers.Binary;
using System.Text;
using Midora.Domain;

namespace Midora.Application.MusicClipboard;

// A frozen record stream, not a Project archive. All codecs below walk the same
// schema in both directions. Only the receiver materializes new page stores.
internal sealed partial class MusicStructureCodec : IDisposable
{
    private readonly CancellationToken _token;
    private readonly MusicCells? _output;
    private readonly IEnumerator<MusicCell>? _input;
    private long _host;
    private MusicCell _block;
    private int _index;
    private long _remaining;
    private int _items;
    private bool Writing => _output != null;
    private static readonly UTF8Encoding Strict = new(false, true);

    private MusicStructureCodec(MusicCells pages, long host, bool writing, CancellationToken cancel)
    {
        _token = cancel;
        _host = host;
        if (writing) _output = pages;
        else
        {
            _index = MusicCell.Width;
            _input = pages.Read(cancel).GetEnumerator();
            _remaining = (long)pages.Count * MusicCell.Width;
        }
    }

    internal static FrozenObjects Encode(MusicStructure root, Guid session, long revision, int tpqn,
        long anchor, long last, MidoraId host, int omitted, BulkEditPreparationContext context)
    {
        var cells = new MusicCells(context.Resources);
        try
        {
            using var codec = new MusicStructureCodec(cells, host.Value, true, context.Token);
            codec.Structure(root.Type, root);
            if (codec._index != 0) cells.Add(codec._block, context.Token);
            cells.Seal(context.Token);
            var descriptor = new MusicObjectDescriptor(session, revision, tpqn, anchor, last, 1, cells.Count,
                root.Type, host.Value, codec._items, omitted, codec._missing.Length);
            descriptor.Validate();
            MusicCodec.Size(descriptor.Layout);
            return new(descriptor, cells);
        }
        catch { cells.Dispose(); throw; }
    }

    internal static MusicStructure Decode(MusicObjectDescriptor info, MusicCells cells, CancellationToken cancel)
    {
        using var codec = new MusicStructureCodec(cells, info.Source, false, cancel);
        try
        {
            var root = codec.Structure(info.Type, null);
            Require(codec._items == info.Items && codec._missing.Length == info.Missing
                && codec._remaining < MusicCell.Width && codec._block[codec._index..].IndexOfAnyExcept((byte)0) < 0
                && !codec._input!.MoveNext());
            if (root.Curve != null)
                Require(root.Curve.Points.Count > 0 && root.Curve.Points[0].Tick == 0
                    && root.Curve.Points[^1].Tick == info.LastOffset);
            return root;
        }
        catch (Exception error) when (error is ArgumentException or OverflowException)
        {
            throw new InvalidDataException("Invalid instrument clipboard value.", error);
        }
    }

    public void Dispose() => _input?.Dispose();
    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException("Invalid structured music clipboard data.");
    }

    private void Bytes(scoped Span<byte> bytes)
    {
        if (!Writing)
        {
            Require(bytes.Length <= _remaining);
            _remaining -= bytes.Length;
        }
        while (!bytes.IsEmpty)
        {
            if (_index == MusicCell.Width)
            {
                Require(_input!.MoveNext());
                _block = _input.Current;
                _index = 0;
            }
            int n = Math.Min(bytes.Length, MusicCell.Width - _index);
            var span = _block[_index..(_index + n)];
            if (Writing) bytes[..n].CopyTo(span);
            else span.CopyTo(bytes);
            _index += n;
            if (Writing && _index == MusicCell.Width)
            {
                _output!.Add(_block, _token);
                _block = default;
                _index = 0;
            }
            bytes = bytes[n..];
        }
    }

    private byte Byte(byte value)
    {
        Span<byte> bytes = stackalloc byte[1] { value };
        Bytes(bytes);
        return bytes[0];
    }

    private bool Flag(bool value) => Byte(value ? (byte)1 : (byte)0) switch
    {
        0 => false, 1 => true, _ => throw new InvalidDataException("Invalid instrument flag.")
    };

    private int I(int value)
    {
        Span<byte> b = stackalloc byte[4];
        if (Writing) BinaryPrimitives.WriteInt32LittleEndian(b, value);
        Bytes(b);
        return Writing ? value : BinaryPrimitives.ReadInt32LittleEndian(b);
    }

    private long L(long value)
    {
        Span<byte> b = stackalloc byte[8];
        if (Writing) BinaryPrimitives.WriteInt64LittleEndian(b, value);
        Bytes(b);
        return Writing ? value : BinaryPrimitives.ReadInt64LittleEndian(b);
    }

    private double D(double value)
    {
        var result = BitConverter.Int64BitsToDouble(L(BitConverter.DoubleToInt64Bits(value)));
        Require(double.IsFinite(result));
        return result;
    }

    private int? Optional(int? value) => Flag(value.HasValue) ? I(value ?? 0) : null;
    private long? Tick(long? value) => Flag(value.HasValue) ? L(value ?? 0) : null;

    private string Text(string? value, int limit = ProjectTextRules.ShortTextMaximumScalars)
    {
        int n = I(Writing ? Strict.GetByteCount(value!) : 0);
        Require(n >= 0 && n <= limit * 4);
        if (!Writing)
        {
            Require(n <= _remaining);
            ClipboardCaptureScope.ReserveMetadata(n, 3);
        }
        byte[] buffer = new byte[n];
        if (Writing) Strict.GetBytes(value!, buffer);
        Bytes(buffer);
        var result = Writing ? value! : Strict.GetString(buffer);
        if (limit == ProjectTextRules.ShortTextMaximumScalars)
            ProjectTextRules.ValidateShortTextContent(result, nameof(value));
        return result;
    }

    private string Name(string? value)
    {
        string name = Text(value);
        Require(!string.IsNullOrWhiteSpace(name));
        return name;
    }

    private string? NullableName(string? value) => Flag(value != null) ? Text(value) : null;

    // Infrequent metadata uses exact names, never numeric CLR enum ordinals.
    private T Code<T>(T value) where T : struct, Enum
    {
        var name = Text(Writing ? Enum.GetName(value) ?? throw new InvalidDataException("Invalid enum.") : null, 64);
        Require(Enum.TryParse<T>(name, false, out var result) && Enum.GetName(result) == name);
        return result;
    }

    private int Count(int n, int minBytes = 1)
    {
        int count = I(n);
        Require(count >= 0 && count <= PagedEditResourceBudget.DefaultMaximumRecordCount - _items
            && count <= BulkEditPreparationContext.Current!.Resources.Budget.MaximumRecordCount - _items
            && (Writing || (long)count * minBytes <= _remaining));
        _items = checked(_items + count);
        _token.ThrowIfCancellationRequested();
        return count;
    }

    private T[] ArrayOf<T>(T[]? values, Func<T, T> readWrite, int bytes = 512)
    {
        int n = Count(values?.Length ?? 0);
        if (!Writing) ClipboardCaptureScope.ReserveMetadata(n, bytes);
        T[] result = Writing ? values! : new T[n];
        for (int i = 0; i < n; i++)
        {
            if ((i & 255) == 0) _token.ThrowIfCancellationRequested();
            T item = readWrite(Writing ? values![i] : default!);
            if (!Writing) result[i] = item;
        }
        return result;
    }

    private IReadOnlyList<T> Series<T>(IReadOnlyList<T>? values, int width, Func<T, T> readWrite) where T : unmanaged
    {
        int n = Count(values?.Count ?? 0, width);
        if (n == 0) return [];
        if (!Writing) return ClipboardCaptureScope.CaptureSeries(Read(), n, reportReadProgress: false);
        int count = 0;
        foreach (T value in values!)
        {
            if ((count++ & 255) == 0) _token.ThrowIfCancellationRequested();
            readWrite(value);
        }
        Require(count == n);
        return values;

        IEnumerable<T> Read()
        {
            for (int i = 0; i < n; i++) yield return readWrite(default);
        }
    }
}

internal sealed class MusicStructureStaging(BoundedEditResources resources, MusicObjectDescriptor expected) : MusicStaging
{
    private readonly MusicCells _cells = new(resources);
    private ClipboardStorageOwner? _owner;
    internal MusicArrangement? Arrangement { get; private set; }
    internal MusicStructure Root { get; private set; } = null!;
    internal override void Begin(MusicLayout layout)
    {
        if (layout.Objects != expected) throw new InvalidDataException("Unexpected instrument content.");
    }

    internal void Append(MusicCell cell, CancellationToken cancel) => _cells.Add(cell, cancel);

    internal override void Seal(CancellationToken cancel)
    {
        if (_cells.Count != expected.Cells) throw new InvalidDataException("Incomplete instrument content.");
        _cells.Seal(cancel);
        using var capture = ClipboardCaptureScope.Enter();
        if (expected.IsArrangement) Arrangement = MusicStructureCodec.DecodeArrangement(expected, _cells, cancel);
        else Root = MusicStructureCodec.Decode(expected, _cells, cancel);
        _owner = ClipboardCaptureScope.TakeStorage();
        _cells.Dispose();
    }

    public override void Dispose()
    {
        _cells.Dispose();
        Interlocked.Exchange(ref _owner, null)?.Release();
    }
}
