using Midora.Application;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Midora.Playback;
using Xunit;
using static Midora.Application.ProjectDomainEditCommands;

namespace Midora.Desktop.Tests;

public sealed partial class TimelineObjectListTests
{
    [Fact]
    public async Task SameTickListVisibilityAndFilteringDoNotChangeEditingOrRestoreOldOrder()
    {
        var hidden = await Run(false, false);
        Assert.Equal(hidden, await Run(true, false));
        Assert.Equal(hidden, await Run(true, true));

        static async Task<string[]> Run(bool open, bool filter)
        {
            using MidoraProject project = new(192);
            PureMidiTrack track = new(project) { Name = "Piano" };
            ProjectGraphConstruction.AddPureMidiTrack(project, new(project) { Name = "Root" }, track, addRoot: true);
            MidiSegment segment = new(project) { LengthTicks = 3072 };
            track.Segments.Add(segment);
            var note = new DirectMidiNote(project) { StartTick = 768, LengthTicks = 192, Key = 60,
                NoteOnVelocity = 100, NoteOnOrder = 12, NoteOffOrder = 14 };
            segment.Notes.Add(note);
            var pc = new DirectMidiChannelEvent(project) { Tick = 768,
                Kind = DirectMidiChannelEventKind.ProgramChange, Data1 = 27, Order = 73 };
            segment.ChannelEvents.Add(pc);
            using ProjectCompilationSession compilation = new(project);
            using ProjectDocumentSession document = new(compilation, ProjectDocumentOrigin.Persisted);
            var original = compilation.LastAttempt;
            long publication = document.PublicationRevision;
            using var frozen = TimelineObjectListSource.CreateMidi(project, segment);
            IReadOnlyCollection<MidoraId> selection = [note.Id];
            if (open)
            {
                if (filter) frozen.ApplyFilter(new() { Types = [ObjectListType.Note] });
                await frozen.View.PrepareAsync(default);
                selection = await frozen.View.ReadSelectionAsync(0, 0);
                Assert.Equal(note.Id, Assert.Single(selection));
            }
            Assert.Same(original, compilation.LastAttempt);
            Assert.Equal(publication, document.PublicationRevision);
            Assert.False(document.IsModified);
            Assert.False(document.CanUndo);
            List<string> history = [];
            await Check(false);
            document.Execute(MoveDirectMidiNotes(segment.Id, selection, 480, 0));
            document.Execute(MoveDirectMidiNotes(segment.Id, selection, -480, 0));
            await Check(true);
            document.Undo();
            document.Undo();
            await Check(false);
            document.Redo();
            document.Redo();
            await Check(true);
            if (open)
            {
                Assert.Equal(note.Id, (await frozen.ReadRowsAsync(0, 1))[0].Id);
                Assert.Equal(12, (await frozen.ReadRowsAsync(0, 1))[0].Order);
            }
            else Assert.False(frozen.IsActivated);
            return history.ToArray();

            async Task Check(bool after)
            {
                var current = track.Segments.Single();
                history.Add($"{compilation.LastAttempt.Fingerprint}:{current.Notes[0].NoteOnOrder}:{current.ChannelEvents[0].Order}");
                if (!open) return;
                using var source = TimelineObjectListSource.CreateMidi(project, current);
                var page = await source.ReadRowsAsync(0, 2);
                Assert.Equal(note.Id, page[after ? 1 : 0].Id);
                Assert.Equal(pc.Id, page[after ? 0 : 1].Id);
                var found = await source.View.LocateAsync(note.Id, CompressedMidoraIdSet.Create(selection));
                Assert.Equal(after ? 1 : 0, found.Index);
            }
        }
    }
}
