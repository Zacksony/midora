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
        ICanonicalSmfTrackPageSource,
        ICanonicalPureMidiAudioMetadataSource
    {
        private readonly PureMidiPlan _plan;
        private readonly IReadOnlyDictionary<MidoraId, int> _unitByRoot;
        private readonly MidiInitialState _resetDefaults;
        private readonly long _compiledStartTick;
        private readonly long _compiledEndTick;
        private readonly Dictionary<(MidoraId RootId, MidoraId GroupId), RootIntervalAnalysis> _analysis = [];
        private readonly Dictionary<MidoraId, SegmentChannelAnalysis> _channelAnalysis = [];
        private readonly Dictionary<MidoraId, long[]> _terminalNotes = [];

        public PureMidiPagedCanonicalSource(
            PureMidiPlan plan,
            IReadOnlyDictionary<MidoraId, int> unitByRoot,
            MidiInitialState resetDefaults,
            long compiledStartTick,
            long compiledEndTick,
            CancellationToken cancellationToken,
            PureMidiEndpointPrefixCache prefixCache)
        {
            _plan = plan;
            _unitByRoot = new Dictionary<MidoraId, int>(unitByRoot);
            _resetDefaults = resetDefaults.Clone();
            _compiledStartTick = compiledStartTick;
            _compiledEndTick = compiledEndTick;
            BuildAnalysis(cancellationToken);
            BuildTerminalNoteCounts(prefixCache, cancellationToken);
            (EventCount, NoteOnEventCount) = CountEvents(cancellationToken);
            PureMidiAudioFragments = BuildAudioFragments(cancellationToken);
            ContentFingerprint = CreateContentFingerprint(cancellationToken);
            PureMidiPresetReferences = BuildPresetReferences(cancellationToken);
        }

        public long EventCount { get; }
        public long NoteOnEventCount { get; }
        public string ContentFingerprint { get; }
        public IReadOnlyList<CanonicalPureMidiAudioFragmentDescriptor> PureMidiAudioFragments { get; }
        public IReadOnlyList<CanonicalMidiPresetReference> PureMidiPresetReferences { get; }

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

        private CanonicalMidiPresetReference[] BuildPresetReferences(
            CancellationToken cancellationToken)
        {
            HashSet<CanonicalMidiPresetReference> result = [];
            foreach (PureMidiRootPlan rootPlan in _plan.Roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_unitByRoot.TryGetValue(rootPlan.Root.Id, out int unit)) continue;
                HashSet<byte> banks = [0];
                HashSet<byte> programs = [0];
                foreach (PureMidiTrackPlan trackPlan in rootPlan.Tracks)
                {
                    foreach (MidiSegment segment in trackPlan.Track.Segments.Where(segment =>
                        _channelAnalysis.ContainsKey(segment.Id)))
                    {
                        SegmentChannelAnalysis analysis = _channelAnalysis[segment.Id];
                        banks.UnionWith(analysis.ReferencedBanks);
                        programs.UnionWith(analysis.ReferencedPrograms);
                    }
                }
                byte port = checked((byte)(unit >> 4));
                byte channel = checked((byte)(unit & 15));
                foreach (byte bank in banks)
                    foreach (byte program in programs)
                        result.Add(new(port, channel, bank, program));
            }
            return result
                .OrderBy(value => value.ZeroBasedPort)
                .ThenBy(value => value.ZeroBasedChannel)
                .ThenBy(value => value.Bank)
                .ThenBy(value => value.Program)
                .ToArray();
        }

        private string CreateAudioFragmentFingerprint(
            PureMidiRootPlan rootPlan,
            PureMidiRootInterval interval)
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            // Paged descriptors hash source values, not the synthesized Reset messages.
            // Preserve every unaffected V4 cache entry, but never reuse audio that
            // implicitly initialized cutoff to 0. Targets are already sorted per Root.
            bool implicitCutoff = !_resetDefaults.Controllers.ContainsKey(74)
                && Array.BinarySearch(_analysis[(rootPlan.Root.Id, interval.GroupId)].UsedTargets,
                    ControlTargetKey(74)) >= 0;
            AppendText(implicitCutoff ? "MIDORA_PURE_MIDI_AUDIO_FRAGMENT_V5_CC74" : PureMidiAudioFragmentFingerprintAbi);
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
                byte port = checked((byte)(unit >> 4));
                byte channel = checked((byte)(unit & 15));
                foreach (PureMidiTrackPlan trackPlan in rootPlan.Tracks)
                {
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
                            includeStateAtStart,
                            events,
                            cancellationToken);
                    }
                }
                AppendRootRangeState(
                    rootPlan,
                    port,
                    channel,
                    startTick,
                    includeStateAtStart,
                    demandedMonitoringSourceIds: null,
                    events,
                    cancellationToken);
                AppendLifecycleRange(
                    rootPlan,
                    port,
                    channel,
                    startTick,
                    endTick,
                    includeStateAtStart,
                    events,
                    cancellationToken);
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
            PureMidiContentPack.EndpointReader? reader) =>
            QueryRenderPagesCore(startTick, endTick, includeStateAtStart, demandedSources,
                cancellationToken, includeTerminal, reader);

        // Preparing: use the same selected sources and segment/local
        // interval as AppendSegmentRange, but only for the unambiguous
        // first segment of each track. No predecessor, clip or history.
        private void DecodeFirstEndpoints(PureMidiContentPack.EndpointReader reader,
            IReadOnlySet<MidoraId> demanded, long endTick, CancellationToken token)
        {
            int remaining = reader.FirstBatchSegmentLimit;
            foreach (var root in _plan.Roots)
            {
                if (!_unitByRoot.ContainsKey(root.Root.Id)) continue;
                foreach (var track in root.Tracks)
                {
                    token.ThrowIfCancellationRequested();
                    if (!demanded.Contains(track.Track.Id) || track.Segments.Length == 0) continue;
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
            PureMidiContentPack.EndpointReader? reader = null)
        {
            if (startTick < _compiledStartTick || endTick > _compiledEndTick || endTick < startTick
                || endTick == startTick && audioTerminal != true)
                throw new ArgumentOutOfRangeException(nameof(startTick));

            if (startTick == 0 && audioTerminal == false && reader is { CanBatch: true }
                && demandedMonitoringSourceIds is not null && Environment.ProcessorCount >= 4)
            {
                DecodeFirstEndpoints(reader, demandedMonitoringSourceIds, endTick, cancellationToken);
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
                    if (segment.Notes.Count == 0 && segment.ChannelEvents.Count == 0) return;
                    AppendSegmentRange(rootPlan.Root, track, segment, port, channel, startTick,
                        endTick, includeStateAtStart, sink, cancellationToken,
                        includeCompiledEnd: audioTerminal ?? true, reader: reader);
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
                        includeStateAtStart,
                        sink,
                        cancellationToken,
                        includeCompiledEnd: audioTerminal ?? true);
                }
            }
            reader?.ReleaseBatch();
            foreach (CanonicalMidiRenderEventPage page in sorter.ReadPages(cancellationToken))
                yield return page;
        }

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

            using BoundedCanonicalSmfEventSorter sorter = new();
            CanonicalSmfSortSink sink = new(sorter);
            foreach (PureMidiRootPlan rootPlan in _plan.Roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PureMidiTrackPlan? trackPlan = rootPlan.Tracks
                    .FirstOrDefault(value => value.Track.Id == exportTrackId);
                if (trackPlan is null || !_unitByRoot.TryGetValue(rootPlan.Root.Id, out int unit))
                    continue;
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
                        includeStateAtStart: false,
                        sink,
                        cancellationToken);
                }
                FilteringSink lifecycle = new(sink, value => value.ExportTrackId == exportTrackId);
                AppendRootRangeState(rootPlan, port, channel, startTick,
                    startTick == _compiledStartTick, null, lifecycle, cancellationToken);
                AppendLifecycleRange(
                    rootPlan,
                    port,
                    channel,
                    startTick,
                    endTick,
                    includeStateAtStart: false,
                    lifecycle,
                    cancellationToken,
                    requiredExportTrackId: exportTrackId);
                break;
            }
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

            using BoundedCanonicalOpaqueEventSorter sorter = new();
            foreach (PureMidiRootPlan rootPlan in _plan.Roots)
            {
                PureMidiTrackPlan? trackPlan = rootPlan.Tracks
                    .FirstOrDefault(value => value.Track.Id == exportTrackId);
                if (trackPlan is null) continue;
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
                break;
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
            bool includeStateAtStart,
            ICollection<CanonicalMidiEvent> output,
            CancellationToken cancellationToken,
            bool includePairedNotes = true,
            bool includeCompiledEnd = true,
            PureMidiContentPack.EndpointReader? reader = null)
        {
            bool terminal = includeCompiledEnd && endTick == _compiledEndTick;
            long segmentEnd = checked(segment.ProjectStartTick + segment.LengthTicks);
            if (segment.ProjectStartTick >= endTick || segmentEnd < startTick) return;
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


        private static int CompareRootStateCandidate(
            RootStateCandidate left,
            RootStateCandidate right)
        {
            int value = left.AbsoluteTick.CompareTo(right.AbsoluteTick);
            if (value != 0) return value;
            value = left.TrackPlan.TrackOrder.CompareTo(right.TrackPlan.TrackOrder);
            if (value != 0) return value;
            value = left.Value.Order.CompareTo(right.Value.Order);
            return value != 0 ? value : left.Value.Id.CompareTo(right.Value.Id);
        }


        private void BuildAnalysis(CancellationToken cancellationToken)
        {
            foreach (PureMidiRootPlan root in _plan.Roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (root.Intervals.Length == 0) continue;
                // BuildRootIntervals merges touching ranges across all selected
                // tracks. A contributing Segment belongs to one component only.
                // Group its analysis as we visit it instead of sorting and
                // scanning every sibling again for each individual interval.
                var groups = new HashSet<long>?[root.Intervals.Length];
                foreach (var (_, segment, index) in EnumerateIntervalMembers(root))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var channel = BuildSegmentChannelAnalysis(segment, cancellationToken);
                    _channelAnalysis.TryAdd(segment.Id, channel);
                    if (channel.UsedTargets.Length != 0)
                        (groups[index] ??= []).UnionWith(channel.UsedTargets);
                }
                for (int i = 0; i < groups.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var targets = groups[i];
                    _analysis.Add((root.Root.Id, root.Intervals[i].GroupId),
                        new(targets is null ? [] : targets.Order().ToArray()));
                }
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

        private static SegmentChannelAnalysis BuildSegmentChannelAnalysis(
            MidiSegment segment,
            CancellationToken cancellationToken)
        {
            const int CheckpointInterval = 16_384;
            long contentStart = segment.ContentOffsetTick;
            long contentEnd = checked(contentStart + segment.LengthTicks);
            HashSet<long> targets = [];
            HashSet<byte> banks = [0];
            HashSet<byte> programs = [0];
            long[] rawActiveNoteCounts = new long[128];
            bool hasRawNotes = false;
            long firstRawNoteTick = long.MaxValue;
            Dictionary<long, DirectMidiChannelEventValue> state = [];
            List<ChannelStateCheckpoint> checkpoints = [];
            long rawNoteOnCount = 0;
            int eventCount = 0;
            foreach (DirectMidiChannelEventValue value in segment.ChannelEvents.QueryOrderedValues(
                contentStart,
                contentEnd))
            {
                cancellationToken.ThrowIfCancellationRequested();
                MidiMessage message = ToMidiMessage(value, channel: 0);
                long target = SemanticTargetForMessage(message);
                if (target != long.MinValue)
                {
                    targets.Add(target);
                    state[target] = value;
                }
                if (value.Kind == DirectMidiChannelEventKind.ControlChange && value.Data1 == 0)
                {
                    banks.Add(checked((byte)value.Data2));
                }
                else if (value.Kind == DirectMidiChannelEventKind.ProgramChange)
                {
                    programs.Add(checked((byte)value.Data1));
                }
                if (message.MessageType == MidiMessageType.NoteOn && message.Byte2 != 0)
                {
                    hasRawNotes = true;
                    firstRawNoteTick = Math.Min(firstRawNoteTick, value.Tick);
                    rawActiveNoteCounts[message.Byte1]++;
                    rawNoteOnCount++;
                }
                else if (message.MessageType == MidiMessageType.NoteOff
                    || message.MessageType == MidiMessageType.NoteOn && message.Byte2 == 0)
                {
                    hasRawNotes = true;
                    firstRawNoteTick = Math.Min(firstRawNoteTick, value.Tick);
                    if (rawActiveNoteCounts[message.Byte1] != 0)
                    {
                        rawActiveNoteCounts[message.Byte1]--;
                    }
                }
                eventCount++;
                if (eventCount % CheckpointInterval == 0 && state.Count != 0)
                {
                    checkpoints.Add(new(
                        value.Tick,
                        state.ToDictionary(entry => entry.Key, entry => entry.Value)));
                }
            }
            return new(
                contentStart,
                targets.Order().ToArray(),
                rawActiveNoteCounts,
                rawNoteOnCount,
                hasRawNotes,
                firstRawNoteTick,
                banks.Order().ToArray(),
                programs.Order().ToArray(),
                checkpoints.ToArray());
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

        private sealed record RootIntervalAnalysis(long[] UsedTargets);

        private readonly record struct RootStateCandidate(
            PureMidiTrackPlan TrackPlan,
            MidiSegment Segment,
            DirectMidiChannelEventValue Value,
            long AbsoluteTick);

        private sealed record SegmentChannelAnalysis(
            long ContentStartTick,
            long[] UsedTargets,
            long[] RawBoundaryNoteKeys,
            long RawNoteOnCount,
            bool HasRawNotes,
            long FirstRawNoteTick,
            byte[] ReferencedBanks,
            byte[] ReferencedPrograms,
            ChannelStateCheckpoint[] StateCheckpoints)
        {
            public Dictionary<long, DirectMidiChannelEventValue> GetStateAt(
                DirectMidiChannelEventCollection events,
                long tick)
            {
                Dictionary<long, DirectMidiChannelEventValue> result = [];
                long scanStart = ContentStartTick;
                int low = 0;
                int high = StateCheckpoints.Length;
                while (low < high)
                {
                    int middle = low + ((high - low) >> 1);
                    if (StateCheckpoints[middle].Tick < tick) low = middle + 1;
                    else high = middle;
                }
                int checkpointIndex = low - 1;
                if (checkpointIndex >= 0)
                {
                    ChannelStateCheckpoint checkpoint = StateCheckpoints[checkpointIndex];
                    foreach ((long target, DirectMidiChannelEventValue value) in checkpoint.State)
                    {
                        result.Add(target, value);
                    }
                    // Re-reading the checkpoint tick is intentional. A checkpoint
                    // may split one same-tick suffix; deterministic assignment
                    // makes replay idempotent and completes that suffix.
                    scanStart = checkpoint.Tick;
                }
                foreach (DirectMidiChannelEventValue value in events.QueryOrderedValues(
                    scanStart,
                    tick))
                {
                    MidiMessage message = ToMidiMessage(value, channel: 0);
                    long target = SemanticTargetForMessage(message);
                    if (target != long.MinValue)
                    {
                        result[target] = value;
                    }
                }
                return result;
            }
        }

        private sealed record ChannelStateCheckpoint(
            long Tick,
            IReadOnlyDictionary<long, DirectMidiChannelEventValue> State);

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
                item.Source.DirectMidiObjectId));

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
