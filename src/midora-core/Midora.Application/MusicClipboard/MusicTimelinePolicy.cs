using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.MusicClipboard;

// Timeline Owner is a Segment or SubVoice. Structural commands name the
// instrument explicitly; Owner is the chain, route or voice when applicable.
// A null lane means "retain the formal targets", not "use the visible lane".
internal readonly record struct MusicEndpoint(Kind Family, MidoraId Owner, MidoraId Instrument = default,
    MusicLane? Lane = null, MidoraId ParameterLane = default, MidoraId Curve = default, int? InsertionIndex = null)
{
    // Invocation constraint only. Never serialized or trusted as clipboard provenance.
    internal MidoraId StripTrack { get; init; }
    // Only a verified, expanded, writable editor lane may request projection.
    // Do not relax exact-target readers and whole-resource commands.
    internal bool PointDestination { get; init; }
    internal MusicComponent Component { get; init; }

    // Conductor is a document singleton. It has no stable owner ID.
    internal static MusicEndpoint Conductor => new(Kind.ConductorEvents, default);
    internal static MusicEndpoint Markers => Conductor;
    internal InstrumentChangeOwner GroupOwner => new(Owner, Instrument == default ? null : Instrument);

    internal MusicOwner Resolve(MidoraProject project)
    {
        if (Owner == default) return default;
        var ownerId = Owner;
        var instrumentId = Instrument;
        if (Family == Kind.SubVoiceTimelineEvents || Family == Kind.InstrumentChanges && Instrument != default)
        {
            var instrument = project.EventInstruments.SingleOrDefault(i => i.Id == instrumentId);
            return new(Voice: instrument?.SubVoices.SingleOrDefault(v => v.Id == ownerId),
                TemplateLength: instrument?.TemplateLengthTicks ?? 0);
        }
        if (Instrument != default) return default;
        return Family switch
        {
            Kind.LogicalNotes or Kind.LogicalParameterLaneContent or Kind.LogicalParameterLane => new(Logical: project.Tracks.SelectMany(t => t.Segments).SingleOrDefault(s => s.Id == ownerId)),
            Kind.DirectMidiNotes or Kind.DirectMidiEvents or Kind.OpaqueMidiEvents or Kind.InstrumentChanges => new(Midi: project.PureMidiTracks
                .SelectMany(t => t.Segments).SingleOrDefault(s => s.Id == ownerId)),
            _ => default
        };
    }
}

internal readonly record struct MusicOwner(Segment? Logical = null, MidiSegment? Midi = null,
    SubVoice? Voice = null, long TemplateLength = 0)
{
    internal bool Exists => Logical != null || Midi != null || Voice != null;
}

internal readonly record struct MusicDecision(string? Reason = null)
{
    internal bool Allowed => Reason is null;
    internal void Require()
    {
        if (Reason != null) throw new InvalidOperationException(Reason);
    }
}

// The header can rule a command out, never authorize a partial read. Freeze and
// staging still check every selected row, including wrapper membership at source.
internal static class MusicTimelinePolicy
{
    internal static MusicDecision Copy(ProjectDocumentSession doc, MusicEndpoint source, int count,
        bool cutting = false, bool playing = false)
    {
        if (playing && cutting) return new("Cannot cut during playback.");
        if (count is <= 0 or > 100_000_000) return new("Select between 1 and 100,000,000 objects.");
        if (count != 1 && source.Family != Kind.ValueCurveContent && Enum.IsDefined(source.Family)
            && MusicCapability.Query(source.Family).Adapter == MusicAdapter.StructureV3)
            return new("Select exactly one instrument object.");
        if (source.Family == Kind.LogicalParameterLane && (count != 1 || source.ParameterLane == default))
            return new("Select a single parameter lane.");
        if (source.PointDestination) return new("A paste target is not a selection.");
        return CheckEndpoint(doc, source, out _, copying: true);
    }

    internal static MusicDecision Read(MusicCurrent current)
    {
        if (current.Empty) return new("The music clipboard is empty.");
        if (current.Change == Guid.Empty || (current.Timeline == null) == (current.Objects == null))
            return new("No compatible music selection is available.");
        try
        {
            MusicLayout layout;
            if (current.Objects is { } objects)
            {
                objects.Validate();
                layout = objects.Layout;
            }
            else
            {
                var music = current.Timeline.GetValueOrDefault();
                music.Validate();
                layout = music.Layout;
            }
            if (MusicCodec.Size(layout) != current.Bytes) return new("Inconsistent music clipboard length.");
        }
        catch (InvalidDataException ex) { return new(ex.Message); }
        return default;
    }

