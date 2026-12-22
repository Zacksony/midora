using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;
using Template = Midora.Domain.TemplateEventKind;

namespace Midora.Application.MusicClipboard;

internal sealed class FrozenMusic : FrozenMusicPayload
{
    // Tie is private sort scratch (formal source ordinal or template ID). It is
    // never written to the shared slot; only the resulting within-tick rank is.
    private readonly record struct Candidate(MusicRow Row, long Tie);
    private static readonly IComparer<Candidate> ByTime = Comparer<Candidate>.Create(static (a, b) =>
    {
        int tick = a.Row.Tick.CompareTo(b.Row.Tick);
        return tick != 0 ? tick : a.Tie.CompareTo(b.Tie);
    });
    private readonly BoundedEditRecordStore<Candidate> _records;

    private FrozenMusic(MusicDescriptor music, BoundedEditRecordStore<Candidate> records) : base(music.Layout) =>
        _records = records;

    internal override bool IsCurrent(ProjectDocumentSession document) => Layout.Session == document.MusicSessionId
        && document.IsMusicRevision(Layout.Timeline!.Value.Revision) && !_records.IsDisposed;

    internal IEnumerable<MusicRow> Rows(CancellationToken cancel) =>
        _records.ReadValues(cancel).Select(static value => value.Row);

    public override void Dispose() => _records.Dispose();

    internal static FrozenMusic Capture(ProjectDocumentSession doc, MusicEndpoint source,
        IReadOnlyCollection<MidoraId> ids, CancellationToken cancel = default,
        IProgress<TimelineEditPreparationProgress>? progress = null, bool cutting = false, bool playing = false) =>
        (FrozenMusic)CaptureCore(doc, source, ids, cancel, progress, cutting, playing, extended: false);

