using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;

namespace Midora.Application.Tests;

public sealed partial class DirectBulkEditTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DenseLandingPreservesHolesTiedResidentsAndSurvivingSelection(bool compact)
    {
        const int count = 5_219;
        using var f = new Fixture();
        var initial = new List<MidoraId>();
        var survivors = new List<MidoraId>();
        var anchors = new List<MidoraId>();
        for (int i = 0; i < count; i++)
        {
            // Same occupants, holes and winner order with/without the
            // bounded tick/key bitmap. Include both extreme key bits.
            int slot = i * 29 % count;
            long t = 4 * (compact ? slot / 8 : slot);
            int key = (slot & 7) == 7 ? 127 : (slot & 7) * 18;
            var move = f.Add(false, t, 30, key);
            initial.Add(move);
            anchors.Add(f.Add(false, t + 3, 0, key));
            if (i % 19 == 0)
            {
                f.Add(false, t + 1, 0, key);
                f.Add(false, t + 1, 0, key);
            }
            // A second attack was appended later but sounds first (1 < 30).
            // Q-ORD17: it wins only at an unoccupied destination.
            if (i % 17 == 0)
            {
                move = f.Add(false, t, 1, key);
                initial.Add(move);
            }
            if (i % 19 != 0) survivors.Add(move);
        }
        initial.Reverse();
        var segment = f.Current.Id;
        DirectMidiNoteValue[] Values() => f.Current.Notes.CreateQuerySnapshot()
            .QueryValues(0, 200_000).OrderBy(v => v.Id).ToArray();
        var original = Values();
        var first = WithTimelineObjectSelection(MoveDirectMidiNotes(segment, initial, 1, 0),
            new(ProjectTimelineOwnerKind.DirectMidiSegment, segment), initial);
        f.Document.Execute(first);
        Assert.Equal(survivors, first.ResultSelectionIds);
        var after = Values();
        var latest = after.ToDictionary(n => n.Id);
        var expected = survivors.ToHashSet();
        var chosen = initial.ToHashSet();
        foreach (var note in original)
        {
            if (chosen.Contains(note.Id) && !expected.Contains(note.Id))
                Assert.False(latest.ContainsKey(note.Id));
            else
            {
                var final = latest[note.Id];
                Assert.Equal(note.StartTick + (expected.Contains(note.Id) ? 1 : 0), final.StartTick);
                Assert.Equal(note, final with { StartTick = note.StartTick,
                    NoteOnOrder = note.NoteOnOrder, NoteOffOrder = note.NoteOffOrder });
            }
        }
        var releases = after.Where(n => expected.Contains(n.Id)).GroupBy(n => n.StartTick + n.LengthTicks)
            .ToDictionary(g => g.Key, g => g.Count());
        foreach (var anchor in anchors)
            Assert.Equal(releases.GetValueOrDefault(latest[anchor].StartTick), latest[anchor].NoteOnOrder);

        var second = WithTimelineObjectSelection(MoveDirectMidiNotes(segment, survivors, 2, 0),
            new(ProjectTimelineOwnerKind.DirectMidiSegment, segment), survivors);
        f.Document.Execute(second);
        Assert.Empty(second.ResultSelectionIds);
        var secondValues = Values();
        Assert.Equal(after.Where(n => !expected.Contains(n.Id)), secondValues);
        f.Document.Undo();
        Assert.Equal(after, Values());
        f.Document.Undo();
        Assert.Equal(original, Values());
        f.Document.Redo();
        Assert.Equal(after, Values());
        f.Document.Redo();
        Assert.Equal(secondValues, Values());
    }
}
