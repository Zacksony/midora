using Midora.Domain;

namespace Midora.Application.MusicClipboard;

// A null mode is reserved for strict legacy callers; it is never a user choice.
internal enum MusicTimingMode { PreserveBeats, KeepTicks }

// Q is applied to source boundaries, never to successive deltas. In particular
// a cropped segment's origin may be negative, and origin + u may exceed Int64.
internal readonly record struct MusicTimeScale
{
    internal int Source { get; }
    internal int Destination { get; }
    internal MusicTimingMode Mode { get; }
    internal bool Reduces => Mode == MusicTimingMode.PreserveBeats && Destination < Source;
    internal const string Unsupported = "Different TPQN: complete Logical Tracks, instrument structures and Segments " +
        "with parameter lanes require matching TPQN. Copy individual notes or event points instead.";

    internal MusicTimeScale(int source, int destination, MusicTimingMode mode)
    {
        if (source is < MidoraProject.MinimumTicksPerQuarterNote or > MidoraProject.MaximumTicksPerQuarterNote
            || destination is < MidoraProject.MinimumTicksPerQuarterNote or > MidoraProject.MaximumTicksPerQuarterNote
            || !Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode), "Invalid TPQN conversion.");
        Source = source;
        Destination = destination;
        Mode = mode;
    }

    internal static MusicDecision Check(MusicCurrent current, int destination, MusicTimingMode? mode,
        out MusicTimeScale scale)
    {
        scale = default;
        if (mode.HasValue && !Enum.IsDefined(mode.Value)) return new("Unknown paste timing mode.");
        int source = current.Objects?.Tpqn ?? current.Timeline!.Value.Tpqn;
        if (source != destination)
        {
            if (mode == null) return new("The source and destination TPQN must match. No timing conversion was made.");
            if (current.Objects is { IsStructure: true, Type: not (MusicType.Segments or MusicType.MidiSegments
                or MusicType.ArrangementSegments or MusicType.PureMidiTrack) }) return new(Unsupported);
        }
        scale = new(source, destination, mode ?? MusicTimingMode.PreserveBeats);
        return default;
    }

    internal Int128 Map(Int128 boundary)
    {
        if (Source == Destination || Mode == MusicTimingMode.KeepTicks) return boundary;
        Int128 numerator = checked(boundary * Destination);
        return checked(numerator + (numerator < 0 ? -(Source / 2) : Source / 2)) / Source;
    }

    internal static long Tick(Int128 value) => value >= 0 && value <= long.MaxValue ? (long)value :
        throw new InvalidOperationException("Converted time is outside the supported tick range.");
}

internal enum MusicAdjustment { MinimumSegment, BecameVisible, BecameHidden, ClippingChanged, LostWrapper, Conversion }
internal readonly record struct MusicTimingSample(MusicAdjustment Reason, int TrackOffset, long SegmentTick, long ContentTick);
internal sealed record MusicTimingReview(MusicTimeScale Scale, long Landing, long MinimumGates, long ExtendedSegments,
    long BecameVisible, long BecameHidden, long ClippingChanged, long DroppedNotes, long DroppedEvents,
    long LostWrappers, SegmentConversionLossSummary Losses, IReadOnlyList<MusicTimingSample> Examples)
{
    internal bool NeedsConfirmation => ExtendedSegments + BecameVisible + BecameHidden + ClippingChanged +
        LostWrappers != 0 || Losses.HasLoss;
}

internal sealed partial class MusicProjection
{
    private readonly List<MusicTimingSample> _samples = [];
    private readonly long _template;
    private long _minimum, _extended, _visible, _hidden, _clipping, _notes, _events, _wrappers;
    internal MusicTimeScale Scale { get; }
    internal long Landing { get; }
    internal SegmentConversionLossSummary Losses { get; set; }

    internal MusicProjection(MusicTimeScale scale, long landing, long template = 0)
        => (Scale, Landing, _template) = (scale, landing, template);

    internal long Point(long tick)
    {
        long offset = MusicTimeScale.Tick(Scale.Map(tick));
        CheckEnd((Int128)Landing + offset + (_template > 0 ? 1 : 0));
        return offset;
    }

    internal MusicRow Row(MusicRow row, bool losesRelease)
    {
        var start = Scale.Map(row.Tick);
        long gate = row.Gate == 0 ? 0 : Gate(start, Scale.Map((Int128)row.Tick + row.Gate));
        CheckEnd(Landing + start + Math.Max(1, gate));
        if (losesRelease) Sample(MusicAdjustment.Conversion, 0, Landing, MusicTimeScale.Tick(start));
        return row with { Tick = MusicTimeScale.Tick(start), Gate = gate };
    }

    private long Gate(Int128 start, Int128 end)
    {
        if (end != start) return MusicTimeScale.Tick(end - start);
        _minimum++;
        return 1;
    }

    private void CheckEnd(Int128 end)
    {
        if (_template > 0 && end > _template)
            throw new InvalidOperationException("The converted selection would extend the destination template.");
        MusicTimeScale.Tick(end);
    }

    private void Sample(MusicAdjustment reason, int row, long tick, long content = 0)
    {
        if (_samples.Count < 8) _samples.Add(new(reason, row, tick, content));
    }

    internal MusicTimingReview Review(MusicStaging data, MusicPasteResult result)
    {
        if (data is MusicTimelineStaging timeline)
        {
            if (timeline.Descriptor.Lane.Shape is MusicShape.Direct or MusicShape.Logical or MusicShape.TemplateNote)
                _notes += timeline.Descriptor.Count - result.Ids.Count;
            else _events += timeline.Descriptor.Count - result.Ids.Count;
            Losses = Losses with { NonZeroNoteOffVelocities = timeline.NonzeroReleaseVelocitiesLost };
        }
        else if (data is MusicEventStaging events)
        {
            if (events.Descriptor.Type is MusicType.ParameterLane or MusicType.Instrument)
                _events += events.Coalesced;
            else _events += events.Count - result.Ids.Count;
        }
        return Snapshot();
    }

    internal void ConversionSample(SegmentConversionPlacement segment) =>
        Sample(MusicAdjustment.Conversion, segment.Source.TrackOffset, segment.StartTick);

    internal MusicTimingReview Snapshot() => new(Scale, Landing, _minimum, _extended, _visible, _hidden, _clipping,
        _notes, _events, _wrappers, Losses, _samples.AsReadOnly());
}
