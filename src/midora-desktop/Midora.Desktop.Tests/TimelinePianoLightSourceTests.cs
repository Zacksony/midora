using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using System.Windows.Media;
using Xunit;

namespace Midora.Desktop.Tests;

public sealed class TimelinePianoLightSourceTests
{
    [Theory]
    [InlineData(-4, 0)]
    [InlineData(160, 127)]
    public void InvalidLogicalPitchesStillContributeToPreviewAndItsFingerprint(int pitch, int edge)
    {
        using var project = new MidoraProject(480);
        var segment = new Segment(project) { LengthTicks = 960 };
        LogicalSegmentPreviewSource Snapshot() => new(segment, segment.Notes.CreateQuerySnapshot(), []);
        var empty = Snapshot();
        var note = new LogicalNote(project) { StartTick = 0, LengthTicks = 2, Note = pitch, Velocity = 88 };
        segment.Notes.Add(note);
        var invalid = Snapshot();
        var preview = new List<TimelineSegmentPreviewNote>();
        invalid.QueryNotes(0, 1, preview);
        Assert.Equal(edge, Assert.Single(preview).Pitch);
        Assert.NotEqual(empty.GetTileContentFingerprint(false, 192, 0), invalid.GetTileContentFingerprint(false, 192, 0));
        note.Note = 42;
        Assert.NotEqual(Snapshot().GetTileContentFingerprint(false, 192, 0), invalid.GetTileContentFingerprint(false, 192, 0));
    }

    [Theory]
    [InlineData("logical", false)]
    [InlineData("direct", false)]
    [InlineData("subvoice", false)]
    [InlineData("logical", true)]
    [InlineData("direct", true)]
    [InlineData("subvoice", true)]
    public void VelocityOnlyChangesSurviveOldZoomAndRestoration(string kind, bool shared)
    {
        using var project = new MidoraProject(480);
        var midi = new MidiSegment(project) { LengthTicks = 200_000 };
        var logical = new Segment(project) { LengthTicks = 200_000 };
        var voice = new SubVoice(project);
        int count = shared ? 65_537 : 128;
        var series = Enumerable.Range(0, count);

        static int Key(int i) => 127 - i % 128;
        static int Velocity(int i) => 1 + (i % 127);
        static long Start(int i) => i / 128 * 256L;
        Action<int> change;
        switch (kind)
        {
            case "direct":
                midi.Notes.AddRange(series.Select(i => new DirectMidiNote(project)
                {
                    StartTick = Start(i), LengthTicks = 128, Key = Key(i),
                    NoteOnVelocity = Velocity(i), NoteOffVelocity = 127
                }));
                change = v => midi.Notes[0].NoteOnVelocity = v;
                break;
            case "logical":
                logical.Notes.AddRange(series.Select(i => new LogicalNote(project)
                {
                    StartTick = Start(i), LengthTicks = 128, Note = Key(i), Velocity = Velocity(i)
                }));
                change = v => logical.Notes[0].Velocity = v;
                break;
            default:
                voice.Events.AddRange(series.Select(i => TemplateEvent.Note(project, Start(i), 128, Key(i), Velocity(i))));
                change = v => voice.Events[0].Value = v;
                break;
        }

        TimelineRenderSnapshot Capture(int revision) => new(revision, kind, [], itemSource: kind switch
        {
            "direct" => new PagedDirectMidiTimelineItemSource(midi, DirectMidiTimelineProjection.Notes),
            "logical" => new PagedLogicalNoteTimelineItemSource(logical, LogicalNoteTimelineProjection.Notes),
            _ => new PagedTemplateNoteTimelineItemSource(voice, TemplateNoteTimelineProjection.Notes)
        });

        static byte[] Paint(TimelineRenderSnapshot source, double scale, PianoNoteLight range) =>
            (new TimelinePianoTileRasterRequest(source, scale, 8, 0, 0,
                Color.FromRgb(100, 100, 100), Colors.Red, Colors.White) { NoteLight = range }).Rasterize().Pixels;

        var light = new PianoNoteLight(36, 100);
        var a = Capture(1);
        Assert.Equal(shared, a.CanSharePianoColumns);
        foreach (var value in new[] { 127, 1, 64 })
        {
            change(value);
            var b = Capture(value + 2);
            foreach (double scale in new[] { .125d, 1, .0625, .125 })
            {
                byte[] before = Paint(a, scale, light);
                byte[] after = Paint(b, scale, light);
                int body = 4 * (4 + 4 * TimelinePianoTileRasterizer.RasterSize);
                Assert.Equal(28, before[body]);
                Assert.Equal(value == 1 ? 28 : value == 64 ? 53 : 78, after[body]);
                Assert.Equal(78, Paint(b, scale, default)[body]);
                Assert.Equal(8, Paint(b, scale, new(10,10))[body]);
                Assert.Equal(value == 1, before.SequenceEqual(after));
            }
        }
    }
}
