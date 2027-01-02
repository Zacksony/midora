using System.Diagnostics;
using Midora.Domain;
using Xunit.Abstractions;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed class DirectMidiOrderLocalityTests(ITestOutputHelper output)
{
    // In this source there are hundreds of endpoint pages. A small edit
    // at the tail should never decode all of them, even for cold release lookup.
    [Fact]
    public void LocalCommandsInMillionNotePackTouchOnlyNearbyPages()
    {
        const int count = 1 << 20;
        const int stride = 128;
        const long tick = (count - 3 * stride) * 4L;
        var dir = Path.Combine(AppContext.BaseDirectory, ".tmp", "OrdLocality");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{Guid.NewGuid():N}.mpk");
        using var project = new MidoraProject(480);
        var track = new PureMidiTrack(project) { Name = "Direct" };
        ProjectGraphConstruction.AddPureMidiTrack(project, new(project) { Name = "Test" }, track, addRoot: true);
        var segment = new MidiSegment(project) { LengthTicks = count * 4L + 1 };
        track.Segments.Add(segment);
        MidoraId control = default;
        try
        {
            using (var writer = new PureMidiContentPackWriter(path))
            {
                for (int i = 0; i < count; i++)
                    writer.AddNote(segment.Id, new(project.AllocateStableId(), 4L * i, 4, i % 128,
                        96, 29, 2, 0));
                for (int i = 0; i < count; i += stride)
                {
                    var id = project.AllocateStableId();
                    writer.AddChannelEvent(segment.Id, new(id, 4L * i, Kind.ControlChange, 11, 90, 1));
                    if (4L * i == tick) control = id;
                }
                writer.Complete().Dispose();
            }

            Assert.NotEqual(default, control);
            for (int run = 0; run < 3; run++)
            {
                Measure("insert", CreateDirectMidiChannelEvent(segment.Id, tick, Kind.ProgramChange, 27), true);
                Measure("value", SetDirectMidiEventValues(segment.Id, [control], data2: 43), false);
            }
        }
        finally { File.Delete(path); }

        void Measure(string name, IProjectEditCommand command, bool insert)
        {
            using var pack = PureMidiContentPack.Open(path);
            using var editProject = new MidoraProject(480);
            var owner = new PureMidiTrack(editProject) { Name = "Direct" };
            ProjectGraphConstruction.AddPureMidiTrack(editProject, new(editProject) { Name = "Test" }, owner, addRoot: true);
            var original = new MidiSegment(editProject) { LengthTicks = segment.LengthTicks };
            owner.Segments.Add(original);
            Assert.Equal(segment.Id, original.Id);
            editProject.AdvanceNextStableId(project.NextStableId);
            original.AttachPagedContent(pack.GetSegmentSource(original.Id));
            Assert.Equal(0, pack.PageCacheMissCount);
            using var scope = BulkEditPreparationContext.Enter(project: editProject);
            using var lease = scope.Resources.BeginResourceLease();
            var watch = Stopwatch.StartNew();
            var edit = command.Prepare(editProject);
            using var cleanup = edit as IDisposable;
            using var publication = lease.Complete(scope.Token);
            Assert.Same(original, owner.Segments[0]);
            edit.Apply(editProject);
            publication.MarkPublished();
            var elapsed = watch.Elapsed.TotalMilliseconds;
            var misses = pack.PageCacheMissCount;
            var applied = owner.Segments[0];
            watch.Restart();
            edit.Undo(editProject);
            var undo = watch.Elapsed.TotalMilliseconds;
            Assert.Same(original, owner.Segments[0]);
            edit.Apply(editProject);
            Assert.Same(applied, owner.Segments[0]);

            output.WriteLine($"ord_local {name} ms={elapsed:F2} undo={undo:F2} misses={misses}/{pack.PageCount} " +
                $"work={scope.Resources.PeakWorkingBytes} staging={scope.Resources.PeakResidentBytes} spill={scope.Resources.PeakSpillBytes}");
            Assert.InRange(misses, 1, 12);
            Assert.Equal(count, applied.Notes.Count);
            var changes = applied.ChannelEvents.CreateQuerySnapshot().QueryValues(tick, tick + 1).OrderBy(e => e.Order).ToArray();
            Assert.Equal(insert ? 2 : 1, changes.Length);
            Assert.Equal((control, 11, insert ? 90 : 43, insert ? 2L : 1L),
                (changes[^1].Id, changes[^1].Data1, changes[^1].Data2, changes[^1].Order));
            if (insert)
                Assert.Equal((Kind.ProgramChange, 27, 1L), (changes[0].Kind, changes[0].Data1, changes[0].Order));
            var notes = applied.Notes.CreateQuerySnapshot().QueryValues(tick - 1, tick + 5).OrderBy(n => n.StartTick).ToArray();
            Assert.Equal([tick - 4, tick, tick + 4], notes.Select(n => n.StartTick));
            Assert.Equal([2L, insert ? 3L : 2L, 2L], notes.Select(n => n.NoteOnOrder));
            Assert.All(notes, n => Assert.Equal(0, n.NoteOffOrder));
            edit.Undo(editProject);
        }
    }
}
