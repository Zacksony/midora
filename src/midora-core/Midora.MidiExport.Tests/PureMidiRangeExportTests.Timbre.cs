using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.MidiExport.Tests;

public sealed partial class PureMidiRangeExportTests
{
    private static DirectMidiChannelEvent Add(MidiSegment segment, MidoraProject p, long tick, int number,
        int value = 0, DirectMidiChannelEventKind kind = DirectMidiChannelEventKind.ControlChange)
    {
        DirectMidiChannelEvent e = new(p)
            { Tick = tick, Kind = kind, Data1 = number, Data2 = value, Order = segment.ChannelEvents.Count };
        segment.ChannelEvents.Add(e);
        return e;
    }

    private static CanonicalCompiledResult Crop(MidoraCompiler compiler, MidoraProject p, int start,
        HashSet<MidoraId>? tracks = null)
    {
        var result = compiler.CompileFull(p, new()
        {
            Purpose = CompilationPurpose.MidiExport, StartTick = start, EndTick = 96, IncludedTrackIds = tracks
        });
        Assert.True(result.IsConsumable, string.Join("\n", result.Diagnostics));
        return result;
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void RestoreCarrierDependsOnActivityAtTheCutNotSourceTrackOrId(bool paged, bool reverse)
    {
        var dir = Directory.CreateTempSubdirectory("midora-restore-track-");
        try
        {
            foreach (int end in new[] { 100, 14, 13 })
            {
                using var p = Create();
                var a = p.PureMidiTracks[0];
                var b = p.PureMidiTracks[1];
                var sa = a.Segments[0];
                var sb = b.Segments[0];
                sa.Notes.Clear();
                sb.Notes.Clear();
                sb.OpaqueEvents.Clear();
                sb.ChannelEvents.Clear();
                sb.ProjectStartTick = 0;
                sb.LengthTicks = end;
                var high = Add(sb, p, 0, 0, 5);
                var low = Add(sb, p, 0, 32, 7);
                var program = Add(sa, p, 1, 12, kind: DirectMidiChannelEventKind.ProgramChange);
                Add(sa, p, 2, 101, 0); Add(sa, p, 2, 100, 0); Add(sb, p, 3, 6, 12);
                Add(sb, p, 4, 0, 64, DirectMidiChannelEventKind.PitchBend);
                Add(sb, p, 5, 121, 0); Add(sa, p, 6, 11, 58);
                Add(sb, p, 7, 62, kind: DirectMidiChannelEventKind.ChannelPressure);
                var later = Add(sb, p, 12, 32, 9);
                Add(sa, p, 36, 14, kind: DirectMidiChannelEventKind.ProgramChange);
                if (reverse) p.ArrangementTracks.Reverse();

                using var pack = paged ? Page(p, Path.Combine(dir.FullName, end + ".mpk")) : null;
                using MidoraCompiler compiler = new();
                foreach (int start in new[] { 12, 13, 14, 37 })
                {
                    var result = Crop(compiler, p, start);
                    MidoraId carrier = reverse && end > start ? b.Id : a.Id;
                    var rows = result.QueryEventPages(start, 96).SelectMany(p => p.Items).ToArray();
                    var restored = rows.Where(v => v.Role == CanonicalEventRole.RangeRestore).ToArray();
                    Assert.Equal(rows.LongLength, result.TotalEventCount);
                    Assert.All(restored, v =>
                    {
                        Assert.Equal(carrier, v.ExportTrackId);
                        Assert.Equal(carrier, v.Source.ExportTrackId);
                        Assert.Equal((1, 9), ((int)v.ZeroBasedPort, (int)v.ZeroBasedChannel));
                        Assert.Equal(v.Source.PureMidiTrackId, v.Source.TrackId);
                    });
                    Assert.Equal(b.Id, Assert.Single(restored, v => v.Source.DirectMidiObjectId == high.Id).Source.TrackId);
                    if (paged)
                    {
                        // Warming a different demand projection must not change the result.
                        // File ownership cannot replace the event's monitoring source.
                        _ = result.QueryMidiRenderEventPages(start, start + 1, true,
                            new HashSet<MidoraId> { a.Id, a.MidiChannelRootId }).SelectMany(p => p.Items).ToArray();
                        var audio = result.QueryMidiRenderEventPages(start, start + 1, true)
                            .SelectMany(p => p.Items).Where(e => e.Role == CanonicalEventRole.RangeRestore).ToArray();
                        Assert.Equal(restored.Select(v => (v.Source.TrackId, v.Source.DirectMidiObjectId, v.Message)),
                            audio.Select(e => (e.TrackId, e.StableObjectId, e.Message)));
                        Assert.Equal(b.Id, Assert.Single(audio, e => e.StableObjectId == high.Id).MonitoringSourceId);
                    }
                    if (start < 37)
                    {
                        Assert.Equal(b.Id, Assert.Single(restored, v => v.Source.DirectMidiObjectId == low.Id).Source.TrackId);
                        Assert.Equal(a.Id, Assert.Single(restored, v => v.Source.DirectMidiObjectId == program.Id).Source.TrackId);
                    }
                    if (start == 12)
                    {
                        var atCut = Assert.Single(rows, v => v.Source.DirectMidiObjectId == later.Id);
                        Assert.Equal(CanonicalEventRole.DirectMidi, atCut.Role);
                        Assert.Equal(b.Id, atCut.ExportTrackId);
                    }
                    var parsed = StandardMidiFile.ParseType0Or1(Encode(result).FileBytes);
                    Assert.Equal(3, parsed.Tracks.Count);
                    int i = 1;
                    foreach (var track in reverse ? new[] { b, a } : [a, b])
                    {
                        var part = result.QuerySmfTrackChannelEventPages(track.Id).SelectMany(page => page.Items).ToArray();
                        var saved = parsed.Tracks[i++];
                        var restore = part.Where(e => e.Role == CanonicalEventRole.RangeRestore).ToArray();
                        if (track.Id == carrier)
                        {
                            Assert.Equal(restored.Select(e => e.Message), restore.Select(e => e.Message));
                            Assert.Equal(restored.Select(e => e.IsPendingBankRestore), restore.Select(e => e.IsPendingBankRestore));
                            Assert.Equal(start is 13 or 14 ? 1 : 0, restore.Count(e => e.IsPendingBankRestore));
                        }
                        else Assert.Empty(restore);
                        Assert.Equal(Math.Max(0L, Math.Min(96, track == a ? 100 : end) - start), saved.EndTick);
                        Assert.Equal(part.Select(e => (e.Tick - start, e.Message)), saved.Events
                            .Where(e => e.Kind == StandardMidiFileEventKind.ChannelVoice).Skip(2).Select(e => (e.Tick, e.Message)));
                    }
                }
            }
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void EndedSiblingIsHistoryOnlyUntilAGapOrExclusion(bool paged, bool gap)
    {
        var dir = Directory.CreateTempSubdirectory("midora-predecessor-");
        try
        {
            using var p = Create();
            var a = p.PureMidiTracks[0];
            var b = p.PureMidiTracks[1];
            var sa = a.Segments[0];
            var sb = b.Segments[0];
            sa.LengthTicks = 10;
            sb.ProjectStartTick = gap ? 11 : 10;
            sb.LengthTicks = 100;
            sa.Notes.Clear();
            sb.Notes.Clear();
            sb.OpaqueEvents.Clear();
            sb.ChannelEvents.Clear();
            var original = Add(sa, p, 9, 11, 73);
            Add(sb, p, 0, 1, 65);
            var other = new MidiChannelRoot(p) { Name = "Independent", RoutingMode = MidiChannelRootRoutingMode.Fixed,
                FixedZeroBasedPort = 1, FixedZeroBasedChannel = 7 };
            p.MidiChannelRoots.Add(other);
            var c = new PureMidiTrack(p) { Name = "Other", MidiChannelRootId = other.Id };
            var sc = new MidiSegment(p) { LengthTicks = 110 };
            Add(sc, p, 9, 11, 32);
            c.Segments.Add(sc);
            p.PureMidiTracks.Add(c);
            p.ArrangementTracks.Insert(0, new(ArrangementTrackKind.PureMidiTrack, c.Id));
            using var pack = paged ? Page(p, Path.Combine(dir.FullName, "clip.mpk")) : null;
            using MidoraCompiler compiler = new();

            foreach (bool includeA in new[] { true, false, true })
            {
                var result = Crop(compiler, p, 22, includeA ? null : [b.Id, c.Id]);
                var exported = Encode(result);
                Assert.True(exported.Succeeded, string.Join("; ", exported.Diagnostics));
                var file = StandardMidiFile.ParseType0Or1(exported.FileBytes).Tracks;
                Assert.Equal(includeA ? 4 : 3, file.Count);
                var rows = result.QueryEventPages(22, 96).SelectMany(page => page.Items)
                    .Where(e => e.Role == CanonicalEventRole.RangeRestore).ToArray();
                Assert.All(rows, e => Assert.Equal(e.ZeroBasedChannel == 7 ? c.Id : b.Id, e.ExportTrackId));
                Assert.Contains(file[1].Events, e => e.Tick == 0 && e.Message.Equals(MidiMessage.ControlChange(7, 11, 32)));
                if (includeA) Assert.Equal(0, file[2].EndTick);
                Assert.Equal(74, file[^1].EndTick);
                bool expected = includeA && !gap;
                Assert.Equal(expected, file[^1].Events.Any(e => e.Tick == 0 && e.Message.Equals(MidiMessage.ControlChange(9, 11, 73))));
                Assert.Equal(expected ? 1 : 0, rows.Count(e => e.Source.TrackId == a.Id
                    && e.Source.DirectMidiObjectId == original.Id && e.ExportTrackId == b.Id));
            }
        }
        finally { dir.Delete(true); }
    }
}
