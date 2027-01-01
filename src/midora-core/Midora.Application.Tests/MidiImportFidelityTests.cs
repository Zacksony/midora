using System.Buffers.Binary;
using System.Text;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Midora.MidiExport;
using Midora.Persistence;
using Xunit.Abstractions;

namespace Midora.Application.Tests;

// Build bytes independently of both the exporter and the SMF writer. These fixtures
// deliberately include running status, reordered tracks and noncanonical prefixes.
public sealed partial class MidiImportFidelityTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(
        AppContext.BaseDirectory, ".tmp", "midi-fidelity-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private const string Gs = "00F00A41104212401015001BF7";
    private const string Xg = "00F00843104C08090700F7";
    private const string Drum = "00F00843104C08090701F7";
    private const string Other = "00F00843104C08080700F7";
    private const string Fx = "00B95B0000B95D00";
    private const string Text = "00FF010154";
    private const string Port = "00FF210100";
    private const string Conductor = "00FF510307A12000FF58040402180800FF2F00";

    private static string Name(string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name);
        Assert.InRange(bytes.Length, 1, 127);
        return "00FF03" + bytes.Length.ToString("X2") + Convert.ToHexString(bytes);
    }

    private static string Mark(int root, int member, byte channel, byte version = 2,
        byte mode = 0, string label = "Group", byte route = 0, byte port = 0)
    {
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        writer.Write("MIDORA"u8);
        writer.Write(version);
        writer.Write((long)root);
        writer.Write((long)member);
        writer.Write(root);
        writer.Write(member);
        writer.Write(route);
        writer.Write(mode);
        if (version == 2)
        {
            writer.Write(port);
            writer.Write(channel);
        }
        if (version == 3) writer.Write((byte)1);
        var text = Encoding.UTF8.GetBytes(label);
        writer.Write(checked((ushort)text.Length));
        writer.Write(text);
        Assert.True(payload.Length < 128);
        return "00FF7F" + payload.Length.ToString("X2") + Convert.ToHexString(payload.ToArray());
    }

    private static byte[] Smf(params string[] tracks) => FileBytes(1, [Conductor, .. tracks]);

    private static byte[] FileBytes(byte format, params string[] tracks)
    {
        using var bytes = new MemoryStream();
        bytes.Write("MThd"u8);
        bytes.Write([0, 0, 0, 6, 0, format, (byte)(tracks.Length >> 8), (byte)tracks.Length, 1, 224]);
        Span<byte> length = stackalloc byte[4];
        foreach (var track in tracks)
        {
            var body = Convert.FromHexString(track);
            BinaryPrimitives.WriteInt32BigEndian(length, body.Length);
            bytes.Write("MTrk"u8);
            bytes.Write(length);
            bytes.Write(body);
        }
        return bytes.ToArray();
    }

    private string Write(byte[] bytes)
    {
        string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".mid");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private MidiProjectImportResult Read(byte[] bytes, bool disk) => disk
        ? MidiProjectImportService.ImportFile(Write(bytes), "Test")
        : MidiProjectImportService.Import(bytes, "Test");

    private static MidiChannelRoot Root(MidoraProject project, int index) =>
        project.MidiChannelRoots.Single(r => r.Id == project.PureMidiTracks[index].MidiChannelRootId);
    private static MidiSegment Segment(MidoraProject project, int index) =>
        Assert.Single(project.PureMidiTracks[index].Segments);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TargetsIncludePartModeBeforeAssigningText(bool disk)
    {
        using var project = Read(Smf(Text + Xg + "00B8077000" + "075001FF2F00"), disk).Project;
        Assert.Equal(2, project.PureMidiTracks.Count);
        Assert.Equal(9, Root(project, 0).FixedZeroBasedChannel);
        Assert.Equal(8, Root(project, 1).FixedZeroBasedChannel);
        Assert.Equal([0L, 1L], Segment(project, 0).OpaqueEvents.EnumerateValues().Select(e => e.Order));
        Assert.Empty(Segment(project, 1).OpaqueEvents);
        Assert.Equal([112, 80], Segment(project, 1).ChannelEvents.EnumerateValues().Select(e => e.Data2));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    public void TextFollowsFirstAddressPerPortEvenAfterSwitchingBack(bool disk, byte format)
    {
        // Voice wins on Port 0. Port 1 never gets a voice; F7 and a corrupt
        // checksum are not Part Mode, but the later valid XG is.
        var body = "00B80770000750" + Text + Xg + "00FF210101" + Text
            + "00F70843104C08080700F7" + "00F00A41104212401015001AF7"
            + Port + Text + "00FF210101" + Xg + Xg + "01FF2F00";
        using var p = Read(format == 0 ? FileBytes(0, body) : Smf(body), disk).Project;
        Assert.Equal(3, p.PureMidiTracks.Count);
        Assert.Equal([8, 9, 9], Enumerable.Range(0, 3).Select(i => (int)Root(p, i).FixedZeroBasedChannel));
        Assert.Equal([0, 0, 1], Enumerable.Range(0, 3).Select(i => (int)Root(p, i).FixedZeroBasedPort));
        Assert.Equal([2L, 9L], Segment(p, 0).OpaqueEvents.EnumerateValues().Select(e => e.Order));
        Assert.Equal([3L], Segment(p, 1).OpaqueEvents.EnumerateValues().Select(e => e.Order));
        Assert.Equal([5L, 6L, 7L, 11L, 12L], Segment(p, 2).OpaqueEvents.EnumerateValues().Select(e => e.Order));
        Assert.Equal([112, 80], Segment(p, 0).ChannelEvents.EnumerateValues().Select(e => e.Data2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StructureOnlyTracksUseTheLowestActualChannelAndNeverAnotherPort(bool disk)
    {
        using var p = Read(Smf("00FF2F00", Text + "00FF210101" + Xg + "01FF2F00",
            "00B7075000B3074101FF2F00", "00FF21010201FF2F00"), disk).Project;
        Assert.Equal(6, p.PureMidiTracks.Count);
        Assert.Empty(p.PureMidiTracks[0].Segments);
        Assert.Equal([3, 3, 9, 7, 3, 0], Enumerable.Range(0, 6).Select(i => (int)Root(p, i).FixedZeroBasedChannel));
        Assert.Equal(Root(p, 0).Id, Root(p, 4).Id);
        Assert.Single(Segment(p, 1).OpaqueEvents);
        Assert.Equal(2, Root(p, 5).FixedZeroBasedPort);
        Assert.Equal(1, Segment(p, 5).LengthTicks);
    }

    private static string Member(string name, int root, int member, byte channel) =>
        Name(name) + Port + Mark(root, member, channel) + $"00{0xb0 + channel:X2}0760" + "60FF2F00";

    [Theory]
    [InlineData(false, "ABC")]
    [InlineData(true, "ABC")]
    [InlineData(true, "BAC")]
    [InlineData(false, "BAC")]
    [InlineData(true, "CAB")]
    [InlineData(false, "CAB")]
    [InlineData(false, "ACB")]
    [InlineData(true, "ACB")]
    public void RestoreOnlyContiguousAutoGroups(bool disk, string order)
    {
        var tracks = new[] { Member("A", 1, 11, 0), Member("B", 1, 12, 0), Member("C", 2, 13, 1) };
        var result = Read(Smf(order.Select(c => tracks[c - 'A']).ToArray()), disk);
        using var p = result.Project;
        bool split = order == "ACB";
        Assert.Equal(order, string.Concat(p.PureMidiTracksInArrangementOrder().Select(t => t.Name)));
        Assert.Equal(2, p.MidiChannelRoots.Count);
        Assert.Equal(Root(p, order.IndexOf('B')).Id, Root(p, order.IndexOf('A')).Id);
        Assert.Equal(MidiChannelRootRoutingMode.Auto, Root(p, order.IndexOf('C')).RoutingMode);
        Assert.Equal(split ? MidiChannelRootRoutingMode.Fixed : MidiChannelRootRoutingMode.Auto,
            Root(p, order.IndexOf('A')).RoutingMode);
        Assert.Equal(split ? 1 : 0, result.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning));
        Assert.Equal(split ? 2 : 0, p.PureMidiTracks.Sum(t => t.Segments.Single().OpaqueEvents.Count));
    }

    [Theory]
    [InlineData(false, Gs + Xg + Fx, 0)]
    [InlineData(true, Gs + Xg + Fx, 0)]
    [InlineData(false, Gs + Xg + Fx + Drum + Xg, 2)]
    [InlineData(true, Gs + Xg + Fx + Drum + Xg, 2)]
    public void OnlyOneProvenPairIsConsumed(bool disk, string events, int modes)
    {
        using var p = Read(Smf(Name("Mode") + Port + Mark(1, 11, 9) + events + "01FF2F00"), disk).Project;
        Assert.Equal(modes, Segment(p, 0).OpaqueEvents.Count);
        Assert.Equal(2, Segment(p, 0).ChannelEvents.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FilePrefixRecognitionNeverSearchesOrStripsByValue(bool disk)
    {
        var marker = Mark(1, 11, 9);
        var name = Name("N");
        var prefix = name + Port + marker;
        foreach (var (body, expected) in new (string, int)[] {
            (prefix + Gs, 1), (prefix + Xg, 1), (prefix + Xg + Gs, 2),
            (prefix + Gs + Text + Xg, 3), (prefix + Gs + "01" + Xg[2..], 2),
            (prefix + Fx + Gs + Xg, 2), (prefix + Gs + Xg + Gs + Xg, 2),
            (name + Port + Gs + Xg, 2), (Port + name + marker + Gs + Xg, 2),
            (name + marker + Gs + Xg, 2), (Port + marker + Gs + Xg, 2),
            (name + Port + Mark(1, 11, 9, version: 1) + Gs + Xg, 2),
            (name + Port + Mark(1, 11, 9, version: 7) + Gs + Xg, 3),
            (name + Port + Mark(1, 11, 9, mode: 1) + Gs + Xg, 2),
            (name + Port + Mark(1, 11, 8) + Gs + Xg, 3),
            (prefix + Gs + Xg + Other, 4), (prefix + Gs + Xg + "00FF0100", 1),
            (name + Port + "01" + marker[2..] + Gs + Xg, 3),
            (prefix + Gs + Xg + "00B97800", 0)
        })
        {
            using var p = Read(Smf(body + "01FF2F00"), disk).Project;
            int count = p.PureMidiTracks.Sum(t => t.Segments.Single().OpaqueEvents.Count);
            Assert.True(expected == count, $"{body}: expected {expected}, actual {count}");
        }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 10)]
    [InlineData(true, 10)]
    public void TailFollowsRetainedPointsNotPairedEnds(bool disk, int end)
    {
        var bytes = Smf(Name("Tail") + (end > 0 ? "00913C640A813C33" : "") + "00B00B49000B4A00FF2F00");
        var result = Read(bytes, disk);
        using var p = result.Project;
        if (end > 0)
        {
            Assert.Equal(end, Segment(p, 0).LengthTicks);
            var n = Assert.Single(Segment(p, 0).Notes);
            Assert.Equal(end, n.LengthTicks);
            Assert.Equal(51, n.NoteOffVelocity);
        }
        var data = Segment(p, end > 0 ? 1 : 0);
        output.WriteLine($"disk={disk}; EOT={end}; channel end={data.LengthTicks}");
        Assert.Equal(end + 1, data.LengthTicks);
        Assert.Equal([73, 74], data.ChannelEvents.EnumerateValues().Select(e => e.Data2));
        var info = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Info, info.Severity);
        Assert.Equal(end, info.Tick);
        Assert.Equal(1, info.SourceTrackIndex);
        Assert.Equal(bytes.Length - 11, info.SourceByteOffset);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InterleavedAutoGroupsAndSplitInterloperKeepActualOrder(bool disk)
    {
        var file = Smf(Member("A", 1, 11, 0), Member("B", 2, 12, 1), Name("Multiple") +
            "00B3075100B2075001FF2F00", Member("C", 1, 13, 0), Member("D", 2, 14, 1), Member("E", 3, 15, 4));
        var result = Read(file, disk);
        using var p = result.Project;
        Assert.Equal([0, 1, 3, 2, 0, 1, 4], Enumerable.Range(0, 7).Select(i => (int)Root(p, i).FixedZeroBasedChannel));
        Assert.Equal(2, result.Diagnostics.Count(d => d.Code == "MIDORA-MIDI-IMPORT-NONCONTIGUOUS-AUTO"));
        Assert.Equal(MidiChannelRootRoutingMode.Auto, Root(p, 6).RoutingMode);
        Assert.All(p.MidiChannelRoots.Where(r => r != Root(p, 6)),
            r => Assert.Equal(MidiChannelRootRoutingMode.Fixed, r.RoutingMode));
        Assert.Equal(4, p.PureMidiTracks.Sum(t => t.Segments.Single().OpaqueEvents.Count));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MarkerIsNotAuthorityOverIdentityRouteOrUnknownContent(bool disk)
    {
        foreach (var second in new[] {
            Mark(1, 11, 0), Mark(1, 12, 0, label: "Not Group"), Mark(1, 12, 0, version: 1),
            Mark(1, 12, 1), Mark(3, 12, 0), Mark(1, 12, 0) + Mark(1, 13, 0),
            Mark(1, 12, 0, label: "  "), Mark(1, 12, 0, version: 99)
        })
        {
            using var p = Read(Smf(Member("A", 1, 11, 0), Name("B") + Port + second +
                "00B0076401FF2F00", Member("C", 2, 14, 2)), disk).Project;
            Assert.Equal(2, p.MidiChannelRoots.Count);
            Assert.Equal(MidiChannelRootRoutingMode.Fixed, Root(p, 0).RoutingMode);
            Assert.Equal(MidiChannelRootRoutingMode.Auto, Root(p, 2).RoutingMode);
            Assert.Single(Segment(p, 0).OpaqueEvents);
            Assert.NotEmpty(Segment(p, 1).OpaqueEvents);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RoutedLegacyAndAddressedEmptyMembersStillRestoreWithoutMissingMembers(bool disk)
    {
        var file = Smf(Name("A") + Port + Mark(1, 13, 9, version: 1) + Drum + "01FF2F00",
            Name("B") + Port + Mark(2, 14, 1) + "00FF2F00", Member("C", 2, 15, 1));
        using var p = Read(file, disk).Project;
        Assert.Equal(2, p.MidiChannelRoots.Count);
        Assert.All(p.MidiChannelRoots, r => Assert.Equal(MidiChannelRootRoutingMode.Auto, r.RoutingMode));
        Assert.Equal(3, p.PureMidiTracks.Count);
        Assert.Single(Segment(p, 0).OpaqueEvents);
        Assert.Empty(p.PureMidiTracks[1].Segments);
        Assert.Equal(Root(p, 1).Id, Root(p, 2).Id);
    }
}
