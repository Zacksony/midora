using System.Windows.Media;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Tests;

public sealed class TimelinePianoVelocityTests
{
    private static readonly PianoNoteLight Standard = new(36, 100);
    private static TimelineRenderItem Note(TimelineItemKind kind, int velocity, int lane, long tick, int length, int id = 1) =>
        new(new(id), kind, tick, tick + length, lane,
            kind == TimelineItemKind.TemplateNote ? velocity / 127d : velocity, 1, TimelineItemState.None);

    private static TimelineRasterBuffer Tile(TimelineRenderSnapshot snapshot, double scale, PianoNoteLight light,
        bool selected = false) => TimelinePianoTileRasterizer.RasterizeBand(snapshot, scale, 8, 0, 0,
            Color.FromRgb(100, 100, 100), Colors.Gold, Colors.White, default, false, selectionOnly: selected, light: light);

    [Theory]
    [InlineData(TimelineItemKind.LogicalNote)]
    [InlineData(TimelineItemKind.TemplateNote)]
    [InlineData(TimelineItemKind.DirectMidiNote)]
    public void TintMatchesAtDetailAndDenseScalesAndNeverRecolorsSelection(TimelineItemKind kind)
    {
        var notes = new[] { Note(kind, 1, 0, 0, 128), Note(kind, 64, 1, 0, 128, 2),
            Note(kind, 127, 2, 0, 128, 3) };
        var snapshot = new TimelineRenderSnapshot(1, "velocity", notes);
        var selected = new TimelineRenderSnapshot(2, "velocity",
            notes.Select(n => n with { State = TimelineItemState.Selected }).ToArray());
        var changed = new TimelineRenderSnapshot(3, "velocity", [notes[0] with { Value = notes[2].Value }, .. notes[1..]]);
        foreach (double scale in new[] { 1, 0.125, 0.0625 })
        {
            var off = Tile(snapshot, scale, default);
            var on = Tile(snapshot, scale, Standard);
            var flat = Tile(snapshot, scale, new(100,100));
            Assert.Equal(off.Pixels, flat.Pixels);
            Assert.NotEqual(off.Pixels, on.Pixels);
            Assert.NotEqual(snapshot.GetPianoTileContentFingerprint(scale, 8, 0, 0),
                changed.GetPianoTileContentFingerprint(scale, 8, 0, 0));
            Assert.Equal(Tile(selected, scale, default, true).Pixels, Tile(selected, scale, Standard, true).Pixels);
            for (int lane = 0; lane < 3; lane++)
            {
                int factor = 36 + lane * 32;
                int body = (4 + (4 + lane * 8) * on.Width) * 4;
                int edge = body - 3 * 4;
                Assert.Equal((factor * 199 + 127) / 255, on.Pixels[body]);
                Assert.Equal(((255 * factor + 50) / 100 * 209 + 127) / 255, on.Pixels[edge]);
                Assert.Equal(199, on.Pixels[body + 3]);
                Assert.Equal(209, on.Pixels[edge + 3]);
            }
        }
    }

    [Fact]
    public void ShortAndTouchingNotesKeepBothEdgesAndMaximumIsPerPitchNotPerColumn()
    {
        var a = Note(TimelineItemKind.DirectMidiNote, 1, 1, 0, 1);
        var b = Note(TimelineItemKind.DirectMidiNote, 127, 0, 1, 1, 2);
        var c = Note(TimelineItemKind.DirectMidiNote, 64, 0, 2, 1, 3);
        var d = Note(TimelineItemKind.DirectMidiNote, 1, 2, 0, 64, 4);
        var e = Note(TimelineItemKind.DirectMidiNote, 127, 2, 64, 64, 5);
        var pixels = Tile(new(1, "on", [a,b,c,d,e]), .125, Standard);
        Assert.Equal(pixels.Pixels, Tile(new(2, "on", [a,c,b,d,e]), .125, Standard).Pixels);
        int Cell(int x, int row, int component) => pixels.Pixels[(1 + x + (row * 8 + 4) * pixels.Width) * 4 + component];
        Assert.Equal(209, Cell(0,0,0));
        Assert.Equal(75, Cell(0,1,0));
        Assert.Equal(209, Cell(0,1,3));
        Assert.Equal(75, Cell(7,2,0));
        Assert.Equal(209, Cell(8,2,0));
        Assert.Equal(199, Cell(9,2,3));
        Assert.Equal(0, Cell(1,1,3));
    }

    [Fact]
    public void DetailedWarningRetainsItsColorAndOutsideKeepsOpacity()
    {
        var a = Note(TimelineItemKind.DirectMidiNote, 1, 1, 0, 64);
        var invalid = new TimelineRenderSnapshot(1, "bad", [a with { State = TimelineItemState.Broken }]);
        Assert.Equal(Tile(invalid, 1, Standard).Pixels, Tile(invalid, 1, default).Pixels);
        var outside = new TimelineRenderSnapshot(2, "margin", [a with { State = TimelineItemState.OutsideActiveRange }]);
        var pixels = Tile(outside, 1, Standard);
        Assert.Equal(89, pixels.Pixels[(4 + 12 * pixels.Width) * 4 + 3]);
    }
}
