using Midora.AudioDevice;

namespace Midora.Audio.Bass;

internal sealed class AudioSegmentCacheStaging : IDisposable
{
    private readonly Entry[] _entries;
    private ReusableAudioReadLease? _readLease;
    private AudioCacheSessionStore.AudioRecoverySpool? _spool;
    private string? _journalDirectory;

    private AudioSegmentCacheStaging(
        MidiRenderPlan plan,
        AudioCacheSessionStore.AudioRecoverySpool spool,
        Entry[] entries,
        ReusableAudioReadLease? readLease,
        string? readManifestPath,
        string? journalDirectory)
    {
        Plan = plan;
        _spool = spool;
        FilePath = spool.Path;
        _entries = entries;
        _readLease = readLease;
        ReadManifestPath = readManifestPath;
        _journalDirectory = journalDirectory;
    }

    public MidiRenderPlan Plan { get; }
    public string FilePath { get; }
    public string? ReadManifestPath { get; }

    public static AudioSegmentCacheStaging? Create(
        MidiRenderPlan plan,
        IAudioPcmCacheSessionAccess? cache,
        string soundFontSetCacheIdentity,
        string nativeDirectory,
        int maximumSampleVoicesPerUnitStream,
        string manifestDirectory)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (cache is null || plan.Segments.IsEmpty
            || cache.AudioCacheSnapshot?.RetentionState
                == AudioCacheRetentionState.DisabledByPreference)
        {
            return null;
        }

