using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.Tests;

public sealed partial class DirectMidiOrderTests
{
    private sealed class Song : IDisposable
    {
        private readonly PureMidiTrack _track;
        private ProjectCompilationSession? _compiler;
        private ProjectDocumentSession? _document;
        internal MidoraProject Project { get; } = new(192);
        internal MidiSegment Segment => Project.PureMidiTracks.Single().Segments.Single();
        internal ProjectCompilationSession Compiler => _compiler ??= new(Project);
        internal ProjectDocumentSession Document => _document ??= new(Compiler);

        internal Song()
        {
            _track = new(Project) { Name = "Piano" };
            ProjectGraphConstruction.AddPureMidiTrack(Project, new(Project) { Name = "Root" }, _track, addRoot: true);
            _track.Segments.Add(new(Project) { LengthTicks = 3072 });
        }

        internal MidoraId Note(long tick, int key, long order, long length = 192, long? off = null, int velocity = 100)
        {
            var note = new DirectMidiNote(Project)
            {
                StartTick = tick, Key = key, LengthTicks = length, NoteOnVelocity = velocity, NoteOffVelocity = 38,
                NoteOnOrder = order, NoteOffOrder = off ?? order
            };
            Segment.Notes.Add(note);
            return note.Id;
        }

        internal MidoraId Event(long tick, Kind kind, int data1, long order, int data2 = 0)
        {
            var item = new DirectMidiChannelEvent(Project)
                { Tick = tick, Kind = kind, Data1 = data1, Data2 = data2, Order = order };
            Segment.ChannelEvents.Add(item);
            return item.Id;
        }

        internal void Draw(long tick, Kind kind, int number, int value = 0) =>
            Execute(UpsertDirectMidiEventPoints(Segment.Id, kind, number, [new(tick, number, value)]));

        internal void Execute(IProjectEditCommand command) => Document.Execute(command);

        // Independent receiver: CC0/32 merely prepare the next PC. Do not use
        // the application's preset projection to decide its own expected answer.
        internal static string[] Onsets(CanonicalCompiledResult result, long from = 0)
        {
            Assert.True(result.IsConsumable, string.Join(Environment.NewLine, result.Diagnostics));
            List<string> heard = [];
            int msb = 0, lsb = 0, usedMsb = 0, usedLsb = 0, program = 0;
            foreach (var item in result.QueryEventPages(from, 3072).SelectMany(p => p.Items))
            {
                var m = item.Message;
                switch (m.MessageType)
                {
                    case MidiMessageType.ControlChange when m.Byte1 == 0: msb = m.Byte2; break;
                    case MidiMessageType.ControlChange when m.Byte1 == 32: lsb = m.Byte2; break;
                    case MidiMessageType.ProgramChange:
                        (usedMsb, usedLsb, program) = (msb, lsb, m.Byte1);
                        break;
                    case MidiMessageType.NoteOn when m.Byte2 != 0:
                        heard.Add($"{item.Tick}:{m.Byte1}={usedMsb}.{usedLsb}/{program}");
                        break;
                }
            }
            return heard.ToArray();
        }

        internal void Check(params string[] expected)
        {
            using var cold = new MidoraCompiler();
            var full = cold.CompileFull(Project);
            var session = Compiler.LastAttempt;
            Assert.Equal(expected, Onsets(full));
            Assert.Equal(expected, Onsets(session));
            AssertCanonical(full, session);
            foreach (long tick in new long[] { 0, 767, 768, 769, 960 })
                Assert.Equal(expected.Where(s => long.Parse(s.AsSpan(0, s.IndexOf(':'))) >= tick),
                    Onsets(Compiler.CompileForPlayback(tick, 3072), tick));
        }

