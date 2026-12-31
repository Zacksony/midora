using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed partial class PureMidiBoundaryProjectionTests
{
    // Independent receiver over the wire stream. Do not call the production
    // preset latch, interval finder or page index to derive expectations.
    private static CanonicalMidiPresetReference[] Sounding(CanonicalCompiledResult result)
    {
        Assert.True(result.IsConsumable, string.Join("; ", result.Diagnostics));
        byte[] pending = new byte[256], active = new byte[256], programs = new byte[256];
        HashSet<CanonicalMidiPresetReference> keys = [];
        foreach (CanonicalMidiEvent e in result.QueryEventPages(result.StartTick, result.EndTick)
            .SelectMany(page => page.Items))
        {
            int unit = e.ZeroBasedPort * 16 + e.ZeroBasedChannel;
            if (e.Message.MessageType == MidiMessageType.ProgramChange)
            {
                programs[unit] = e.Message.Byte1;
                active[unit] = pending[unit];
            }
            if (e.Message.MessageType == MidiMessageType.ControlChange && e.Message.Byte1 == 0)
                pending[unit] = e.Message.Byte2;
            if (e.Message.MessageType == MidiMessageType.NoteOn && e.Message.Byte2 != 0)
                keys.Add(new(e.ZeroBasedPort, e.ZeroBasedChannel, active[unit], programs[unit]));
        }
        return keys.OrderBy(k => k.ZeroBasedPort).ThenBy(k => k.ZeroBasedChannel)
            .ThenBy(k => k.Bank).ThenBy(k => k.Program).ToArray();
    }

    [Theory]
    [InlineData(12, false)]
    [InlineData(27, true)]
    [InlineData(31, false)]
    [InlineData(52, true)]
    public void PresetIndexMatchesEveryOnsetIncludingSameTickOrderOffsetsAndOverlays(int seed, bool raw)
    {
        using var project = Create(seed, raw);
        using MidoraCompiler compiler = new();
        project.GlobalResetDefaults.Controllers[0] = 23;
        project.GlobalResetDefaults.Program = 6;
        Random random = new(seed);
        foreach (var track in project.PureMidiTracks)
        foreach (var s in track.Segments)
        {
            if (seed > 28 && s.ProjectStartTick > 0) s.ProjectStartTick += 10;
            for (int j = 0; j < 34; j++)
            {
                bool bank = j % 3 == 0;
                s.ChannelEvents.Add(new(project)
                {
                    Tick = random.Next(8, 63), Order = random.Next(0, 40),
                    Kind = bank ? DirectMidiChannelEventKind.ControlChange : DirectMidiChannelEventKind.ProgramChange,
                    Data1 = bank ? 0 : random.Next(0, 11), Data2 = bank ? random.Next(0, 7) : 0
                });
            }
        }
        var cuts = new[] { (0, 112), (0, 1), (1, 30), (12, 31), (29, 30), (30, 31),
            (44, 80), (50, 95), (60, 61), (67, 107), (90, 110) };
        CanonicalCompiledResult Range((int Start, int End) range) => compiler.CompileFull(project, new()
        {
            StartTick = range.Start, EndTick = range.End, Purpose = CompilationPurpose.Playback
        });
        var oracle = cuts.Select(cut => Sounding(Range(cut))).ToArray();
        var dir = Directory.CreateTempSubdirectory("midora-presets-");
        try
        {
            using var pack = Page(project, Path.Combine(dir.FullName, "source.mpk"));
            var frozen = Range(cuts[0]);
            Assert.True(frozen.HasPagedPureMidiEvents);
            for (int pass = 0; pass < 3; pass++)
            {
                for (int i = 0; i < cuts.Length; i++)
                {
                    var result = Range(cuts[i]);
                    var actual = result.PureMidiPresetReferences;
                    if (pass == 0) Assert.Equal(oracle[i], actual);
                    Assert.Equal(Sounding(result), actual);
                }
                var edited = project.PureMidiTracks[0].Segments[0];
                if (pass == 0)
                {
                    edited.Notes.Remove(edited.Notes.First());
                    edited.Notes.First().StartTick = 40;
                    edited.Notes.Add(new(project) { StartTick = 40, LengthTicks = 3, Key = 67, NoteOnVelocity = 78, NoteOnOrder = 17 });
                    edited.ChannelEvents.Single(v => v.Kind == DirectMidiChannelEventKind.ControlChange
                        && v.Data1 == 11).Data2 = 29;
                }
                else if (pass == 1)
                {
                    edited.ChannelEvents.First(v => v.Kind == DirectMidiChannelEventKind.ProgramChange).Data1 = 106;
                    edited.ChannelEvents.First(v => v.Kind == DirectMidiChannelEventKind.ControlChange && v.Data1 == 0).Data2 = 54;
                }
            }
            Assert.Equal(oracle[0], frozen.PureMidiPresetReferences);
            Assert.Equal(oracle[0], Sounding(frozen));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(2047)]
    [InlineData(2048)]
    [InlineData(2049)]
    [InlineData(65537)]
    public void DenseProgramChangesHaveBoundedMetadataAndNeverRescanACutPrefix(int count)
    {
        using MidoraProject project = new(480);
        MidiChannelRoot root = new(project) { Name = "Root" };
        project.MidiChannelRoots.Add(root);
        PureMidiTrack track = new(project) { Name = "Direct", MidiChannelRootId = root.Id };
        project.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
        project.PureMidiTracks.Add(track);
        MidiSegment s = new(project) { LengthTicks = 100 };
        track.Segments.Add(s);
        var dir = Directory.CreateTempSubdirectory("midora-preset-limit-");
        try
        {
            using PureMidiContentPackWriter writer = new(Path.Combine(dir.FullName, "source.mpk"));
            for (int i = 0; i < count - 2; i++)
                writer.AddChannelEvent(s.Id, new(project.AllocateStableId(), 5,
                    DirectMidiChannelEventKind.ProgramChange, i % 120, 0, i));
            writer.AddChannelEvent(s.Id, new(project.AllocateStableId(), 6,
                DirectMidiChannelEventKind.ControlChange, 0, 8, count));
            writer.AddNote(s.Id, new(project.AllocateStableId(), 8, 8, 60, 100, 1, count + 10, count + 11));
            writer.AddChannelEvent(s.Id, new(project.AllocateStableId(), 10,
                DirectMidiChannelEventKind.ProgramChange, 123, 0, count + 11));
            writer.AddNote(s.Id, new(project.AllocateStableId(), 10, 8, 62, 100, 1, count + 11, count + 12));
            using var pack = writer.Complete();
            s.AttachPagedContent(pack.GetSegmentSource(s.Id));
            using MidoraCompiler compiler = new();
            var full = compiler.CompileFull(project);
            Assert.Equal(Sounding(full), full.PureMidiPresetReferences);
            Assert.Equal(count > 2048 ? count : 0, compiler.ChannelHistory.PresetFallbackRecords);

            var cut = compiler.CompileFull(project, new() { StartTick = 8, EndTick = 40 });
            Assert.Equal(Sounding(cut), cut.PureMidiPresetReferences);
            Assert.Equal([(0, (count - 3) % 120), (8, 123)],
                cut.PureMidiPresetReferences.Select(p => ((int)p.Bank, (int)p.Program)));
            Assert.Equal(count > 2048 ? 1 : 0, compiler.ChannelHistory.PresetFallbackRecords);
            Assert.Equal(0, compiler.ChannelHistory.BuiltRecords);
            Assert.InRange(compiler.ChannelHistory.PresetEndpointQueries, 1, 2);
            var tail = compiler.CompileFull(project, new() { StartTick = 11, EndTick = 60 });
            Assert.True(tail.IsConsumable);
            Assert.Empty(tail.PureMidiPresetReferences);
            Assert.Equal(0, compiler.ChannelHistory.PresetFallbackRecords);
            Assert.Equal(0, compiler.ChannelHistory.PresetEndpointQueries);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(2000, 2, false)]
    [InlineData(130, 2048, true)]
    public void ManyIntervalsHaveOneAggregatePresetBudgetAndDoNotRescanEndedSegments(
        int count, int programs, bool gap)
    {
        using MidoraProject project = new(480);
        MidiChannelRoot root = new(project) { Name = "Root" };
        project.MidiChannelRoots.Add(root);
        PureMidiTrack track = new(project) { Name = "Intervals", MidiChannelRootId = root.Id };
        project.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
        project.PureMidiTracks.Add(track);
        var dir = Directory.CreateTempSubdirectory("midora-contiguous-");
        try
        {
            using var writer = new PureMidiContentPackWriter(Path.Combine(dir.FullName, "source.mpk"));
            for (int i = 0; i < count; i++)
            {
                var s = new MidiSegment(project) { ProjectStartTick = i * (gap ? 6 : 5), LengthTicks = 5 };
                track.Segments.Add(s);
                writer.AddChannelEvent(s.Id, new(project.AllocateStableId(), 0,
                    DirectMidiChannelEventKind.ControlChange, 0, i / 128, 0));
                for (int j = 1; j < programs; j++)
                    writer.AddChannelEvent(s.Id, new(project.AllocateStableId(), 1,
                        DirectMidiChannelEventKind.ProgramChange, i % 128, 0, j));
                writer.AddNote(s.Id, new(project.AllocateStableId(), 2, 2, 60, 90, 0, 2, 3));
            }
            using var pack = writer.Complete();
            foreach (var s in track.Segments) s.AttachPagedContent(pack.GetSegmentSource(s.Id));
            using var compiler = new MidoraCompiler();
            for (int pass = 0; pass < 2; pass++)
            {
                var result = compiler.CompileFull(project);
                Assert.True(result.IsConsumable, string.Join("; ", result.Diagnostics));
                var stats = compiler.ChannelHistory;
                Assert.Equal(Enumerable.Range(0, count),
                    result.PureMidiPresetReferences.Select(x => x.Bank * 128 + x.Program));
                Assert.InRange(stats.PresetIndexBytes, 0, 8 * 1024 * 1024);
                // The first 0/0 is already active. As an independent interval
                // it needs no lookup. In a connected interval every segment
                // is visited once when active and retired at most once.
                Assert.Equal(gap ? count - 1 : count * 2L - 1, stats.PresetCandidateVisits);
                if (gap)
                {
                    Assert.InRange(stats.PresetIndexBytes, 7 * 1024 * 1024, 8 * 1024 * 1024);
                    Assert.Equal(3 * 2048, stats.PresetFallbackRecords);
                }
                else Assert.Equal(4000, stats.PresetFallbackRecords);
                if (pass > 0) Assert.Equal(0, stats.BuiltRecords);
            }
        }
        finally { dir.Delete(true); }
    }
}
