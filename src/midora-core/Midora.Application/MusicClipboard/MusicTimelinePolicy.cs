using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.MusicClipboard;

// Owner is a Segment or SubVoice, never an inferred track/channel or a display name.
// A null lane means "retain the formal targets", not "use the visible lane".
internal readonly record struct MusicEndpoint(Kind Family, MidoraId Owner, MidoraId Instrument = default,
    MusicLane? Lane = null)
{
    // Conductor is a document singleton. It has no stable owner ID.
    internal static MusicEndpoint Markers => new(Kind.ConductorEvents, default);

    internal MusicOwner Resolve(MidoraProject project)
    {
        if (Owner == default) return default;
        var ownerId = Owner;
        var instrumentId = Instrument;
        if (Family == Kind.SubVoiceTimelineEvents)
        {
            var instrument = project.EventInstruments.SingleOrDefault(i => i.Id == instrumentId);
            return new(Voice: instrument?.SubVoices.SingleOrDefault(v => v.Id == ownerId),
                TemplateLength: instrument?.TemplateLengthTicks ?? 0);
        }
        if (Instrument != default) return default;
        return Family switch
        {
            Kind.LogicalNotes => new(Logical: project.Tracks.SelectMany(t => t.Segments).SingleOrDefault(s => s.Id == ownerId)),
            Kind.DirectMidiNotes or Kind.DirectMidiEvents => new(Midi: project.PureMidiTracks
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
        return CheckEndpoint(doc, source, out _);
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
        MusicCurrent current, long tick, bool playing = false)
    {
        if (playing) return new("Cannot paste during playback.");
        var read = Read(current);
        if (!read.Allowed) return read;
        var result = CheckEndpoint(doc, target, out var owner);
        if (!result.Allowed) return result;
        if ((current.Objects?.Tpqn ?? current.Timeline?.Tpqn) != doc.Project.TicksPerQuarterNote)
            return new("The source and destination TPQN must match. No timing conversion was made.");
        if (current.Objects is { } markers)
        {
            if (target != MusicEndpoint.Markers) return new(MusicCapability.Query(Kind.ConductorEvents).Rejection);
            if (tick < 0 || tick > long.MaxValue - markers.LastOffset)
                return new("The last marker would exceed the tick range.");
            var next = doc.Project.NextStableId;
            return next <= 0 || next > long.MaxValue - markers.Count
                ? new("Not enough destination IDs for these markers.") : default;
        }
        var music = current.Timeline!.Value;
        bool notes = music.Family is Kind.LogicalNotes or Kind.DirectMidiNotes;
        if (notes ? target.Family is not (Kind.LogicalNotes or Kind.DirectMidiNotes) : target.Family != music.Family)
            return new("This music selection cannot be pasted into that type of editor.");
        if (!notes && target.Lane is { } lane && !music.Lane.Matches(lane))
            return new("The destination must match the original event target.");
        if (tick < 0 || tick > long.MaxValue - music.Span)
            return new("The pasted timeline would exceed the tick range.");
        if (owner.Voice != null)
        {
            bool local = current.IsLocal(doc);
            if (local && music.Instrument != target.Instrument.Value)
                return new("Within this project, paste into the same Event Instrument.");
            if (!local && tick + music.Span > owner.TemplateLength)
                return new("The selection would extend the destination template.");
        }
        long first = doc.Project.NextStableId;
        if (first <= 0 || first > long.MaxValue - music.Count ||
            (music.Family == Kind.LogicalNotes && target.Family == Kind.DirectMidiNotes
                && first + music.Count - 1 > long.MaxValue / 2))
            return new("Not enough destination IDs or MIDI event order values.");
        return default;
    }

    private static MusicDecision CheckEndpoint(ProjectDocumentSession doc, MusicEndpoint endpoint, out MusicOwner owner)
    {
        owner = default;
        if (!Enum.IsDefined(endpoint.Family)) return new("Unknown music selection.");
        if (!doc.IsMusicRevision(doc.PublicationRevision)) return new("The project is no longer available.");
        var capability = MusicCapability.Query(endpoint.Family);
        if (capability.Adapter == MusicAdapter.OrdinaryMarkersV3)
            return endpoint == MusicEndpoint.Markers ? default : new(capability.Rejection);
        if (!capability.HasTimelineAdapter) return new(capability.Rejection);
        if (endpoint.Lane is { } lane && (!lane.ValidFor(endpoint.Family) || lane.Shape == MusicShape.Multiple))
            return new("Invalid timeline lane.");
        owner = endpoint.Resolve(doc.Project);
        return owner.Exists ? default : new("The Segment or SubVoice is not available in this project.");
    }
}
