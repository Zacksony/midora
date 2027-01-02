using Kind = Midora.Application.ProjectObjectClipboardKind;
using Direct = Midora.Domain.DirectMidiChannelEventKind;
using Template = Midora.Domain.TemplateEventKind;

namespace Midora.Application.MusicClipboard;

// No clipboard lease, source graph, destination document or project command is retained.
internal sealed class MusicTimelineStaging(BoundedEditResources resources, MusicEndpoint target,
    long tick, Guid session, long revision) : MusicStaging
{
    private readonly BoundedEditRecordStore<MusicRow> _rows = new(resources);
    internal MusicEndpoint Target => target;
    internal long Tick => tick;
    internal int NonzeroReleaseVelocitiesLost { get; private set; }
    internal MusicDescriptor Descriptor { get; private set; }
    internal bool IsCurrent(ProjectDocumentSession document) => document.MusicSessionId == session
        && document.IsMusicRevision(revision) && !_rows.IsDisposed;

    internal override void Begin(MusicLayout layout) =>
        Descriptor = layout.Timeline ?? throw new InvalidDataException("Expected a music timeline.");
    internal void Append(MusicRow row, CancellationToken cancel)
    {
        bool losesRelease = target.Family == Kind.LogicalNotes && row.Shape == MusicShape.Direct && row.Secondary != 0;
        if (losesRelease) NonzeroReleaseVelocitiesLost++;
        // For independent MIDI pastes which can collapse ticks, keep the
        // existing page in source coordinates until collision planning.
        _rows.Add(ProjectPoints || ReducedMidi != null ? row : Timing?.Row(row, losesRelease) ?? row, cancel);
    }
    internal MusicProjection? ReducedMidi => Timing?.Scale.Reduces == true &&
        target.Family is Kind.DirectMidiNotes or Kind.DirectMidiEvents ? Timing : null;
    internal IEnumerable<MusicRow> OriginalRows(CancellationToken token) => _rows.ReadValues(token);
    internal override void Seal(CancellationToken cancel) => _rows.Seal();
    public override void Dispose() => _rows.Dispose();

    private IReadOnlyList<T> Project<T>(Kind kind, Func<MusicRow, T> convert)
    {
        if (!_rows.IsSealed || target.Family != kind) throw new InvalidOperationException("Wrong timeline destination.");
        return new ProjectedClipboardList<MusicRow, T>(_rows, convert);
    }

    internal IReadOnlyList<LogicalNoteClipboardSnapshot> LogicalNotes =>
        Project<LogicalNoteClipboardSnapshot>(Kind.LogicalNotes, static r => new(r.Tick, r.Gate, r.Number, r.Value));

    internal IReadOnlyList<DirectMidiNoteClipboardSnapshot> DirectNotes =>
        Project<DirectMidiNoteClipboardSnapshot>(Kind.DirectMidiNotes, static r => new(
            r.Tick, r.Gate, r.Number, r.Value, r.Secondary, r.Order, r.EndOrder, r.Shape == MusicShape.Direct));

    internal IReadOnlyList<DirectMidiEventClipboardSnapshot> DirectEvents =>
        Project<DirectMidiEventClipboardSnapshot>(Kind.DirectMidiEvents, Channel);

    internal static DirectMidiEventClipboardSnapshot Channel(MusicRow r) => r.Shape switch
        {
            MusicShape.Controller => new(r.Tick, Direct.ControlChange, r.Number, r.Value, r.Order),
            MusicShape.PolyPressure => new(r.Tick, Direct.PolyphonicKeyPressure, r.Number, r.Value, r.Order),
            MusicShape.Pressure => new(r.Tick, Direct.ChannelPressure, r.Value, 0, r.Order),
            MusicShape.Program => new(r.Tick, Direct.ProgramChange, r.Value, 0, r.Order),
            MusicShape.Bend => new(r.Tick, Direct.PitchBend, r.Value, r.Secondary, r.Order),
            _ => throw new InvalidDataException()
        };

    internal IReadOnlyList<TemplateEventClipboardSnapshot> TemplateEvents =>
        Project<TemplateEventClipboardSnapshot>(Kind.SubVoiceTimelineEvents, TemplateValue);
    internal static TemplateEventClipboardSnapshot TemplateValue(MusicRow r) => new(r.Shape switch
        {
            MusicShape.TemplateNote => Template.Note,
            MusicShape.TemplateController => Template.ControlChange,
            MusicShape.TemplateProgram => Template.Program,
            MusicShape.TemplateBend => Template.PitchBend,
            MusicShape.Bank => Template.Bank,
            MusicShape.Rpn => Template.RegisteredParameter,
            MusicShape.Nrpn => Template.NonRegisteredParameter,
            MusicShape.BendRange => Template.PitchBendRange,
            _ => throw new InvalidDataException()
        }, r.Tick, r.Gate, r.Number, r.Value, r.Secondary, (r.Flags & 1) != 0, (r.Flags & 2) != 0, (r.Flags & 4) != 0);
}
