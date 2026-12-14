using Midora.Application.MusicClipboard;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Theory]
    [InlineData("FirstPage", 112)]
    [InlineData("Flushed", 39)]
    [InlineData("Verified", 112)]
    public void StorageFailureDuringCutPreservesOldGenerationAndReclaimsPreparation(string when, int win32)
    {
        using Song original = new(), source = new();
        var before = Send(original, original.DirectNotes, original.Note());
        var id = source.Note(key: 74);
        using var paths = new MusicSlotFiles(_paths);
        var failing = new MusicSlot(_paths)
        {
            Checkpoint = stage =>
            {
                if (stage.ToString() == when)
                    throw new IOException("Simulated storage failure", unchecked((int)0x80070000) | win32);
            }
        };
        var error = Assert.Throws<IOException>(() => CutRequest(source, source.DirectNotes, id).Publish(failing));
        Assert.Equal(win32, error.HResult & 65535);
        Assert.Equal(before, _slot.Query());
        Assert.Empty(source.Doc.History);
        Assert.Equal(id, Assert.Single(CurrentMidi(source).Notes).Id);
        Assert.Empty(Directory.EnumerateFiles(paths.Work));
        Assert.Equal(before.Bytes, new FileInfo(Assert.Single(Directory.EnumerateFiles(paths.Data, "*.music"))).Length);
    }

    [Fact]
    public void FormalReaderAndReservationShareOneBudgetEvenAfterExplicitClear()
    {
        using Song a = new(), b = new();
        var aId = a.Note();
        var bId = b.Note();
        var first = Send(a, a.DirectNotes, aId);
        using var paths = new MusicSlotFiles(_paths);
        var single = new MusicSlot(_paths, first.Bytes);
        var pair = new MusicSlot(_paths, 2 * first.Bytes);
        using (var held = _slot.Acquire(first.Change))
        {
            Assert.Throws<IOException>(() => CutRequest(b, b.DirectNotes, bId).Publish(single));
            Assert.Equal(first, _slot.Query());
            using var copy = CopyRequest(b, b.DirectNotes, bId).Publish(pair);
            Assert.Equal(MusicOutcome.Copied, copy.Complete(b.Doc).Outcome);
            Assert.Equal(2 * first.Bytes, Directory.EnumerateFiles(paths.Data, "*.music").Sum(p => new FileInfo(p).Length));
            var replacement = pair.Query();
            Assert.False(pair.Clear(first.Change));
            Assert.True(pair.Clear(replacement.Change));
            Assert.Throws<IOException>(() => CutRequest(b, b.DirectNotes, bId).Publish(single));
            Assert.True(single.Query().Empty);
            Assert.Empty(b.Doc.History);
            Assert.Empty(Directory.EnumerateFiles(paths.Work));
        }
        using var success = CopyRequest(b, b.DirectNotes, bId).Publish(single);
        Assert.Equal(MusicOutcome.Copied, success.Complete(b.Doc).Outcome);
        Assert.Single(Directory.EnumerateFiles(paths.Data, "*.music"));
    }
}
