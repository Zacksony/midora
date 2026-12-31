using System.Runtime.CompilerServices;
using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    private readonly PureMidiPagedCanonicalSource.ChannelCache _channelCache = new();
    internal ChannelHistoryStatistics ChannelHistory => _channelCache.Statistics;

    internal sealed class ChannelHistoryStatistics
    {
        public long BuiltRecords { get; internal set; }
        public long ReusedCheckpoints { get; internal set; }
        public int Hits { get; internal set; }
        public int ColdBuilds { get; internal set; }
        public int Repairs { get; internal set; }
        public int Convergences { get; internal set; }
        public int MaxSuffix { get; internal set; }
        public int MaxStride { get; internal set; }
        public long SuffixRecords { get; internal set; }
        public long PresetFallbackRecords { get; internal set; }
        public long PresetEndpointQueries { get; internal set; }
        public long PresetCandidateVisits { get; internal set; }
        public long PresetIndexBytes { get; internal set; }
        public long RetainedBytes { get; internal set; }
    }

    private sealed partial class PureMidiPagedCanonicalSource
    {
        // Tokens have identity only, with no path back to the owner, its decoded
        // pages or other Project revisions. Equal Generation alone is unsafe
        // when an edit branches from Undo or adopts different paged data.
        private sealed record Input(MidoraId Segment, MidoraId Track, int Order, long Start, long Length,
            long Offset, object? Source, bool Clear, object Exclusions, object Replaced, object Added);
        private sealed record Analysis(ChannelIndex Index, SegmentChannelAnalysis[] Segments, long[] Targets);
        private sealed record Entry(Input[] Inputs, uint Selectors, Analysis Analysis,
            Dictionary<(int, MidoraId), DirectMidiChannelEventValue>? Edits, long Bytes);

        private sealed class ChannelSummary
        {
            private readonly HashSet<long> _targets = [];
            private long[]? _notes;
            private long _firstRaw = long.MaxValue;

            public void Add(DirectMidiChannelEventValue value, MidiMessage message)
            {
                long target = SemanticTargetForMessage(message);
                if (target != long.MinValue && target != ControlTargetKey(AllSoundOffController)) _targets.Add(target);
                if (message.MessageType is MidiMessageType.NoteOn or MidiMessageType.NoteOff)
                {
                    _notes ??= new long[128];
                    _firstRaw = Math.Min(_firstRaw, value.Tick);
                    if (!IsNoteOff(message)) _notes[message.Byte1]++;
                    else if (_notes[message.Byte1] != 0) _notes[message.Byte1]--;
                }
            }

            public SegmentChannelAnalysis Finish() =>
                new(_targets.Order().ToArray(), _notes ?? [], _notes is not null, _firstRaw);
        }

        public sealed class ChannelCache
        {
            private const long Limit = 64L * 1024 * 1024;
            private const int MaxEdits = 2048;
            private readonly ConditionalWeakTable<object, object> _identities = new();
            private readonly Dictionary<(MidoraId, MidoraId), Entry> _latest = [];
            // The preparation cache can decline an exceptionally large index.
            // A paged result still needs that exact index for its own readers.
            // Borrow it while the consumer keeps it alive; never pin old
            // Projects or packs, and never accumulate weak handles per edit.
            private WeakReference<PureMidiPagedCanonicalSource>? _full, _range;
            private long _bytes;
            public ChannelHistoryStatistics Statistics { get; private set; } = new();

            public void Clear()
            {
                _latest.Clear();
                _identities.Clear();
                _full = _range = null;
                _bytes = 0;
                Begin();
            }

            public void Begin() => Statistics = new() { RetainedBytes = _bytes };
            public void Remember(PureMidiPagedCanonicalSource source, bool full)
            {
                ref var slot = ref (full ? ref _full : ref _range);
                if (slot is null) slot = new(source);
                else slot.SetTarget(source);
            }

            private object Id(object key) => _identities.GetValue(key, static _ => new object());

            private Input Identify(ChannelMember member)
            {
                var s = member.Segment;
                var v = s.ChannelEvents.CreateFormalSequenceSnapshot();
                return new(s.Id, member.TrackId, member.Order, s.ProjectStartTick, s.LengthTicks,
                    s.ContentOffsetTick, v.Source is null ? null : Id(v.Source), v.ClearsSource,
                    Id(v.RemovedSourceIds), Id(v.Replacements), Id(v.Added));
            }

            private static uint Selectors(PureMidiPagedCanonicalSource owner)
            {
                uint selectors = 0;
                for (int cc = 98; cc <= 101; cc++)
                    if (owner._resetDefaults.Controllers.TryGetValue(cc, out int value))
                        selectors |= (uint)(value + 1) << (8 * (cc - 98));
                return selectors;
            }
            public void Build(PureMidiPagedCanonicalSource owner, CancellationToken ct)
            {
                uint selectors = Selectors(owner);
                var defaults = owner._resetDefaults;
                bool msb = BankComponents.Read(defaults, 0).HasValue;
                bool lsb = BankComponents.Read(defaults, 32).HasValue;
                foreach (var root in owner._plan.Roots)
                {
                    ct.ThrowIfCancellationRequested();
                    if (root.Intervals.Length == 0) continue;
                    List<ChannelMember>?[] groups = new List<ChannelMember>?[root.Intervals.Length];
                    var onsets = msb || lsb || defaults.Program.HasValue ? new bool[groups.Length] : null;
                    foreach (var (track, segment, index) in owner.EnumerateIntervalMembers(root))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (onsets is not null && !onsets[index] && segment.Notes.Count != 0)
                            onsets[index] = segment.Notes.CreateQuerySnapshot().HasStart(
                                new(segment.ContentOffsetTick),
                                new(ContentBoundary(segment, root.Intervals[index].EndTick)), ct);
                        if (segment.ChannelEvents.Count == 0)
                            owner._channelAnalysis.Add(segment.Id, EmptySummary);
                        else
                            (groups[index] ??= []).Add(new(segment, track.Track.Id, track.TrackOrder));
                    }
                    for (int i = 0; i < groups.Length; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var interval = root.Intervals[i];
                        var members = groups[i]?.ToArray() ?? [];
                        var result = Resolve(root.Root.Id, interval, members, selectors, ct);
                        for (int j = 0; j < members.Length; j++)
                            owner._channelAnalysis.Add(members[j].Segment.Id, result.Segments[j]);
                        var targets = result.Targets;
                        // A fresh stream cannot rely on the previous interval's cleanup.
                        // Only the wire history is reusable across note/default edits.
                        if (onsets is not null && (onsets[i] || result.Index.HasRawOnset
                            || Array.BinarySearch(targets, ProgramTargetKey) >= 0))
                            targets = TimbreResetTargets(targets, msb, lsb);
                        owner._analysis.Add((root.Root.Id, interval.GroupId),
                            new(result.Targets, targets, members, result.Index.ForPresetBudget(Statistics)));
                    }
                }
            }

            private static readonly SegmentChannelAnalysis EmptySummary = new([], [], false, long.MaxValue);

            private static long[] TimbreResetTargets(long[] used, bool msb, bool lsb)
            {
                if (Array.BinarySearch(used, ProgramTargetKey) >= 0
                    && (!msb || Array.BinarySearch(used, BankMsbTargetKey) >= 0)
                    && (!lsb || Array.BinarySearch(used, BankLsbTargetKey) >= 0))
                    return used;
                var targets = new HashSet<long>(used) { ProgramTargetKey };
                if (msb) targets.Add(BankMsbTargetKey);
                if (lsb) targets.Add(BankLsbTargetKey);
                return targets.Order().ToArray();
            }

            private Analysis Resolve(MidoraId root, PureMidiRootInterval interval,
                ChannelMember[] members, uint selectors, CancellationToken ct)
            {
                if (members.Length == 0) return new(ChannelIndex.Empty, [], []);
                var key = (root, interval.GroupId);
                var inputs = members.Select(Identify).ToArray();
                _latest.TryGetValue(key, out var previous);
                if (previous?.Selectors != selectors) previous = null;
                if (previous is not null && inputs.AsSpan().SequenceEqual(previous.Inputs))
                {
                    Statistics.Hits++;
                    Statistics.ReusedCheckpoints += previous.Analysis.Index.Checkpoints.Length;
                    return previous.Analysis;
                }
                if (Borrow(_full) is { } full) return full;
                if (Borrow(_range) is { } range) return range;

                Dictionary<(int, MidoraId), DirectMidiChannelEventValue>? edits = [];
                for (int i = 0; i < members.Length; i++)
                {
                    var m = members[i];
                    var values = m.Segment.ChannelEvents;
                    var v = values.CreateFormalSequenceSnapshot();
                    if ((long)v.Added.Count + v.Replacements.Count + edits.Count > MaxEdits)
                    {
                        edits = null;
                        break;
                    }
                    foreach (var value in values.EditedValues) edits.TryAdd((i, value.Id), value);
                }

                Analysis analysis;
                if (previous is not null && TryGetEditBounds(previous, inputs, members, edits, out long first, out long last))
                {
                    Statistics.Repairs++;
                    analysis = previous.Analysis with
                    {
                        Index = ChannelIndex.Build(members, interval.StartTick, interval.EndTick, ct, Statistics,
                            previous: previous.Analysis.Index, first: first, last: last)
                    };
                }
                else
                {
                    Statistics.ColdBuilds++;
                    var summaries = members.Select(_ => new ChannelSummary()).ToArray();
                    var index = ChannelIndex.Build(members, interval.StartTick, interval.EndTick, ct, Statistics, summaries);
                    var metadata = summaries.Select(s => s.Finish()).ToArray();
                    var targets = metadata.SelectMany(m => m.UsedTargets).Distinct().Order().ToArray();
                    if (selectors != 0 && RootChannelState.Seed(selectors, targets) is { } seed)
                        index = ChannelIndex.Build(members, interval.StartTick, interval.EndTick, ct, Statistics, seed: seed);
                    analysis = new(index, metadata, targets);
                }

                ct.ThrowIfCancellationRequested();
                long bytes = 768L + 4096L * inputs.Length + 224L * (edits?.Count ?? 0) + analysis.Index.EstimatedBytes;
                if (_latest.Remove(key, out var replaced)) _bytes -= replaced.Bytes;
                if (bytes <= Limit)
                {
                    if (_bytes > Limit - bytes)
                    {
                        _latest.Clear();
                        _bytes = 0;
                    }
                    _latest.Add(key, new(inputs, selectors, analysis, edits, bytes));
                    _bytes += bytes;
                }
                Statistics.RetainedBytes = _bytes;
                return analysis;

                Analysis? Borrow(WeakReference<PureMidiPagedCanonicalSource>? slot)
                {
                    if (slot is null || !slot.TryGetTarget(out var source)
                        || !source._analysis.TryGetValue(key, out var old)
                        || old.Members.Length != inputs.Length || selectors != Selectors(source))
                        return null;
                    for (int i = 0; i < inputs.Length; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (inputs[i] != Identify(old.Members[i])) return null;
                    }
                    Statistics.Hits++;
                    Statistics.ReusedCheckpoints += old.Index.Checkpoints.Length;
                    return new(old.Index, old.Members.Select(m => source._channelAnalysis[m.Segment.Id]).ToArray(),
                        old.UsedTargets);
                }
            }

            // Do not use a range fingerprint as proof that bytes or their sources
            // are identical. This fast path admits only verified, order-preserving
            // control value changes. Other revisions get a new immutable index.
            private static bool TryGetEditBounds(Entry previous, Input[] inputs, ChannelMember[] members,
                Dictionary<(int, MidoraId), DirectMidiChannelEventValue>? edits, out long first, out long last)
            {
                first = long.MaxValue;
                last = -1;
                var prior = previous.Edits;
                if (prior is null || edits is null || previous.Inputs.Length != inputs.Length) return false;
                for (int i = 0; i < inputs.Length; i++)
                {
                    var old = previous.Inputs[i];
                    if ((inputs[i] with { Replaced = old.Replaced, Added = old.Added }) != old) return false;
                }

                foreach (var (key, before) in prior)
                {
                    if (!edits.TryGetValue(key, out var current)) return false;
                    if (current == before) continue;
                    if (!Eligible(before, current)) return false;
                    var segment = members[key.Item1].Segment;
                    if (!Inside(segment, current.Tick)) continue;
                    long t = ProjectTick(segment, current.Tick);
                    first = Math.Min(first, t);
                    last = Math.Max(last, t);
                }
                foreach (var (key, current) in edits)
                {
                    if (prior.ContainsKey(key)) continue;
                    var member = members[key.Item1];
                    var source = member.Segment.ChannelEvents.PagedSource;
                    if (source is null || inputs[key.Item1].Clear
                        || !member.Segment.ChannelEvents.CreateFormalSequenceSnapshot().Replacements.ContainsKey(key.Item2))
                        return false;
                    int ordinal = source.FindChannelEventIndex(key.Item2);
                    if (ordinal < 0 || !Eligible(source.GetChannelEvent(ordinal), current)) return false;
                    if (!Inside(member.Segment, current.Tick)) continue;
                    long t = ProjectTick(member.Segment, current.Tick);
                    first = Math.Min(first, t);
                    last = Math.Max(last, t);
                }
                return first <= last;

                static bool Inside(MidiSegment s, long tick) =>
                    tick >= s.ContentOffsetTick && tick < s.ContentOffsetTick + s.LengthTicks;

                static bool Eligible(DirectMidiChannelEventValue before, DirectMidiChannelEventValue after) =>
                    before.Kind == DirectMidiChannelEventKind.ControlChange && before.Data1 != 0
                    && (before with { Data2 = after.Data2 }) == after;
            }
        }
    }
}
