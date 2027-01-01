using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Midora.MidiExport;
using Midora.Persistence;

namespace Midora.Application.Tests;

public sealed partial class MidiImportFidelityTests
{
    private static string EmptyMember(string name, int group, int member, byte mode = 0) =>
        Name(name) + Mark(group, member, 0, version: 3, mode: mode, label: "同名") + "00FF2F00";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnassignedRequiresConsistentExactStructureAndUsesActualMemberOrder(bool disk)
    {
        string a = EmptyMember("A", 1, 11, 1);
        string b = EmptyMember("B", 1, 12, 1);
        string c = EmptyMember("C", 2, 13);
        using var p = Read(Smf(b, a, c), disk).Project;
        Assert.Equal(["B", "A", "C"], p.PureMidiTracks.Select(t => t.Name));
        Assert.Equal(2, p.MidiChannelRoots.Count);
        Assert.Same(Root(p, 0), Root(p, 1));
        Assert.NotSame(Root(p, 0), Root(p, 2));
        Assert.Equal(MidiChannelMode.Percussion, Root(p, 0).ChannelMode);
        Assert.All(p.MidiChannelRoots, r =>
        {
            Assert.Equal("同名", r.Name);
            Assert.Equal(MidiChannelRootRoutingMode.Auto, r.RoutingMode);
        });
        Assert.All(p.PureMidiTracks, t => Assert.Empty(t.Segments));
        using var selected = Read(Smf(b, c), disk).Project;
        Assert.Equal(2, selected.MidiChannelRoots.Count);

        var split = Read(Smf(a, c, b), disk);
        using var other = split.Project;
        Assert.Single(split.Diagnostics, d => d.Code.EndsWith("NONCONTIGUOUS-AUTO", StringComparison.Ordinal));
        Assert.Equal(MidiChannelRootRoutingMode.Auto, Root(other, 1).RoutingMode);
        Assert.Empty(other.PureMidiTracks[1].Segments);
        foreach (int i in new[] { 0, 2 })
        {
            Assert.Equal(MidiChannelRootRoutingMode.Fixed, Root(other, i).RoutingMode);
            Assert.Equal(0x7f, Assert.Single(Segment(other, i).OpaqueEvents.EnumerateValues()).MetaType);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UntrustedUnassignedNeverErasesOriginalMessagesOrRequiresGuessingARoute(bool disk)
    {
        var prefix = Name("First");
        var v3 = Mark(1, 11, 0, version: 3);
        foreach (var input in new[]
        {
            prefix + Port + v3, prefix + v3 + "00B20755", prefix + v3 + Text,
            prefix + v3 + Xg, prefix + v3 + v3, v3, v3 + prefix, prefix + "01" + v3[2..],
            prefix + Mark(1, 11, 0, version: 3, route: 1), prefix + Mark(1, 11, 0, version: 4),
            prefix + v3[..^16] + "02" + v3[^14..], prefix + v3[..^14] + "0600" + v3[^10..],
            prefix + Mark(1, 11, 0, version: 3, mode: 5)
        })
        {
            using var p = Read(Smf(input + "00FF2F00"), disk).Project;
            Assert.All(p.MidiChannelRoots, r => Assert.Equal(MidiChannelRootRoutingMode.Fixed, r.RoutingMode));
            Assert.Contains(Segment(p, 0).OpaqueEvents.EnumerateValues(), v => v.MetaType == 0x7f);
        }
        using var nonzero = Read(Smf(prefix + v3 + "04FF2F00"), disk).Project;
        Assert.Equal(4, Segment(nonzero, 0).LengthTicks);
        using var mixed = Read(Smf(prefix + v3 + "00FF2F00", Name("B") + Port + Mark(1, 12, 2)
            + "00B2075500FF2F00"), disk).Project;
        Assert.All(mixed.PureMidiTracks, t => Assert.Single(t.Segments.Single().OpaqueEvents));
        Assert.Equal(85, Segment(mixed, 1).ChannelEvents.EnumerateValues().Single().Data2);
    }
}
