using Midora.Compiler;
using Midora.Domain;
using Midora.Persistence;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArrangementBatchGateOnlyStillPlacesTheChangedRelease(bool paged)
    {
        using var f = new Song();
        var id = f.Note(567, 60, 40, length: 221, off: 400);
        f.Event(768, Kind.ControlChange, 64, 0, 127);
        f.Note(768, 60, 1, length: 201);
        Pad(f, paged);
        using var program = BatchEditExpressionProgram.Compile(new Dictionary<BatchEditField, string?>
        {
            [BatchEditField.Gate] = "201", [BatchEditField.Tick] = null,
            [BatchEditField.KeyNumber] = null, [BatchEditField.Velocity] = null
        });
        f.Execute(BatchEditArrangementSegmentExposedNotes([f.Segment.Id], program));
        Check();
        f.Document.Undo();
        Assert.Equal(["cc64", "on60"], Sequence(f.Segment));
        var restored = f.Segment.Notes.Single(n => n.Id == id);
        Assert.Equal((221L, 40L, 400L), (restored.LengthTicks, restored.NoteOnOrder, restored.NoteOffOrder));
        f.Document.Redo();
        Check();

        void Check()
        {
            Assert.Equal(["off60", "cc64", "on60"], Sequence(f.Segment));
            var release = f.Segment.Notes.Single(n => n.Id == id);
            Assert.Equal((201L, 40L, 0L), (release.LengthTicks, release.NoteOnOrder, release.NoteOffOrder));
            Assert.Equal(1, f.Segment.ChannelEvents.Single(c => c.Tick == 768).Order);
            Assert.Equal(2, f.Segment.Notes.Single(n => n.StartTick == 768).NoteOnOrder);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnsafeSecondReleaseDoesNotPublishFirstOwnerOrLeakFallback(bool staged)
    {
        using var f = new Song();
        var project = f.Project;
        var track = project.PureMidiTracks[0];
        var first = f.Segment;
        var second = new MidiSegment(project) { ProjectStartTick = 3072, LengthTicks = 3072 };
        track.Segments.Add(second);

        // Either landing forces a late release. The first can warn (other
        // key), the second MUST refuse: the key is re-attacked before it.
        var a = Populate(first, 61);
        var b = Populate(second, 60);
        var next = project.NextStableId;
        var revision = f.Document.PublicationRevision;
        List<string?> messages = [];
        f.Document.ContentChanged += (_, e) => messages.Add(e.MidiPlacementWarning);
        var cmd = HumanizeDirectMidiNotes([new(first.Id, [a.Id]), new(second.Id, [b.Id])],
            new(TimelineHumanizeField.Disabled, TimelineHumanizeField.Override(201, 201),
                TimelineHumanizeField.Disabled, Seed: 9));

        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            if (!staged) f.Document.Execute(cmd);
            else
            {
                using var edit = f.Document.PrepareEdit(cmd);
                f.Document.ExecutePrepared(edit);
            }
        });
        Assert.Contains("768", error.Message);
        Assert.Empty(messages);
        Assert.Empty(f.Document.History);
        Assert.Equal(revision, f.Document.PublicationRevision);
        Assert.Equal(next, project.NextStableId);
        Assert.Same(first, track.Segments[0]);
        Assert.Same(second, track.Segments[1]);
        Assert.Equal((221L, 221L), (a.LengthTicks, b.LengthTicks));
        f.Execute(SetDirectMidiNoteValues(first.Id, [a.Id], noteOnVelocity: 44));
        Assert.Null(Assert.Single(messages));

        DirectMidiNote Populate(MidiSegment owner, int attack)
        {
            var selected = Add(567, 60, 221, 300);
            Add(768, attack, 192, 1);
            Add(576, 60, 192, 2);
            return selected;

            DirectMidiNote Add(long tick, int key, long gate, long order)
            {
                var n = new DirectMidiNote(project)
                {
                    StartTick = tick, LengthTicks = gate, Key = key, NoteOnVelocity = 100,
                    NoteOnOrder = order, NoteOffOrder = order
                };
                owner.Notes.Add(n);
                return n;
            }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LaterEditsUsePublishedOrdersEvenAfterSavingAndReopening(bool makeRoom, bool tie)
    {
        using var f = new Song();
        var a = f.Event(768, Kind.ProgramChange, 12, 0);
        var b = f.Event(769, Kind.ProgramChange, 27, tie ? 0 : 1);
        var c = f.Note(768, 60, 0);
        var d = f.Note(769, 63, 1);
        if (makeRoom)
        {
            f.Draw(768, Kind.ControlChange, 0, 5);
            f.Draw(768, Kind.ControlChange, 32, 9);
        }

        var id = f.Segment.Id;
        var values = f.Segment.ChannelEvents.Select(v => (v.Id, v.Order)).ToArray();
        Assert.Equal(makeRoom ? 2 : 0, values.Single(v => v.Id == a).Order);
        string directory = Path.Combine(AppContext.BaseDirectory, ".tmp", "ord-chain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var packages = new MidoraProjectPackageV1("1.0.0-dev");
            string path = Path.Combine(directory, "followup.midora");
            await packages.SaveCopyAsync(f.Project, path);
            var file = await packages.OpenAsync(path);
            using var reopened = file.Project;
            Assert.Empty(file.Diagnostics);
            using var session = new ProjectCompilationSession(reopened);
            using var saved = new ProjectDocumentSession(session);
            Assert.Equal(values, reopened.PureMidiTracks[0].Segments[0].ChannelEvents.Select(v => (v.Id, v.Order)));
            Run(f.Document, false);
            Run(saved, true);
            Assert.Equal(Read(f.Document), Read(saved));
            Song.AssertCanonical(f.Compiler.LastAttempt, session.LastAttempt);
        }
        finally { Directory.Delete(directory, true); }

        static (MidoraId Id, long Order, int Velocity)[] Read(ProjectDocumentSession doc) =>
            doc.Project.PureMidiTracks[0].Segments[0].Notes.Select(n => (n.Id, n.NoteOnOrder, n.NoteOnVelocity)).ToArray();

        void Run(ProjectDocumentSession doc, bool reverse)
        {
            // Command-start order chooses the last PC; new placement cannot
            // change the winner. ID breaks an original tie, not storage order.
            var quant = QuantizeDirectMidiEvents(id, reverse ? [a, b] : [b, a], TimelineQuantizeGrid.FromCustomTicks(4));
            doc.Execute(quant);
            var survivor = Assert.Single(doc.Project.PureMidiTracks[0].Segments[0].ChannelEvents,
                e => e.Kind == Kind.ProgramChange);
            Assert.Equal((makeRoom ? a : b, 768L, makeRoom ? 12 : 27), (survivor.Id, survivor.Tick, survivor.Data1));
            Assert.Equal([survivor.Id], quant.ResultSelectionIds);
            var before = Read(doc);
            // CC0 and CC32 force C past the second vacant label. Without
            // them, moving the winning PC from 769 needs just one label.
            Assert.Equal((5L, 8L, 9L), (id.Value, c.Value, d.Value));
            Assert.Equal([(c, makeRoom ? 2L : 1L, 100), (d, 1L, 100)], before);
            doc.Execute(HumanizeDirectMidiNotes(id, reverse ? [d, c] : [c, d],
                new(TimelineHumanizeField.Disabled, TimelineHumanizeField.Disabled,
                    TimelineHumanizeField.Add(-40, 20), 227)));
            var humanized = Read(doc);
            Assert.NotEqual(before, humanized);
            // Independent fixed-seed vector (seed 227, field 2, [-40,+20]):
            // owner 5, (8,order 2) -> -34; (8,order 1) -> -17; (9,1) -> +14.
            Assert.Equal([(c, makeRoom ? 2L : 1L, makeRoom ? 66 : 83), (d, 1L, 114)], humanized);
            doc.Undo();
            Assert.Equal(before, Read(doc));
            doc.Undo();
            Assert.Equal(values, doc.Project.PureMidiTracks[0].Segments[0].ChannelEvents.Select(v => (v.Id, v.Order)));
            doc.Redo();
            doc.Redo();
            Assert.Equal(humanized, Read(doc));
        }
    }
}
