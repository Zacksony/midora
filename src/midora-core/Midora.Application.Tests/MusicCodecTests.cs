using System.Buffers.Binary;
using System.Security.Cryptography;
using Midora.Application.MusicClipboard;

namespace Midora.Application.Tests;

public sealed class MusicCodecTests
{
    private static readonly byte[] Scope = new byte[32];
    private static readonly Guid Id = new("01234567-89ab-cdef-0123-456789abcdef");
    private sealed class Sample(int notes = 1, int blob = 3, int nodes = 3, int edges = 2) :
        MusicSource(new(Id, 32767, 7, 0, long.MaxValue, notes, 1, nodes, edges, blob, "静音🎹"))
    {
        internal override MusicEdge EdgeAt(int index) => new(index + 2, index + 1);
        internal override MusicNote NoteAt(int index) => new(index, 1, (byte)(index % 128), 127, 0, 1);
        internal override MusicPoint PointAt(int index) => new(long.MaxValue - 1, -0.125, 1);
        internal override int ReadBlob(int offset, Span<byte> destination)
        {
            for (int i = 0; i < destination.Length; i++) destination[i] = (byte)((offset + i) % 131);
            return destination.Length;
        }
    }

    private sealed class Verify(Sample source) : MusicStaging
    {
        internal int Notes, Edges, Points, ByteCount;
        internal override void Edge(MusicEdge edge) => Assert.Equal(source.EdgeAt(Edges++), edge);
        internal override void Note(MusicNote note) => Assert.Equal(source.NoteAt(Notes++), note);
        internal override void Point(MusicPoint point) => Assert.Equal(source.PointAt(Points++), point);
        internal override void Bytes(int offset, ReadOnlySpan<byte> bytes)
        {
            Assert.Equal(ByteCount, offset);
            for (int i = 0; i < bytes.Length; i++)
                if ((offset + i) % 131 != bytes[i]) throw new InvalidDataException();
            ByteCount += bytes.Length;
        }
    }

    [Fact]
    public void OnlyExplicitTimelineKindsHaveAdapters()
    {
        var kinds = Enum.GetValues<ProjectObjectClipboardKind>();
        Assert.Equal(23, kinds.Length);
        foreach (var kind in kinds)
        {
            var capability = MusicCapability.Query(kind);
            Assert.Equal(kind is ProjectObjectClipboardKind.LogicalNotes or ProjectObjectClipboardKind.DirectMidiNotes
                or ProjectObjectClipboardKind.DirectMidiEvents or ProjectObjectClipboardKind.SubVoiceTimelineEvents,
                capability.HasTimelineAdapter);
            Assert.NotEmpty(capability.Scope);
            Assert.Contains(capability.FirstStage, new[] { "C2", "C3" });
        }
        Assert.Throws<NotSupportedException>(() => MusicCapability.Query((ProjectObjectClipboardKind)99));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(4095, 1048575)]
    [InlineData(4096, 1048576)]
    [InlineData(4097, 1048577)]
    public void StrictRoundTrip(int notes, int blob)
    {
        Sample sample = new(notes, blob);
        using var stream = new MemoryStream();
        var version = MusicCodec.Write(stream, Scope, Id, sample, default);
        Assert.Equal(MusicCodec.Size(sample.Layout), stream.Length);
        using Verify check = new(sample);
        Assert.Equal(sample.Layout, MusicCodec.Read(stream, Scope, version, check, default, fixture: true));
        Assert.Equal((notes, 2, 1, blob), (check.Notes, check.Edges, check.Points, check.ByteCount));
    }

    [Fact]
    public void FrozenManifestAndIndependentGenerations()
    {
        using var a = new MemoryStream();
        using var b = new MemoryStream();
        var x = MusicCodec.Write(a, Scope, Id, new Sample(), default);
        var y = MusicCodec.Write(b, Scope, Guid.NewGuid(), new Sample(), default);
        Assert.NotEqual(x.Digest, y.Digest);
        Assert.True(a.ToArray().AsSpan(MusicLimits.Header).SequenceEqual(b.ToArray().AsSpan(MusicLimits.Header)));
        Assert.Equal("6ACB5D4B82E3FF6E7505786DE7F0AC70C9535C647D7E9902974E8E7D812D9886",
            Convert.ToHexString(SHA256.HashData(a.ToArray())));
    }

