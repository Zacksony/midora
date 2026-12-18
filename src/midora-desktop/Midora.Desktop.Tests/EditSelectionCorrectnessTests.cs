using Midora.Application;
using Midora.Compiler;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Xunit;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Desktop.Presentation.Interaction.WorkspaceTimelineSelectionKind;

namespace Midora.Desktop.Tests;

/// <summary>
/// Exercises ordinary desktop edits, not WithTimelineObjectSelection: the
/// latter requests a different result and would hide stale selection bugs.
/// </summary>
[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class EditSelectionCorrectnessTests(Xunit.Abstractions.ITestOutputHelper log)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParameterPointsKeepOnlyTheLastWriterAcrossUndoAndRedo(bool paged)
    {
        await using var t = await Scenario.CreateAsync(Kind.LogicalNote);
        var project = t.Project;
        var segment = project.Tracks.Single().Segments.Single();
        var parameter = new LogicalParameterDefinition(project)
            { Name = "Bend", Type = LogicalParameterType.Double, Minimum = 0, Maximum = 127 };
        project.EventInstruments.Single().LogicalParameters.Add(parameter);
        var lane = new LogicalParameterLane(project) { ParameterId = parameter.Id };
        segment.ParameterLanes.Add(lane);
        lane.Points.AddRange(new[] { 0, 6, 35 }.Select((tick, i) =>
            new CurvePoint(project, tick, 41 + i, CurveInterpolation.Step)));
        if (paged)
            lane.Points.AddRange(Enumerable.Range(0, 4096).Select(i =>
                new CurvePoint(project, 500 + i, 99, CurveInterpolation.Step)));
        var ids = lane.Points.Take(2).Select(p => p.Id).ToArray();
        var source = new WorkspaceTimelineSelectionSource(Kind.LogicalParameterPoint, segment.Id, lane.Id);
        t.Selection.ApplyRange(ids, WorkspaceSelectionRangeMode.Replace, source);
        t.Session.RefreshWorkspaceSelection(t.Workspace);
        var before = Read();
        Assert.True(t.Commit(SetLogicalParameterPoints(segment.Id, lane.Id, t.Selection.SharedIds, tick: 35)).Changed);
        Check();
        t.Session.Undo();
        Assert.Equal(before, Read());
        Assert.Equal(ids, t.Selection.SharedIds.Order());
        t.Session.Redo();
        Check();

        (MidoraId Id, long Tick, double Value, CurveInterpolation Mode)[] Read() =>
            t.Project.Tracks.Single().Segments.Single().ParameterLanes.Single().Points
                .Select(p => (p.Id, p.Tick, p.Value, p.Interpolation)).ToArray();

        void Check()
        {
            Assert.Equal(ids[1], Assert.Single(t.Selection.SharedIds));
            Assert.Equal(source, t.Selection.HomogeneousTimelineSource);
            Assert.Equal(before.Skip(3).Prepend((ids[1], 35L, 42d, CurveInterpolation.Step)), Read());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SubVoiceCcBatchKeepsLastWriterAndOtherTargets(bool paged)
    {
        await using var t = await Scenario.CreateAsync(Kind.TemplateNote);
        var project = t.Project;
        var instrument = project.EventInstruments.Single();
        var voice = instrument.SubVoices.Single();
        var target = MidiValueTarget.ControlChange(11);
        var points = new[] { 0, 6, 35 }.Select((tick, i) => TemplateEvent.ControlChange(project, tick, 11, 41 + i)).ToArray();
        voice.Events.AddRange(points);
        voice.Events.Add(TemplateEvent.ControlChange(project, 35, 7, 67));
        if (paged)
        {
            instrument.TemplateLengthTicks = 10000;
            voice.Events.AddRange(Enumerable.Range(0, 4096).Select(i => TemplateEvent.ControlChange(project, 500 + i, 11, 99)));
        }
        var ids = points.Take(2).Select(p => p.Id).ToArray();
        var source = new WorkspaceTimelineSelectionSource(Kind.SubVoiceEventPoint, instrument.Id, voice.Id, target);
        t.Selection.ApplyRange(ids, WorkspaceSelectionRangeMode.Replace, source);
        t.Session.RefreshWorkspaceSelection(t.Workspace);
        var before = Read();
        MidoraId occupied = points[2].Id;
        using var formula = BatchEditExpressionProgram.Compile(new Dictionary<BatchEditField, string?>
            { [BatchEditField.PointValue] = null, [BatchEditField.Tick] = "=35" });
        Assert.True(t.Commit(BatchEditSubVoiceEventPoints(instrument.Id, voice.Id, t.Selection.SharedIds, target, formula)).Changed);
        Check();
        t.Session.Undo();
        Assert.Equal(before, Read());
        Assert.Equal(ids, t.Selection.SharedIds.Order());
        t.Session.Redo();
        Check();

        (MidoraId Id, long Tick, TemplateEventKind Kind, int Number, int Value)[] Read() =>
            t.Project.EventInstruments.Single().SubVoices.Single().Events
                .Select(e => (e.Id, e.Tick, e.Kind, e.Number, e.Value)).ToArray();

        void Check()
        {
            Assert.Equal(ids[1], Assert.Single(t.Selection.SharedIds));
            Assert.Equal(source, t.Selection.HomogeneousTimelineSource);
            Assert.Equal(before.Where(e => e.Id != ids[0] && e.Id != occupied)
                .Select(e => e.Id == ids[1] ? (e.Id, 35L, e.Kind, e.Number, e.Value) : e), Read());
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(4097)]
    public async Task OncePublicationStartsLateCancellationCannotInterruptCommit(int total)
    {
        await using var t = await Scenario.CreateAsync(Kind.DirectMidiNote, total);
        var before = t.Read();
        var original = new[] { before[0].Id, before[2].Id };
        t.Select(original);
        using var cancel = new CancellationTokenSource();
        using var plan = t.Session.PrepareProjectEdit(t.Move(48, 1), t.Workspace, cancel.Token);
        // A ready plan may be discarded by its caller. If the caller elects
        // to publish it, neither side of publication may still observe this token.
        cancel.Cancel();
        Assert.True(t.Session.ExecutePreparedPreservingWorkspaceSelection(plan, t.Workspace).Changed);
        var after = before.Skip(1).Select(n => n.Id == original[1] ? n with { Tick = 52, Key = 63 } : n).ToArray();
        t.AssertState(after, [original[1]]);
        t.Session.Undo();
        t.AssertState(before, original);
        t.Session.Redo();
        t.AssertState(after, [original[1]]);
    }

    [Fact]
    public async Task LargeSelectionKeepsSurvivorsOnBothSidesOfDenseCollisions()
    {
        await using var t = await Scenario.CreateAsync(Kind.DirectMidiNote, 8198);
        var before = t.Read();
        // 384 rows, 16 keys per row. At +256 rows the first 128 land on
        // other movers, the middle 128 hit residents, the last 128 are free.
        var incoming = before[6..6150];
        var original = incoming.Select(n => n.Id).ToArray();
        t.Select(original);
        var kept = incoming[..2048].Concat(incoming[4096..]).Select(n => n with { Tick = n.Tick + 256 }).ToArray();
        var expected = before.Take(6).Concat(kept).Concat(before.Skip(6150)).ToArray();
        Assert.True(t.Commit(t.Move(256, 0)).Changed);
        t.AssertState(expected, kept.Select(n => n.Id));
        t.Session.Undo();
        t.AssertState(before, original);
        t.Session.Redo();
        t.AssertState(expected, kept.Select(n => n.Id));
    }

    [Fact]
    public async Task ReentrantEditInAnotherProjectCannotRemoveSameNumericIdsFromOuterSelection()
    {
        await using var outer = await Scenario.CreateAsync(Kind.DirectMidiNote);
        await using var inner = await Scenario.CreateAsync(Kind.DirectMidiNote);
        var notes = outer.Read();
        var original = notes.Take(4).Select(n => n.Id).ToArray();
        Assert.Equal(original, inner.Read().Take(4).Select(n => n.Id));
        outer.Select(original);
        inner.Select(original);
        var saved = outer.Selection.SharedIds;
        var revision = outer.Selection.Revision;
        var nested = new NestedEdit(outer.Move(100, 0), () =>
        {
            inner.Session.Execute(inner.Move(48, 1));
            inner.Session.Undo();
            inner.Session.Redo();
        });
        Assert.True(outer.Commit(nested).Changed);
        Assert.Same(saved, outer.Selection.SharedIds);
        Assert.Equal(revision, outer.Selection.Revision);
        outer.AssertState(notes.Select(n => saved.Contains(n.Id) ? n with { Tick = n.Tick + 100 } : n).ToArray(), original);
        Assert.Equal(4, inner.Read().Length);
    }

    private sealed class NestedEdit(IProjectEditCommand outer, Action nested) : IProjectEditCommand
    {
        public string Name => "Nested document edit";
        public IPreparedProjectEdit Prepare(MidoraProject project)
        {
            nested();
            return outer.Prepare(project);
        }
    }

    [Theory]
    [InlineData(6, false)]
    [InlineData(4097, false)]
    [InlineData(6, true)]
    [InlineData(4097, true)]
    public async Task MixedSelectionPreservesUneditedObjectsAndUnrelatedDuplicates(int total, bool typed)
    {
        await using var t = await Scenario.CreateAsync(Kind.DirectMidiNote, total);
        var sid = t.Midi.Id;
        const DirectMidiChannelEventKind cc = DirectMidiChannelEventKind.ControlChange;
        t.Session.Execute(CreateDirectMidiChannelEvent(sid, 0, cc, 11, 41));
        var eventId = t.Midi.ChannelEvents.Single().Id;
        // Imported unselected duplicates both inside and outside the target set.
        foreach (long tick in new long[] { 48, 77, 77 })
            t.Midi.Notes.Add(new DirectMidiNote(t.Project)
            {
                StartTick = tick, Key = 61, LengthTicks = 1, NoteOnVelocity = 50, NoteOffVelocity = 13,
                NoteOnOrder = 100000 + 2 * t.Midi.Notes.Count, NoteOffOrder = 100001 + 2 * t.Midi.Notes.Count
            });
        var owner = new TimelineObjectOwner(ProjectTimelineOwnerKind.DirectMidiSegment, sid);
        var before = t.Read();
        var noteIds = before.Take(4).Select(n => n.Id).ToArray();
        t.Select([..noteIds, eventId]);
        var original = t.Selection.SharedIds;
        var keep = CompressedMidoraIdSet.Create([eventId]);
        var move = MoveDirectMidiNotes(sid, noteIds, 48, 1);
        if (typed)
        {
            var adapted = WithTimelineObjectSelection(move, owner, noteIds);
            using var plan = t.Session.PrepareProjectEdit(adapted, t.Workspace, retainedSelectionIds: keep);
            t.Session.ExecutePreparedPreservingWorkspaceSelection(plan, t.Workspace, adapted);
        }
        else t.Commit(move);
        Check();
        t.Session.Undo();
        Assert.Equal(before, t.Read());
        Assert.True(original.SetEquals(t.Selection.SharedIds));
        t.Session.Redo();
        Check();

        void Check()
        {
            var after = t.Read();
            Assert.Equal(before[4..], after[2..]);
            Assert.Equal(new[] { before[2] with { Tick = 52, Key = 63 },
                before[3] with { Tick = 54, Key = 1 } }, after[..2]);
            var mixed = TimelineObjectSelection.Capture(t.Project, owner, t.Selection.SharedIds);
            Assert.True(mixed.IsMixed);
            Assert.Equal(noteIds[2..], mixed.Notes.Order());
            Assert.Equal(eventId, Assert.Single(mixed.Events));
            Assert.Equal(41, t.Midi.ChannelEvents.Single().Data2);
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(4097)]
    public async Task CommitFailureRollsBackMusicAndSelection(int total)
    {
        await using var t = await Scenario.CreateAsync(Kind.DirectMidiNote, total);
        var before = t.Read();
        var ids = before.Take(4).Select(n => n.Id).ToArray();
        t.Select(ids);
        var document = t.Session.Document!;
        var revision = document.PublicationRevision;
        var original = t.Selection.SharedIds;
        var failure = new ThrowBeforePublication();
        using var plan = document.PrepareEdit(t.Move(48, 1), default, null, failure);
        Assert.Throws<SimulatedFailure>(() => document.ExecutePrepared(plan, failure));
        Assert.Equal(revision, document.PublicationRevision);
        Assert.Same(original, t.Selection.SharedIds);
        t.AssertState(before, ids);
        Assert.True(t.Commit(t.Move(48, 1)).Changed);
        Assert.Equal(ids[2..], t.Selection.SharedIds.Order());
    }

    private sealed class SimulatedFailure : Exception;

    private sealed class ThrowBeforePublication : TimelineRemovalCapture
    {
        protected override void Record(MidoraId id) { }
        internal override void Prepare(CancellationToken cancellationToken) => throw new SimulatedFailure();
        internal override void Publish() => Assert.Fail("Never publish on rollback.");
    }

    [Theory]
    [InlineData(6, 64)]
    [InlineData(6, 65535)]
    [InlineData(4097, 65535)]
    public async Task SplitAndJoinImmediatelyAfterSelectionShrink(int total, int limit)
    {
        await using var t = await Scenario.CreateAsync(Kind.DirectMidiNote, total);
        var before = t.Read();
        t.Select(before.Take(4).Select(n => n.Id));
        t.Commit(t.Move(48, 1));
        var baseNotes = t.Read();
        MidoraId[] kept = [before[2].Id, before[3].Id];
        t.AssertState(baseNotes, kept);
        var sid = t.Midi.Id;
        var command = SplitDirectMidiNotes(sid, t.Selection.SharedIds, new()
            { Mode = NoteSplitMode.FixedPieceLength, FixedPieceLengthTicks = 4, MaximumResultObjects = limit });
        Assert.True(t.Commit(command).Changed);
        var after = t.Read();
        var fragments = after.Where(n => t.Selection.SharedIds.Contains(n.Id)).OrderBy(n => n.Tick).ToArray();
        // Owner-wide grid from 52: 56, 60, 64. The second note starts
        // two ticks later, so it has four pieces, not three.
        Assert.Equal(7, fragments.Length);
        Assert.Equal(baseNotes.Length + 5, after.Length);
        Assert.Equal(kept, fragments.Take(2).Select(n => n.Id));
        Assert.Equal([(52L, 63, 4L), (54L, 1, 2L), (56L, 1, 4L), (56L, 63, 4L),
            (60L, 1, 4L), (60L, 63, 4L), (64L, 1, 2L)],
            fragments.OrderBy(n => n.Tick).ThenBy(n => n.Key).Select(n => (n.Tick, n.Key, n.Gate)));
        Assert.All(fragments, n => Assert.Equal(90, n.Velocity));
        Assert.True(t.Commit(JoinDirectMidiNotes(sid, t.Selection.SharedIds, new())).Changed);
        t.AssertState(baseNotes, kept);
        t.Session.Undo();
        t.AssertState(after, fragments.Select(n => n.Id));
        t.Session.Undo();
        t.AssertState(baseNotes, kept);
        t.Session.Redo();
        t.AssertState(after, fragments.Select(n => n.Id));
        t.Session.Redo();
        t.AssertState(baseNotes, kept);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EventsKeepLastNewcomerAndUnrelatedLane(bool paged)
    {
        await using var t = await Scenario.CreateAsync(Kind.DirectMidiNote);
        var sid = t.Midi.Id;
        const DirectMidiChannelEventKind cc = DirectMidiChannelEventKind.ControlChange;
        t.Session.Execute(CreateDirectMidiChannelEvent(sid, 0, cc, 11, 41));
        t.Session.Execute(CreateDirectMidiChannelEvent(sid, 6, cc, 11, 42));
        t.Session.Execute(CreateDirectMidiChannelEvent(sid, 35, cc, 11, 43));
        t.Session.Execute(CreateDirectMidiChannelEvent(sid, 35, cc, 7, 44));
        if (paged)
            t.Midi.ChannelEvents.AddRange(Enumerable.Range(0, 4096).Select(i => new DirectMidiChannelEvent(t.Project)
                { Kind = cc, Tick = 500 + i, Data1 = 11, Data2 = 100, Order = i + 100 }));
        var original = t.Midi.ChannelEvents.Select(e => (e.Id, e.Tick, e.Data1, e.Data2, e.Order)).ToArray();
        var ids = original.Take(2).Select(e => e.Id).ToArray();
        var source = new WorkspaceTimelineSelectionSource(Kind.DirectMidiEventPoint, sid,
            DirectMidiEventKind: cc, DirectMidiData1: 11);
        t.Selection.ApplyRange(ids, WorkspaceSelectionRangeMode.Replace, source);
        t.Session.RefreshWorkspaceSelection(t.Workspace);
        Assert.True(t.Commit(SetDirectMidiEventValues(sid, t.Selection.SharedIds, tick: 35)).Changed);
        Check();
        t.Session.Undo();
        Assert.Equal(original, t.Midi.ChannelEvents.Select(e => (e.Id, e.Tick, e.Data1, e.Data2, e.Order)));
        Assert.Equal(ids, t.Selection.SharedIds.Order());
        t.Session.Redo();
        Check();

        void Check()
        {
            Assert.Equal(original.Length - 2, t.Midi.ChannelEvents.Count);
            Assert.Equal(ids[1], Assert.Single(t.Selection.SharedIds));
            Assert.Equal(source, t.Selection.HomogeneousTimelineSource);
            var at = t.Midi.ChannelEvents.Where(e => e.Tick == 35).OrderBy(e => e.Data1).ToArray();
            Assert.Equal(2, at.Length);
            Assert.Equal((original[3].Id, 7, 44), (at[0].Id, at[0].Data1, at[0].Data2));
            Assert.Equal((ids[1], 11, 42), (at[1].Id, at[1].Data1, at[1].Data2));
        }
    }

    [Theory]
    [InlineData(517, 1729)]
    [InlineData(4097, 1729)]
    [InlineData(8207, 33461)]
    public async Task ChainedEditsFollowIndependentModelIncludingHistoryBranches(int total, int seed)
    {
        await using var t = await Scenario.CreateAsync(Kind.DirectMidiNote, total);
        var random = new Random(seed);
        var model = t.Read();
        var sid = t.Midi.Id;
        int collisions = 0;
        for (int step = 0; step < 24; step++)
        {
            // Only choose a new selection every third step. Following edits must
            // immediately consume the last result, without re-resolving the selection.
            if (step % 3 == 0 || t.Selection.SharedIds.Count < 2)
            {
                var sample = model.Where(n => n.Tick >= 980 && n.Key < 16).ToArray();
                random.Shuffle(sample);
                t.Select(sample.Take(Math.Min(sample.Length, 32 + step * 2)).Select(n => n.Id));
            }
            var original = t.Selection.SharedIds;
            Assert.NotEmpty(original);
            Note[] selected = model.Where(n => original.Contains(n.Id)).ToArray();
            var fixedNotes = model.Where(n => !original.Contains(n.Id)).ToArray();
            var occupied = fixedNotes.Select(n => (n.Tick, n.Key)).ToHashSet();
            long minTick = selected.Min(n => n.Tick);
            int pitchSum = selected.Max(n => n.Key) + selected.Min(n => n.Key);
            int pitch = random.Next(1, 6) * (step % 2 == 0 ? 1 : -1);
            int ticks = random.Next(1, 4);
            int velocity = 45 + step;
            (IProjectEditCommand command, Func<Note, Note> transform) pair = (step % 6) switch
            {
                0 => (MoveDirectMidiNotes(sid, original, ticks, pitch),
                    n => n with { Tick = n.Tick + ticks, Key = n.Key + pitch }),
                1 => (AdjustDirectMidiNoteEdges(sid, original, -ticks, 0),
                    n => n with { Tick = n.Tick - ticks, Gate = n.Gate + ticks }),
                2 => (SetDirectMidiNoteValues(sid, original, noteOnVelocity: velocity),
                    n => n with { Velocity = velocity }),
                3 => (FlipDirectMidiNotesVertical(sid, original),
                    n => n with { Key = pitchSum - n.Key }),
                4 => (ScaleDirectMidiNotes(sid, original, 2),
                    n => n with { Tick = minTick + (n.Tick - minTick) * 2, Gate = n.Gate * 2 }),
                _ => (TransposeDirectMidiNotes(sid, original, pitch), n => n with { Key = n.Key + pitch })
            };
            var kept = selected.Select(pair.transform).Where(n => n.Key is >= 0 and <= 127)
                .Where(n => !occupied.Contains((n.Tick, n.Key))).ToArray();
            collisions += selected.Length - kept.Length;
            var next = fixedNotes.Concat(kept).OrderBy(n => n.Id).ToArray();
            var unchanged = model.SequenceEqual(next);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            bool changed = t.Commit(pair.command).Changed;
            var commit = timer.ElapsedMilliseconds;
            Assert.Equal(!unchanged, changed);
            t.AssertState(next, kept.Select(n => n.Id));
            var read = timer.ElapsedMilliseconds;
            log.WriteLine($"{step}: {model.Length} objects, {original.Count} selected; {pair.command.Name}: commit {commit} ms, verify {read - commit} ms.");
            if (changed && step % 4 == 0)
            {
                t.Session.Undo();
                t.AssertState(model, original);
                if (step % 8 == 4) continue; // form a branch at the next edit
                t.Session.Redo();
                t.AssertState(next, kept.Select(n => n.Id));
            }
            model = next;
        }
        Assert.True(collisions > 0);
    }


    [Theory]
    [InlineData(Kind.DirectMidiNote, 6)]
    [InlineData(Kind.DirectMidiNote, 4097)]
    [InlineData(Kind.LogicalNote, 6)]
    [InlineData(Kind.TemplateNote, 6)]
    public async Task WholeSelectionDiscardedAndRecovered(Kind kind, int total)
    {
        await using var t = await Scenario.CreateAsync(kind, total);
        var before = t.Read();
        var original = before.Take(2).Select(n => n.Id).ToArray();
        t.Select(original);
        Assert.True(t.Commit(t.Move(48, 1)).Changed);
        t.AssertState(before[2..], []);
        Assert.Null(t.Selection.HomogeneousTimelineSource);
        t.Session.Undo();
        t.AssertState(before, original);
        t.Session.Redo();
        t.AssertState(before[2..], []);
        t.Session.Undo();
        t.Select([before[2].Id]);
        Assert.True(t.Commit(t.Move(9, 0)).Changed);
        Assert.False(t.Session.Document!.CanRedo);
        Assert.Equal([before[2].Id], t.Selection.Ids);
        t.Session.Undo();
        t.AssertState(before, [before[2].Id]);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(4097)]
    public async Task FailedCanceledStaleOrAbandonedEditDoesNotPrune(int total)
    {
        await using var t = await Scenario.CreateAsync(Kind.DirectMidiNote, total);
        var before = t.Read();
        var original = before.Take(4).Select(n => n.Id).ToArray();
        t.Select(original);
        var state = t.Session.Document!.CurrentStateId;
        long revision = t.Selection.Revision;
        var owner = new TimelineObjectOwner(ProjectTimelineOwnerKind.DirectMidiSegment, t.Midi.Id);
        var invalid = new[] { original[0], t.Midi.Id };
        Assert.Throws<ArgumentException>(() => ProjectTimelineObjectSelection.ReadMembers(t.Project, owner, invalid).ToArray());
        using (t.Session.PrepareProjectEdit(t.Move(48, 1), t.Workspace)) { }
        using var cancel = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => t.Session.PrepareProjectEdit(
            t.Move(48, 1), t.Workspace, cancel.Token, new CancelAtReady(cancel)));
        Assert.Equal(revision, t.Selection.Revision);
        t.AssertState(before, original);
        using var stale = t.Session.PrepareProjectEdit(t.Move(48, 1), t.Workspace);
        t.Select([before[5].Id]);
        Assert.Throws<InvalidOperationException>(() =>
            t.Session.ExecutePreparedPreservingWorkspaceSelection(stale, t.Workspace));
        Assert.Equal(state, t.Session.Document.CurrentStateId);
        t.AssertState(before, [before[5].Id]);
    }

    private sealed class CancelAtReady(CancellationTokenSource source) : IProgress<TimelineEditPreparationProgress>
    {
        public void Report(TimelineEditPreparationProgress value)
        {
            if (value.Phase == TimelineEditPreparationPhase.Ready) source.Cancel();
        }
    }

    private readonly record struct Note(MidoraId Id, long Tick, int Key, long Gate, int Velocity, int Off = 0);

    private sealed class Scenario(DesktopSessionController session, WorkspaceViewModel workspace,
        WorkspaceTimelineSelectionSource source) : IAsyncDisposable
    {
        public DesktopSessionController Session => session;
        public WorkspaceViewModel Workspace => workspace;
        public WorkspaceSelection Selection => workspace.Selection;
        public MidoraProject Project => session.Project!;
        public MidiSegment Midi => Project.PureMidiTracks.Single().Segments.Single();
        private Segment Logical => Project.Tracks.Single().Segments.Single();
        private EventInstrument Instrument => Project.EventInstruments.Single();
        private SubVoice Voice => Instrument.SubVoices.Single();
        public ValueTask DisposeAsync() => session.DisposeAsync();

        public Note[] Read() => (source.Kind switch
        {
            Kind.DirectMidiNote => ReadFormalNotes().Select(n =>
                new Note(n.Id, n.StartTick, n.Key, n.LengthTicks, n.NoteOnVelocity, n.NoteOffVelocity)),
            Kind.LogicalNote => Logical.Notes.Select(n =>
                new Note(n.Id, n.StartTick, n.Note, n.LengthTicks, n.Velocity)),
            _ => Voice.Events.Where(e => e.Kind == TemplateEventKind.Note).Select(n =>
                new Note(n.Id, n.Tick, n.Number, n.LengthTicks, n.Value))
        }).OrderBy(n => n.Id).ToArray();

        // Do not materialize every editable Note: after a paged root shrinks
        // below the small-edit threshold that can warm unrelated mutable overlays.
        private IEnumerable<DirectMidiNoteValue> ReadFormalNotes()
        {
            var source = Midi.Notes.CreateObjectSource();
            for (int i = 0; i < source.Count; i++) yield return source.GetByOrdinal(i);
        }

        public void Select(IEnumerable<MidoraId> ids)
        {
            Selection.ApplyRange(ids, WorkspaceSelectionRangeMode.Replace, source);
            session.RefreshWorkspaceSelection(workspace);
        }

        public IProjectEditCommand Move(long tick, int pitch) => source.Kind switch
        {
            Kind.DirectMidiNote => MoveDirectMidiNotes(Midi.Id, Selection.SharedIds, tick, pitch),
            Kind.LogicalNote => MoveLogicalNotes(Logical.Id, Selection.SharedIds, tick, pitch),
            _ => MoveTemplateNotes(Instrument.Id, Voice.Id, Selection.SharedIds, tick, pitch)
        };

        public ProjectEditExecution Commit(IProjectEditCommand command, bool immediate = false)
        {
            if (immediate) return session.ExecutePreservingWorkspaceSelection(command, workspace);
            using var plan = session.PrepareProjectEdit(command, workspace);
            var result = session.ExecutePreparedPreservingWorkspaceSelection(plan, workspace,
                command as ITimelineSelectionResultEditCommand);
            session.RefreshWorkspaceSelection(workspace);
            return result;
        }

        public void AssertState(Note[] all, IEnumerable<MidoraId> selected)
        {
            var expected = selected.ToHashSet();
            Assert.Equal(all, Read());
            Assert.Equal(expected.Order(), Selection.Ids.Order());
            if (expected.Count == 0)
            {
                Assert.Null(Selection.Primary);
                Assert.Null(Selection.Anchor);
                return;
            }
            Assert.Contains(Selection.Primary!.Value, expected);
            Assert.Contains(Selection.Anchor!.Value, expected);
            Assert.Equal(source, Selection.HomogeneousTimelineSource);
            var owner = source.Kind switch
            {
                Kind.DirectMidiNote => new TimelineObjectOwner(ProjectTimelineOwnerKind.DirectMidiSegment, Midi.Id),
                Kind.LogicalNote => new TimelineObjectOwner(ProjectTimelineOwnerKind.LogicalSegment, Logical.Id),
                _ => new TimelineObjectOwner(ProjectTimelineOwnerKind.SubVoice, Voice.Id, Instrument.Id)
            };
            Assert.Equal(expected.Order(), ProjectTimelineObjectSelection.ReadMembers(Project, owner, Selection.SharedIds)
                .Select(member => member.Id).Order());
            // Template notes have no multi-property projection, even before a move.
            if (expected.Count > 1 && source.Kind != Kind.TemplateNote)
            {
                var result = ObjectPropertiesProjection.ReadMultiSelection(Project,
                    ObjectPropertiesSelectionContext.Capture(workspace), default, null);
                Assert.True(result.HasEditableFields, result.Context);
            }
        }

        public static async Task<Scenario> CreateAsync(Kind kind, int total = 6)
        {
            var session = new DesktopSessionController(ApplicationPreferences.Default);
            try
            {
                await session.CreateProjectAsync(new NewProjectCreationRequest
                    { ProjectName = "Selection consistency", PersistenceMode = NewProjectPersistenceMode.CreateUnsaved });
                Assert.False(session.HasEnabledSoundFonts);
                var project = session.Project!;
                if (kind == Kind.DirectMidiNote)
                {
                    session.Execute(CreatePureMidiTrackWithNewRoot("MIDI"));
                    session.Execute(CreateMidiSegment(project.PureMidiTracks.Single().Id, 0, 50_000));
                    var midi = project.PureMidiTracks.Single().Segments.Single();
                    foreach (var (tick, key) in Seeds())
                        session.Execute(CreateDirectMidiNote(midi.Id, tick, 12, key, 90, 35));
                    if (total > 6)
                        midi.Notes.AddRange(Enumerable.Range(0, total - 6).Select(i => new DirectMidiNote(project)
                        {
                            StartTick = 1000 + i / 16, LengthTicks = 7, Key = i % 16, NoteOnVelocity = 120,
                            NoteOnOrder = 50 + i * 2, NoteOffOrder = 51 + i * 2
                        }));
                    return new(session, session.OpenSegment(midi.Id), new(kind, midi.Id));
                }

                session.Execute(CreateEventInstrument("Voice"));
                var instrument = project.EventInstruments.Single();
                if (kind == Kind.TemplateNote)
                {
                    var voice = instrument.SubVoices.Single();
                    foreach (var (tick, key) in Seeds())
                        session.Execute(CreateTemplateNote(instrument.Id, voice.Id, tick, 12, key, 90));
                    if (total > 6)
                        voice.Events.AddRange(Enumerable.Range(0, total - 6).Select(i => new TemplateEvent(project)
                        {
                            Kind = TemplateEventKind.Note, Tick = 100 + i / 16, LengthTicks = 7,
                            Number = i % 16, Value = 120
                        }));
                    return new(session, session.OpenInstrument(instrument.Id), new(kind, instrument.Id, voice.Id));
                }
                session.Execute(CreateLogicalTrack("Track", instrument.Id));
                session.Execute(CreateSegment(project.Tracks.Single().Id, 0, 50_000));
                var logical = project.Tracks.Single().Segments.Single();
                foreach (var (tick, key) in Seeds())
                    session.Execute(CreateLogicalNote(logical.Id, tick, 12, key, 90));
                if (total > 6)
                    logical.Notes.AddRange(Enumerable.Range(0, total - 6).Select(i => new LogicalNote(project)
                    {
                        StartTick = 100 + i / 16, LengthTicks = 7, Note = i % 16, Velocity = 120
                    }));
                return new(session, session.OpenSegment(logical.Id), new(kind, logical.Id));
            }
            catch
            {
                await session.DisposeAsync();
                throw;
            }

            // +48 ticks and +1 key: exact collision, out of range, two survivors.
            // A partial overlap (key 63 at tick 55) is not an exact collision.
            static (long, int)[] Seeds() => [(0, 60), (2, 127), (4, 62), (6, 0), (48, 61), (55, 63)];
        }
    }

    [Theory]
    [InlineData(Kind.DirectMidiNote, 6, false)]
    [InlineData(Kind.DirectMidiNote, 4095, false)]
    [InlineData(Kind.DirectMidiNote, 4096, false)]
    [InlineData(Kind.DirectMidiNote, 4097, false)]
    [InlineData(Kind.DirectMidiNote, 4097, true)]
    [InlineData(Kind.LogicalNote, 6, false)]
    [InlineData(Kind.LogicalNote, 4096, false)]
    [InlineData(Kind.TemplateNote, 6, false)]
    [InlineData(Kind.TemplateNote, 4096, false)]
    public async Task OccupiedAndOutOfRangeInOneMove(Kind kind, int total, bool immediate)
    {
        await using var t = await Scenario.CreateAsync(kind, total);
        var before = t.Read();
        var original = before.Take(4).Select(n => n.Id).ToArray();
        t.Select(original);
        t.AssertState(before, original);
        Assert.True(t.Commit(t.Move(48, 1), immediate).Changed);

        Note[] after = [before[2] with { Tick = 52, Key = 63 }, before[3] with { Tick = 54, Key = 1 }, ..before[4..]];
        t.AssertState(after, original[2..]);
        Assert.Equal(original[2], t.Selection.Primary);
        t.Session.Undo();
        t.AssertState(before, original);
        Assert.Equal(original[0], t.Selection.Primary);
        t.Session.Redo();
        t.AssertState(after, original[2..]);
    }
}
