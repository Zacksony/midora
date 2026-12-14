using Midora.Domain;

namespace Midora.Application.MusicClipboard;

// Deliberately not wire tags: adding an enum member must require a new capability decision.
internal readonly record struct MusicCapability(string FirstStage, string Scope)
{
    internal bool HasTimelineAdapter => FirstStage == "C2";

    internal static MusicCapability Query(ProjectObjectClipboardKind kind) => kind switch
    {
        ProjectObjectClipboardKind.LogicalNotes => new("C2", "Logical note projection"),
        ProjectObjectClipboardKind.DirectMidiNotes => new("C2", "Direct notes including release velocity"),
        ProjectObjectClipboardKind.DirectMidiEvents => new("C2", "Supported channel targets and storage domains"),
        ProjectObjectClipboardKind.SubVoiceTimelineEvents => new("C2", "Supported template notes and points"),
        ProjectObjectClipboardKind.OpaqueMidiEvents => new("C3", "Opaque event provenance"),
        ProjectObjectClipboardKind.ConductorEvents => new("C3", "Conductor start state"),
        ProjectObjectClipboardKind.LogicalParameterLaneContent => new("C3", "Exact parameter target"),
        ProjectObjectClipboardKind.LogicalParameterLane => new("C3", "Parameter owner"),
        ProjectObjectClipboardKind.InstrumentChanges => new("C3", "Explicit raw member associations"),
        ProjectObjectClipboardKind.Segments => new("C3", "Logical crop and hidden content"),
        ProjectObjectClipboardKind.MidiSegments => new("C3", "MIDI crop and hidden content"),
        ProjectObjectClipboardKind.ArrangementSegments => new("C3", "Multi-track placement"),
        ProjectObjectClipboardKind.LogicalTrack => new("C3", "Usage and definition closure"),
        ProjectObjectClipboardKind.PureMidiTrack => new("C3", "Root sharing and channel mode"),
        ProjectObjectClipboardKind.EventInstrument => new("C3", "Instrument closure"),
        ProjectObjectClipboardKind.SubVoice => new("C3", "Template dependencies"),
        ProjectObjectClipboardKind.LogicalParameterDefinition => new("C3", "Parameter domain"),
        ProjectObjectClipboardKind.LogicalParameterMapping => new("C3", "Mapping dependencies"),
        ProjectObjectClipboardKind.MappingChain => new("C3", "Mapping owner"),
        ProjectObjectClipboardKind.MappingStep => new("C3", "Step order and dependencies"),
        ProjectObjectClipboardKind.MappingFunction => new("C3", "Restricted expression ABI v3"),
        ProjectObjectClipboardKind.ValueCurveContent => new("C3", "Curve domain"),
        ProjectObjectClipboardKind.EnvelopePreset => new("C3", "Envelope domain"),
        _ => throw new NotSupportedException("Unknown music clipboard object kind.")
    };
}

internal readonly record struct MusicNote(long Tick, long Gate, byte Key, byte Velocity, byte Release, int Node);
internal readonly record struct MusicPoint(long Tick, double Value, int Node);
internal readonly record struct MusicEdge(int From, int To);

// One closed layout per protocol. With Timeline set, all fixture-only fields
// must be empty, and the descriptor alone determines the complete layout.
internal readonly record struct MusicLayout(Guid Session, int Tpqn, long Anchor, long Start, long End,
    int Notes, int Points = 0, int Nodes = 0, int Edges = 0, int BlobBytes = 0, string Label = "",
    MusicDescriptor? Timeline = null)
{
    internal void Validate()
    {
        if (Timeline is { } music)
        {
            music.Validate();
            if (this != music.Layout) throw new InvalidDataException("Inconsistent timeline descriptor.");
            return;
        }
        if (Session == Guid.Empty || Tpqn is < MidoraProject.MinimumTicksPerQuarterNote
            or > MidoraProject.MaximumTicksPerQuarterNote || Start < 0 || End <= Start
            || Anchor < Start || Anchor >= End || Notes < 0 || Points < 0 || Nodes is < 0 or > 1_000_000
            || Edges is < 0 or > 4_000_000 || Edges > (long)Nodes * (Nodes - 1) / 2
            || BlobBytes is < 0 or > 0x0FFF_FFFF || Label is null || Label.Length > 512)
            throw new InvalidDataException("Invalid music clipboard layout.");
        MusicLimits.Records((long)Notes + Points, (long)Notes + Points);
    }
}

internal abstract class MusicSource(MusicLayout layout)
{
    internal MusicLayout Layout { get; } = layout;
    internal virtual MusicEdge EdgeAt(int index) => throw new InvalidDataException();
    internal virtual MusicNote NoteAt(int index) => throw new InvalidDataException();
    internal virtual MusicPoint PointAt(int index) => throw new InvalidDataException();
    internal virtual int ReadBlob(int offset, Span<byte> destination) => throw new InvalidDataException();
}

// Sinks are detached builders only; no project commits from inside the decoder.
internal abstract class MusicStaging : IDisposable
{
    internal virtual void Begin(MusicLayout layout) { }
    internal virtual void Edge(MusicEdge edge) { }
    internal virtual void Note(MusicNote note) { }
    internal virtual void Point(MusicPoint point) { }
    internal virtual void Bytes(int offset, ReadOnlySpan<byte> bytes) { }
    public virtual void Dispose() { }
}

internal static class MusicLimits
{
    internal const int Header = 1024, Entry = 80, Page = 1 << 20, Rows = 4096, Pages = 524_288;
    internal const long Snapshot = 16L << 30, Quota = 32L << 30, Margin = 64L << 20;

    internal static void Records(long candidates, long results)
    {
        if (candidates is < 0 or > 100_000_000 || results is < 0 or > 100_000_000)
            throw new InvalidDataException("Music clipboard record budget exceeded.");
    }

    internal static long Total(long pages, long bytes)
    {
        if (pages is < 0 or > Pages || bytes is < 0 or > Snapshot
            || bytes > pages * Page || bytes > Snapshot - Header - pages * Entry)
            throw new InvalidDataException("Music clipboard byte budget exceeded.");
        return Header + pages * Entry + bytes;
    }
}
