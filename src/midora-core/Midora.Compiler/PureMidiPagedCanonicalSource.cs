using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    private sealed partial class PureMidiPagedCanonicalSource :
        ICanonicalMidiEventPageSource,
        ICanonicalMidiRenderPageSource,
        ICanonicalDemandFilteredMidiRenderPageSource,
        ICanonicalAudioWindowSource,
        ICompletePureMidiSmfTrackPageSource,
        ICanonicalPureMidiAudioMetadataSource, ICanonicalNoteFreeSource
    {
        private readonly PureMidiPlan _plan;
        private readonly IReadOnlyDictionary<MidoraId, int> _unitByRoot;
        private readonly Dictionary<MidoraId, (PureMidiRootPlan Root, PureMidiTrackPlan Track)> _smfIndex = [];
        private readonly MidiInitialState _resetDefaults;
        private readonly long _compiledStartTick;
        private readonly long _compiledEndTick;
        private readonly Dictionary<(MidoraId RootId, MidoraId GroupId), RootIntervalAnalysis> _analysis = [];
        private readonly Dictionary<MidoraId, SegmentChannelAnalysis> _channelAnalysis = [];
        private readonly record struct TerminalNotes(long[] Counts, long EarliestCandidateTick);
        private readonly Dictionary<MidoraId, TerminalNotes> _terminalNotes = [];

        public PureMidiPagedCanonicalSource(
            PureMidiPlan plan,
            IReadOnlyDictionary<MidoraId, int> unitByRoot,
            MidiInitialState resetDefaults,
            long compiledStartTick,
            long compiledEndTick,
            CancellationToken cancellationToken,
            PureMidiEndpointPrefixCache prefixCache, ChannelCache channelCache, ICollection<CompilerDiagnostic> diagnostics)
        {
            _plan = plan;
            _unitByRoot = new Dictionary<MidoraId, int>(unitByRoot);
            _resetDefaults = resetDefaults.Clone();
            _compiledStartTick = compiledStartTick;
            _compiledEndTick = compiledEndTick;
            if (plan.IsDeferred)
            {
                foreach (var root in plan.Roots)
                    foreach (var track in root.Tracks)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        _smfIndex.Add(track.Track.Id, (root, track));
                    }
            }
            channelCache.Build(this, cancellationToken);
            BuildTerminalNoteCounts(prefixCache, cancellationToken);
            (EventCount, NoteOnEventCount, PureMidiPresetReferences) =
                CountEvents(cancellationToken, diagnostics, channelCache.Statistics);
            PureMidiAudioFragments = BuildAudioFragments(cancellationToken);
            ContentFingerprint = CreateContentFingerprint(cancellationToken);
        }

        public long EventCount { get; }
        public long NoteOnEventCount { get; }
        public string ContentFingerprint { get; }
        public IReadOnlyList<CanonicalPureMidiAudioFragmentDescriptor> PureMidiAudioFragments { get; }
        public IReadOnlyList<CanonicalMidiPresetReference> PureMidiPresetReferences { get; }

        public void MarkNoteFreeTracks(IReadOnlyDictionary<MidoraId, int> indices, Span<bool> result)
        {
            // Reuse the compile-time channel summaries: NoteOff and zero-velocity
            // NoteOn alone can change a sibling. Never infer this from NoteOn count.
            foreach (var root in _plan.Roots)
                foreach (var source in root.Tracks)
                {
                    if (!indices.TryGetValue(source.Track.Id, out int index)) continue;
                    bool proven = true;
                    foreach (var segment in source.Track.Segments)
                        if (segment.Notes.Count != 0 ||
                            !_channelAnalysis.TryGetValue(segment.Id, out var analysis) || analysis.HasRawNotes)
                        {
                            proven = false;
                            break;
                        }
                    result[index] = proven;
                }
        }

        private CanonicalPureMidiAudioFragmentDescriptor[] BuildAudioFragments(
            CancellationToken cancellationToken)
        {
            List<CanonicalPureMidiAudioFragmentDescriptor> result = [];
            foreach (PureMidiRootPlan rootPlan in _plan.Roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_unitByRoot.TryGetValue(rootPlan.Root.Id, out int unit)) continue;
                foreach (PureMidiRootInterval interval in rootPlan.Intervals)
                {
                    long start = Math.Max(_compiledStartTick, interval.StartTick);
                    long end = Math.Min(_compiledEndTick, interval.EndTick);
                    if (end <= start) continue;
                    MidoraId[] contributingTrackIds = rootPlan.Tracks
                        .Where(track => track.Track.Segments.Any(segment => IsRepresentableMidiSegment(segment) &&
                            segment.ProjectStartTick < interval.EndTick
                            && checked(segment.ProjectStartTick + segment.LengthTicks) > interval.StartTick))
                        .Select(track => track.Track.Id)
                        .Order()
                        .ToArray();
                    result.Add(new(
                        rootPlan.Root.Id,
                        interval.GroupId,
                        start,
                        end,
                        checked((byte)(unit >> 4)),
                        checked((byte)(unit & 15)),
                        rootPlan.Root.ChannelMode,
                        CreateAudioFragmentFingerprint(rootPlan, interval),
                        contributingTrackIds));
                }
            }
            return result.ToArray();
        }

        private string CreateAudioFragmentFingerprint(
            PureMidiRootPlan rootPlan,
            PureMidiRootInterval interval)
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            // Source hashes cannot capture a change to generated resets or state recovery.
            // Keep the implicit cutoff dependency in the new projection ABI.
            bool implicitCutoff = !_resetDefaults.Controllers.ContainsKey(74)
                && Array.BinarySearch(_analysis[(rootPlan.Root.Id, interval.GroupId)].UsedTargets,
                    ControlTargetKey(74)) >= 0;
            AppendText(PureMidiAudioFragmentFingerprintAbi);
            if (implicitCutoff) AppendLong(BuiltInControllerReset(74));
            AppendLong(rootPlan.Root.Id.Value);
            AppendLong((int)rootPlan.Root.ChannelMode);
            AppendLong(interval.GroupId.Value);
            AppendLong(interval.StartTick);
            AppendLong(interval.EndTick);
            AppendInitialState(_resetDefaults);
            foreach (PureMidiTrackPlan trackPlan in rootPlan.Tracks.OrderBy(value => value.TrackOrder))
            {
                foreach (MidiSegment segment in trackPlan.Track.Segments
                    .Where(value => IsRepresentableMidiSegment(value) && value.ProjectStartTick < interval.EndTick
                        && checked(value.ProjectStartTick + value.LengthTicks) > interval.StartTick)
                    .OrderBy(value => value.ProjectStartTick)
                    .ThenBy(value => value.Id))
                {
                    AppendLong(trackPlan.Track.Id.Value);
                    AppendLong(trackPlan.TrackOrder);
                    AppendLong(segment.Id.Value);
                    AppendLong(segment.ProjectStartTick);
                    AppendLong(segment.LengthTicks);
                    AppendLong(segment.ContentOffsetTick);
                    AppendText(segment.PagedContentFingerprint ?? string.Empty);
                    AppendDirectNoteContent(segment.Notes);
                    AppendDirectChannelEventContent(segment.ChannelEvents);
                    AppendOpaqueMidiContent(segment.OpaqueEvents);
                }
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());

            void AppendDirectNoteContent(DirectMidiNoteCollection notes)
            {
                AppendLong(notes.HasPagedSource ? 1 : 0);
                AppendLong(notes.ClearsPagedSource ? 1 : 0);
                MidoraId[] removed = notes.RemovedSourceIds.Order().ToArray();
                AppendLong(removed.Length);
                foreach (MidoraId id in removed)
                    AppendLong(id.Value);
                DirectMidiNoteValue[] edited = notes.EditedValues
                    .OrderBy(value => value.Id)
                    .ToArray();
                AppendLong(edited.Length);
                foreach (DirectMidiNoteValue value in edited)
                {
                    AppendLong(value.Id.Value);
                    AppendLong(value.StartTick);
                    AppendLong(value.LengthTicks);
                    AppendLong(value.Key);
                    AppendLong(value.NoteOnVelocity);
                    AppendLong(value.NoteOffVelocity);
                    AppendLong(value.NoteOnOrder);
                    AppendLong(value.NoteOffOrder);
                }
            }

            void AppendDirectChannelEventContent(DirectMidiChannelEventCollection events)
            {
                AppendLong(events.HasPagedSource ? 1 : 0);
                AppendLong(events.ClearsPagedSource ? 1 : 0);
                MidoraId[] removed = events.RemovedSourceIds.Order().ToArray();
                AppendLong(removed.Length);
                foreach (MidoraId id in removed)
                    AppendLong(id.Value);
                DirectMidiChannelEventValue[] edited = events.EditedValues
                    .OrderBy(value => value.Id)
                    .ToArray();
                AppendLong(edited.Length);
                foreach (DirectMidiChannelEventValue value in edited)
                {
                    AppendLong(value.Id.Value);
                    AppendLong(value.Tick);
                    AppendLong((int)value.Kind);
                    AppendLong(value.Data1);
                    AppendLong(value.Data2);
                    AppendLong(value.Order);
                }
            }

            void AppendOpaqueMidiContent(OpaqueMidiEventCollection events)
            {
                AppendLong(events.HasPagedSource ? 1 : 0);
                AppendLong(events.ClearsPagedSource ? 1 : 0);
                MidoraId[] removed = events.RemovedSourceIds.Order().ToArray();
                AppendLong(removed.Length);
                foreach (MidoraId id in removed)
                    AppendLong(id.Value);
                OpaqueMidiEventValue[] edited = events.EditedValues
                    .OrderBy(value => value.Id)
                    .ToArray();
                AppendLong(edited.Length);
                foreach (OpaqueMidiEventValue value in edited)
                {
                    AppendLong(value.Id.Value);
                    AppendLong(value.Tick);
                    AppendLong((int)value.Kind);
                    AppendLong(value.MetaType);
                    AppendLong(value.Order);
                    AppendLong(value.Payload.Length);
                    hash.AppendData(value.Payload.Span);
                }
            }

            void AppendInitialState(MidiInitialState value)
            {
                AppendLong(value.BankMsb ?? -1);
                AppendLong(value.BankLsb ?? -1);
                AppendLong(value.Program ?? -1);
                AppendLong(value.PitchBend ?? -1);
                AppendLong(value.PitchBendRangeSemitones ?? -1);
                AppendLong(value.PitchBendRangeCents ?? -1);
                foreach ((int key, int item) in value.Controllers.OrderBy(item => item.Key))
                {
                    AppendLong(key);
                    AppendLong(item);
                }
                foreach ((int key, int item) in value.RegisteredParameters.OrderBy(item => item.Key))
                {
                    AppendLong(key);
                    AppendLong(item);
                }
                foreach ((int key, int item) in value.NonRegisteredParameters.OrderBy(item => item.Key))
                {
                    AppendLong(key);
                    AppendLong(item);
                }
            }

            void AppendLong(long value)
            {
                Span<byte> bytes = stackalloc byte[8];
                BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
                hash.AppendData(bytes);
            }

            void AppendText(string value)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(value);
                AppendLong(bytes.Length);
                hash.AppendData(bytes);
            }
        }

        private void AppendRootProjection(PureMidiRootPlan root, int unit,
            long startTick, long endTick, bool includeStateAtStart,
            ICollection<CanonicalMidiEvent> events, CancellationToken cancellationToken)
        {
            byte port = checked((byte)(unit >> 4));
            byte channel = checked((byte)(unit & 15));
            foreach (var track in root.Tracks)
            {
                foreach (var segment in track.Track.Segments.Where(IsRepresentableMidiSegment))
                    AppendSegmentRange(root.Root, track, segment, port, channel, startTick, endTick,
                        events, cancellationToken);
            }
            AppendRootRangeState(root, port, channel, startTick, includeStateAtStart,
                demandedMonitoringSourceIds: null, events, cancellationToken);
            AppendLifecycleRange(root, port, channel, startTick, endTick, events, cancellationToken);
        }

        public IEnumerable<CanonicalMidiEventPage> QueryPages(
            long startTick,
            long endTick,
            bool includeStateAtStart,
            CancellationToken cancellationToken = default)
        {
            if (startTick < _compiledStartTick || endTick > _compiledEndTick || endTick <= startTick)
                throw new ArgumentOutOfRangeException(nameof(startTick));

            using BoundedCanonicalMidiRenderEventSorter sorter = new();
            CanonicalMidiRenderSortSink events = new(sorter);
            foreach (PureMidiRootPlan rootPlan in _plan.Roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_unitByRoot.TryGetValue(rootPlan.Root.Id, out int unit)) continue;
                AppendRootProjection(rootPlan, unit, startTick, endTick, includeStateAtStart,
                    events, cancellationToken);
            }

            foreach (CanonicalMidiEventPage page in sorter.ReadCanonicalPages(cancellationToken))
                yield return page;
        }

        public IEnumerable<CanonicalMidiRenderEventPage> QueryRenderPages(
            long startTick,
            long endTick,
            bool includeStateAtStart,
            CancellationToken cancellationToken = default) =>
            QueryRenderPagesCore(
                startTick,
                endTick,
                includeStateAtStart,
                demandedMonitoringSourceIds: null,
                cancellationToken);

        public IEnumerable<CanonicalMidiRenderEventPage> QueryRenderPages(
            long startTick,
            long endTick,
            bool includeStateAtStart,
            IReadOnlySet<MidoraId> demandedMonitoringSourceIds,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(demandedMonitoringSourceIds);
            return QueryRenderPagesCore(
                startTick,
                endTick,
                includeStateAtStart,
                demandedMonitoringSourceIds,
                cancellationToken);
        }

        public IEnumerable<CanonicalMidiEvent> QueryRootRestores(CancellationToken cancellationToken)
        {
            if (_compiledStartTick == 0) yield break;
            using BoundedCanonicalMidiRenderEventSorter sorter = new();
            CanonicalMidiRenderSortSink sink = new(sorter);
            foreach (var root in _plan.Roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_unitByRoot.TryGetValue(root.Root.Id, out int unit)) continue;
                AppendRootRangeState(root, (byte)(unit >> 4), (byte)(unit & 15),
                    _compiledStartTick, true, null, sink, cancellationToken);
            }
            foreach (var page in sorter.ReadCanonicalPages(cancellationToken))
                foreach (var value in page.Items) yield return value;
        }

        public IEnumerable<CanonicalMidiRenderEventPage> QueryAudioWindow(
            long startTick, long endTick, bool includeStateAtStart, bool includeTerminal,
            IReadOnlySet<MidoraId>? demandedSources, CancellationToken cancellationToken,
            PureMidiContentPack.EndpointReader? reader, IReadOnlySet<MidoraId>? controlsOnly) =>
            QueryRenderPagesCore(startTick, endTick, includeStateAtStart, demandedSources,
                cancellationToken, includeTerminal, reader, controlsOnly);

        // Preparing: use the same selected sources and segment/local
        // interval as AppendSegmentRange, but only for the unambiguous
        // first segment of each track. No predecessor, clip or history.
        private void DecodeFirstEndpoints(PureMidiContentPack.EndpointReader reader,
            IReadOnlySet<MidoraId> demanded, long endTick, CancellationToken token, IReadOnlySet<MidoraId>? controlsOnly)
        {
            int remaining = reader.FirstBatchSegmentLimit;
            foreach (var root in _plan.Roots)
            {
                if (!_unitByRoot.ContainsKey(root.Root.Id)) continue;
                foreach (var track in root.Tracks)
                {
                    token.ThrowIfCancellationRequested();
                    if (!demanded.Contains(track.Track.Id) || track.Segments.Length == 0
                        || controlsOnly?.Contains(track.Track.Id) == true) continue;
                    // Budget even the earlier short, edited or ambiguous segments:
                    // their cursors share the directory with staged reads.
                    foreach (var segment in track.Segments)
                    {
                        if (segment.ProjectStartTick >= endTick) break;
                        if (--remaining < 0)
                        {
                            reader.ReleaseBatch();
                            return;
                        }
                    }
                    var first = track.Segments[0];
                    if (first.ProjectStartTick != 0 || first.LengthTicks < endTick) continue;
                    reader.ConsiderFirstNotes(first.Notes, first.ContentOffsetTick, ContentBoundary(first, endTick));
                }
            }
            reader.DecodeFirstNotes(token);
        }

        private IEnumerable<CanonicalMidiRenderEventPage> QueryRenderPagesCore(
            long startTick,
            long endTick,
            bool includeStateAtStart,
            IReadOnlySet<MidoraId>? demandedMonitoringSourceIds,
            CancellationToken cancellationToken,
            bool? audioTerminal = null,
            PureMidiContentPack.EndpointReader? reader = null, IReadOnlySet<MidoraId>? controlsOnly = null)
        {
            if (startTick < _compiledStartTick || endTick > _compiledEndTick || endTick < startTick
                || endTick == startTick && audioTerminal != true)
                throw new ArgumentOutOfRangeException(nameof(startTick));

            if (startTick == 0 && audioTerminal == false && reader is { CanBatch: true }
                && demandedMonitoringSourceIds is not null && Environment.ProcessorCount >= 4)
            {
                DecodeFirstEndpoints(reader, demandedMonitoringSourceIds, endTick, cancellationToken, controlsOnly);
            }
            using BoundedCanonicalMidiRenderEventSorter sorter = new();
            CanonicalMidiRenderSortSink sink = new(sorter);
            foreach (PureMidiRootPlan rootPlan in _plan.Roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_unitByRoot.TryGetValue(rootPlan.Root.Id, out int unit)) continue;
                bool lifecycleDemanded = demandedMonitoringSourceIds is null
                    || demandedMonitoringSourceIds.Contains(rootPlan.Root.Id);
                if (!lifecycleDemanded
                    && demandedMonitoringSourceIds is not null
                    && !rootPlan.Tracks.Any(value =>
                        demandedMonitoringSourceIds.Contains(value.Track.Id)))
                {
                    continue;
                }
                byte port = checked((byte)(unit >> 4));
                byte channel = checked((byte)(unit & 15));
                foreach (PureMidiTrackPlan trackPlan in rootPlan.Tracks)
                {
                    if (demandedMonitoringSourceIds is not null
                        && !demandedMonitoringSourceIds.Contains(trackPlan.Track.Id))
                    {
                        continue;
                    }
                    // The range plan is ordered, non-overlapping within a track
                    // (SRS 23). A segment ending on the left edge can still own
                    // releases. At the compilation origin itself that predecessor
                    // is outside the plan, so retain the complete boundary path.
                    if (startTick == _compiledStartTick && startTick != 0)
                    {
                        foreach (var segment in trackPlan.Track.Segments)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (IsRepresentableMidiSegment(segment)) Append(trackPlan, segment);
                        }
                        continue;
                    }

                    var segments = trackPlan.Segments;
                    int first = 0, last = segments.Length;
                    while (first < last)
                    {
                        int mid = first + ((last - first) >> 1);
                        if (segments[mid].ProjectStartTick + segments[mid].LengthTicks < startTick)
                            first = mid + 1;
                        else last = mid;
                    }
                    for (int i = first; i < segments.Length && segments[i].ProjectStartTick < endTick; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Append(trackPlan, segments[i]);
                    }
                }

                void Append(PureMidiTrackPlan track, MidiSegment segment)
                {
                    // This branch emits only paired/channel events. State,
                    // SysEx modes and Root lifecycle are separate consumers.
                    bool includeNotes = segment.Notes.Count != 0 && controlsOnly?.Contains(track.Track.Id) != true;
                    if (!includeNotes && segment.ChannelEvents.Count == 0) return;
                    AppendSegmentRange(rootPlan.Root, track, segment, port, channel, startTick,
                        endTick, sink, cancellationToken,
                        includePairedNotes: includeNotes, includeCompiledEnd: audioTerminal ?? true, reader: reader);
                }
                AppendRootRangeState(
                    rootPlan,
                    port,
                    channel,
                    startTick,
                    includeStateAtStart,
                    demandedMonitoringSourceIds,
                    sink,
                    cancellationToken);
                if (lifecycleDemanded)
                {
                    AppendLifecycleRange(
                        rootPlan,
                        port,
                        channel,
                        startTick,
                        endTick,
                        sink,
                        cancellationToken,
                        includeCompiledEnd: audioTerminal ?? true);
                }
            }
            reader?.ReleaseBatch();
            foreach (CanonicalMidiRenderEventPage page in sorter.ReadPages(cancellationToken))
                yield return page;
        }

        bool ICompletePureMidiSmfTrackPageSource.ContainsTrack(MidoraId id) => _smfIndex.ContainsKey(id);

        public IEnumerable<CanonicalSmfTrackChannelEventPage> QueryTrackChannelEventPages(
            MidoraId exportTrackId,
            long startTick,
            long endTick,
            CancellationToken cancellationToken = default)
        {
            if (exportTrackId == default
                || startTick < _compiledStartTick
                || endTick > _compiledEndTick
                || endTick <= startTick)
            {
                throw new ArgumentOutOfRangeException(nameof(exportTrackId));
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!_smfIndex.TryGetValue(exportTrackId, out var pair)
                || !_unitByRoot.TryGetValue(pair.Root.Root.Id, out int unit))
                yield break;
            var (rootPlan, trackPlan) = pair;
            // Do not use ExportEndTick: a segment ending at the cut may still
            // contribute a release at time zero. A track without *any* segment
            // never carries state restoration, lifecycle or note endpoints.
            if (trackPlan.Track.Segments.Count == 0) yield break;
            using BoundedCanonicalSmfEventSorter sorter = new();
            CanonicalSmfSortSink sink = new(sorter);
            byte port = checked((byte)(unit >> 4));
            byte channel = checked((byte)(unit & 15));
            foreach (MidiSegment segment in trackPlan.Track.Segments.Where(IsRepresentableMidiSegment))
            {
                AppendSegmentRange(
                    rootPlan.Root,
                    trackPlan,
                    segment,
                    port,
                    channel,
                    startTick,
                    endTick,
                    sink,
                    cancellationToken);
            }
            FilteringSink lifecycle = new(sink, value => value.ExportTrackId == exportTrackId);
            if (startTick == _compiledStartTick && rootPlan.RestoreTrackId == exportTrackId)
                AppendRootRangeState(rootPlan, port, channel, startTick, true, null, sink, cancellationToken);
            AppendLifecycleRange(
                rootPlan,
                port,
                channel,
                startTick,
                endTick,
                lifecycle,
                cancellationToken,
                requiredExportTrackId: exportTrackId);
            foreach (CanonicalSmfTrackChannelEventPage page in sorter.ReadPages(cancellationToken))
                yield return page;
        }

        public IEnumerable<CanonicalOpaqueMidiEventPage> QueryTrackOpaqueEventPages(
            MidoraId exportTrackId,
            long startTick,
            long endTick,
            CancellationToken cancellationToken = default)
        {
            if (exportTrackId == default
                || startTick < _compiledStartTick
                || endTick > _compiledEndTick
                || endTick <= startTick)
            {
                throw new ArgumentOutOfRangeException(nameof(exportTrackId));
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!_smfIndex.TryGetValue(exportTrackId, out var pair) || pair.Track.Segments.Length == 0)
                yield break;
            var (rootPlan, trackPlan) = pair;
            using BoundedCanonicalOpaqueEventSorter sorter = new();
            foreach (MidiSegment segment in trackPlan.Segments)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long contentStart = segment.ContentOffsetTick;
                long contentEnd = checked(contentStart + segment.LengthTicks);
                foreach (OpaqueMidiEventValue value in segment.OpaqueEvents.QueryValues(
                    contentStart,
                    contentEnd))
                {
                    long absoluteTick = ProjectTick(segment, value.Tick);
                    if (absoluteTick < startTick || absoluteTick >= endTick) continue;
                    SourceReference source = DirectSource(
                        rootPlan.Root.Id,
                        trackPlan.Track.Id,
                        segment.Id,
                        value.Id,
                        absoluteTick,
                        SourceOrigin.OpaqueMidiEvent);
                    sorter.Add(new(
                        trackPlan.Track.Id,
                        absoluteTick,
                        value.Kind,
                        value.MetaType,
                        value.Payload,
                        value.Order,
                        source,
                        trackPlan.TrackOrder));
                }
            }
            foreach (CanonicalOpaqueMidiEventPage page in sorter.ReadPages(cancellationToken))
                yield return page;
        }

        private void AppendSegmentRange(
            MidiChannelRoot root,
            PureMidiTrackPlan trackPlan,
            MidiSegment segment,
            byte port,
            byte channel,
            long startTick,
            long endTick,
            ICollection<CanonicalMidiEvent> output,
            CancellationToken cancellationToken,
            bool includePairedNotes = true,
            bool includeCompiledEnd = true,
            PureMidiContentPack.EndpointReader? reader = null)
        {
            bool terminal = includeCompiledEnd && endTick == _compiledEndTick;
            long segmentEnd = checked(segment.ProjectStartTick + segment.LengthTicks);
            if (segment.ProjectStartTick >= endTick || segmentEnd < startTick) return;
            // A release at a page seam still belongs to its compiled lifetime.
            // At the origin, exclude a disconnected predecessor (including
            // Fixed roots reserved without any active segments in this cut).
            if (segmentEnd == _compiledStartTick && !_channelAnalysis.ContainsKey(segment.Id)) return;
            long contentStart = segment.ContentOffsetTick;
            long contentEnd = checked(contentStart + segment.LengthTicks);
            long queryContentStart = ContentBoundary(segment, startTick);
            long queryContentEnd = ContentBoundary(segment, endTick);

            long endpointQueryEnd = Math.Max(queryContentEnd, SaturatingAdd(queryContentStart, 1));
            if (includePairedNotes)
            {
                PureMidiContentPack.EndpointReader.NoteSlice starts = startTick == endTick ? default
                    : reader?.Notes(segment.Notes, queryContentStart, endpointQueryEnd, true, cancellationToken)
                        ?? new(segment.Notes.QueryStartValues(queryContentStart, endpointQueryEnd));
                foreach (DirectMidiNoteValue note in starts)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (note.StartTick < contentStart || note.StartTick >= contentEnd) continue;
                    long absoluteStart = ProjectTick(segment, note.StartTick);
                    if (absoluteStart < startTick || absoluteStart >= endTick) continue;
                    SourceReference source = DirectSource(
                        root.Id,
                        trackPlan.Track.Id,
                        segment.Id,
                        note.Id,
                        absoluteStart,
                        SourceOrigin.DirectMidiNote);
                    AddDirect(
                        absoluteStart,
                        note.NoteOnOrder,
                        endpointOrder: 1,
                        note.Id,
                        MidiMessage.NoteOn(
                            channel,
                            checked((byte)note.Key),
                            checked((byte)note.NoteOnVelocity)),
                        source,
                        trackPlan,
                        output,
                        port,
                        channel);
                }

                long noteEndQueryEnd = endpointQueryEnd;
                if (terminal && noteEndQueryEnd < long.MaxValue)
                {
                    noteEndQueryEnd++;
                }
                if (segmentEnd < endTick && noteEndQueryEnd <= contentEnd && contentEnd < long.MaxValue)
                    noteEndQueryEnd = contentEnd + 1;
                var ends = reader?.Notes(segment.Notes, queryContentStart, noteEndQueryEnd, false, cancellationToken)
                    ?? new PureMidiContentPack.EndpointReader.NoteSlice(
                        segment.Notes.QueryEndValues(queryContentStart, noteEndQueryEnd));
                foreach (DirectMidiNoteValue note in ends)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (note.StartTick < contentStart || note.StartTick >= contentEnd) continue;
                    // Gates crossing the content boundary are emitted only by the
                    // clipped-end query below, including a window starting at that end.
                    if (SaturatingAdd(note.StartTick, note.LengthTicks) > contentEnd) continue;
                    long absoluteStart = ProjectTick(segment, note.StartTick);
                    long absoluteEnd = Math.Min(segmentEnd, SaturatingAdd(absoluteStart, note.LengthTicks));
                    if (absoluteEnd < startTick
                        || absoluteEnd > endTick
                        || absoluteEnd == endTick && !terminal)
                    {
                        continue;
                    }
                    SourceReference source = DirectSource(
                        root.Id,
                        trackPlan.Track.Id,
                        segment.Id,
                        note.Id,
                        absoluteEnd,
                        SourceOrigin.DirectMidiNote);
                    AddDirect(
                        absoluteEnd,
                        note.NoteOffOrder,
                        endpointOrder: 0,
                        note.Id,
                        MidiMessage.NoteOff(
                            channel,
                            checked((byte)note.Key),
                            checked((byte)note.NoteOffVelocity)),
                        source,
                        trackPlan,
                        output,
                        port,
                        channel);
                }

                bool includeSegmentEnd = segmentEnd >= startTick
                    && (segmentEnd < endTick
                        || terminal && segmentEnd == endTick);
                if (includeSegmentEnd)
                {
                    // A half-open endpoint query cannot include Int64.MaxValue.
                    // At that single boundary recover exact releases as well as
                    // clipped gates from the last tick, without scanning history.
                    foreach (DirectMidiNoteValue note in contentEnd == long.MaxValue
                        ? ActivePairedNotes(segment, segmentEnd, true, cancellationToken)
                        : segment.Notes.QueryActiveValues(contentEnd))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (note.StartTick < contentStart || note.StartTick >= contentEnd) continue;
                        SourceReference source = DirectSource(
                            root.Id,
                            trackPlan.Track.Id,
                            segment.Id,
                            note.Id,
                            segmentEnd,
                            SourceOrigin.DirectMidiNote);
                        AddDirect(
                            segmentEnd,
                            note.NoteOffOrder,
                            endpointOrder: 0,
                            note.Id,
                            MidiMessage.NoteOff(
                                channel,
                                checked((byte)note.Key),
                                checked((byte)note.NoteOffVelocity)),
                            source,
                            trackPlan,
                            output,
                            port,
                            channel,
                            CanonicalEventRole.DirectMidi);
                    }
                }

            }

            long channelEnd = terminal && queryContentEnd < contentEnd
                ? queryContentEnd + 1 : endpointQueryEnd;
            var channels = reader?.Channels(segment.ChannelEvents, queryContentStart, channelEnd, cancellationToken)
                ?? new PureMidiContentPack.EndpointReader.ChannelSlice(
                    segment.ChannelEvents.QueryOrderedValues(queryContentStart, channelEnd));
            foreach (DirectMidiChannelEventValue value in channels)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (value.Tick < contentStart || value.Tick >= contentEnd) continue;
                long absoluteTick = ProjectTick(segment, value.Tick);
                MidiMessage message = ToMidiMessage(value, channel);
                long target = SemanticTargetForMessage(message);
                if (absoluteTick < startTick) continue;
                if (absoluteTick >= endTick && !(absoluteTick == endTick
                    && terminal && IsNoteOff(message))) continue;
                SourceReference source = DirectSource(
                    root.Id,
                    trackPlan.Track.Id,
                    segment.Id,
                    value.Id,
                    absoluteTick,
                    SourceOrigin.DirectMidiChannelEvent);
                AddDirect(
                    absoluteTick,
                    value.Order,
                    endpointOrder: 1,
                    value.Id,
                    message,
                    source,
                    trackPlan,
                    output,
                    port,
                    channel,
                    CanonicalEventRole.DirectMidi,
                    target);
            }
            if ((segmentEnd >= startTick
                    && (segmentEnd < endTick
                        || terminal && segmentEnd == endTick))
                && _channelAnalysis.TryGetValue(segment.Id, out var analysis)
                && analysis.HasRawNotes && analysis.RawBoundaryNoteKeys.AsSpan().ContainsAnyExcept(0L))
            {
                AppendRemainingNoteOffs(root, [(trackPlan, segment)], analysis.RawBoundaryNoteKeys, segmentEnd,
                    port, channel, output, cancellationToken, rawOnly: true);
            }
        }

        private IEnumerable<(PureMidiTrackPlan TrackPlan, MidiSegment Segment)>
            EnumerateAnalysisSegments(PureMidiRootPlan rootPlan) =>
            EnumerateIntervalMembers(rootPlan).Select(static item => (item.TrackPlan, item.Segment));

        private IEnumerable<(PureMidiTrackPlan TrackPlan, MidiSegment Segment, int Index)>
            EnumerateIntervalMembers(PureMidiRootPlan rootPlan)
        {
            var intervals = rootPlan.Intervals;
            if (intervals.Length == 0) yield break;
            foreach (PureMidiTrackPlan trackPlan in rootPlan.Tracks)
            {
                // Use the full track, NOT trackPlan.Segments. The latter may
                // omit an already-ended sibling needed for mid-range state.
                int index = 0;
                foreach (MidiSegment segment in trackPlan.Track.Segments
                    .Where(IsRepresentableMidiSegment)
                    .Where(value => value.ProjectStartTick < _compiledEndTick)
                    .OrderBy(value => value.ProjectStartTick)
                    .ThenBy(value => value.Id))
                {
                    while (index < intervals.Length && intervals[index].EndTick <= segment.ProjectStartTick)
                        index++;
                    if (index == intervals.Length) break;
                    if (checked(segment.ProjectStartTick + segment.LengthTicks) > intervals[index].StartTick)
                        yield return (trackPlan, segment, index);
                }
            }
        }

        private string CreateContentFingerprint(CancellationToken cancellationToken)
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            AppendText("MIDORA_PURE_MIDI_CANONICAL_RANGE_V2");
            AppendLong(_compiledStartTick);
            AppendLong(_compiledEndTick);
            foreach (PureMidiRootPlan rootPlan in _plan.Roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AppendLong(rootPlan.Root.Id.Value);
                AppendLong(_unitByRoot.GetValueOrDefault(rootPlan.Root.Id, -1));
            }
            // Reuse the full lifecycle identities already computed above. They
            // include prior sibling state, defaults and COW content, not merely
            // Segments intersecting the requested playback range. Re-hashing
            // only that subset could reuse stale range state after an edit.
            foreach (CanonicalPureMidiAudioFragmentDescriptor fragment in PureMidiAudioFragments)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AppendText(fragment.SemanticFingerprint);
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());

            void AppendLong(long value)
            {
                Span<byte> bytes = stackalloc byte[8];
                BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
                hash.AppendData(bytes);
            }

            void AppendText(string value)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(value);
                AppendLong(bytes.Length);
                hash.AppendData(bytes);
            }
        }

        private static void AddDirect(
            long tick,
            long explicitOrder,
            int endpointOrder,
            MidoraId stableId,
            MidiMessage message,
            SourceReference source,
            PureMidiTrackPlan trackPlan,
            ICollection<CanonicalMidiEvent> output,
            byte port,
            byte channel,
            CanonicalEventRole role = CanonicalEventRole.DirectMidi,
            long semanticTarget = long.MinValue)
        {
            if (endpointOrder is < 0 or > 1)
            {
                throw new ArgumentOutOfRangeException(nameof(endpointOrder));
            }
            long stableOrder = EncodeDirectMidiStableOrder(message, stableId);
            output.Add(new(
                tick,
                port,
                channel,
                message,
                role,
                stableOrder,
                semanticTarget,
                stableOrder,
                source,
                trackPlan.Track.Id,
                trackPlan.TrackOrder,
                explicitOrder));
        }

        private static long SaturatingAdd(long left, long right) =>
            right <= 0 || left > long.MaxValue - right ? long.MaxValue : left + right;

        private sealed record SegmentChannelAnalysis(
            long[] UsedTargets,
            long[] RawBoundaryNoteKeys,
            bool HasRawNotes,
            long FirstRawNoteTick);

        private sealed class CanonicalSmfSortSink(BoundedCanonicalSmfEventSorter sorter) :
            ICollection<CanonicalMidiEvent>
        {
            public int Count => throw new NotSupportedException();
            public bool IsReadOnly => false;

            public void Add(CanonicalMidiEvent item) => sorter.Add(new(
                item.ExportTrackId,
                item.Tick,
                item.ZeroBasedPort,
                item.ZeroBasedChannel,
                item.Message,
                item.Role,
                item.SmfEventOrder,
                item.Source.DirectMidiObjectId) { IsPendingBankRestore = item.IsPendingBankRestore });

            public void Clear() => throw new NotSupportedException();
            public bool Contains(CanonicalMidiEvent item) => throw new NotSupportedException();
            public void CopyTo(CanonicalMidiEvent[] array, int arrayIndex) =>
                throw new NotSupportedException();
            public bool Remove(CanonicalMidiEvent item) => throw new NotSupportedException();
            public IEnumerator<CanonicalMidiEvent> GetEnumerator() =>
                throw new NotSupportedException();
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
                GetEnumerator();
        }

        private sealed class CanonicalMidiRenderSortSink(
            BoundedCanonicalMidiRenderEventSorter sorter) : ICollection<CanonicalMidiEvent>
        {
            public int Count => throw new NotSupportedException();
            public bool IsReadOnly => false;
            public void Add(CanonicalMidiEvent item) => sorter.Add(item);
            public void Clear() => throw new NotSupportedException();
            public bool Contains(CanonicalMidiEvent item) => throw new NotSupportedException();
            public void CopyTo(CanonicalMidiEvent[] array, int arrayIndex) =>
                throw new NotSupportedException();
            public bool Remove(CanonicalMidiEvent item) => throw new NotSupportedException();
            public IEnumerator<CanonicalMidiEvent> GetEnumerator() =>
                throw new NotSupportedException();
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
                GetEnumerator();
        }
    }
}
