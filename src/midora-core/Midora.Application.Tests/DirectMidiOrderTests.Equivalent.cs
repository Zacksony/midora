using Midora.Domain;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectionProbeCannotContributeASecondWarningOrRetainProvisionalPages(bool paged)
    {
        using var scope = BulkEditPreparationContext.Enter(resources: new BoundedEditResources(
            new PagedEditResourceBudget(maximumResidentBytes: 0)));
        using var song = new Song();
        var program = song.Event(384, Kind.ProgramChange, 12, 1);
        song.Note(768, 61, 1);
        song.Note(766, 62, 0, 2, 2);
        Pad(song, paged);
        var segment = song.Segment.Id;
        MidoraId[] selected = [program];
        ITimelineSelectionResultEditCommand Edit() => WithTimelineObjectSelection(
            AdjustDirectMidiEventPointValues(segment, selected, 384, 0, false),
            new(ProjectTimelineOwnerKind.DirectMidiSegment, segment), selected);
        List<string?> notifications = [];
        song.Document.ContentChanged += (_, args) => notifications.Add(args.MidiPlacementWarning);
        using (var cancelled = song.Document.PrepareEdit(Edit()))
        {
            Assert.True(scope.Resources.SpillBytes > 0);
            Assert.Empty(notifications);
        }
        Assert.Equal((0L, 0L, 0L), (scope.Resources.WorkingBytes, scope.Resources.ResidentBytes, scope.Resources.SpillBytes));
        Assert.Empty(song.Document.History);
        Assert.Empty(notifications);
        var command = Edit();
        using var staged = song.Document.PrepareEdit(command);
        Assert.Empty(notifications);
        song.Document.ExecutePrepared(staged);
        Assert.Equal(["on61", "off62", "pc12"], Sequence(song.Segment));
        Assert.Equal([program], command.ResultSelectionIds);
        var warning = Assert.Single(notifications);
        Assert.Equal(1, warning!.Split("tick 768", StringSplitOptions.None).Length - 1);
        Assert.Contains("1 position", warning);
        song.Document.Undo();
        Assert.Equal([warning, null], notifications);
        song.Document.Redo();
        Assert.Equal([warning, null, warning], notifications);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 8)]
    [InlineData(true, 7)]
    [InlineData(true, 9)]
    public void SelectionProbeRewindsOnlyTheDiscardedPlanAndKeepsPublishedPages(bool paged, int earlier)
    {
        using var song = new Song();
        var program = song.Event(384, Kind.ProgramChange, 12, 1);
        song.Note(768, 61, 1);
        song.Note(766, 62, 0, 2, 2);
        Pad(song, paged);
        var segment = song.Segment.Id;
        using var scope = BulkEditPreparationContext.Enter(project: song.Project,
            resources: new BoundedEditResources(new PagedEditResourceBudget(maximumResidentBytes: 0)));
        for (int i = 0; i < earlier; i++) scope.PlacementWarnings.Add(segment, i + 10);
        var command = WithTimelineObjectSelection(AdjustDirectMidiEventPointValues(segment, [program], 384, 0, false),
            new(ProjectTimelineOwnerKind.DirectMidiSegment, segment), [program]);

        var plan = command.Prepare(song.Project);
        using (plan as IDisposable)
        {
            Assert.Equal(earlier + 1, scope.PlacementWarnings.Count);
            Assert.Contains("tick 10", scope.PlacementWarnings.Message);
            Assert.Equal(earlier < 8, scope.PlacementWarnings.Message!.Contains("tick 768", StringComparison.Ordinal));
            Assert.Empty(command.ResultSelectionIds);
            plan.Apply(song.Project);
        }
        Assert.Equal([program], command.ResultSelectionIds);
        Assert.Equal(["on61", "off62", "pc12"], Sequence(song.Segment));
    }

    // Put the same owner on opposite sides of the bounded-preparation
    // threshold. IDs of old objects are identical, new IDs differ only
    // by the padding. Compare both endpoints, not just visible onsets.
    [Theory]
    [InlineData("move")]
    [InlineData("copy")]
    [InlineData("left")]
    [InlineData("right")]
    [InlineData("value")]
    [InlineData("scale")]
    [InlineData("flip")]
    [InlineData("pc-move")]
    [InlineData("pc-copy")]
    [InlineData("pc-value")]
    [InlineData("pc-scale")]
    [InlineData("pc-flip")]
    public void CompetitionAndPlacementDoNotDependOnIrrelevantContentOrSelectionOrder(string operation)
    {
        int successes = 0;
        for (int seed = 0; seed < 8; ++seed)
        {
            var expected = Edit(seed, false);
            Assert.Equal(expected, Edit(seed, true));
            if (expected[0] == "committed") successes++;
        }

        Assert.True(successes > 0);

        string[] Edit(int seed, bool paged)
        {
            using var song = new Song();
            var random = new Random(571 + seed);
            var seg = song.Segment.Id;
            List<MidoraId> notes = [], programs = [];
            long Order() => random.Next(4) switch { 0 => long.MaxValue, 1 => 0, _ => random.Next(12) };
            for (int i = 0; i < 18; ++i)
            {
                long tick = 384 + 6 * random.Next(7);
                int key = 58 + (i % 6);
                notes.Add(song.Note(tick, key, Order(), 6L * random.Next(1, 6), Order(), i + 50));
                programs.Add(song.Event(tick, Kind.ProgramChange, i + 16, Order()));
                // Existing residents include a note at the landing point
                // and an independent control that must not be discarded.
                song.Note(480 + i % 7 * 6, key, Order(), 12, Order(), i + 85);
                song.Event(480 + i % 7 * 6, Kind.ControlChange, 1, Order(), i);
            }
            long firstNew = song.Project.NextStableId;
            if (paged)
            {
                Pad(song, true);
                notes.Reverse();
                programs.Reverse();
            }
            var before = Read();
            var revision = song.Document.PublicationRevision;
            var nextId = song.Project.NextStableId;
            List<string?> notifications = [];
            song.Document.ContentChanged += (_, args) => notifications.Add(args.MidiPlacementWarning);
            var command = operation switch
            {
                "move" => MoveDirectMidiNotes(seg, notes, 96, 0),
                "copy" => DuplicateDirectMidiNotes(seg, notes, 96, 0),
                "left" => AdjustDirectMidiNoteEdges(seg, notes, -6, 0),
                "right" => AdjustDirectMidiNoteEdges(seg, notes, 0, 96),
                "value" => SetDirectMidiNoteValues(seg, notes, startTick: 480),
                "scale" => ScaleDirectMidiNotes(seg, notes, 0.0625),
                "flip" => FlipDirectMidiNotesHorizontal(seg, notes),
                "pc-move" => AdjustDirectMidiEventPointValues(seg, programs, 96, 0, false),
                "pc-copy" => AdjustDirectMidiEventPointValues(seg, programs, 96, 0, true),
                "pc-value" => SetDirectMidiEventValues(seg, programs, tick: 480),
                "pc-scale" => ScaleDirectMidiEventPoints(seg, programs, 0.0625),
                "pc-flip" => FlipDirectMidiEventPointsHorizontal(seg, programs),
                _ => throw new ArgumentOutOfRangeException(nameof(operation))
            };
            var targetIds = operation.StartsWith("pc-", StringComparison.Ordinal) ? programs : notes;
            var publishSelection = (seed & 2) != 0 && operation is not ("copy" or "pc-copy");
            if (publishSelection)
                command = WithTimelineObjectSelection(command, new(ProjectTimelineOwnerKind.DirectMidiSegment, seg), targetIds);
            try
            {
                if ((seed & 1) == 0) song.Execute(command);
                else
                {
                    using var staged = song.Document.PrepareEdit(command);
                    Assert.Equal(revision, song.Document.PublicationRevision);
                    Assert.Equal(before, Read());
                    song.Document.ExecutePrepared(staged);
                }
            }
            catch (InvalidOperationException refusal) when (
                refusal.Message.Contains("the MIDI sequence has no safe slot before the note", StringComparison.Ordinal) ||
                refusal.Message.Contains("preserving MIDI source order would miss the required note boundary", StringComparison.Ordinal))
            {
                Assert.Empty(notifications);
                Assert.Empty(song.Document.History);
                Assert.Equal(nextId, song.Project.NextStableId);
                Assert.Equal(revision, song.Document.PublicationRevision);
                Assert.Equal(before, Read());
                return ["rejected", refusal.Message];
            }
            var warning = Assert.Single(notifications);
            if (publishSelection)
            {
                var survivors = song.Segment.Notes.Select(n => n.Id)
                    .Concat(song.Segment.ChannelEvents.Select(p => p.Id))
                    .Where(targetIds.Contains).OrderBy(id => id.Value);
                var selection = Assert.IsAssignableFrom<ITimelineSelectionResultEditCommand>(command);
                Assert.Equal(survivors, selection.ResultSelectionIds.OrderBy(id => id.Value));
            }
            var after = Read();
            Assert.NotEqual(before, after);
            song.Document.Undo();
            Assert.Equal(before, Read());
            song.Document.Redo();
            Assert.Equal(after, Read());
            return ["committed", warning ?? "", .. after];

            long Identity(MidoraId id) => paged && id.Value >= firstNew ? id.Value - 4097 : id.Value;
            string[] Read() => song.Segment.Notes.Select(n =>
                    $"N{Identity(n.Id)} {n.StartTick} {n.Key} {n.LengthTicks} {n.NoteOnVelocity} {n.NoteOffVelocity} {n.NoteOnOrder} {n.NoteOffOrder}")
                .Concat(song.Segment.ChannelEvents.Where(e => e.Tick != 1200).Select(e =>
                    $"P{Identity(e.Id)} {e.Tick} {e.Kind} {e.Data1} {e.Data2} {e.Order}"))
                .Order(StringComparer.Ordinal).ToArray();
        }
    }
}
