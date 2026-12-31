using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed partial class ChannelStateRecoveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VeryLateRootActivationDoesNotCrossIntoLogicalCleanupOrders(bool paged)
    {
        using Fixture f = new();
        long tick = long.MaxValue / 2 - long.MinValue / 4 - 3;
        f.A.ProjectStartTick = f.B.ProjectStartTick = tick;
        f.Project.GlobalResetDefaults.BankMsb = 5;
        f.Project.GlobalResetDefaults.BankLsb = 7;
        f.Project.GlobalResetDefaults.Program = 12;
        f.Write(f.A, 10, DirectMidiChannelEventKind.ProgramChange, 14);
        if (paged) f.Page();
        var activation = f.Range(tick, tick + 100).QueryEventPages(tick, tick + 1, false)
            .SelectMany(p => p.Items).ToArray();
        Assert.Equal(["0:5", "32:7", "P12"], Tones(activation));
        Assert.DoesNotContain(activation, e => e.IsAllocationCleanup);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(32, false)]
    [InlineData(0, true)]
    [InlineData(32, true)]
    public void RootBankDefaultsRespectEitherSpellingAndNeverReorderRawDuplicates(int cc, bool paged)
    {
        using Fixture f = new();
        f.Project.GlobalResetDefaults.Controllers[cc] = 9;
        f.Cc(f.A, 4, cc, 7);
        f.Cc(f.A, 4, cc, 4);
        if (paged) f.Page();
        var result = f.Range(0);
        var sent = result.QueryEventPages(0, result.EndTick, false)
            .SelectMany(p => p.Items).Where(e => IsControl(e, cc)).ToArray();
        Assert.Equal([9, 7, 4, 9], sent.Select(e => (int)e.Message.Byte2));
        Assert.Equal([0L, 4, 4, result.EndTick], sent.Select(e => e.Tick));
        Assert.Equal(2, sent.Count(e => e.Role == CanonicalEventRole.DirectMidi));
    }

    private static string[] Tones(IEnumerable<CanonicalMidiEvent> items) => items
        .Where(e => e.Message.MessageType == MidiMessageType.ProgramChange || IsControl(e, 0) || IsControl(e, 32))
        .Select(e => e.Message.MessageType == MidiMessageType.ProgramChange ? $"P{e.Message.Byte1}"
            : $"{e.Message.Byte1}:{e.Message.Byte2}").ToArray();

    [Fact]
    public void SuffixRepairMustKeepTheAdoptedBankUntilTheNextPcReallyConverges()
    {
        const int count = 68_000, cut = 20_000, secondPc = 34_000;
        using Fixture f = new(firstEnd: count + 2);
        using (f.A.ChannelEvents.BeginBatchChangeAll())
        {
            f.Cc(f.A, 0, 0, 5);
            f.Cc(f.A, 1, 32, 7);
            f.Write(f.A, 2, DirectMidiChannelEventKind.ProgramChange, 12);
            f.Cc(f.A, 3, 32, 9);
            for (int i = 4; i < count; i++)
                if (i == secondPc) f.Write(f.A, i, DirectMidiChannelEventKind.ProgramChange, 12);
                else f.Cc(f.A, i, 11, i % 128);
        }
        f.Page();
        var frozen = f.Range(0, count);
        // The last CC32, current program number and all other held values
        // match at checkpoints 1 and 2. The bank used by the PC does not.
        f.A.ChannelEvents[1].Data2 = 6;
        var edited = f.Range(cut, count);
        var stats = f.Compiler.ChannelHistory;
        Assert.Equal(1, stats.Repairs);
        Assert.Equal(1, stats.Convergences);
        Assert.Equal(3 * 16_384, stats.BuiltRecords);
        Assert.Equal(1, stats.ReusedCheckpoints);
        Assert.Equal(["0:5", "32:6", "P12", "32:9"], At(edited, cut));
        Assert.Equal(["0:5", "32:9", "P12"], At(edited, secondPc + 1));
        f.Compiler.ClearCache();
        Assert.Equal(["0:5", "32:7", "P12", "32:9"], At(frozen, cut));
        Assert.Equal(At(f.Range(cut, count), cut), At(edited, cut));

        static string[] At(CanonicalCompiledResult result, long tick) => Tones(
            result.QueryEventPages(tick, tick + 1, true).SelectMany(p => p.Items));
    }

    [Theory]
    [InlineData(true, false, 14)]
    [InlineData(false, true, 12)]
    [InlineData(true, true, 12)]
    [InlineData(false, false, 14)]
    public void SharedBankAndRepeatedPcUseTheirExecutionTimeSnapshots(bool auto, bool paged, int second)
    {
        using Fixture f = new(auto);
        f.Cc(f.A, 0, 0, 5);
        var adopted = f.Cc(f.A, 0, 32, 7);
        f.Write(f.B, 0, DirectMidiChannelEventKind.ProgramChange, 12);
        var pending = f.Cc(f.A, 12, 32, 9);
        f.Write(f.B, 36, DirectMidiChannelEventKind.ProgramChange, second);
        if (paged) f.Page();
        var full = f.Range(0);
        foreach (long cut in new long[] { 0, 11, 12, 13, 22, 36, 37 })
        {
            var rows = f.At(cut);
            var restored = rows.Where(e => e.Role == CanonicalEventRole.RangeRestore);
            Assert.Equal(cut switch
            {
                0 => Array.Empty<string>(),
                <= 12 => ["0:5", "32:7", "P12"],
                37 => ["0:5", "32:9", $"P{second}"],
                _ => ["0:5", "32:7", "P12", "32:9"]
            }, Tones(restored));
            var direct = rows.Where(e => e.Role == CanonicalEventRole.DirectMidi);
            Assert.Equal(cut switch
            {
                0 => new[] { "0:5", "32:7", "P12" },
                12 => ["32:9"],
                36 => [$"P{second}"],
                _ => []
            }, Tones(direct));
            if (cut is > 12 and <= 36)
            {
                Assert.Equal([adopted, pending], restored.Where(e => IsControl(e, 32)).Select(e => e.Source.DirectMidiObjectId));
                Assert.Equal(pending, Assert.Single(restored, e => e.IsPendingBankRestore).Source.DirectMidiObjectId);
            }
            else Assert.DoesNotContain(rows, e => e.IsPendingBankRestore);
            if (full.HasPagedPureMidiEvents)
            {
                var queried = full.QueryEventPages(cut, cut + 1, true).SelectMany(p => p.Items);
                Assert.Equal(Tones(rows), Tones(queried));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoreDoesNotAdoptTheLatestBankAtTheProjectBaselineOrInventAProgram(bool usesPc)
    {
        using Fixture f = new();
        f.Project.GlobalResetDefaults.Controllers[0] = 31;
        f.Project.GlobalResetDefaults.Program = 23;
        f.Cc(f.A, 2, 0, 7);
        f.Cc(f.A, 4, 0, 9);
        if (usesPc) f.Write(f.B, 30, DirectMidiChannelEventKind.ProgramChange, 12);
        Assert.Equal(usesPc ? ["0:31", "P23", "0:9"] : new[] { "0:9" }, Tones(f.At(6)));
        if (usesPc) Assert.Equal(["0:9", "P12"], Tones(f.At(31)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResetClosureTracksActualOnsetsWithoutCachingThemWithControllerHistory(bool paged)
    {
        using Fixture f = new();
        var defaults = f.Project.GlobalResetDefaults;
        defaults.Controllers[0] = 5;
        defaults.BankLsb = 7;
        defaults.Program = 12;
        f.Cc(f.A, 4, 32, 9);
        f.B.ContentOffsetTick = 15;
        if (paged) f.Page();
        DirectMidiNote Note(long tick) => new(f.Project)
        {
            StartTick = tick, LengthTicks = 2, Key = 60, NoteOnVelocity = 100,
            NoteOffVelocity = 40, NoteOnOrder = 1, NoteOffOrder = 2
        };
        f.B.Notes.Add(Note(5));   // before the source window
        f.B.Notes.Add(Note(215)); // exactly at its exclusive end
        Assert.Equal(["32:9"], Tones(f.At(6)));
        var used = Note(24);
        f.B.Notes.Add(used);
        Assert.Equal(["0:5", "32:7", "P12"], Tones(f.At(0)));
        var frozen = f.Range(6);
        Assert.Equal(["0:5", "32:7", "P12", "32:9"], Tones(f.At(6)));
        defaults.Controllers[0] = 8;
        defaults.Program = null;
        Assert.Equal(["0:8", "32:7", "P0", "32:9"], Tones(f.At(6)));
        Assert.True(f.B.Notes.Remove(used));
        Assert.Equal(["32:9"], Tones(f.At(6)));
        Assert.Equal(["0:5", "32:7", "P12", "32:9"],
            Tones(frozen.QueryEventPages(6, 7, false).SelectMany(p => p.Items)));
        f.Write(f.A, 21, DirectMidiChannelEventKind.NoteOn, 62, 0); // release only
        Assert.Equal(["32:9"], Tones(f.At(6)));
        f.Write(f.A, 24, DirectMidiChannelEventKind.NoteOn, 62, 77);
        Assert.Equal(["0:8", "32:7", "P0", "32:9"], Tones(f.At(6)));
    }
}