        internal static void AssertCanonical(CanonicalCompiledResult expected, CanonicalCompiledResult actual)
        {
            Assert.Equal(expected.TotalEventCount, actual.TotalEventCount);
            Assert.Equal(expected.TotalNoteOnEventCount, actual.TotalNoteOnEventCount);
            Assert.Equal(Events(expected), Events(actual));
            Assert.Equal(expected.Diagnostics.ToArray(), actual.Diagnostics.ToArray());
            Assert.Equal(expected.Allocations.ToArray(), actual.Allocations.ToArray());

            static CanonicalMidiEvent[] Events(CanonicalCompiledResult r) =>
                r.QueryEventPages(r.StartTick, r.EndTick, includeStateAtStart: true)
                    .SelectMany(p => p.Items).ToArray();
        }

        public void Dispose()
        {
            _document?.Dispose();
            _compiler?.Dispose();
            Project.Dispose();
        }
    }

    [Fact]
    public void ExistingInterleaveSurvivesVelocityAndGateChangesAndRangeStarts()
    {
        using var f = new Song();
        f.Event(768, Kind.ControlChange, 1, 8, 127);
        var first = f.Note(768, 60, 12);
        f.Event(768, Kind.ControlChange, 0, 72);
        f.Event(768, Kind.ProgramChange, 27, 73);
        f.Note(960, 63, 79);
        f.Check("768:60=0.0/0", "960:63=0.0/27");
        f.Execute(SetDirectMidiNoteValues(f.Segment.Id, [first], lengthTicks: 170, noteOnVelocity: 95));
        f.Check("768:60=0.0/0", "960:63=0.0/27");
        Assert.Equal(12, f.Segment.Notes.Single(v => v.Id == first).NoteOnOrder);
        f.Document.Undo();
        f.Check("768:60=0.0/0", "960:63=0.0/27");
    }

    [Fact]
    public void TwoProgramChangesMustNotMoveAheadOfBothNotes()
    {
        using var f = new Song();
        f.Note(768, 61, 8);
        f.Event(768, Kind.ProgramChange, 27, 7);
        f.Event(768, Kind.ProgramChange, 12, 1);
        f.Note(768, 60, 2);
        f.Check("768:60=0.0/12", "768:61=0.0/27");
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 32)]
    [InlineData(false, 0)]
    [InlineData(false, 32)]
    public void NewProgramAndBankAlwaysReachFirstOnset(bool noteFirst, int unrelated)
    {
        using var f = new Song();
        void AddNote() => f.Execute(CreateDirectMidiNote(f.Segment.Id, 768, 192, 60, 100));
        if (noteFirst) AddNote();
        for (int i = 0; i < unrelated; i++)
            f.Execute(CreateDirectMidiChannelEvent(f.Segment.Id, 1200 + i, Kind.ControlChange, 1, 42));
        f.Draw(768, Kind.ProgramChange, 27);
        f.Draw(768, Kind.ControlChange, 32, 9);
        f.Draw(768, Kind.ControlChange, 0, 5);
        if (!noteFirst) AddNote();
        f.Check("768:60=5.9/27");
        f.Document.Undo();
        f.Document.Redo();
        f.Check("768:60=5.9/27");
    }

    [Theory]
    [InlineData(2, 40)]
    [InlineData(4096, 12)]
    [InlineData(4097, 40)]
    public void CoordinateOverwriteKeepsFirstExecutionSlotNotFirstStorageRow(int count, int program)
    {
        using var f = new Song();
        var last = f.Event(768, Kind.ProgramChange, 27, 7);
        f.Note(768, 61, 8);
        f.Note(768, 60, 2);
        var first = f.Event(768, Kind.ProgramChange, 12, 1);
        for (int i = 2; i < count; i++) f.Event(1900, Kind.ControlChange, 7, i);
        f.Draw(768, Kind.ProgramChange, program);
        var pc = Assert.Single(f.Segment.ChannelEvents.QueryValues(768, 769));
        Assert.Equal((first, 1L, program), (pc.Id, pc.Order, (int)pc.Data1));
        Assert.Equal(count - 1, f.Segment.ChannelEvents.Count);
        f.Check($"768:60=0.0/{program}", $"768:61=0.0/{program}");
        f.Document.Undo();
        Assert.Equal(new[] {last, first}, f.Segment.ChannelEvents.Take(2).Select(e => e.Id));
        f.Check("768:60=0.0/12", "768:61=0.0/27");
    }
}
