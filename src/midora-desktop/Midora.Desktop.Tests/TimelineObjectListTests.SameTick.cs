using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

public sealed partial class TimelineObjectListTests
{
    [Theory]
    [InlineData(12, false)]
    [InlineData(152, true)]
    public async Task SameTickDirectListDistinguishesInterleavedAndRebuiltOnsets(long order, bool afterPc)
    {
        using MidoraProject project = new(192);
        MidiSegment segment = new(project) { LengthTicks = 3072 };
        DirectMidiNote note = new(project) { StartTick = 768, LengthTicks = 192, Key = 60,
            NoteOnVelocity = 100, NoteOnOrder = order, NoteOffOrder = order + 1 };
        segment.Notes.Add(note);
        var cc = new DirectMidiChannelEvent(project) { Tick = 768, Kind = DirectMidiChannelEventKind.ControlChange,
            Data1 = 1, Data2 = 127, Order = 8 };
        var bank = new DirectMidiChannelEvent(project) { Tick = 768, Kind = DirectMidiChannelEventKind.ControlChange,
            Data1 = 0, Order = 72 };
        var pc = new DirectMidiChannelEvent(project) { Tick = 768, Kind = DirectMidiChannelEventKind.ProgramChange,
            Data1 = 27, Order = 73 };
        segment.ChannelEvents.AddRange([pc, bank, cc]);
        using var source = TimelineObjectListSource.CreateMidi(project, segment);
        var first = await source.ReadRowsAsync(0, 4);
        MidoraId[] expected = afterPc ? [cc.Id, bank.Id, pc.Id, note.Id] : [cc.Id, note.Id, bank.Id, pc.Id];
        Assert.Equal(expected, first.Select(r => r.Id));
        Assert.Equal(expected[1..], (await source.ReadRowsAsync(1, 3)).Select(r => r.Id));
    }
}
