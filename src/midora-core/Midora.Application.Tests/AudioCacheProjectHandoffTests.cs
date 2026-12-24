using Midora.Audio;
using Midora.Domain;
using Midora.Playback;

namespace Midora.Application.Tests;

public sealed class AudioCacheProjectHandoffTests
{
    [Fact]
    public async Task ReaderArrivingAfterCompactionWasClaimedOnlyLeasesTheReplacement()
    {
        // Test-only barriers; no timing hook in production and no large dead Pack needed.
        static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(instance)!;

        var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, ".tmp",
            $"journal-compact-{Guid.NewGuid():N}"));
        try
        {
            using var store = new AudioCacheSessionStore(root.FullName, 4096);
            string a = new('a', 64), b = new('b', 64), c = new('c', 64);
            byte[] original = [11, 12, 13, 14];
            store.RegisterReusableGenerations([new("retired", a), new("live", b)]);
            using var spool = store.CreateRecoverySpool(0);
            string directory = spool.CreateJournalDirectory();
            using (var writer = new AudioCachePackJournalWriter(directory))
            {
                writer.WriteBlock(a, 0, 1, original.Length, original);
                writer.WriteBlock(b, 0, 1, original.Length, original);
                writer.Complete();
            }
            store.AdoptReusableAudioPackJournals(spool, directory, [a, b]);
            using var first = store.AcquireReusableReadLease([b])!;
            string priorPath = first.Entries[b].Extents[0].Path;
            store.RegisterReusableGeneration("retired", c);
            Assert.True(store.TryCompactReusable(true, TimeSpan.Zero));
            Assert.True(store.GetSnapshot().CompactionPending);

            var pack = Field<AudioCachePackStore>(store, "_packStore");
            var gate = Field<object>(store, "_sync");
            using var entered = new ManualResetEventSlim();
            Task<ReusableAudioReadLease?> reader;
            var timeout = TimeSpan.FromSeconds(5);
            lock (Field<object>(pack, "_sync"))
            {
                first.Dispose();
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    lock (gate) return Field<bool>(store, "_compactionInProgress");
                }, timeout));

                // The publisher has checked for leases, but cannot yet take the Pack lock.
                reader = Task.Run(() =>
                {
                    lock (gate)
                    {
                        entered.Set();
                        return store.AcquireReusableReadLease([b]);
                    }
                });
                Assert.True(entered.Wait(timeout));
                // A waiting reader must yield the session lock to the publisher.
                Assert.True(Monitor.TryEnter(gate, timeout));
                try { Assert.False(reader.IsCompleted); }
                finally { Monitor.Exit(gate); }
                Assert.True(File.Exists(priorPath));
                // Run the actual swap under the same lock, at a test-sized threshold.
                // The queued pass will see no dead records and wake the waiting reader.
                Assert.True(pack.TryCompact(true, TimeSpan.Zero, 1, 0.01, 0));
                Assert.False(File.Exists(priorPath));
                Assert.False(reader.IsCompleted);
            }
            using var next = await reader.WaitAsync(timeout);
            Assert.NotNull(next);
            string current = next.Entries[b].Extents[0].Path;
            Assert.NotEqual(priorPath, current);
            Assert.True(File.Exists(current));
            Assert.False(store.TryReadReusable(a, out _));
            Assert.True(store.TryReadReusable(b, out var read));
            Assert.Equal(original, read);
            Assert.Equal(0, store.GetSnapshot().DeadReusableBytes);
            Assert.Equal(new ReusableBudget(AudioCachePackStore.ComputeRecordLength(original.Length), 0, 4096),
                store.ReadSharedBudget());
            store.Dispose();
            Assert.True(File.Exists(current));
            next.Dispose();
            Assert.False(File.Exists(current));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("current")]
    [InlineData("replace")]
    [InlineData("late-failure")]
    [InlineData("closed")]
    public async Task DelayedJournalCanOnlyAffectItsOriginalActiveSession(string mode)
    {
        var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, ".tmp",
            $"journal-project-{Guid.NewGuid():N}"));
        try
        {
            using var session = new ProjectCompilationSession(new MidoraProject(192));
            string key = AudioCacheSessionStore.ComputeKey([10, 23]);
            _ = session.ConfigureAudioCache(root.FullName, 4096);
            var original = session.AudioCacheSnapshot!.Value;
            using var spool = session.CreateSparseTransientAudioSpool(0);
            string directory = spool.CreateJournalDirectory();
            byte[] data = [1, 2, 3, 4];
            using (var writer = new AudioCachePackJournalWriter(directory))
            {
                writer.WriteBlock(key, 0, 1, data.Length, data);
                writer.Complete();
            }
            using var entered = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            AudioCacheWarning activeWarning = session.AudioCacheWarning;
            var delayed = Task.Run(() => session.AdoptReusableAudioPackJournals(
                spool, directory, new PendingKey(key, entered, resume)));
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
                // Directory preparation must not monopolize the Project lock.
                await Task.Run(() =>
                {
                    switch (mode)
                    {
                        case "closed":
                            session.Dispose();
                            break;
                        case "replace":
                        case "late-failure":
                            _ = session.ConfigureAudioCache(root.FullName, 8192);
                            Assert.NotEqual(original.SessionPath, session.AudioCacheSnapshot!.Value.SessionPath);
                            Assert.True(session.PublishReusableAudio(key, [42]).Published);
                            activeWarning = session.AudioCacheWarning;
                            if (mode == "late-failure")
                                File.Delete(Path.Combine(directory, AudioCacheJournalDirectory.Name));
                            break;
                        default:
                            Assert.Equal(original.SessionPath, session.AudioCacheSnapshot!.Value.SessionPath);
                            break;
                    }
                }).WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(Directory.Exists(directory));
            }
            finally
            {
                resume.Set();
                await delayed.WaitAsync(TimeSpan.FromSeconds(5));
            }
            Assert.False(Directory.Exists(directory));
            if (mode != "current") Assert.False(Directory.Exists(original.SessionPath));
            if (mode == "closed") return;

            var snapshot = session.AudioCacheSnapshot!.Value;
            Assert.Equal(activeWarning, session.AudioCacheWarning);
            Assert.Equal(AudioCacheRetentionState.Enabled, snapshot.RetentionState);
            Assert.Equal(0, snapshot.TransientBytes);
            Assert.Equal(mode == "current" ? 1 : 0, snapshot.JournalPublishedEntryCount);
            Assert.True(session.TryReadReusableAudio(key, out byte[] result));
            Assert.Equal(mode == "current" ? data : new byte[] { 42 }, result);
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class PendingKey(string key, ManualResetEventSlim entered, ManualResetEventSlim resume)
        : IReadOnlyCollection<string>
    {
        public int Count => 1;

        public IEnumerator<string> GetEnumerator()
        {
            entered.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
            yield return key;
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
