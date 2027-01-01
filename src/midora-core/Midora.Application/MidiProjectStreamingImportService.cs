using System.Diagnostics;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Midora.Persistence;

namespace Midora.Application;

public static partial class MidiProjectImportService
{
    private const double ScanningSourceProgressEnd = 0.15;
    private const double ImportingEventsProgressEnd = 0.95;

    public static MidiProjectImportResult ImportFile(
        string path,
        string projectName,
        IReadOnlyDictionary<byte, byte>? zeroBasedPortMapping = null,
        CancellationToken cancellationToken = default,
        IProgress<MidiProjectImportProgress>? progress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(projectName);
        using var source = new MidiImportFile(path);
        return source.Import(projectName, zeroBasedPortMapping, cancellationToken, progress);
    }

    // The window owns one of these for the whole open request, including any
    // mapping review. On rejection or cancellation the same handle is released.
    internal sealed class MidiImportFile(string path) : IDisposable
    {
        internal string SourcePath { get; } = Path.GetFullPath(path);
        private FileStream? _stream;
        private PreparedMidiImport? _plan;
        private bool _disposed;

        internal MidiProjectImportResult Import(
            string projectName,
            IReadOnlyDictionary<byte, byte>? mapping,
            CancellationToken cancellationToken,
            IProgress<MidiProjectImportProgress>? progress)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentNullException.ThrowIfNull(projectName);
            cancellationToken.ThrowIfCancellationRequested();
            _stream ??= new(SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                256 * 1024, FileOptions.SequentialScan);
            _plan ??= new(_stream, default, cancellationToken, progress);
            return _plan.Import(projectName, default, mapping, cancellationToken, progress);
        }

