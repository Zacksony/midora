using Midora.Domain;
using Midora.Midi;

namespace Midora.Application.Tests;

public sealed partial class MidiImportFidelityTests
{
    [Fact]
    public void DeepFifoAcrossPageBoundariesReusesSpilledBlocksAndPreservesEndOrder()
    {
        const int count = PureMidiContentPackWriter.MaximumPageRecordCount + 457;
        static IEnumerable<StandardMidiFileEvent> Stream()
        {
            yield return StandardMidiFileEvent.Text(0, 3, "Test");
            yield return StandardMidiFileEvent.Text(0, 1, "Text before addresses");
            yield return StandardMidiFileEvent.SystemExclusive(0, Convert.FromHexString(Xg[6..]));
            for (int i = 0; i < count; i++)
                yield return StandardMidiFileEvent.ChannelVoice(i, MidiMessage.NoteOn(7, 55, (byte)(i % 127 + 1)));
            for (int i = 0; i < count; i++)
            {
                yield return StandardMidiFileEvent.ChannelVoice(i + count, MidiMessage.NoteOff(7, 55, (byte)(i % 128)));
                yield return StandardMidiFileEvent.ChannelVoice(i + count, MidiMessage.NoteOn(7, 55, 4));
            }
        }
        var bytes = StandardMidiFile.EncodeType1(480, [new StandardMidiFileTrack(count * 2 - 1, Stream())]);
        var a = Read(bytes, false);
        using var memory = a.Project;
        var b = Read(bytes, true);
        using var disk = b.Project;
        Assert.Equal(a.Diagnostics.ToArray(), b.Diagnostics.ToArray());
        Assert.Single(a.Diagnostics, d => d.Code.EndsWith("UNPAIRED-NOTE", StringComparison.Ordinal));
        foreach (var p in new[] { memory, disk })
        {
            var split = Segment(p, 0);
            Assert.Equal(2, split.OpaqueEvents.Count);
            Assert.Equal(count * 2 - 1, split.LengthTicks);
            var body = Segment(p, 1);
            Assert.True(body.UsesPagedContent);
            Assert.Equal(count * 2, body.LengthTicks);
            Assert.Equal(count, body.Notes.Count);
            Assert.Equal(count, body.ChannelEvents.Count);
            int i = 0;
            foreach (var n in body.Notes.EnumerateValues())
            {
                Assert.Equal((long)i, n.StartTick);
                Assert.Equal(count, n.LengthTicks);
                Assert.Equal(i % 127 + 1, n.NoteOnVelocity);
                Assert.Equal(i % 128, n.NoteOffVelocity);
                Assert.Equal(count + 3L + 2L * i++, n.NoteOffOrder);
            }
            Assert.Equal(count, i);
            int pending = 0;
            foreach (var e in body.ChannelEvents.EnumerateValues())
                Assert.Equal(count + 4L + 2L * pending++, e.Order);
            Assert.Equal(count, pending);
            var file = body.TryGetPristineContentPack()!.Path;
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(file)!, "active-notes.tmp")));
        }
    }

    private sealed class Progress(Action<MidiProjectImportProgress> report) : IProgress<MidiProjectImportProgress>
    {
        public void Report(MidiProjectImportProgress value) => report(value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailureAfterAPublishedTrackAndSpilledNotesLeavesNoCandidate(bool cancel)
    {
        var file = Smf(Name("First") + "00903C6401803C0000FF2F00",
            Name("Second") + string.Concat(Enumerable.Repeat("00903D01", 18_000)) + "00FF2F00");
        var path = Write(file);
        using var stop = new CancellationTokenSource();
        bool triggered = false;
        static IEnumerable<string> WorkFiles() => Directory.EnumerateFiles(
            Midora.Common.MidoraProgramData.Current.SessionContentDirectory,
            "active-notes.tmp", SearchOption.AllDirectories);
        var existing = Directory.Exists(Midora.Common.MidoraProgramData.Current.SessionContentDirectory)
            ? WorkFiles().ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        string? work = null;
        var progress = new Progress(p =>
        {
            if (p.Phase != MidiProjectImportPhase.ImportingEvents || p.ProcessedEventCount < 8192 || triggered) return;
            triggered = true;
            work = Path.GetDirectoryName(WorkFiles().Single(file => !existing.Contains(file)));
            if (!cancel) throw new IOException("injected failure");
            stop.Cancel();
        });
        void Import() => MidiProjectImportService.ImportFile(path, "Test", cancellationToken: stop.Token, progress: progress);
        if (cancel) Assert.ThrowsAny<OperationCanceledException>(Import);
        else Assert.Equal("injected failure", Assert.Throws<IOException>(Import).Message);
        Assert.True(triggered);
        Assert.NotNull(work);
        Assert.False(Directory.Exists(work));
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
    }

    [Fact]
    public void OversizedLateRecordReportsSourceAndRejectsCompletedEarlierTrack()
    {
        int count = PureMidiContentPackWriter.MaximumDecodedPageByteCount - 32;
        var small = new StandardMidiFileTrack(3, [StandardMidiFileEvent.ChannelVoice(1,
            MidiMessage.NoteOff(0, 11, 63))]);
        var large = new StandardMidiFileTrack(5, [StandardMidiFileEvent.SystemExclusive(3, new byte[count])]);
        var bytes = StandardMidiFile.EncodeType1(480, [small, large]);
        foreach (bool disk in new[] { true, false })
        {
            var ex = Assert.Throws<InvalidDataException>(() => Read(bytes, disk));
            Assert.Contains("MTrk 1 at byte", ex.Message);
        }
    }
}
