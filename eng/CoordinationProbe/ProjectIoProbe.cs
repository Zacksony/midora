using System.Diagnostics;
using Midora.Domain;
using Midora.Persistence;

namespace Midora.CoordinationProbe;

internal static class ProjectIoProbe
{
    internal static async Task<int> RunAsync(Fixtures files)
    {
        using var process = Process.GetCurrentProcess();
        using var guard = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var watch = new Timer(_ =>
        {
            process.Refresh();
            if (process.PrivateMemorySize64 >= 8L << 30 ||
                GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < (1L << 30))
                guard.Cancel();
        }, null, 0, 250);
        var token = guard.Token;
        var packages = new MidoraProjectPackageV1("1.0.0");
        Console.WriteLine("rows pass bytes readMs editMs inspectMs saveMs allocatedMiB privateMiB peakWorkingMiB handles");
        foreach (int count in new[] { 0, 1, 4095, 4096, 4097, 400_000, 1_000_000 })
        {
            token.ThrowIfCancellationRequested();
            files.Verify();
            using (var seed = new MidoraProject(480))
            {
                var root = new MidiChannelRoot(seed) { Name = "Root" };
                var track = new PureMidiTrack(seed) { Name = "Test", MidiChannelRootId = root.Id };
                var segment = new MidiSegment(seed) { LengthTicks = checked(4L * count + 10) };
                track.Segments.Add(segment);
                seed.MidiChannelRoots.Add(root);
                seed.PureMidiTracks.Add(track);
                seed.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
                segment.Notes.AddRange(Enumerable.Range(0, count).Select(i =>
                {
                    if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                    return new DirectMidiNote(seed)
                    {
                        Key = i % 128, NoteOnVelocity = 100, LengthTicks = 5,
                        StartTick = 4L * i, NoteOnOrder = 2 * i, NoteOffOrder = 2 * i + 1
                    };
                }));
                await packages.SaveCopyAsync(seed, files.P, cancellationToken: token);
            }
            for (int pass = 1; pass <= 3; pass++)
            {
                long allocated = GC.GetTotalAllocatedBytes();
                var clock = Stopwatch.StartNew();
                await using (var plain = await packages.OpenAsync(files.P, token))
                    Verify(plain, count);
                double plainMs = clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                double openMs, saveMs;
                await using (var opened = await packages.OpenForEditingAsync(files.P, token))
                {
                    openMs = clock.Elapsed.TotalMilliseconds;
                    Verify(opened, count);
                    clock.Restart();
                    await packages.SaveCoreAsync(opened.Project, opened.Presentation, files.P, opened.FileInformation,
                        null, true, true, null, token, ProjectFileSession.For(opened.Project));
                    saveMs = clock.Elapsed.TotalMilliseconds;
                }
                clock.Restart();
                var observed = await ProjectSaveTarget.InspectAsync(files.P, token);
                double inspectMs = clock.Elapsed.TotalMilliseconds;
                process.Refresh();
                Console.WriteLine(FormattableString.Invariant(
                    $"{count} {pass} {observed.Length} {plainMs:F2} {openMs:F2} {inspectMs:F2} {saveMs:F2} {(GC.GetTotalAllocatedBytes()-allocated)/1048576d:F2} {process.PrivateMemorySize64/1048576d:F1} {process.PeakWorkingSet64/1048576d:F1} {process.HandleCount}"));
            }
            await using var result = await packages.OpenAsync(files.P, token);
            Verify(result, count);
            File.Delete(files.P);
        }
        return 0;
    }

    private static void Verify(MidoraProjectOpenResultV1 result, int count)
    {
        var notes = result.Project.PureMidiTracks.Single().Segments.Single().Notes;
        if (notes.Count != count || (count > 0 && notes[count - 1].StartTick != 4L * (count - 1)))
            throw new InvalidDataException("Synthetic notes did not round-trip.");
    }
}