        public void Dispose()
        {
            _disposed = true;
            _stream?.Dispose();
            _plan = null;
        }
    }

    private sealed class PreparedMidiImport
    {
        private readonly FileStream? _file;
        private readonly StandardMidiFileStreamResult _scan;
        private readonly StreamingTrackPlan[] _tracks;
        private readonly StreamingBucket[] _buckets;
        private readonly List<MidiProjectImportDiagnostic> _diagnostics = [];
        private readonly byte[] _sourcePorts;
        private readonly TimeSpan _firstPassElapsed;
        private bool _started;

        internal PreparedMidiImport(FileStream? file, ReadOnlySpan<byte> bytes,
            CancellationToken cancellationToken, IProgress<MidiProjectImportProgress>? progress)
        {
            _file = file;
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new(MidiProjectImportPhase.ScanningSource, 0, 0, 0, file?.Length ?? bytes.Length, 0));
            Stopwatch timer = Stopwatch.StartNew();
            StreamingFirstPassVisitor firstPass = new(progress);
            _scan = Scan(bytes, firstPass, cancellationToken);
            progress?.Report(new(MidiProjectImportPhase.ScanningSource, _scan.EventCount, _scan.EventCount,
                _scan.Header.FileByteCount, _scan.Header.FileByteCount, ScanningSourceProgressEnd));
            cancellationToken.ThrowIfCancellationRequested();
            _tracks = firstPass.Tracks;
            AddStreamingTrackNameDiagnostic(_tracks, _diagnostics);
            _buckets = PlanImport(_scan.Header.Format, _tracks, _diagnostics, cancellationToken);
            _sourcePorts = _buckets.Where(b => b.HasAddress).Select(b => b.Key.SourcePort).Distinct().Order().ToArray();
            _firstPassElapsed = timer.Elapsed;
        }

        private StandardMidiFileStreamResult Scan(ReadOnlySpan<byte> bytes, IStandardMidiFileStreamVisitor visitor,
            CancellationToken cancellationToken) => _file is null
                ? StandardMidiFile.ScanMemoryType0Or1(bytes, visitor, cancellationToken)
                : StandardMidiFile.ScanType0Or1(_file, visitor, cancellationToken);

        internal MidiProjectImportResult Import(string projectName, ReadOnlySpan<byte> bytes,
            IReadOnlyDictionary<byte, byte>? mapping, CancellationToken cancellationToken,
            IProgress<MidiProjectImportProgress>? progress)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_started) throw new InvalidOperationException("This MIDI import already started its second pass.");
            Dictionary<byte, byte> portMap = ValidatePortMap(_sourcePorts, _buckets, mapping);
            _started = true;
            var scan = _scan;
            var tracks = _tracks;
            var diagnostics = _diagnostics;
            MidoraProject project = new(scan.Header.TicksPerQuarterNote);
            List<StreamingImportTarget> targets = [];
            try
            {
                // Preserve ordinary editable collections for small, already-resident inputs.
                // Bound this path by record count as well as the original byte limit.
                bool paged = _file is not null || scan.EventCount > PureMidiContentPackWriter.MaximumPageRecordCount
                    || scan.PayloadByteCount > PureMidiContentPackWriter.MaximumDecodedPageByteCount;
                using PagedImportStorage? storage = paged ? new(project, cancellationToken) : null;
                project.Metadata.ProjectName = projectName.Trim();
                ImportStreamingConductor(project, tracks, diagnostics, cancellationToken);
                CreateStreamingProjectStructure(
                    project, _buckets, portMap, storage, targets, diagnostics, cancellationToken);

                Stopwatch secondPassTimer = Stopwatch.StartNew();
                StreamingSecondPassVisitor secondPass = new(
                    project,
                    tracks,
                    targets,
                    diagnostics,
                    cancellationToken,
                    scan.EventCount,
                    scan.Header.FileByteCount,
                    progress);
                StandardMidiFileStreamResult secondScan = Scan(bytes, secondPass, cancellationToken);
                if (secondScan.Header != scan.Header
                    || secondScan.EventCount != scan.EventCount
                    || secondScan.PayloadByteCount != scan.PayloadByteCount
                    || !secondScan.Tracks.SequenceEqual(scan.Tracks))
                {
                    throw new InvalidDataException(
                        "The MIDI source changed between the two streaming import passes.");
                }
                secondPass.Complete();
                secondPassTimer.Stop();

                progress?.Report(new(
                    MidiProjectImportPhase.ValidatingProject,
                    scan.EventCount,
                    scan.EventCount,
                    scan.Header.FileByteCount,
                    scan.Header.FileByteCount,
                    0.96));

                using MidoraCompiler compiler = new();
                CanonicalCompiledResult validation = compiler.CompileFull(project, cancellationToken: cancellationToken);
                if (!validation.IsConsumable)
                {
                    string detail = string.Join(
                        Environment.NewLine,
                        validation.Diagnostics
                            .Where(value => value.Severity == DiagnosticSeverity.Error)
                            .Select(value => $"{value.Code}: {value.Message}"));
                    throw new InvalidDataException(
                        "The imported MIDI cannot form a valid Midora Project."
                        + (detail.Length == 0 ? string.Empty : Environment.NewLine + detail));
                }

                progress?.Report(new(
                    MidiProjectImportPhase.FinalizingProject,
                    scan.EventCount,
                    scan.EventCount,
                    scan.Header.FileByteCount,
                    scan.Header.FileByteCount,
                    0.98));

                cancellationToken.ThrowIfCancellationRequested();
                MidiProjectImportMetrics? metrics = _file is null ? null : new(
                    scan.Header.FileByteCount,
                    scan.EventCount,
                    scan.PayloadByteCount,
                    targets.Sum(value => value.ImportedNoteCount),
                    targets.Sum(value => value.ImportedChannelEventCount + value.ImportedOpaqueEventCount),
                    targets.Sum(value => value.ContentPack?.PageCount ?? 0),
                    targets.Sum(value => value.ContentPack is null
                        ? 0L
                        : new FileInfo(value.ContentPack.Path).Length),
                    _firstPassElapsed,
                    secondPassTimer.Elapsed,
                    GC.GetTotalMemory(forceFullCollection: false),
                    Environment.WorkingSet);
                if (_file is not null) ProjectFileSession.For(project).ProtectMidiSource(_file);
                return new(project, diagnostics.ToArray(), metrics);
            }
            catch (Exception importFailure)
            {
                List<Exception>? cleanupFailures = null;
                foreach (StreamingImportTarget target in targets)
                {
                    try
                    {
                        target.DisposePendingWriter();
                    }
                    catch (Exception cleanupFailure)
                    {
                        (cleanupFailures ??= []).Add(cleanupFailure);
                    }
                }
                try
                {
                    project.Dispose();
                }
                catch (Exception cleanupFailure)
                {
                    (cleanupFailures ??= []).Add(cleanupFailure);
                }
                if (cleanupFailures is not null)
                {
                    cleanupFailures.Insert(0, importFailure);
                    throw new AggregateException(
                        "MIDI import failed and one or more unpublished content-pack resources also failed to clean up.",
                        cleanupFailures);
                }
                throw;
            }
        }
    }

    private sealed class PagedImportStorage : IDisposable
    {
        private readonly string _directory;
        private readonly CancellationToken _cancellationToken;
        public PureMidiContentPackDecodedCache Cache { get; } = new();
        public PendingNoteFile Pending { get; }

        public PagedImportStorage(MidoraProject project, CancellationToken cancellationToken)
        {
            _directory = SessionContentDirectoryLease.Create(project).DirectoryPath;
            Pending = new(_directory);
            _cancellationToken = cancellationToken;
            project.RegisterRuntimeResource(Cache);
        }

        public PureMidiContentPackWriter Open(MidoraId trackId) =>
            new(Path.Combine(_directory, $"mt_{trackId.Value}.mpk"), _cancellationToken);

        public void Dispose() => Pending.Dispose();
    }

    // A marker is a claim, not an instruction to move a track or to discard
    // its other events. Only one routed candidate per source track is retained.
    private static StreamingBucket[] PlanImport(
        ushort format, StreamingTrackPlan[] tracks,
        List<MidiProjectImportDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        Dictionary<long, List<StreamingTrackPlan>> groups = [];
        HashSet<long> invalid = [];
        Dictionary<long, long> members = [];
        Dictionary<int, long> rootOrders = [];
        Dictionary<int, long> positions = [];
        Dictionary<(byte Port, byte Channel), long> addresses = [];

        foreach (var track in tracks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (track.Candidate is not { } candidate) continue;
            var metadata = candidate.Metadata;
            long groupId = metadata.SourceRootId;
            if (!groups.TryGetValue(groupId, out var group)) groups.Add(groupId, group = []);
            group.Add(track);
            if (track.DuplicateMarker || candidate.Tick != 0
                || !TryResolveRoute(track, candidate, out var resolved))
            {
                invalid.Add(groupId);
                continue;
            }
            track.AcceptedMetadata = resolved;
            if (group.Count > 1 && group[0].AcceptedMetadata is { } first
                && !SameGroup(first, resolved))
                invalid.Add(groupId);
            Register(members, metadata.SourceTrackId, groupId, allowSameGroup: false);
            Register(positions, metadata.TrackOrder, groupId, allowSameGroup: false);
            Register(rootOrders, metadata.RootOrder, groupId, allowSameGroup: true);
            if (resolved.SourcePort is byte port && resolved.SourceChannel is byte channel)
                Register(addresses, (port, channel), groupId, allowSameGroup: true);
        }
        foreach (var (memberId, rootId) in members)
        {
            if (!groups.ContainsKey(memberId)) continue;
            invalid.Add(memberId);
            invalid.Add(rootId);
        }

        foreach (long id in invalid)
            Reject(groups[id]);

        // Every accepted member has exactly one bucket. Check positions after
        // splitting other sources and skipping the conductor, not the MTrk IDs.
        var buckets = BuildStreamingBuckets(format, tracks);
        if (groups.Count == 0) return buckets;
        Dictionary<long, int> last = [];
        invalid.Clear();
        for (int index = 0; index < buckets.Length; index++)
        {
            var track = buckets[index].Track;
            if (track.AcceptedMetadata is not { RoutingMode: MidiChannelRootRoutingMode.Auto } m) continue;
            long id = m.SourceRootId;
            if (last.TryGetValue(id, out int previous) && previous != index - 1 && invalid.Add(id))
            {
                var source = track.Candidate!.Value;
                diagnostics.Add(new(
                    "MIDORA-MIDI-IMPORT-NONCONTIGUOUS-AUTO", DiagnosticSeverity.Warning,
                    $"Auto group '{m.RootName}' has non-adjacent members at MTrk {track.SourceTrackIndex}. "
                    + "Kept file order and used the standard MIDI routing instead.",
                    track.SourceTrackIndex, source.SourceByteOffset, source.Tick));
            }
            last[id] = index;
        }
        foreach (long id in invalid)
            Reject(groups[id]);
        if (invalid.Count != 0) buckets = BuildStreamingBuckets(format, tracks);

        // An ordinary track on the same route cannot implicitly join an
        // unrelated Auto block. Each rejected address can change the lowest
        // structure-only route once, with at most 16 channels per port.
        while (true)
        {
            invalid.Clear();
            foreach (var bucket in buckets)
            {
                if (bucket.Track.AcceptedMetadata is not null
                    || !addresses.TryGetValue((bucket.Key.SourcePort, bucket.Key.Channel), out long id))
                    continue;
                if (groups[id][0].AcceptedMetadata is { RoutingMode: MidiChannelRootRoutingMode.Auto })
                    invalid.Add(id);
            }
            if (invalid.Count == 0) return buckets;
            cancellationToken.ThrowIfCancellationRequested();
            foreach (long id in invalid) Reject(groups[id]);
            buckets = BuildStreamingBuckets(format, tracks);
        }

        void Register<TKey>(Dictionary<TKey, long> index, TKey key, long id, bool allowSameGroup)
            where TKey : notnull
        {
            if (index.TryAdd(key, id)) return;
            long other = index[key];
            if (other == id && allowSameGroup) return;
            invalid.Add(id);
            invalid.Add(other);
        }

        static bool SameGroup(MidoraTrackMetadata a, MidoraTrackMetadata b) =>
            a.Version == b.Version && a.RootOrder == b.RootOrder
            && a.RoutingMode == b.RoutingMode && a.ChannelMode == b.ChannelMode
            && a.SourcePort == b.SourcePort && a.SourceChannel == b.SourceChannel
            && a.RootName == b.RootName;

        static void Reject(List<StreamingTrackPlan> group)
        {
            foreach (var track in group)
            {
                var candidate = track.Candidate!.Value;
                track.RecordOpaquePort(candidate.SourcePort, candidate.Order);
                track.AcceptedMetadata = null;
            }
        }
    }

    private static bool TryResolveRoute(StreamingTrackPlan track, StreamingMetadataCandidate candidate,
        out MidoraTrackMetadata metadata)
    {
        metadata = candidate.Metadata;
        if (metadata.Version == 3)
            return track.HasInitialName && candidate.Order == 1 && track.EventCount == 2 && track.EndTick == 0;
        if (track.ChannelRoutes.Count > 1 || track.OpaquePortFirstOrders.Keys.Any(p => p != candidate.SourcePort))
            return false;
        if (track.ChannelRoutes.Count == 0)
            return metadata.SourcePort == candidate.SourcePort && metadata.SourceChannel.HasValue;
        var (port, channel) = track.ChannelRoutes.Keys.Single();
        if (port != candidate.SourcePort) return false;
        if (metadata.Version == 1)
            metadata = metadata with { SourcePort = port, SourceChannel = channel };
        return metadata.SourcePort == port && metadata.SourceChannel == channel;
    }

    private static StreamingBucket[] BuildStreamingBuckets(
        ushort format,
        IReadOnlyList<StreamingTrackPlan> tracks)
    {
        // A structure-only track can precede its port's first addressed MTrk.
        // Include addresses established solely by a verified route marker.
        Dictionary<byte, byte> lowest = [];
        foreach (StreamingTrackPlan track in tracks)
        {
            foreach (var route in track.ChannelRoutes.Keys)
                Register(route.Port, route.Channel);
            if (track.AcceptedMetadata is { SourcePort: byte port, SourceChannel: byte channel })
                Register(port, channel);
        }

        List<StreamingBucket> result = [];
        foreach (StreamingTrackPlan track in tracks)
        {
            if (track.AcceptedMetadata is { Version: 3 })
            {
                if (format != 1 || track.SourceTrackIndex != 0) result.Add(new(null, track, 1));
                continue;
            }
            // The index is local to a single MTrk. Text can be earlier than
            // every address on that Port, but cannot change address order.
            Dictionary<byte, StreamingBucket> firstByPort = [];
            List<StreamingBucket> local = [];
            foreach (((byte port, byte channel), long firstOrder) in track.ChannelRoutes)
            {
                StreamingBucket bucket = new(new(track.SourceTrackIndex, port, channel), track, firstOrder);
                local.Add(bucket);
                if (!firstByPort.TryGetValue(port, out var first) || firstOrder < first.FirstOrder)
                    firstByPort[port] = bucket;
            }
            foreach ((byte port, long firstOrder) in track.OpaquePortFirstOrders)
            {
                if (!firstByPort.TryGetValue(port, out var owner))
                {
                    owner = Structure(port, firstOrder);
                    local.Add(owner);
                }
                owner.OwnsOpaque = true;
            }
            if (local.Count == 0 && !(format == 1 && track.SourceTrackIndex == 0))
                local.Add(Structure(track.AcceptedMetadata?.SourcePort ?? track.FinalSourcePort, long.MaxValue));
            result.AddRange(local.OrderBy(b => b.FirstOrder));

            StreamingBucket Structure(byte port, long order) => new(
                new(track.SourceTrackIndex, port, track.AcceptedMetadata?.SourceChannel ?? lowest.GetValueOrDefault(port)),
                track, order);
        }
        return result.ToArray();

        void Register(byte port, byte channel)
        {
            if (!lowest.TryGetValue(port, out var previous) || channel < previous)
                lowest[port] = channel;
        }
    }

    private static void CreateStreamingProjectStructure(
        MidoraProject project,
        IReadOnlyList<StreamingBucket> buckets,
        IReadOnlyDictionary<byte, byte> portMap,
        PagedImportStorage? storage,
        ICollection<StreamingImportTarget> targets,
        ICollection<MidiProjectImportDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        Dictionary<(byte Port, byte Channel), MidiChannelRoot> roots = [];
        Dictionary<long, MidiChannelRoot> unassigned = [];
        var routeMetadata = buckets
            .Where(b => b.HasAddress && b.Track.AcceptedMetadata is not null)
            .GroupBy(b => (b.Key.SourcePort, b.Key.Channel))
            .ToDictionary(g => g.Key, g => g.First().Track.AcceptedMetadata!);
        Dictionary<int, int> bucketCountBySourceTrack = buckets
            .GroupBy(value => value.Track.SourceTrackIndex)
            .ToDictionary(value => value.Key, value => value.Count());
        HashSet<int> fallbackSourceTracks = [];
        int fallbackCount = 0;
        int pureMidiTrackOrdinal = 0;
        foreach (StreamingBucket bucket in buckets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!bucket.HasAddress)
            {
                // This member has no channel target or Segment. Pass two only
                // consumes the two verified structural records on this MTrk.
                var marker = bucket.Track.AcceptedMetadata!;
                if (!unassigned.TryGetValue(marker.SourceRootId, out var group))
                {
                    group = new(project)
                    {
                        Name = marker.RootName, RoutingMode = MidiChannelRootRoutingMode.Auto,
                        ChannelMode = marker.ChannelMode
                    };
                    unassigned.Add(marker.SourceRootId, group);
                    project.MidiChannelRoots.Add(group);
                }
                AddMember(group, bucket.Track.TrackName);
                continue;
            }
            byte targetPort = portMap[bucket.Key.SourcePort];
            var route = (targetPort, bucket.Key.Channel);
            if (!roots.TryGetValue(route, out MidiChannelRoot? root))
            {
                var marker = routeMetadata.GetValueOrDefault((bucket.Key.SourcePort, bucket.Key.Channel));
                root = new(project)
                {
                    Name = marker?.RootName
                        ?? $"Port {targetPort + 1} / Channel {bucket.Key.Channel + 1}",
                    RoutingMode = marker?.RoutingMode
                        ?? MidiChannelRootRoutingMode.Fixed,
                    FixedZeroBasedPort = targetPort,
                    FixedZeroBasedChannel = bucket.Key.Channel,
                    ChannelMode = marker?.ChannelMode
                        ?? (bucket.Key.Channel == 9 ? MidiChannelMode.Percussion : MidiChannelMode.Melodic)
                };
                roots.Add(route, root);
                project.MidiChannelRoots.Add(root);
            }
            bool fallback = string.IsNullOrWhiteSpace(bucket.Track.TrackName);
            string baseName = fallback
                ? $"MIDI Track {bucket.Key.SourceTrackIndex + 1}"
                : bucket.Track.TrackName;
            if (fallback)
            {
                fallbackCount++;
                fallbackSourceTracks.Add(bucket.Key.SourceTrackIndex);
            }
            string name = bucketCountBySourceTrack[bucket.Key.SourceTrackIndex] == 1
                ? baseName
                : $"{baseName} [Port {targetPort + 1}, Channel {bucket.Key.Channel + 1}]";
            PureMidiTrack track = AddMember(root, name);
            MidiSegment? segment = null;
            if (bucket.Track.EndTick > 0)
            {
                segment = new(project)
                {
                    ProjectStartTick = 0,
                    LengthTicks = bucket.Track.EndTick,
                    ContentOffsetTick = 0
                };
                track.Segments.Add(segment);
            }
            targets.Add(new(bucket, targetPort, track, segment, storage));
        }
        PureMidiTrack AddMember(MidiChannelRoot root, string name)
        {
            PureMidiTrack track = new(project)
            {
                Name = name,
                MidiChannelRootId = root.Id,
                Color = ProjectTrackColorPolicy.ColorForPureMidiTrackOrdinal(pureMidiTrackOrdinal++)
            };
            project.PureMidiTracks.Add(track);
            project.ArrangementTracks.Add(new(ArrangementTrackKind.PureMidiTrack, track.Id));
            return track;
        }

        if (fallbackCount != 0)
        {
            diagnostics.Add(new(
                "MIDORA-MIDI-IMPORT-FALLBACK-TRACK-NAME",
                DiagnosticSeverity.Info,
                $"Assigned deterministic fallback names to {fallbackCount} Pure MIDI Track(s) "
                + $"derived from {fallbackSourceTracks.Count} source MTrk(s) with no usable non-blank Track Name.",
                fallbackSourceTracks.Min()));
        }
    }

    private static void AddStreamingTrackNameDiagnostic(
        IReadOnlyList<StreamingTrackPlan> tracks,
        ICollection<MidiProjectImportDiagnostic> diagnostics)
    {
        StreamingTrackPlan[] decodedWindows31J = tracks
            .Where(value => value.Windows31JTrackNameCount != 0)
            .OrderBy(value => value.SourceTrackIndex)
            .ToArray();
        if (decodedWindows31J.Length != 0)
        {
            diagnostics.Add(new(
                "MIDORA-MIDI-IMPORT-WINDOWS-31J-TRACK-NAME",
                DiagnosticSeverity.Info,
                $"Decoded {decodedWindows31J.Sum(value => value.Windows31JTrackNameCount)} "
                + $"non-UTF-8 Track Name Meta event(s) from {decodedWindows31J.Length} "
                + "source MTrk(s) as Windows-31J (code page 932).",
                decodedWindows31J[0].SourceTrackIndex,
                decodedWindows31J[0].FirstWindows31JTrackNameByteOffset));
        }

        StreamingTrackPlan[] affected = tracks
            .Where(value => value.InvalidTrackNameCount != 0)
            .OrderBy(value => value.SourceTrackIndex)
            .ToArray();
        if (affected.Length == 0) return;
        diagnostics.Add(new(
            "MIDORA-MIDI-IMPORT-INVALID-TRACK-NAME",
            DiagnosticSeverity.Info,
            $"Discarded {affected.Sum(value => value.InvalidTrackNameCount)} Track Name Meta event(s) "
            + $"from {affected.Length} source MTrk(s) because the payload was not strict UTF-8. "
            + "The payload also could not be decoded as Windows-31J. "
            + "A remaining valid name was used when available; otherwise a deterministic fallback name was assigned.",
            affected[0].SourceTrackIndex,
            affected[0].FirstInvalidTrackNameByteOffset));
    }

    private static void ImportStreamingConductor(
        MidoraProject project,
        IReadOnlyList<StreamingTrackPlan> tracks,
        ICollection<MidiProjectImportDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        project.Conductor.Tempos.Clear();
        project.Conductor.TimeSignatures.Clear();
        project.Conductor.KeySignatures.Clear();
        project.Conductor.Markers.Clear();
        Dictionary<long, ImportedTempo> tempos = [];
        Dictionary<long, ImportedTimeSignature> timeSignatures = [];
        Dictionary<long, ImportedKeySignature> keySignatures = [];
        int identical = 0;
        int conflicting = 0;
        HashSet<long> identicalTicks = [];
        HashSet<long> conflictingTicks = [];
        ImportedTempo? firstIdentical = null;
        (ImportedTempo Previous, ImportedTempo Replacement)? firstConflict = null;
        int timeSignatureDuplicateCount = 0;
        int conflictingTimeSignatureDuplicateCount = 0;
        HashSet<long> timeSignatureDuplicateTicks = [];
        ImportedConductorDuplicate? firstTimeSignatureDuplicate = null;
        int keySignatureDuplicateCount = 0;
        int conflictingKeySignatureDuplicateCount = 0;
        HashSet<long> keySignatureDuplicateTicks = [];
        ImportedConductorDuplicate? firstKeySignatureDuplicate = null;
        int windows31JMarkerCount = 0;
        ImportedTextLocation? firstWindows31JMarker = null;
        int invalidMarkerCount = 0;
        ImportedTextLocation? firstInvalidMarker = null;
        foreach (StreamingTrackPlan track in tracks)
        {
            foreach (StreamedStandardMidiFileEvent value in track.ConductorEvents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadOnlySpan<byte> data = value.Data.Span;
                switch (value.Type)
                {
                    case StandardMidiFile.SetTempoMetaType:
                        RequireStreamingLength(track, value, 3, "Set Tempo");
                        int microseconds = data[0] << 16 | data[1] << 8 | data[2];
                        if (microseconds == 0)
                            throw new InvalidDataException(
                                $"SMF MTrk {track.SourceTrackIndex} has a zero Set Tempo value at byte {value.SourceByteOffset}.");
                        ImportedTempo replacement = new(
                            value.Tick,
                            microseconds,
                            60_000_000m / microseconds,
                            track.SourceTrackIndex,
                            value.Order,
                            value.SourceByteOffset);
                        if (tempos.TryGetValue(value.Tick, out ImportedTempo previous))
                        {
                            if (previous.MicrosecondsPerQuarterNote == replacement.MicrosecondsPerQuarterNote)
                            {
                                identical++;
                                identicalTicks.Add(value.Tick);
                                firstIdentical ??= replacement;
                            }
                            else
                            {
                                conflicting++;
                                conflictingTicks.Add(value.Tick);
                                firstConflict ??= (previous, replacement);
                            }
                        }
                        tempos[value.Tick] = replacement;
                        break;
                    case StandardMidiFile.TimeSignatureMetaType:
                        RequireStreamingLength(track, value, 4, "Time Signature");
                        if (data[1] > 30)
                            throw new InvalidDataException(
                                $"SMF MTrk {track.SourceTrackIndex} has an unrepresentable Time Signature denominator at byte {value.SourceByteOffset}.");
                        ImportedTimeSignature importedTimeSignature = new(
                            value.Tick,
                            data[0],
                            checked(1 << data[1]),
                            track.SourceTrackIndex,
                            value.Order,
                            value.SourceByteOffset);
                        if (timeSignatures.TryGetValue(
                            value.Tick,
                            out ImportedTimeSignature previousTimeSignature))
                        {
                            timeSignatureDuplicateCount++;
                            timeSignatureDuplicateTicks.Add(value.Tick);
                            if (previousTimeSignature.Numerator != importedTimeSignature.Numerator
                                || previousTimeSignature.Denominator != importedTimeSignature.Denominator)
                            {
                                conflictingTimeSignatureDuplicateCount++;
                            }
                            firstTimeSignatureDuplicate ??= new(
                                value.Tick,
                                track.SourceTrackIndex,
                                value.SourceByteOffset);
                        }
                        timeSignatures[value.Tick] = importedTimeSignature;
                        break;
                    case StandardMidiFile.KeySignatureMetaType:
                        RequireStreamingLength(track, value, 2, "Key Signature");
                        ImportedKeySignature importedKeySignature = new(
                            value.Tick,
                            unchecked((sbyte)data[0]),
                            data[1] != 0,
                            track.SourceTrackIndex,
                            value.Order,
                            value.SourceByteOffset);
                        if (keySignatures.TryGetValue(
                            value.Tick,
                            out ImportedKeySignature previousKeySignature))
                        {
                            keySignatureDuplicateCount++;
                            keySignatureDuplicateTicks.Add(value.Tick);
                            if (previousKeySignature.SharpsFlats != importedKeySignature.SharpsFlats
                                || previousKeySignature.IsMinor != importedKeySignature.IsMinor)
                            {
                                conflictingKeySignatureDuplicateCount++;
                            }
                            firstKeySignatureDuplicate ??= new(
                                value.Tick,
                                track.SourceTrackIndex,
                                value.SourceByteOffset);
                        }
                        keySignatures[value.Tick] = importedKeySignature;
                        break;
                    case StandardMidiFile.MarkerMetaType:
                        ImportMarker(
                            project,
                            value,
                            track.SourceTrackIndex,
                            ref windows31JMarkerCount,
                            ref firstWindows31JMarker,
                            ref invalidMarkerCount,
                            ref firstInvalidMarker);
                        break;
                }
            }
            track.ConductorEvents.Clear();
        }
        foreach (ImportedTempo value in tempos.Values.OrderBy(value => value.Tick))
            project.Conductor.Tempos.Add(new(project, value.Tick, value.BeatsPerMinute));
        foreach (ImportedTimeSignature value in timeSignatures.Values.OrderBy(value => value.Tick))
            project.Conductor.TimeSignatures.Add(new(
                project,
                value.Tick,
                value.Numerator,
                value.Denominator));
        foreach (ImportedKeySignature value in keySignatures.Values.OrderBy(value => value.Tick))
            project.Conductor.KeySignatures.Add(new(
                project,
                value.Tick,
                value.SharpsFlats,
                value.IsMinor));
        AppendMarkerEncodingDiagnostics(
            diagnostics,
            windows31JMarkerCount,
            firstWindows31JMarker,
            invalidMarkerCount,
            firstInvalidMarker);
        if (!tempos.ContainsKey(0))
        {
            project.Conductor.Tempos.Insert(0, new(project, 0, 120m));
            diagnostics.Add(new(
                "MIDORA-MIDI-IMPORT-DEFAULT-TEMPO",
                DiagnosticSeverity.Info,
                "The source had no Set Tempo event at tick 0; Midora added an explicit 120 BPM Tempo state."));
        }
        if (!timeSignatures.ContainsKey(0))
        {
            project.Conductor.TimeSignatures.Insert(0, new(project, 0, 4, 4));
            diagnostics.Add(new(
                "MIDORA-MIDI-IMPORT-DEFAULT-TIME-SIGNATURE",
                DiagnosticSeverity.Info,
                "The source had no Time Signature event at tick 0; Midora added an explicit 4/4 Time Signature state."));
        }
        if (identical != 0)
        {
            ImportedTempo first = firstIdentical!.Value;
            diagnostics.Add(new(
                "MIDORA-MIDI-IMPORT-REDUNDANT-TEMPO",
                DiagnosticSeverity.Info,
                $"Removed {identical} redundant Set Tempo event(s) at {identicalTicks.Count} tick position(s); "
                + "the last event in source MTrk/event order was retained.",
                first.SourceTrackIndex,
                first.SourceByteOffset,
                first.Tick));
        }
        if (conflicting != 0)
        {
            (ImportedTempo previous, ImportedTempo replacement) = firstConflict!.Value;
            diagnostics.Add(new(
                "MIDORA-MIDI-IMPORT-CONFLICTING-TEMPO",
                DiagnosticSeverity.Warning,
                $"Resolved {conflicting} conflicting Set Tempo event(s) at {conflictingTicks.Count} tick position(s) "
                + "by retaining the last event in source MTrk/event order. "
                + $"First conflict at tick {replacement.Tick}: MTrk {previous.SourceTrackIndex} "
                + $"({FormatBpm(previous.BeatsPerMinute)} BPM) was replaced by MTrk {replacement.SourceTrackIndex} "
                + $"({FormatBpm(replacement.BeatsPerMinute)} BPM).",
                replacement.SourceTrackIndex,
                replacement.SourceByteOffset,
                replacement.Tick));
        }
        AppendConductorDuplicateDiagnostic(
            diagnostics,
            "TIME-SIGNATURE",
            "Time Signature",
            timeSignatureDuplicateCount,
            conflictingTimeSignatureDuplicateCount,
            timeSignatureDuplicateTicks.Count,
            firstTimeSignatureDuplicate);
        AppendConductorDuplicateDiagnostic(
            diagnostics,
            "KEY-SIGNATURE",
            "Key Signature",
            keySignatureDuplicateCount,
            conflictingKeySignatureDuplicateCount,
            keySignatureDuplicateTicks.Count,
            firstKeySignatureDuplicate);
    }

    private static void RequireStreamingLength(
        StreamingTrackPlan track,
        StreamedStandardMidiFileEvent value,
        int expected,
        string kind)
    {
        if (value.DataLength != expected)
            throw new InvalidDataException(
                $"SMF MTrk {track.SourceTrackIndex} {kind} payload has length {value.DataLength}, expected {expected}, at byte {value.SourceByteOffset}.");
    }

    private sealed class StreamingFirstPassVisitor(
        IProgress<MidiProjectImportProgress>? progress) : IStandardMidiFileStreamVisitor
    {
        private const long ReportInterval = 8_192;
        private readonly IProgress<MidiProjectImportProgress>? _progress = progress;
        private StreamingTrackPlan? _current;
        private byte _port;
        private long _processedEventCount;
        private long _totalSourceBytes;
        private long _lastReportedEventCount;

        public StreamingTrackPlan[] Tracks { get; private set; } = [];

        public void OnHeader(StandardMidiFileStreamHeader header)
        {
            _totalSourceBytes = header.FileByteCount;
            Tracks = Enumerable.Range(0, header.TrackCount)
                .Select(value => new StreamingTrackPlan(value))
                .ToArray();
        }

        public void OnTrackStart(int sourceTrackIndex, long chunkByteCount)
        {
            _current = Tracks[sourceTrackIndex];
            _port = 0;
        }

        public bool ShouldReadPayload(
            int sourceTrackIndex,
            StandardMidiFileEventKind kind,
            byte type,
            int payloadByteCount) => kind switch
        {
            StandardMidiFileEventKind.SystemExclusive => payloadByteCount <= 16,
            StandardMidiFileEventKind.Meta => type switch
            {
                StandardMidiFile.TrackNameMetaType or StandardMidiFile.MarkerMetaType => true,
                StandardMidiFile.MidiPortMetaType => payloadByteCount == 1,
                StandardMidiFile.SetTempoMetaType or StandardMidiFile.TimeSignatureMetaType
                    or StandardMidiFile.KeySignatureMetaType => payloadByteCount <= 4,
                0x7f => payloadByteCount <= 37 + ushort.MaxValue,
                _ => false
            },
            _ => false
        };

        public void OnEvent(in StreamedStandardMidiFileEvent value)
        {
            _processedEventCount++;
            if (_progress is not null
                && _processedEventCount - _lastReportedEventCount >= ReportInterval)
            {
                _lastReportedEventCount = _processedEventCount;
                long processedBytes = Math.Clamp(
                    value.SourceByteOffset,
                    0,
                    _totalSourceBytes);
                double sourceFraction = _totalSourceBytes == 0
                    ? 0
                    : processedBytes / (double)_totalSourceBytes;
                _progress.Report(new(
                    MidiProjectImportPhase.ScanningSource,
                    _processedEventCount,
                    0,
                    processedBytes,
                    _totalSourceBytes,
                    sourceFraction * ScanningSourceProgressEnd));
            }
            StreamingTrackPlan track = _current
                ?? throw new InvalidOperationException("No streaming Track is active.");
            long sourceOffset = value.SourceByteOffset;
            if (value.Kind == StandardMidiFileEventKind.Meta
                && value.Type == StandardMidiFile.MidiPortMetaType)
            {
                if (!value.PayloadWasRead || value.DataLength != 1)
                    throw new InvalidDataException(
                        $"SMF MTrk {track.SourceTrackIndex} has an invalid MIDI Port Meta payload at byte {value.SourceByteOffset}.");
                _port = value.Data.Span[0];
                if (value.Order == 1 && value.Tick == 0 && track.HasInitialName)
                    track.HasInitialPort = true;
                return;
            }
            if (value.Kind == StandardMidiFileEventKind.Meta
                && value.Type == StandardMidiFile.TrackNameMetaType)
            {
                if (TryDecodeImportedText(
                        value.Data.Span,
                        out string decoded,
                        out ImportedTextEncoding encoding))
                {
                    if (encoding == ImportedTextEncoding.Windows31J)
                    {
                        track.Windows31JTrackNameCount++;
                        track.FirstWindows31JTrackNameByteOffset ??= sourceOffset;
                    }
                    string normalized = decoded.Trim();
                    if (normalized.Length != 0) track.TrackName = normalized;
                    if (value.Order == 0 && value.Tick == 0 && encoding == ImportedTextEncoding.Utf8
                        && normalized.Length != 0)
                        track.HasInitialName = true;
                }
                else
                {
                    track.InvalidTrackNameCount++;
                    track.FirstInvalidTrackNameByteOffset ??= sourceOffset;
                }
                return;
            }
            if (value.Kind == StandardMidiFileEventKind.Meta
                && value.Type == 0x7f
                && TryParseMidoraMetadata(value.Data.Span, out MidoraTrackMetadata? metadata))
            {
                if (track.Candidate is null)
                    track.Candidate = new(metadata!, _port, value.Order, value.Tick, value.SourceByteOffset);
                else
                {
                    track.DuplicateMarker = true;
                    track.RecordOpaquePort(_port, value.Order);
                }
                return;
            }
            if (value.Kind == StandardMidiFileEventKind.Meta && IsConductorType(value.Type))
            {
                track.ConductorEvents.Add(value);
                return;
            }
            if (value.Kind == StandardMidiFileEventKind.ChannelVoice)
            {
                var route = (_port, value.Message.ChannelNumber);
                if (!track.ChannelRoutes.TryGetValue(route, out long firstOrder)
                    || value.Order < firstOrder)
                    track.ChannelRoutes[route] = value.Order;
            }
            else
            {
                if (value.Kind == StandardMidiFileEventKind.SystemExclusive
                    && value.Type == 0xf0
                    && MidiChannelModeSystemExclusive.TryParseF0Payload(
                        value.Data.Span,
                        out MidiChannelModeSystemExclusive channelMode))
                {
                    if (value.Order == 3 && value.Tick == 0 && track.HasInitialPort
                        && track.Candidate is { Order: 2, Tick: 0 }
                        && value.Data.Span.SequenceEqual(RolandGsChannel10NormalPart))
                        track.HasInitialGs = true;
                    if (value.Order == 4 && value.Tick == 0 && track.HasInitialGs
                        && value.Data.Span.SequenceEqual(YamahaXgChannel10NormalPart))
                        track.HasInitialPair = true;
                    var route = (_port, channelMode.TargetChannel);
                    if (!track.ChannelRoutes.TryGetValue(route, out long firstOrder)
                        || value.Order < firstOrder)
                        track.ChannelRoutes[route] = value.Order;
                }
                track.RecordOpaquePort(_port, value.Order);
            }
        }

        public void OnTrackEnd(StandardMidiFileStreamTrackResult result)
        {
            StreamingTrackPlan track = _current
                ?? throw new InvalidOperationException("No streaming Track is active.");
            track.EndTick = result.EndTick;
            track.FinalSourcePort = _port;
            track.EventCount = result.EventCount;
            _current = null;
        }
    }

    private sealed class StreamingSecondPassVisitor : IStandardMidiFileStreamVisitor
    {
        private readonly MidoraProject _project;
        private readonly StreamingTrackPlan[] _tracks;
        private readonly Dictionary<StreamingBucketKey, StreamingImportTarget> _targets;
        private readonly Dictionary<(int Track, byte Port), StreamingImportTarget> _opaqueOwners;
        private readonly ILookup<int, StreamingImportTarget> _bySource;
        private readonly ICollection<MidiProjectImportDiagnostic> _diagnostics;
        private readonly CancellationToken _cancellationToken;
        private readonly long _totalEventCount;
        private readonly long _totalSourceBytes;
        private readonly IProgress<MidiProjectImportProgress>? _progress;
        private StreamingTrackPlan? _current;
        private byte _port;
        private long _processedEventCount;
        private long _lastReportedEventCount;

        public StreamingSecondPassVisitor(
            MidoraProject project,
            StreamingTrackPlan[] tracks,
            IEnumerable<StreamingImportTarget> targets,
            ICollection<MidiProjectImportDiagnostic> diagnostics,
            CancellationToken cancellationToken,
            long totalEventCount,
            long totalSourceBytes,
            IProgress<MidiProjectImportProgress>? progress)
        {
            _project = project;
            _tracks = tracks;
            _targets = targets.ToDictionary(value => value.Bucket.Key);
            _opaqueOwners = _targets.Values
                .Where(t => t.Bucket.OwnsOpaque)
                .ToDictionary(t => (t.Bucket.Key.SourceTrackIndex, t.Bucket.Key.SourcePort));
            _bySource = _targets.Values.ToLookup(t => t.Bucket.Key.SourceTrackIndex);
            _diagnostics = diagnostics;
            _cancellationToken = cancellationToken;
            _totalEventCount = totalEventCount;
            _totalSourceBytes = totalSourceBytes;
            _progress = progress;
        }

        public void OnHeader(StandardMidiFileStreamHeader header)
        {
        }

        public void OnTrackStart(int sourceTrackIndex, long chunkByteCount)
        {
            _current = _tracks[sourceTrackIndex];
            _port = 0;
        }

        public bool ShouldReadPayload(
            int sourceTrackIndex,
            StandardMidiFileEventKind kind,
            byte type,
            int payloadByteCount) =>
            // Pass one already decoded Conductor/name records. Skip an oversized
            // opaque payload too: OnEvent reports its actual track and byte offset.
            payloadByteCount <= MaximumOpaquePayloadBytes
            && (kind != StandardMidiFileEventKind.Meta
                || type != StandardMidiFile.TrackNameMetaType && !IsConductorType(type));

        public void OnEvent(in StreamedStandardMidiFileEvent value)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _processedEventCount++;
            if (_progress is not null
                && (_processedEventCount - _lastReportedEventCount >= 8_192
                    || _processedEventCount == _totalEventCount))
            {
                _lastReportedEventCount = _processedEventCount;
                double eventFraction = _totalEventCount == 0
                    ? 1
                    : Math.Clamp(_processedEventCount / (double)_totalEventCount, 0, 1);
                _progress.Report(new(
                    MidiProjectImportPhase.ImportingEvents,
                    _processedEventCount,
                    _totalEventCount,
                    Math.Clamp(value.SourceByteOffset, 0, _totalSourceBytes),
                    _totalSourceBytes,
                    ScanningSourceProgressEnd
                        + eventFraction
                        * (ImportingEventsProgressEnd - ScanningSourceProgressEnd)));
            }
            StreamingTrackPlan track = _current
                ?? throw new InvalidOperationException("No streaming Track is active.");
            if (value.Kind == StandardMidiFileEventKind.Meta
                && value.Type == StandardMidiFile.MidiPortMetaType)
            {
                if (value.DataLength != 1)
                    throw new InvalidDataException(
                        $"SMF MTrk {track.SourceTrackIndex} has an invalid MIDI Port Meta payload at byte {value.SourceByteOffset}.");
                _port = value.Data.Span[0];
                return;
            }
            if (value.Kind == StandardMidiFileEventKind.Meta
                && (value.Type == StandardMidiFile.TrackNameMetaType || IsConductorType(value.Type)))
                return;
            if (value.Kind == StandardMidiFileEventKind.Meta
                && value.Type == 0x7f
                && track.AcceptedMetadata is not null && track.Candidate?.Order == value.Order)
                return;
            if (value.Kind == StandardMidiFileEventKind.ChannelVoice)
            {
                StreamingBucketKey key = new(
                    track.SourceTrackIndex,
                    _port,
                    value.Message.ChannelNumber);
                if (!_targets.TryGetValue(key, out StreamingImportTarget? target))
                    throw new InvalidDataException("The streaming MIDI import route plan changed between passes.");
                target.AcceptChannelEvent(_project, value);
                return;
            }
            if (track.IsInitialization(value.Order)) return;
            StreamingImportTarget? owner = null;
            if (value.Kind == StandardMidiFileEventKind.SystemExclusive
                && value.Type == 0xf0
                && MidiChannelModeSystemExclusive.TryParseF0Payload(
                    value.Data.Span,
                    out MidiChannelModeSystemExclusive channelMode))
            {
                _targets.TryGetValue(
                    new StreamingBucketKey(track.SourceTrackIndex, _port, channelMode.TargetChannel),
                    out owner);
            }
            owner ??= _opaqueOwners.GetValueOrDefault((track.SourceTrackIndex, _port));
            if (owner is null)
                throw new InvalidDataException("The streaming MIDI opaque-event ownership plan changed between passes.");
            owner.AcceptOpaqueEvent(_project, value);
        }

        public void OnTrackEnd(StandardMidiFileStreamTrackResult result)
        {
            ImportPosition? unmatched = null;
            foreach (var target in _bySource[result.SourceTrackIndex])
            {
                _cancellationToken.ThrowIfCancellationRequested();
                target.EndSourceTrack(_project, _cancellationToken);
                if (target.FirstUnpaired is { } raw) RecordEarliest(ref unmatched, raw);
                if (target.FirstTail is not { } tail) continue;
                _extendedTracks++;
                RecordEarliest(ref _firstTail, tail);
            }
            if (unmatched is { } first)
                _diagnostics.Add(new(
                    "MIDORA-MIDI-IMPORT-UNPAIRED-NOTE", DiagnosticSeverity.Warning,
                    $"MTrk {first.Track} contains unmatched Note messages. First at tick {first.Tick}, "
                    + $"Port {first.Port + 1}, Channel {first.Channel + 1}; "
                    + "they were preserved as raw direct MIDI events.",
                    first.Track, first.Offset, first.Tick, first.Port, first.Channel));
            _current = null;
        }

        private int _extendedTracks;
        private ImportPosition? _firstTail;

        public void Complete()
        {
            if (_firstTail is { } first)
                _diagnostics.Add(new(
                    "MIDORA-MIDI-IMPORT-EXTENDED-TAIL", DiagnosticSeverity.Info,
                    $"Extended {_extendedTracks} derived track(s) by one tick each to retain events at End of Track. "
                    + $"First: MTrk {first.Track}, tick {first.Tick}, byte {first.Offset}.",
                    first.Track, first.Offset, first.Tick, first.Port, first.Channel));
        }
    }

    private readonly record struct ImportPosition(int Track, byte Port, byte Channel, long Tick, long Offset);

    private static void RecordEarliest(ref ImportPosition? current, ImportPosition next)
    {
        if (current is null || next.Offset < current.Value.Offset) current = next;
    }

    internal static long ExtendImportTail(int track, long tick, long offset)
    {
        if (tick == long.MaxValue)
            throw new InvalidDataException(
                $"SMF MTrk {track} cannot retain the event at tick {tick}, byte {offset}: the required Segment length exceeds Int64.");
        return checked(tick + 1);
    }

    private static bool IsConductorType(byte type) => type is
        StandardMidiFile.SetTempoMetaType
            or StandardMidiFile.TimeSignatureMetaType
            or StandardMidiFile.KeySignatureMetaType
            or StandardMidiFile.MarkerMetaType;

    private const int MaximumOpaquePayloadBytes = PureMidiContentPackWriter.MaximumDecodedPageByteCount - 33;

    private sealed class StreamingImportTarget
    {
        private PendingNoteQueue?[]? _activeNotes;
        private ImportPosition? _firstUnpaired;
        private ImportPosition? _firstTail;
        public ImportPosition? FirstUnpaired => _firstUnpaired;
        public ImportPosition? FirstTail => _firstTail;
        private readonly PagedImportStorage? _storage;
        private List<DirectMidiNote>? _residentNotes;
        private List<DirectMidiChannelEvent>? _residentEvents;

        private PureMidiContentPackWriter GetWriter() => Writer ??= _storage!.Open(Track.Id);

        public StreamingImportTarget(
            StreamingBucket bucket,
            byte targetPort,
            PureMidiTrack track,
            MidiSegment? segment,
            PagedImportStorage? storage)
        {
            Bucket = bucket;
            TargetPort = targetPort;
            Track = track;
            Segment = segment;
            _storage = storage;
        }

        public StreamingBucket Bucket { get; }
        public byte TargetPort { get; }
        public PureMidiTrack Track { get; }
        public MidiSegment? Segment { get; private set; }

        private void RecordPoint(MidoraProject project, long tick, long offset, bool unpaired = false)
        {
            if (Segment is null)
            {
                // EOT=0: defer creating even an empty segment until a real
                // retained point arrives. Only a positive duration is published.
                Segment = new(project) { LengthTicks = 1 };
                Track.Segments.Add(Segment);
            }
            if (!unpaired && tick != Bucket.Track.EndTick) return;
            ImportPosition source = new(Bucket.Key.SourceTrackIndex, TargetPort, Bucket.Key.Channel, tick, offset);
            if (unpaired) RecordEarliest(ref _firstUnpaired, source);
            if (tick == Bucket.Track.EndTick) RecordEarliest(ref _firstTail, source);
        }

        public PureMidiContentPackWriter? Writer { get; private set; }
        public PureMidiContentPack? ContentPack { get; private set; }
        public long ImportedNoteCount { get; private set; }
        public long ImportedChannelEventCount { get; private set; }
        public long ImportedOpaqueEventCount { get; private set; }

        public void AcceptChannelEvent(
            MidoraProject project,
            in StreamedStandardMidiFileEvent value)
        {
            MidiMessage message = value.Message;
            if (message.MessageType == MidiMessageType.NoteOn && message.Byte2 != 0)
            {
                _activeNotes ??= new PendingNoteQueue?[128];
                PendingNoteQueue queue = _activeNotes[message.Byte1] ??= new(_storage?.Pending);
                queue.Enqueue(new(value.Tick, value.Order, message, value.SourceByteOffset));
                return;
            }
            if (message.MessageType == MidiMessageType.NoteOff
                || message.MessageType == MidiMessageType.NoteOn && message.Byte2 == 0)
            {
                PendingNoteQueue? queue = _activeNotes?[message.Byte1];
                if (queue is null || !queue.TryDequeue(out PendingNoteOn start))
                {
                    WriteRaw(project, value.Tick, value.Order, message, value.SourceByteOffset);
                    return;
                }
                if (value.Tick <= start.Tick)
                {
                    WriteRaw(project, start.Tick, start.Order, start.Message, start.SourceByteOffset);
                    WriteRaw(project, value.Tick, value.Order, message, value.SourceByteOffset);
                    return;
                }
                if (_storage is null)
                    (_residentNotes ??= []).Add(new(project)
                    {
                        StartTick = start.Tick,
                        LengthTicks = value.Tick - start.Tick,
                        Key = start.Message.Byte1,
                        NoteOnVelocity = start.Message.Byte2,
                        NoteOffVelocity = message.MessageType == MidiMessageType.NoteOff ? message.Byte2 : 0,
                        NoteOnOrder = start.Order,
                        NoteOffOrder = value.Order
                    });
                else
                    GetWriter().AddNote(Segment!.Id, new(
                        project.AllocateStableId(), start.Tick, value.Tick - start.Tick,
                        start.Message.Byte1, start.Message.Byte2,
                        message.MessageType == MidiMessageType.NoteOff ? message.Byte2 : 0,
                        start.Order, value.Order));
                ImportedNoteCount++;
                return;
            }
            WriteRaw(project, value.Tick, value.Order, message, value.SourceByteOffset);
        }

        public void AcceptOpaqueEvent(
            MidoraProject project,
            in StreamedStandardMidiFileEvent value)
        {
            RecordPoint(project, value.Tick, value.SourceByteOffset);
            if (value.DataLength > MaximumOpaquePayloadBytes)
                throw new InvalidDataException(
                    $"SMF MTrk {value.SourceTrackIndex} at byte {value.SourceByteOffset} contains one opaque event whose {value.DataLength}-byte payload exceeds the bounded Pure MIDI page size.");
            OpaqueMidiEventKind kind = value.Kind == StandardMidiFileEventKind.Meta
                ? OpaqueMidiEventKind.Meta
                : value.Type == 0xf7 ? OpaqueMidiEventKind.SystemExclusiveContinuation : OpaqueMidiEventKind.SystemExclusive;
            byte metaType = value.Kind == StandardMidiFileEventKind.Meta ? value.Type : (byte)0;
            if (_storage is null)
                Segment!.OpaqueEvents.Add(new(project)
                {
                    Tick = value.Tick, Kind = kind, MetaType = metaType, Payload = value.Data.ToArray(), Order = value.Order
                });
            else
                GetWriter().AddOpaqueEvent(Segment!.Id, new(
                    project.AllocateStableId(), value.Tick, kind, metaType, value.Data, value.Order));
            ImportedOpaqueEventCount++;
        }

        public void EndSourceTrack(MidoraProject project, CancellationToken cancellationToken)
        {
            // Drain the heads of at most 128 FIFO queues. A missing Note Off
            // must not cause another array/sort of all pending notes.
            if (_activeNotes is not null)
            {
                PriorityQueue<PendingNoteQueue, long> heads = new();
                foreach (var queue in _activeNotes)
                    if (queue is not null && queue.TryPeek(out var first)) heads.Enqueue(queue, first.Order);
                _activeNotes = null;
                while (heads.TryDequeue(out var queue, out _))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!queue.TryDequeue(out var note))
                        throw new InvalidOperationException("The active MIDI note queue is unexpectedly empty.");
                    WriteRaw(project, note.Tick, note.Order, note.Message, note.SourceByteOffset);
                    if (queue.TryPeek(out var next)) heads.Enqueue(queue, next.Order);
                }
            }
            if (FirstTail is { } tail)
                Segment!.LengthTicks = ExtendImportTail(tail.Track, tail.Tick, tail.Offset);
            // Release paged builders and file handles before the next source track.
            if (_residentNotes is not null)
                Segment!.Notes.AddRange(_residentNotes.OrderBy(n => n.NoteOnOrder));
            if (_residentEvents is not null)
                foreach (var item in _residentEvents.OrderBy(e => e.Order))
                    Segment!.ChannelEvents.Add(item);
            _residentNotes = null;
            _residentEvents = null;
            if (Writer is null || Segment is null) return;
            ContentPack = Writer.Complete(_storage!.Cache);
            project.RegisterRuntimeResource(ContentPack);
            Writer.Dispose();
            Writer = null;
            Segment.AttachPagedContent(ContentPack.GetSegmentSource(Segment.Id));
        }

        public void DisposePendingWriter()
        {
            PureMidiContentPackWriter? writer = Writer;
            Writer = null;
            writer?.Dispose();
        }

        private void WriteRaw(
            MidoraProject project,
            long tick,
            long order,
            MidiMessage message,
            long sourceOffset)
        {
            RecordPoint(project, tick, sourceOffset, message.MessageType is MidiMessageType.NoteOn or MidiMessageType.NoteOff);
            DirectMidiChannelEventKind kind = message.MessageType switch
            {
                MidiMessageType.NoteOff => DirectMidiChannelEventKind.NoteOff,
                MidiMessageType.NoteOn when message.Byte2 == 0 => DirectMidiChannelEventKind.NoteOff,
                MidiMessageType.NoteOn => DirectMidiChannelEventKind.NoteOn,
                MidiMessageType.PolyphonicKeyPressure => DirectMidiChannelEventKind.PolyphonicKeyPressure,
                MidiMessageType.ControlChange => DirectMidiChannelEventKind.ControlChange,
                MidiMessageType.ProgramChange => DirectMidiChannelEventKind.ProgramChange,
                MidiMessageType.ChannelPressure => DirectMidiChannelEventKind.ChannelPressure,
                MidiMessageType.PitchWheelChange => DirectMidiChannelEventKind.PitchBend,
                _ => throw new InvalidDataException($"Unsupported MIDI channel event type {message.MessageType}.")
            };
            int data2 = message.MessageType == MidiMessageType.NoteOn && kind == DirectMidiChannelEventKind.NoteOff
                ? 0 : message.Byte2;
            if (_storage is null)
                (_residentEvents ??= []).Add(new(project)
                {
                    Tick = tick, Kind = kind, Data1 = message.Byte1, Data2 = data2, Order = order
                });
            else
                GetWriter().AddChannelEvent(Segment!.Id, new(
                    project.AllocateStableId(), tick, kind, message.Byte1, data2, order));
            ImportedChannelEventCount++;
        }
    }

    private sealed class StreamingTrackPlan(int sourceTrackIndex)
    {
        public int SourceTrackIndex { get; } = sourceTrackIndex;
        public long EndTick { get; set; }
        public long EventCount { get; set; }
        public string TrackName { get; set; } = string.Empty;
        public byte FinalSourcePort { get; set; }
        public Dictionary<(byte Port, byte Channel), long> ChannelRoutes { get; } = [];
        public Dictionary<byte, long> OpaquePortFirstOrders { get; } = [];
        public List<StreamedStandardMidiFileEvent> ConductorEvents { get; } = [];
        public StreamingMetadataCandidate? Candidate { get; set; }
        public bool DuplicateMarker { get; set; }
        public MidoraTrackMetadata? AcceptedMetadata { get; set; }
        public bool HasInitialName { get; set; }
        public bool HasInitialPort { get; set; }
        public bool HasInitialGs { get; set; }
        public bool HasInitialPair { get; set; }
        public bool IsInitialization(long order) => order is 3 or 4 && HasInitialPair
            && AcceptedMetadata is { Version: 2, ChannelMode: MidiChannelMode.Melodic, SourceChannel: 9 };
        public int Windows31JTrackNameCount { get; set; }
        public long? FirstWindows31JTrackNameByteOffset { get; set; }
        public int InvalidTrackNameCount { get; set; }
        public long? FirstInvalidTrackNameByteOffset { get; set; }

        public void RecordOpaquePort(byte port, long order)
        {
            if (!OpaquePortFirstOrders.TryGetValue(port, out long first) || order < first)
                OpaquePortFirstOrders[port] = order;
        }
    }

    private readonly record struct StreamingMetadataCandidate(
        MidoraTrackMetadata Metadata,
        byte SourcePort,
        long Order,
        long Tick,
        long SourceByteOffset);

    private readonly record struct StreamingBucketKey(
        int SourceTrackIndex,
        byte SourcePort,
        byte Channel);

    private sealed class StreamingBucket(
        StreamingBucketKey? key,
        StreamingTrackPlan track,
        long firstOrder)
    {
        public bool HasAddress => key.HasValue;
        public StreamingBucketKey Key => key
            ?? throw new InvalidOperationException("An unassigned Auto member has no import address.");
        public StreamingTrackPlan Track { get; } = track;
        public long FirstOrder { get; } = firstOrder;
        public bool OwnsOpaque { get; set; }
    }

    private readonly record struct PendingNoteOn(
        long Tick,
        long Order,
        MidiMessage Message,
        long SourceByteOffset);
}