    [Theory]
    [InlineData(8, 2)]       // Unknown protocol
    [InlineData(12, 9)]      // Numeric contract
    [InlineData(16, 0x80)]   // Required feature
    [InlineData(20, 1)]      // Unsupported payload, including legacy code
    [InlineData(24, -1)]     // Scope
    [InlineData(88, 32768)]
    [InlineData(92, 1000001)]
    [InlineData(120, 524289)]
    [InlineData(128, -1)]
    [InlineData(140, 0)]
    [InlineData(144, 4000001)]
    [InlineData(176, int.MaxValue)]
    [InlineData(184, 1024)]  // Overlapping sections
    [InlineData(240, -1)]
    [InlineData(304, 513)]
    [InlineData(308, -1)]    // Invalid UTF-8
    public void RejectResignedInvalidHeader(int offset, int value)
    {
        using var a = new MemoryStream();
        var version = MusicCodec.Write(a, Scope, Id, new Sample(), default);
        Span<byte> header = a.GetBuffer().AsSpan(0, MusicLimits.Header);
        BinaryPrimitives.WriteInt32LittleEndian(header[offset..], value);
        SHA256.HashData(header[..^32], header[^32..]);
        version = version with { Digest = SHA256.HashData(header) };
        var exception = Record.Exception(() => MusicCodec.Read(a, Scope, version, null, default, fixture: true));
        Assert.True(exception is InvalidDataException or NotSupportedException);
    }

    [Theory]
    [InlineData(0, 9)]
    [InlineData(4, 1)]
    [InlineData(8, -1)]
    [InlineData(12, 4097)]
    [InlineData(16, 2)]
    [InlineData(20, int.MaxValue)]
    [InlineData(24, 1048577)]
    [InlineData(28, -1)]
    [InlineData(48, 0)]
    public void RejectBadPage(int offset, int value)
    {
        using var a = new MemoryStream();
        var version = MusicCodec.Write(a, Scope, Id, new Sample(), default);
        BinaryPrimitives.WriteInt32LittleEndian(a.GetBuffer().AsSpan(MusicLimits.Header + offset), value);
        Assert.Throws<InvalidDataException>(() => MusicCodec.Read(a, Scope, version, null, default, fixture: true));
    }

    [Fact]
    public void RejectTruncatedOrUnexplainedBytes()
    {
        using var a = new MemoryStream();
        var version = MusicCodec.Write(a, Scope, Id, new Sample(), default);
        foreach (int delta in new[] { 1, -1 })
        {
            a.SetLength(version.Length + delta);
            Assert.Throws<InvalidDataException>(() => MusicCodec.Read(a, Scope, version, null, default, fixture: true));
        }
    }

    [Fact]
    public void BoundedCountsAndByteArithmetic()
    {
        long pages = MusicLimits.Pages;
        long data = MusicLimits.Snapshot - MusicLimits.Header - MusicLimits.Entry * pages;
        Assert.Equal(MusicLimits.Snapshot - 1, MusicLimits.Total(pages, data - 1));
        Assert.Equal(MusicLimits.Snapshot, MusicLimits.Total(pages, data));
        MusicLimits.Total(pages - 1, data);
        MusicLimits.Records(99_999_999, 100_000_000);
        MusicLimits.Records(100_000_000, 99_999_999);
        foreach (long n in new long[] { -1, 100_000_001, long.MaxValue })
        {
            Assert.Throws<InvalidDataException>(() => MusicLimits.Records(n, 0));
            Assert.Throws<InvalidDataException>(() => MusicLimits.Records(0, n));
        }
        Assert.Throws<InvalidDataException>(() => MusicLimits.Total(pages, data + 1));
        Assert.Throws<InvalidDataException>(() => MusicLimits.Total(pages + 1, 0));
        Assert.Throws<InvalidDataException>(() => MusicLimits.Total(long.MaxValue, 1));
        Assert.Throws<InvalidDataException>(() => MusicLimits.Total(1, long.MaxValue));
        var max = new Sample(99_999_999, 0x0FFF_FFFF, 1_000_000, 4_000_000).Layout;
        max.Validate();
        (max with { Nodes = 999999, Edges = 3999999, BlobBytes = 0x0FFF_FFFE }).Validate();
        Assert.Throws<InvalidDataException>(() => (max with { Notes = 100_000_000 }).Validate());
        Assert.Throws<InvalidDataException>(() => (max with { Notes = int.MaxValue, Points = int.MaxValue }).Validate());
        Assert.Throws<InvalidDataException>(() => (max with { BlobBytes = 0x1000_0000 }).Validate());
    }

    [Theory]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    public void DepthIsValidatedWithoutRecursion(int depth)
    {
        using var a = new MemoryStream();
        var version = MusicCodec.Write(a, Scope, Id, new Sample(nodes: depth, edges: depth - 1), default);
        if (depth > 64) Assert.Throws<InvalidDataException>(() => MusicCodec.Read(a, Scope, version, null, default, fixture: true));
        else Assert.Equal(depth, MusicCodec.Read(a, Scope, version, null, default, fixture: true).Nodes);
    }
}
