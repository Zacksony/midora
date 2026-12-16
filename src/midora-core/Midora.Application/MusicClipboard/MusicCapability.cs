using Kind = Midora.Application.ProjectObjectClipboardKind;
using static Midora.Application.MusicClipboard.MusicOriginView;
using static Midora.Application.MusicClipboard.MusicPasteEffect;
using static Midora.Application.MusicClipboard.MusicCoordinates;
using static Midora.Application.MusicClipboard.MusicAdapter;

namespace Midora.Application.MusicClipboard;

// These are command contracts, not ordinal values in the wire format.
// A registered local command does not automatically acquire a shared adapter.
internal enum MusicAdapter { Pending, TimelineV2, OrdinaryMarkersV3 }
internal enum MusicOriginView { Roll, Events, InstrumentLane, Conductor, Arrangement, Header, Browser, Instrument, LegacyApi }
internal enum MusicCoordinates { SegmentRelative, TemplateRelative, HostRelative, ProjectAbsolute, TrackRelative, Structure }
internal enum MusicPasteEffect { Unchanged, Survivors, NewRoots, RetainOwner }

internal readonly record struct MusicCapability(
    MusicOriginView Source, MusicCoordinates Coordinates, MusicPasteEffect Effect,
    string Scope, string CutRequires, string Target, string? Confirmation = null,
    MusicAdapter Adapter = Pending)
{
    internal string FirstStage => HasTimelineAdapter ? "C2" : "C3";
    internal bool HasTimelineAdapter => Adapter == TimelineV2;
    internal int? Protocol => Adapter switch { TimelineV2 => 2, OrdinaryMarkersV3 => 3, _ => null };
    internal string Rejection => Adapter == Pending
        ? $"Sharing {Scope} is not available yet."
        : $"This selection requires {Target}.";

    internal static MusicCapability Query(Kind kind) => kind switch
    {
        Kind.LogicalNotes => new(Roll, SegmentRelative, Survivors, "logical notes", "editable notes",
            "a Logical or MIDI Segment", Adapter: TimelineV2),
        Kind.DirectMidiNotes => new(Roll, SegmentRelative, Survivors, "direct notes", "editable notes",
            "a MIDI or Logical Segment", "loss of nonzero release velocity", TimelineV2),
        Kind.DirectMidiEvents => new(Events, SegmentRelative, Survivors, "channel points", "independent events",
            "a matching MIDI target", Adapter: TimelineV2),
        Kind.SubVoiceTimelineEvents => new(Roll, TemplateRelative, Survivors, "template notes or points",
            "independent events", "a compatible SubVoice in the permitted template", Adapter: TimelineV2),
        Kind.OpaqueMidiEvents => new(Events, SegmentRelative, Survivors, "opaque events", "complete raw records",
            "a MIDI Segment"),
        Kind.ConductorEvents => new(Conductor, ProjectAbsolute, Survivors, "ordinary markers",
            "no End or required start state", "the Conductor (ordinary markers only)", Adapter: OrdinaryMarkersV3),
        Kind.LogicalParameterLaneContent => new(Events, SegmentRelative, Survivors, "parameter points",
            "deletable Step points", "an existing compatible lane", "explicit parameter binding"),
        Kind.LogicalParameterLane => new(Events, SegmentRelative, NewRoots, "parameter lane",
            "deletable lane", "a bound Segment without the lane", "explicit parameter binding"),
        Kind.InstrumentChanges => new(InstrumentLane, HostRelative, Survivors, "instrument changes",
            "complete groups", "a MIDI Segment or SubVoice"),
        Kind.Segments => new(LegacyApi, ProjectAbsolute, Survivors, "logical Segments",
            "whole Segments", "compatible tracks", "conversion loss or parameter binding"),
        Kind.MidiSegments => new(LegacyApi, ProjectAbsolute, Survivors, "MIDI Segments",
            "whole Segments", "compatible tracks", "conversion loss"),
        Kind.ArrangementSegments => new(Arrangement, ProjectAbsolute, Survivors, "mixed Segments",
            "whole Segments", "compatible relative tracks", "conversion loss or parameter binding"),
        Kind.LogicalTrack => new(Header, TrackRelative, NewRoots, "logical track", "removable track",
            "an Arrangement position", "nonempty track or unresolved dependencies"),
        Kind.PureMidiTrack => new(Header, TrackRelative, NewRoots, "MIDI track", "removable track",
            "an Arrangement position", "nonempty track"),
        Kind.EventInstrument => new(Browser, Structure, NewRoots, "Event Instrument", "deletable definition",
            "the instrument library", "references or unresolved dependencies"),
        Kind.SubVoice => new(Instrument, Structure, NewRoots, "SubVoice", "deletable voice",
            "an Event Instrument", "dependencies"),
        Kind.LogicalParameterDefinition => new(Instrument, Structure, NewRoots, "parameter definition",
            "deletable parameter", "an Event Instrument", "references"),
        Kind.LogicalParameterMapping => new(Instrument, Structure, RetainOwner, "parameter mapping",
            "removable mapping", "an existing parameter mapping", "replacement"),
        Kind.MappingChain => new(Instrument, Structure, RetainOwner, "mapping chain",
            "optional owner", "an existing mapping chain", "replacement"),
        Kind.MappingStep => new(Instrument, Structure, NewRoots, "mapping step",
            "removable step", "a compatible chain position", "dependencies"),
        Kind.MappingFunction => new(Instrument, Structure, NewRoots, "mapping function",
            "deletable function", "an ABI v3 instrument", "references"),
        Kind.ValueCurveContent => new(Events, TemplateRelative, Survivors, "curve points",
            "deletable points", "a curve with the same target"),
        Kind.EnvelopePreset => new(Instrument, Structure, NewRoots, "envelope preset",
            "deletable preset", "an instrument with isolation", "references"),
        _ => throw new NotSupportedException("Unknown music clipboard object kind.")
    };
}