    internal static FrozenMusicPayload CaptureCore(ProjectDocumentSession doc, MusicEndpoint source,
        IReadOnlyCollection<MidoraId> ids, CancellationToken cancel, IProgress<TimelineEditPreparationProgress>? progress,
        bool cutting, bool playing, bool extended)
    {
        cancel.ThrowIfCancellationRequested();
        long revision = doc.PublicationRevision;
        int count = ids.Count;
        MusicTimelinePolicy.Copy(doc, source, count, cutting, playing).Require();
        MidoraProject project = doc.Project;
        MusicOwner owner = source.Resolve(project);
        using var scope = BulkEditPreparationContext.Enter(cancel, progress, project: project);
        long anchor = long.MaxValue, end = 0;
        MusicLane lane = default;
        bool raw = false;
        var sorted = BoundedEditSort.Sort(Validate(), ByTime, scope.Resources, scope.Token,
            scope.ProgressInRange(0.8, 0.2));
        try
        {
            if (sorted.Count != count || !doc.IsMusicRevision(revision))
                throw new InvalidOperationException("The selection or source project changed during copy.");
            if (raw)
            {
                using (sorted)
                {
                    var writer = new MusicEventWriter(doc, revision, scope);
                    return writer.Build(MusicType.RawChannel, count, () =>
                    {
                        foreach (var candidate in sorted.ReadValues(scope.Token))
                        {
                            var row = candidate.Row;
                            var e = row.Shape == default
                                ? new DirectMidiEventClipboardSnapshot(row.Tick, (DirectMidiChannelEventKind)row.Number,
                                    row.Value, row.Secondary, row.Order)
                                : MusicTimelineStaging.Channel(row);
                            writer.Append(MusicEvent.Channel(new(default, e.Tick, e.Kind, e.Data1, e.Data2, e.Order)));
                        }
                    });
                }
            }
            MusicDescriptor music = new(source.Family, lane, doc.MusicSessionId, revision,
                project.TicksPerQuarterNote, anchor, checked(end - anchor), count, source.Instrument.Value, owner.TemplateLength)
                { Component = source.Component.AppliesTo(lane) ? source.Component : MusicComponent.None };
            music.Validate();
            scope.Token.ThrowIfCancellationRequested();
            return new FrozenMusic(music, sorted);
        }
        catch { sorted.Dispose(); throw; }

        IEnumerable<Candidate> Validate()
        {
            foreach (var candidate in SelectValues())
            {
                var row = candidate.Row;
                if (extended && source.Family == Kind.DirectMidiEvents && row.Shape == default)
                {
                    if (source.Lane != null) throw new InvalidOperationException("Raw Note messages are not a value lane.");
                    raw = true;
                    yield return candidate;
                    continue;
                }
                row.Validate(source.Family);
                if (source.Lane is { } expected && !row.Lane.Matches(expected))
                    throw new InvalidOperationException("The selection does not belong to the requested lane.");
                lane = lane.Include(row.Lane);
                anchor = Math.Min(anchor, row.Tick);
                end = Math.Max(end, row.Tick + row.Duration);
                yield return candidate;
            }
        }

        IEnumerable<Candidate> SelectValues()
        {
            long ordinal = 0;
            var read = scope.ProgressInRange(0, 0.8);
            switch (source.Family)
            {
                case Kind.DirectMidiNotes:
                    foreach (var n in ProjectTimelineReadPreparation.ReadSelectedValues(project,
                        owner.Midi!.Notes.CreateObjectSource(), ids, scope.Token, read))
                        yield return new(new(n.StartTick, n.LengthTicks, n.NoteOnOrder, n.NoteOffOrder,
                            MusicShape.Direct, n.Key, n.NoteOnVelocity, n.NoteOffVelocity), ordinal++);
                    break;
                case Kind.LogicalNotes:
                    foreach (var n in ProjectTimelineReadPreparation.ReadSelectedValues(project,
                        owner.Logical!.Notes.CreateQuerySnapshot(), ids, scope.Token, read))
                        yield return new(new(n.StartTick, n.LengthTicks, 0, 0,
                            MusicShape.Logical, n.Note, n.Velocity), ordinal++);
                    break;
                case Kind.DirectMidiEvents:
                    foreach (var e in ProjectTimelineReadPreparation.ReadSelectedValues(project,
                        owner.Midi!.ChannelEvents.CreateObjectSource(), ids, scope.Token, read))
                    {
                        if (!extended) RequireIndependent(owner.Midi.InstrumentChanges, e.Id);
                        if (extended && e.Kind is DirectMidiChannelEventKind.NoteOff or DirectMidiChannelEventKind.NoteOn)
                        {
                            ProjectDomainEditCommands.ValidateDirectMidiEvent(e.Tick, e.Kind, e.Data1, e.Data2);
                            if (e.Order < 0) throw new InvalidDataException("Invalid MIDI order.");
                            yield return new(new(e.Tick, 0, e.Order, 0, default, (int)e.Kind, e.Data1, e.Data2), ordinal++);
                        }
                        else yield return new(FromChannel(e), ordinal++);
                    }
                    break;
                case Kind.SubVoiceTimelineEvents:
                    foreach (var e in ProjectTimelineReadPreparation.ReadSelectedValues(project,
                        owner.Voice!.Events.CreateQuerySnapshot(), ids, scope.Token, read))
                    {
                        if (!extended) RequireIndependent(owner.Voice.InstrumentChanges, e.Id);
                        yield return new(FromTemplate(e), e.Id.Value);
                    }
                    break;
                default: throw new NotSupportedException("Unsupported music selection.");
            }
        }
    }

    private static void RequireIndependent(InstrumentChangeSet set, MidoraId id)
    {
        if (set.TryGetByMember(id, out _))
            throw new InvalidOperationException("Instrument Change members cannot be shared as independent points.");
    }

    private static MusicRow FromChannel(DirectMidiChannelEventValue e)
    {
        var shape = MusicLane.From(DirectMidiLaneKey.From(e)).Shape;
        return shape is MusicShape.Controller or MusicShape.PolyPressure
            ? new(e.Tick, 0, e.Order, 0, shape, e.Data1, e.Data2)
            : new(e.Tick, 0, e.Order, 0, shape, 0, e.Data1, e.Data2);
    }

    private static MusicRow FromTemplate(TemplateEventSnapshotValue e)
    {
        var shape = e.Kind switch
        {
            Template.Note => MusicShape.TemplateNote,
            Template.ControlChange => MusicShape.TemplateController,
            Template.Program => MusicShape.TemplateProgram,
            Template.PitchBend => MusicShape.TemplateBend,
            Template.Bank => MusicShape.Bank,
            Template.RegisteredParameter => MusicShape.Rpn,
            Template.NonRegisteredParameter => MusicShape.Nrpn,
            Template.PitchBendRange => MusicShape.BendRange,
            _ => throw new InvalidDataException("Unsupported template event.")
        };
        return new(e.Tick, e.LengthTicks, 0, 0, shape, e.Number, e.Value, e.SecondaryValue,
            (e.HasBankMsb ? 1 : 0) | (e.HasBankLsb ? 2 : 0) | (e.FollowPitchDelta ? 4 : 0));
    }
}