    internal static MusicDecision Paste(ProjectDocumentSession doc, MusicEndpoint target,
        MusicCurrent current, long tick, bool playing = false,
        MusicTimingMode? mode = MusicTimingMode.PreserveBeats)
    {
        if (playing) return new("Cannot paste during playback.");
        var read = Read(current);
        if (!read.Allowed) return read;
        var result = CheckEndpoint(doc, target, out var owner);
        if (!result.Allowed) return result;
        if (target.StripTrack != default && (target.Owner != target.StripTrack ||
            current.Objects is not { Family: Kind.Segments or Kind.MidiSegments or Kind.ArrangementSegments }))
            return new(MusicArrangement.StripOnly);
        var timing = MusicTimeScale.Check(current, doc.Project.TicksPerQuarterNote, mode, out var scale);
        if (!timing.Allowed) return timing;
        if (target.PointDestination)
            return MusicPointPaste.Check(doc, target, owner, current, scale, tick);
        if (current.Objects is { Type: MusicType.ParameterSeries, Items: > 1 })
            return new(MusicPointPaste.NeedLane);
        if (current.Objects is { } objects)
        {
            var last = scale.Map(objects.LastOffset);
            if (last > long.MaxValue) return new("The converted content would exceed the tick range.");
            objects = objects with { LastOffset = (long)last };
            if (objects.IsArrangement)
                return MusicArrangement.CheckTarget(doc.Project, target, objects, current.IsLocal(doc), tick);
            if (target.Family != objects.Family || target.Lane != null
                || target.Family == Kind.LogicalParameterLane && target.ParameterLane != default)
                return new(MusicCapability.Query(objects.Family).Rejection);
            if (tick < 0 || tick > long.MaxValue - objects.LastOffset)
                return new("The last event would exceed the tick range.");
            if (objects.IsStructure)
                return MusicStructures.CheckPaste(doc, target, current, objects, tick);
            long required = objects.Count;
            if (objects.Type == MusicType.Instrument)
            {
                required *= owner.Midi != null ? 4 : 3;
                if (tick + objects.LastOffset == long.MaxValue) return new("Invalid Instrument Change tick.");
                // Inst. is a complete Bank/Program value, not a template row
                // tied to its originating Definition. Preserve the local command.
                if (owner.Voice != null && !current.IsLocal(doc) && tick + objects.LastOffset >= owner.TemplateLength)
                    return new("The selection would extend the destination template.");
            }
            var next = doc.Project.NextStableId;
            return next <= 0 || next > long.MaxValue - required || required > 100_000_000
                ? new("Not enough destination IDs or result capacity for these events.") : default;
        }
        var music = current.Timeline!.Value;
        bool notes = music.Family is Kind.LogicalNotes or Kind.DirectMidiNotes;
        if (notes ? target.Family is not (Kind.LogicalNotes or Kind.DirectMidiNotes) : target.Family != music.Family)
            return new("This music selection cannot be pasted into that type of editor.");
        if (!notes && target.Lane is { } lane && !music.Lane.Matches(lane))
            return new("The destination must match the original event target.");
        // Scalar spans include a single sentinel Tick, not a duration to rescale.
        // A minimum Gate may extend further; all actual ends are checked during staging.
        Int128 span = music.Lane.Shape is MusicShape.Logical or MusicShape.Direct or MusicShape.TemplateNote
            ? Int128.Max(1, scale.Map(music.Span)) : scale.Map(music.Span - 1) + 1;
        if (tick < 0 || tick + span > long.MaxValue)
            return new("The pasted timeline would exceed the tick range.");
        if (owner.Voice != null)
        {
            bool local = current.IsLocal(doc);
            if (local && music.Instrument != target.Instrument.Value)
                return new("Within this project, paste into the same Event Instrument.");
            if (!local && tick + span > owner.TemplateLength)
                return new("The selection would extend the destination template.");
        }
        long first = doc.Project.NextStableId;
        if (first <= 0 || first > long.MaxValue - music.Count ||
            (music.Family == Kind.LogicalNotes && target.Family == Kind.DirectMidiNotes
                && first + music.Count - 1 > long.MaxValue / 2))
            return new("Not enough destination IDs or MIDI event order values.");
        return default;
    }

    private static MusicDecision CheckEndpoint(ProjectDocumentSession doc, MusicEndpoint endpoint, out MusicOwner owner,
        bool copying = false)
    {
        owner = default;
        if (!Enum.IsDefined(endpoint.Family)) return new("Unknown music selection.");
        if (!doc.IsMusicRevision(doc.PublicationRevision)) return new("The project is no longer available.");
        if (endpoint.StripTrack != default && (endpoint.Family != Kind.ArrangementSegments ||
            !doc.Project.ArrangementTracks.Any(row => row.TrackId == endpoint.StripTrack)))
            return new("The Segment track is no longer available.");
        var capability = MusicCapability.Query(endpoint.Family);
        if (capability.Adapter == MusicAdapter.ArrangementV3)
            return endpoint == new MusicEndpoint(endpoint.Family, endpoint.Owner) { StripTrack = endpoint.StripTrack }
                ? default : new("Unexpected Arrangement target.");
        if (capability.Adapter == MusicAdapter.StructureV3)
            return MusicStructures.CheckEndpoint(doc.Project, endpoint);
        if (endpoint.Curve != default || endpoint.InsertionIndex.HasValue) return new("Unexpected structural target.");
        if (endpoint.Component != MusicComponent.None &&
            (endpoint.Family != Kind.SubVoiceTimelineEvents || !copying && (!endpoint.PointDestination ||
                !endpoint.Component.AppliesTo(endpoint.Lane.GetValueOrDefault()))))
            return new("Invalid event component.");
        if (endpoint.Family == Kind.ConductorEvents)
            return endpoint == MusicEndpoint.Markers ? default : new(capability.Rejection);
        if (capability.Adapter == MusicAdapter.Pending) return new(capability.Rejection);
        if (endpoint.ParameterLane != default && endpoint.Family is not (Kind.LogicalParameterLane or Kind.LogicalParameterLaneContent))
            return new("Unexpected parameter lane.");
        if (endpoint.Lane is { } lane && (!lane.ValidFor(endpoint.Family) || lane.Shape == MusicShape.Multiple))
            return new("Invalid timeline lane.");
        owner = endpoint.Resolve(doc.Project);
        if (!owner.Exists) return new("The Segment or SubVoice is not available in this project.");
        if (!copying && endpoint.Family == Kind.LogicalParameterLaneContent || endpoint.ParameterLane != default)
        {
            if (endpoint.ParameterLane == default || !owner.Logical!.ParameterLanes.Any(l => l.Id == endpoint.ParameterLane))
                return new("An existing Logical Parameter Lane is required.");
        }
        return default;
    }
}