        AudioUnitCacheStaging.ValidateSoundFontSetCacheIdentity(soundFontSetCacheIdentity);
        string nativeIdentity = AudioUnitCacheStaging.ComputeNativeIdentity(nativeDirectory);
        AudioFormat format = new(plan.SampleRate, 2, AudioSampleFormat.Float32);
        bool retentionEnabled = cache.AudioCacheSnapshot?.RetentionState
            == AudioCacheRetentionState.Enabled;
        bool usePackJournal = retentionEnabled
            && cache.SupportsReusableAudioPackJournals;
        HashSet<int> bypassedCacheOwnerSourceIndices =
            ResolveInitiallyBypassedCacheOwnerSourceIndices(plan);
        string[] keys = new string[plan.Segments.Length];
        AudioCacheGenerationBinding[] generations =
            new AudioCacheGenerationBinding[plan.Segments.Length];
        int keyIndex = 0;
        foreach (MidiSegmentRenderPlan segment in plan.Segments)
        {
            string key = MidiSegmentPcmCacheKey.Create(
                segment,
                plan.SampleRate,
                soundFontSetCacheIdentity,
                nativeIdentity,
                maximumSampleVoicesPerUnitStream);
            keys[keyIndex++] = key;
            generations[keyIndex - 1] = new(
                $"segment:{segment.TrackId}:{segment.SegmentId}",
                key);
        }
        cache.RegisterReusableAudioGenerations(generations);
        ReusableAudioReadLease? readLease = cache.AcquireReusableAudioReadLease(keys);
        long stagingByteLength = 0;
        for (int index = 0; index < plan.Segments.Length; index++)
        {
            MidiSegmentRenderPlan segment = plan.Segments[index];
            if (!usePackJournal
                && (readLease?.Entries.TryGetValue(
                    keys[index],
                    out ReusableAudioReadEntry? directEntry) != true
                    || directEntry!.PayloadLength != segment.PcmPayloadByteCount))
            {
                stagingByteLength = checked(
                    stagingByteLength + segment.PcmPayloadByteCount);
            }
        }
        List<ReusableAudioReadEntry> directEntries = [];
        AudioCacheSessionStore.AudioRecoverySpool spool =
            CreateSpool(cache, readLease, stagingByteLength);
        List<Entry> entries = [];
        MidiSegmentRenderPlan[] segments = new MidiSegmentRenderPlan[plan.Segments.Length];
        try
        {
            FileStream staging = (FileStream)spool.Stream;
            byte[] headerBuffer = new byte[AudioPcmCachePayload.HeaderByteCount];
            long nextPayloadOffset = 0;
            for (int index = 0; index < segments.Length; index++)
            {
                MidiSegmentRenderPlan segment = plan.Segments[index];
                string key = keys[index];
                long payloadOffset = nextPayloadOffset;
                long expectedLength = segment.PcmPayloadByteCount;
                ReusableAudioReadEntry? directEntry = null;
                bool directHit = readLease is not null
                    && readLease.Entries.TryGetValue(key, out directEntry)
                    && directEntry.PayloadLength == expectedLength;
                bool hit = directHit;
                long copiedLength = 0;
                if (!directHit && !retentionEnabled)
                {
                    hit = cache.TryCopyReusableAudio(key, staging, out copiedLength);
                }
                if (!directHit && hit && !ValidateCopiedPayload(
                    staging,
                    payloadOffset,
                    copiedLength,
                    expectedLength,
                    format,
                    segment.FrameCount))
                {
                    cache.InvalidateReusableAudio(key);
                    hit = false;
                }
                if (directHit)
                {
                    directEntries.Add(directEntry!);
                }
                if (directHit)
                {
                    // Direct Pack hits have no payload in the transient spool.
                    // The unique negative binding is used only as Segment
                    // identity by the read-ahead schedule.
                    long directBinding = -2;
                    segments[index] = Clone(segment, key, directBinding, true);
                    entries.Add(new(
                        key,
                        directBinding,
                        expectedLength,
                        segment.EndFrame,
                        true,
                        PublishEligible: false));
                    continue;
                }
                nextPayloadOffset = checked(nextPayloadOffset + expectedLength);
                staging.Position = payloadOffset;
                if (!hit && !retentionEnabled)
                {
                    staging.Position = payloadOffset;
                    staging.SetLength(payloadOffset);
                    segments[index] = Clone(segment, null, -1, false);
                    continue;
                }
                if (!hit && !usePackJournal)
                {
                    staging.Position = payloadOffset;
                    staging.SetLength(payloadOffset);
                    Span<byte> header = headerBuffer;
                    header.Clear();
                    AudioPcmCachePayload.WriteHeader(header, format, segment.FrameCount);
                    staging.Write(header);
                    staging.SetLength(checked(payloadOffset + expectedLength));
                }
                staging.Position = checked(payloadOffset + expectedLength);
                segments[index] = Clone(segment, key, payloadOffset, hit);
                entries.Add(new(
                    key,
                    payloadOffset,
                    expectedLength,
                    segment.EndFrame,
                    hit,
                    PublishEligible: !bypassedCacheOwnerSourceIndices.Contains(
                        segment.SourceIndex)));
            }
            staging.Flush(flushToDisk: true);
            if (entries.Count == 0)
            {
                spool.Dispose();
                readLease?.Dispose();
                return null;
            }

            MidiRenderPlan stagedPlan = new(
                plan.SampleRate,
                plan.TotalFrameCount,
                plan.Ports,
                plan.SourceIds,
                plan.InitiallyDisabledSourceIndices,
                plan.UnitFragments,
                segments,
                plan.UnitDescriptors,
                plan.EventPageProvider,
                plan.EventStreamDescriptor,
                plan.CacheSourceBindings,
                plan.ReferencedPresetKeys);
            string? readManifestPath = null;
            if (directEntries.Count != 0)
            {
                readManifestPath = Path.Combine(
                    Path.GetFullPath(manifestDirectory),
                    "segment-cache-read.marm");
                ReusableAudioReadManifest.Write(readManifestPath, directEntries);
            }
            string? journalDirectory = null;
            if (usePackJournal && entries.Any(static entry => !entry.Hit))
            {
                journalDirectory = spool.CreateJournalDirectory();
            }
            return new(
                stagedPlan,
                spool,
                entries.ToArray(),
                readLease,
                readManifestPath,
                journalDirectory);
        }
        catch
        {
            spool.Dispose();
            readLease?.Dispose();
            throw;
        }
    }

    private static AudioCacheSessionStore.AudioRecoverySpool CreateSpool(
        IAudioPcmCacheSessionAccess cache, ReusableAudioReadLease? readLease, long length)
    {
        try { return cache.CreateSparseTransientAudioSpool(length); }
        catch
        {
            readLease?.Dispose();
            throw;
        }
    }

    internal static void MarkInvalidCapture(string path, bool writeFailed, bool journaled)
    {
        try
        {
            File.WriteAllText(path + ".invalidated",
                writeFailed ? "cache-io-failure\n" : "monitoring-generation\n");
        }
        catch (Exception ex) when (journaled && AudioCacheJournalDirectory.IsFailure(ex)
            && !HasSeal(AudioCachePackJournal.GetDirectoryPath(path)))
        {
            // A full disk can also reject the warning marker. The direct
            // writer never seals a bypassed or failed generation. Its absence
            // suffices to reject it even if this last write failed.
        }
    }

    private static bool HasSeal(string journalDirectory) =>
        File.Exists(Path.Combine(journalDirectory, AudioCacheJournalDirectory.Name));

    public void PublishCompleted(
        IAudioPcmCacheSessionAccess cache,
        long completedRenderFrame)
    {
        ArgumentNullException.ThrowIfNull(cache);
        if (File.Exists(FilePath + ".invalidated"))
        {
            // Monitoring bypass is normal, a retention I/O failure isn't.
            // Never issue a warning against a replacement cache session.
            try
            {
                using var input = File.OpenRead(FilePath + ".invalidated");
                Span<byte> marker = stackalloc byte[32];
                int bytes = input.ReadAtLeast(marker, marker.Length, throwOnEndOfStream: false);
                if (marker[..bytes].SequenceEqual("monitoring-generation\n"u8)) return;
            }
            catch (Exception ex) when (AudioCacheJournalDirectory.IsFailure(ex)) { }
            _spool?.ReportJournalFailure();
            return;
        }
        if (_journalDirectory is not null && !HasSeal(_journalDirectory))
        {
            _spool?.ReportJournalFailure();
            return;
        }
        if (_entries.All(entry => !entry.PublishEligible
            || entry.Hit || entry.EndFrame > completedRenderFrame))
        {
            return;
        }
        AudioCachePublishSlice[] slices = _entries
            .Where(entry => entry.PublishEligible
                && !entry.Hit
                && entry.EndFrame <= completedRenderFrame)
            .Select(entry => new AudioCachePublishSlice(
                entry.Key,
                entry.PayloadOffset,
                entry.PayloadLength))
            .ToArray();
        if (slices.Length == 0)
        {
            return;
        }
        AudioCacheSessionStore.AudioRecoverySpool? spool =
            Interlocked.Exchange(ref _spool, null);
        if (spool is null)
        {
            return;
        }
        string? journalDirectory = Interlocked.Exchange(ref _journalDirectory, null);
        if (journalDirectory is not null)
        {
            try
            {
                spool.ExpectedLengths = slices.ToDictionary(
                    static slice => slice.Key, static slice => slice.PayloadLength, StringComparer.Ordinal);
                cache.AdoptReusableAudioPackJournals(spool, journalDirectory, spool.ExpectedLengths.Keys);
            }
            finally { spool.Dispose(); }
            return;
        }
        cache.QueueReusableAudioBatch(spool, slices);
    }

    public void Dispose()
    {
        ReusableAudioReadLease? lease = Interlocked.Exchange(ref _readLease, null);
        if (lease is not null)
        {
            try
            {
                if (ReadManifestPath is not null)
                    ConsumeCorruptionReport(lease, ReadManifestPath + ReusableAudioReadManifest.CorruptionSuffix);
            }
            finally { lease.Dispose(); }
        }
        AudioCacheSessionStore.AudioRecoverySpool? spool =
            Interlocked.Exchange(ref _spool, null);
        spool?.Dispose();
        _journalDirectory = null;
        TryDelete(FilePath + ".invalidated");
    }

    private static void ConsumeCorruptionReport(ReusableAudioReadLease lease, string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            AudioCacheJournalDirectory.CheckFile(path);
            using var marker = File.OpenRead(path);
            if (marker.Length != 32) return;
            Span<byte> key = stackalloc byte[32];
            marker.ReadExactly(key);
            lease.IsolateCorruptPack(Convert.ToHexStringLower(key));
        }
        catch (Exception ex) when (AudioCacheJournalDirectory.IsFailure(ex)) { }
        finally { TryDelete(path); }
    }

    private static MidiSegmentRenderPlan Clone(
        MidiSegmentRenderPlan value,
        string? cacheKey,
        long cacheOffset,
        bool cacheHit) => new(
            value.TrackId,
            value.SegmentId,
            value.SourceIndex,
            value.StartFrame,
            value.EndFrame,
            value.SemanticFingerprint,
            cacheKey,
            cacheOffset,
            cacheHit);

    private static bool ValidateCopiedPayload(
        FileStream staging,
        long payloadOffset,
        long copiedLength,
        long expectedLength,
        AudioFormat format,
        long expectedFrameCount)
    {
        if (copiedLength != expectedLength)
        {
            return false;
        }
        long end = staging.Position;
        try
        {
            staging.Position = payloadOffset;
            Span<byte> header = stackalloc byte[AudioPcmCachePayload.HeaderByteCount];
            staging.ReadExactly(header);
            return AudioPcmCachePayload.ValidateHeader(header, format) == expectedFrameCount;
        }
        catch (InvalidDataException)
        {
            return false;
        }
        finally
        {
            staging.Position = end;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static HashSet<int> ResolveInitiallyBypassedCacheOwnerSourceIndices(
        MidiRenderPlan plan)
    {
        HashSet<int> bypassed = [.. plan.InitiallyDisabledSourceIndices.ToArray()];
        MidiRenderCacheSourceBinding[] bindings = plan.CacheSourceBindings.ToArray();
        bool changed;
        do
        {
            changed = false;
            foreach (MidiRenderCacheSourceBinding binding in bindings)
            {
                if (bypassed.Contains(binding.SourceIndex))
                {
                    changed |= bypassed.Add(binding.CacheOwnerSourceIndex);
                }
            }
        }
        while (changed);
        return bypassed;
    }

    private readonly record struct Entry(
        string Key,
        long PayloadOffset,
        long PayloadLength,
        long EndFrame,
        bool Hit,
        bool PublishEligible);
}
