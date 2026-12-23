using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Desktop;

// A menu may outlive the active tab. Do not retain the document, its selection pages,
// or any lease on the shared generation while the menu is visible.
internal readonly record struct MusicCommandContext(Guid Session, long Publication, long Selection,
    TimelineObjectOwner Owner, long Tick, WorkspaceTimelineSelectionSource? Lane = null)
{
    internal const string Unsupported = "Choose a compatible music editor or object.";
    internal const string Changed = "The editor or selection changed. Open the menu again.";
    internal const string Mixed = "Copy or cut notes and events separately from the selection menu.";
    internal const string Stale = "The music clipboard changed in another window. Check the new content and retry.";

    internal static MusicCommandContext? Capture(ProjectDocumentSession? document, WorkspaceViewModel? workspace,
        WorkspaceTimelineSelectionSource? lane = null, long? here = null)
    {
        if (document is null || workspace is not { IsDisposed: false } || workspace is InstrumentWorkspaceViewModel { ActiveSectionIndex: not 1 }
            || !MainWindow.TryGetTimelineObjectOwner(workspace, out var owner)) return null;
        var curve = CurveTarget(document, workspace, owner, out bool curveSelection);
        return new(document.MusicSessionId, document.PublicationRevision, workspace.Selection.Revision,
            owner, DesktopSessionController.MusicPasteTick(workspace, here), lane)
            { Key = workspace.Key, ActiveIndex = lane.HasValue || curve.Owner != default ? Index(workspace) : -1,
              Fixed = curve, Place = curveSelection ? Site.Curve : Site.Roll,
              Points = Destination(workspace, owner),
              ParameterId = (workspace as TimelineWorkspaceViewModel)?.GetActiveParameterLaneOption()?.LaneId ?? default };
    }

    private static bool MatchesLane(WorkspaceTimelineSelectionSource source, MusicEndpoint target) => source.Kind switch
    {
        WorkspaceTimelineSelectionKind.LogicalParameterPoint => target.ParameterLane == source.SecondaryOwnerId,
        WorkspaceTimelineSelectionKind.DirectMidiEventPoint when source.DirectMidiEventKind is { } kind =>
            MusicLane.From(new DirectMidiLaneKey(kind, source.DirectMidiData1)) == target.Lane,
        WorkspaceTimelineSelectionKind.SubVoiceEventPoint when source.MidiTarget is { } midi => MusicLane.From(midi) == target.Lane,
        _ => false
    };

    private readonly record struct PointSite(MusicEndpoint Endpoint, string Name, MidiValueTarget? Template = null);
    private PointSite? Points { get; init; }
    internal string? PointLabel => Points?.Name;
    internal MidiValueTarget? PointTemplate => Points?.Template;

    private static PointSite? Destination(WorkspaceViewModel view, TimelineObjectOwner owner)
    {
        if (view.PresentedLane is not { } shown || shown.Owner != owner.OwnerId) return null;
        if (view is TimelineWorkspaceViewModel { IsLowerEditorVisible: true } roll &&
            roll.GetActiveParameterLaneOption() is { IsBroken: false, IsOpaqueMidiLane: false } option &&
            LaneTabKey.From(option) == shown.Key)
        {
            if (option.DirectMidiTarget is { } midi && owner.Kind == ProjectTimelineOwnerKind.DirectMidiSegment)
            {
                var address = MusicLane.From(new DirectMidiLaneKey(midi.Kind, midi.Data1));
                if (address.ValidFor(Kind.DirectMidiEvents))
                    return new(new(Kind.DirectMidiEvents, owner.OwnerId, Lane: address) { PointDestination = true }, option.Label);
            }
            if (option.LaneId is { } id && owner.Kind == ProjectTimelineOwnerKind.LogicalSegment)
                return new(new(Kind.LogicalParameterLaneContent, owner.OwnerId, ParameterLane: id)
                    { PointDestination = true }, option.Label);
        }
        if (view is InstrumentWorkspaceViewModel { IsLowerEditorVisible: true, ActiveLowerEditorIndex: 2 } sv &&
            sv.GetRenderLane(sv.ActiveRenderLaneIndex) is { Target: { } target } lane && lane.SubVoiceId == owner.OwnerId &&
            LaneTabKey.From(target) == shown.Key && MusicLane.From(target).ValidFor(Kind.SubVoiceTimelineEvents))
            return new(new(Kind.SubVoiceTimelineEvents, owner.OwnerId, owner.EventInstrumentId.GetValueOrDefault(),
                MusicLane.From(target)) { PointDestination = true, Component = MusicComponents.From(target) }, lane.Label, target);
        return null;
    }

    // Older templates expose curve points on the MIDI target's lane, not on a
    // distinct list row. Never reinterpret an ordinary event as a curve point.
    private static MusicEndpoint CurveTarget(ProjectDocumentSession document, WorkspaceViewModel view,
        TimelineObjectOwner owner, out bool selected)
    {
        selected = false;
        if (view is not InstrumentWorkspaceViewModel sv || owner.EventInstrumentId is not { } host) return default;
        var voice = document.Project.EventInstruments.Find(i => i.Id == host)?.SubVoices.Find(v => v.Id == owner.OwnerId);
        if (voice is null || voice.Curves.Count == 0) return default;
        var lane = sv.GetRenderLane(sv.ActiveRenderLaneIndex);
        MidoraId match = default;
        int count = 0;
        foreach (var curve in voice.Curves)
        {
            if (view.Selection.HomogeneousTimelineSource is null && view.Selection.Primary is { } id &&
                curve.Points.TryGetById(id, out _))
            {
                selected = true;
                return new(Kind.ValueCurveContent, voice.Id, host, Curve: curve.Id);
            }
            if (lane?.Target == curve.Target) { match = curve.Id; count++; }
        }
        return count == 1 ? new(Kind.ValueCurveContent, voice.Id, host, Curve: match) : default;
    }

    internal MidoraId ParameterId { get; init; }
    internal enum Site { Roll, Arrangement, Header, Browser, Structure, Instrument, Conductor, Inst, Opaque, Curve, WholeLane, SegmentStrip }
    private object? StripLifetime { get; init; }
    private long StripCursor { get; init; }
    internal Site Place { get; init; }
    internal WorkspaceKey Key { get; init; }
    internal long HeaderSelection { get; init; }
    internal MidoraId? ArrangementPrimary { get; init; }
    internal long FilterVersion { get; init; }
    // Even an unfiltered List can be replaced by the time a delayed
    // clipboard command runs. Canvas contexts have no List version.
    internal long ListVersion { get; init; }
    internal MidoraId? Single { get; init; }
    internal MusicEndpoint Fixed { get; init; }
    internal int ActiveIndex { get; init; }
    internal bool RequiresClassification => Place is Site.Roll or Site.Opaque or Site.Inst;

    internal static MusicCommandContext? For(ProjectDocumentSession? doc, WorkspaceViewModel? view, Site place,
        MidoraId? single = null, Kind? kind = null)
    {
        if (doc is null || view is not { IsDisposed: false }) return null;
        MainWindow.TryGetTimelineObjectOwner(view, out var owner);
        var id = single.GetValueOrDefault();
        MusicEndpoint endpoint;
        switch (place)
        {
            case Site.Conductor when view is TimelineWorkspaceViewModel { IsConductor: true }:
                endpoint = MusicEndpoint.Conductor;
                break;
            case Site.SegmentStrip when view is TimelineWorkspaceViewModel
                { IsSegment: true, IsPresentationSuspended: false, Strip: var strip }
                && strip is { IsPresented: true, PresentationToken: { } lifetime, Editing: { } edit, EditCursorTick: long cursor }
                && edit.Publication == doc.PublicationRevision:
                return new(doc.MusicSessionId, doc.PublicationRevision, strip.Selection.Revision, owner, cursor)
                {
                    Place = place, Key = view.Key, StripLifetime = lifetime, StripCursor = cursor,
                    Fixed = new(Kind.ArrangementSegments, edit.TrackId) { StripTrack = edit.TrackId }
                };
            case Site.Arrangement when view is TimelineWorkspaceViewModel { IsArrangement: true } arrangement:
                var track = doc.Project.ArrangementTracks.Count == 0 ? default
                    : MainWindow.ResolveArrangementSegmentPasteTrack(doc.Project, arrangement);
                endpoint = new(Kind.ArrangementSegments, track);
                break;
            case Site.Header when view is TimelineWorkspaceViewModel headers && (headers.IsArrangement || headers.ShowTracks):
                if (headers.TrackHeaders.ConductorSelected || headers.TrackHeaders.SelectedTrackId != single ||
                    headers.TrackHeaders.Rows is not { } rows) return null;
                // A damaged track retains its place in the order. That alone does
                // not make it a valid track endpoint (or the blank append target).
                if (single.HasValue && (!rows.ArrangementLanes.Any(r => r.ObjectId == id && r.CanContainSegments)
                    || !doc.Project.ArrangementTracks.Any(t => t.TrackId == id))) return null;
                endpoint = new(single.HasValue && doc.Project.PureMidiTracks.Any(t => t.Id == id)
                    ? Kind.PureMidiTrack : Kind.LogicalTrack, id);
                if (headers.TrackHeaders.SelectedIds.Count > 1 && doc.Project.ArrangementTracks.Any(t =>
                    headers.TrackHeaders.SelectedIds.Contains(t.TrackId) &&
                    (t.Kind == ArrangementTrackKind.PureMidiTrack) != (endpoint.Family == Kind.PureMidiTrack)))
                    endpoint = new(Kind.MixedTracks, id);
                break;
            case Site.Browser when view is TimelineWorkspaceViewModel { IsArrangement: true } or LibraryWorkspaceViewModel:
                endpoint = new(Kind.EventInstrument, default, InsertionIndex: single.HasValue
                    ? doc.Project.EventInstruments.FindIndex(i => i.Id == id) + 1 : null);
                break;
            case Site.Structure when view is InstrumentWorkspaceViewModel instrument && instrument.ObjectId is { } host:
                var step = instrument.MappingSteps.FirstOrDefault(s => s.Id == id);
                var chain = instrument.MappingChains.FirstOrDefault(c => c.Id == (step?.ChainId ?? id));
                kind ??= StructureKind(instrument, id);
                if (!kind.HasValue)
                {
                    if (single.HasValue) return null;
                    place = Site.Instrument;
                    endpoint = new(default, default, host);
                    break;
                }
                endpoint = kind switch
                {
                    Kind.MappingStep => new(Kind.MappingStep, step?.ChainId ?? chain?.Id ?? default, host,
                        InsertionIndex: step is null ? chain?.StepCount : step.Index + 1),
                    Kind.MappingChain => new(Kind.MappingChain, chain?.Id ?? default, host),
                    Kind.LogicalParameterMapping => new(Kind.LogicalParameterMapping, id, host),
                    _ => new(kind.Value, default, host, InsertionIndex: InsertAfter(instrument, kind.Value, id))
                };
                break;
            case Site.Inst when owner.OwnerId != default && owner.Kind != ProjectTimelineOwnerKind.LogicalSegment:
                endpoint = new(Kind.InstrumentChanges, owner.OwnerId, owner.EventInstrumentId.GetValueOrDefault());
                break;
            case Site.Opaque when owner.Kind == ProjectTimelineOwnerKind.DirectMidiSegment:
                endpoint = new(Kind.OpaqueMidiEvents, owner.OwnerId);
                break;
            case Site.WholeLane when owner.Kind == ProjectTimelineOwnerKind.LogicalSegment:
                endpoint = new(Kind.LogicalParameterLane, owner.OwnerId, ParameterLane: id);
                break;
            default: return null;
        }
        return new MusicCommandContext(doc.MusicSessionId, doc.PublicationRevision, view.Selection.Revision,
            owner, DesktopSessionController.MusicPasteTick(view))
            {
                Place = place, Key = view.Key, Single = single, Fixed = endpoint, ActiveIndex = Index(view),
                Points = place == Site.WholeLane ? Destination(view, owner) : null,
                ArrangementPrimary = place == Site.Arrangement ? ((TimelineWorkspaceViewModel)view).TrackHeaders.SelectedTrackId : null,
                HeaderSelection = place is Site.Header or Site.Arrangement && view is TimelineWorkspaceViewModel headerView
                    ? headerView.TrackHeaders.SelectionVersion : 0
            };
    }

    private static int Index(WorkspaceViewModel view) => view switch
    {
        InstrumentWorkspaceViewModel instrument => instrument.ActiveRenderLaneIndex,
        TimelineWorkspaceViewModel { IsSegment: true } segment => segment.ActiveParameterLaneIndex,
        _ => view.ActiveLane ?? -1
    };

    internal static Kind? StructureKind(InstrumentWorkspaceViewModel instrument, MidoraId id)
    {
        if (instrument.SubVoices.Any(i => i.Id == id)) return Kind.SubVoice;
        if (instrument.Parameters.Any(i => i.Id == id)) return Kind.LogicalParameterDefinition;
        if (instrument.ParameterMappings.Any(i => i.Id == id)) return Kind.LogicalParameterMapping;
        if (instrument.MappingChains.Any(i => i.Id == id)) return Kind.MappingChain;
        if (instrument.MappingSteps.Any(i => i.Id == id)) return Kind.MappingStep;
        if (instrument.Envelopes.Any(i => i.Id == id)) return Kind.EnvelopePreset;
        if (instrument.MappingFunctions.Any(i => i.Id == id)) return Kind.MappingFunction;
        return null;
    }

    private static int? InsertAfter(InstrumentWorkspaceViewModel instrument, Kind kind, MidoraId id)
    {
        if (id == default) return null;
        IEnumerable<MidoraId> ids = kind switch
        {
            Kind.SubVoice => instrument.SubVoices.Select(i => i.Id),
            Kind.LogicalParameterDefinition => instrument.Parameters.Select(i => i.Id),
            Kind.MappingFunction => instrument.MappingFunctions.Select(i => i.Id),
            Kind.EnvelopePreset => instrument.Envelopes.Select(i => i.Id),
            _ => []
        };
        int index = 0;
        foreach (var candidate in ids) { index++; if (candidate == id) return index; }
        return null;
    }

    internal bool Matches(ProjectDocumentSession? doc, WorkspaceViewModel? workspace)
    {
        if (workspace is not { IsDisposed: false } || workspace.Key != Key || doc?.MusicSessionId != Session ||
            doc.PublicationRevision != Publication) return false;
        if (Place == Site.SegmentStrip)
            return For(doc, workspace, Site.SegmentStrip) is { } actual && (actual with { Tick = Tick }) == this;
        if (workspace.Selection.Revision != Selection) return false;
        if (ListVersion != 0 && (workspace.ObjectList.Source?.View is not { Current: true } current ||
            current.Version != ListVersion)) return false;
        if (FilterVersion != 0 && (workspace.ObjectList.Source?.View is not { Current: true } view ||
            view.FilterVersion != FilterVersion)) return false;
        if (Place is Site.Roll or Site.Curve) return Capture(doc, workspace, Lane, Tick) is { } roll &&
            (roll with { FilterVersion = FilterVersion, ListVersion = ListVersion }) == this;
        if (Place == Site.WholeLane && Points != Destination(workspace, Owner)) return false;
        if (Place is Site.Inst or Site.Opaque or Site.WholeLane or Site.Arrangement
            && ActiveIndex != Index(workspace)) return false;
        if (Place == Site.Arrangement && workspace is TimelineWorkspaceViewModel arrangement &&
            arrangement.TrackHeaders.SelectionVersion != HeaderSelection) return false;
        if (Place == Site.Header)
            return workspace is TimelineWorkspaceViewModel host && (host.IsArrangement || host.ShowTracks) &&
                !host.TrackHeaders.ConductorSelected && host.TrackHeaders.SelectedTrackId == Single &&
                host.TrackHeaders.SelectionVersion == HeaderSelection;
        if (Place == Site.Browser && (workspace is TimelineWorkspaceViewModel browser
            ? browser.SelectedBrowserInstrumentId : (workspace as LibraryWorkspaceViewModel)?.SelectedInstrument?.Id) != Single) return false;
        if (Place is Site.Inst or Site.Opaque or Site.WholeLane &&
            (!MainWindow.TryGetTimelineObjectOwner(workspace, out var owner) || owner != Owner)) return false;
        return true;
    }

    private MusicEndpoint Endpoint(bool notes, MusicLane? lane = null) => Owner.Kind switch
    {
        ProjectTimelineOwnerKind.DirectMidiSegment => new(notes ? Kind.DirectMidiNotes : Kind.DirectMidiEvents, Owner.OwnerId, Lane: lane),
        ProjectTimelineOwnerKind.LogicalSegment when notes => new(Kind.LogicalNotes, Owner.OwnerId),
        ProjectTimelineOwnerKind.SubVoice => new(Kind.SubVoiceTimelineEvents, Owner.OwnerId, Owner.EventInstrumentId.GetValueOrDefault(),
            notes ? new MusicLane(MusicShape.TemplateNote) : lane),
        _ => default
    };

    internal MusicDecision Copy(ProjectDocumentSession document, WorkspaceViewModel workspace, bool cut, bool playing,
        out MusicEndpoint source, TimelineObjectSelection? resolved = null, bool? subset = null)
    {
        source = default;
        if (!Matches(document, workspace)) return new(Changed);
        var selection = Place == Site.SegmentStrip ? ((TimelineWorkspaceViewModel)workspace).Strip.Selection : workspace.Selection;
        int count = selection.SharedIds.Count;
        if (!RequiresClassification)
        {
            if (Place == Site.Instrument) return new("Select an instrument object first.");
            source = Fixed;
            if (Place is Site.Arrangement or Site.SegmentStrip) source = source with { Owner = selection.Primary.GetValueOrDefault() };
            if (Place is Site.Header or Site.Browser or Site.Structure or Site.WholeLane)
            {
                if (!Single.HasValue) return new("Select an object to copy.");
                if (Place == Site.Structure && workspace is InstrumentWorkspaceViewModel instrument)
                {
                    var id = Single.Value;
                    if (StructureKind(instrument, id) != source.Family) return new(Changed);
                    if (cut && source.Family == Kind.MappingChain && instrument.MappingChains.Any(c => c.Id == id && !c.CanDelete))
                        return new("Required mapping chains cannot be cut.");
                }
                count = Place == Site.Header ? ((TimelineWorkspaceViewModel)workspace).TrackHeaders.SelectedIds.Count : 1;
            }
            return MusicTimelinePolicy.Copy(document, source, count, cut, playing);
        }
        if (count == 0) return new("Select notes or events first.");
        if (resolved != null && (resolved.Owner != Owner || resolved.FilterVersion != FilterVersion ||
            !ReferenceEquals(resolved.AllIds, workspace.Selection.SharedIds)))
            return new(Changed);
        if (FilterVersion != 0 && resolved is not { Ids.Count: > 0 })
            return new("Select a matching List row first.");
        var typed = resolved == null ? workspace.Selection.HomogeneousTimelineSource : resolved.EventSource;
        if (resolved?.IsMixed == true && subset is null) return new(Mixed);
        if (Place == Site.Inst || resolved is { InstrumentMembers.Count: > 0, IsMixed: false })
        {
            source = new(Kind.InstrumentChanges, Owner.OwnerId, Owner.EventInstrumentId.GetValueOrDefault());
            if (resolved != null) count = resolved.InstrumentMembers.Count;
        }
        else if (subset ?? (resolved != null ? resolved.Notes.Count != 0 : typed?.Kind is
            WorkspaceTimelineSelectionKind.DirectMidiNote or WorkspaceTimelineSelectionKind.LogicalNote or WorkspaceTimelineSelectionKind.TemplateNote))
        {
            source = Endpoint(true);
            if (resolved != null) count = resolved.Notes.Count;
        }
        else
        {
            if (resolved != null) count = resolved.Events.Count;
            if (resolved?.ContainsOpaque == true && resolved.Opaque.Count != count) return new(Mixed);
            if (resolved?.ContainsOpaque == true || Place == Site.Opaque && resolved == null)
                source = new(Kind.OpaqueMidiEvents, Owner.OwnerId);
            else if (Owner.Kind == ProjectTimelineOwnerKind.LogicalSegment)
            {
                if (typed is { Kind: WorkspaceTimelineSelectionKind.LogicalParameterPoint, SecondaryOwnerId: { } id })
                    source = new(Kind.LogicalParameterLaneContent, Owner.OwnerId, ParameterLane: id);
                else if (resolved is { Events.Count: > 0 }) source = new(Kind.LogicalParameterLaneContent, Owner.OwnerId);
                else return new("Select parameter points first.");
            }
            else
            {
                source = Endpoint(false);
                if (source.Family == Kind.SubVoiceTimelineEvents && Lane?.MidiTarget is { } field &&
                    field == PointTemplate)
                    source = source with { Component = MusicComponents.From(field) };
            }
        }
        return source == default ? new(Unsupported) : MusicTimelinePolicy.Copy(document, source, count, cut, playing);
    }

    internal MusicDecision Paste(ProjectDocumentSession document, MusicCurrent current, bool playing, out MusicEndpoint target,
        MusicTimingMode mode = MusicTimingMode.PreserveBeats)
    {
        target = default;
        if (document.MusicSessionId != Session || document.PublicationRevision != Publication) return new(Changed);
        var read = MusicTimelinePolicy.Read(current);
        if (!read.Allowed) return read;
        if (MusicPointPaste.IsPointPayload(current))
        {
            if (Place is not (Site.Roll or Site.WholeLane) || Points is not { } visible ||
                Place == Site.WholeLane && visible.Endpoint.ParameterLane != Single)
                return new(MusicPointPaste.NeedLane);
            if (Lane is { } from && (!MatchesLane(from, visible.Endpoint) ||
                from.MidiTarget is { } field && field != visible.Template)) return new(MusicPointPaste.NeedLane);
            target = visible.Endpoint;
            return MusicTimelinePolicy.Paste(document, target, current, Tick, playing, mode);
        }
        if (current.Objects is { Family: Kind.SubVoice or Kind.LogicalParameterDefinition or Kind.MappingFunction or Kind.EnvelopePreset } resource &&
            (Place == Site.Instrument || Place == Site.Roll && Lane == null && Owner.Kind == ProjectTimelineOwnerKind.SubVoice ||
                Place == Site.Structure && Single != null && Fixed.Family != resource.Family))
        {
            target = new(resource.Family, default, Owner.EventInstrumentId ?? Fixed.Instrument);
            return MusicTimelinePolicy.Paste(document, target, current, Tick, playing, mode);
        }
        if (Place != Site.Roll)
        {
            target = Place switch
            {
                Site.WholeLane when current.Objects?.Family == Kind.LogicalParameterLaneContent =>
                    Fixed with { Family = Kind.LogicalParameterLaneContent },
                Site.WholeLane => Fixed with { ParameterLane = default },
                Site.Arrangement when current.Objects?.Family is Kind.LogicalTrack or Kind.PureMidiTrack or Kind.MixedTracks =>
                    new(current.Objects.Value.Family, ArrangementPrimary ?? default),
                _ => Fixed
            };
            if (Place == Site.Structure && current.Objects is { Family: Kind.MappingStep } && Fixed.Family == Kind.MappingChain)
                target = Fixed with { Family = Kind.MappingStep };
            if (Place == Site.Structure && current.Objects is { Family: Kind.MappingChain } && Fixed.Family == Kind.MappingStep)
                target = Fixed with { Family = Kind.MappingChain, InsertionIndex = null };
            return MusicTimelinePolicy.Paste(document, target, current, Tick, playing, mode);
        }
        if (current.Objects is { } objects)
        {
            if (objects.Family == Kind.ValueCurveContent && Fixed.Curve != default &&
                (Lane is null || Lane.Value.Kind == WorkspaceTimelineSelectionKind.SubVoiceEventPoint))
            {
                target = Fixed;
                return MusicTimelinePolicy.Paste(document, target, current, Tick, playing, mode);
            }
            if (Lane is not null && Lane.Value.Kind != WorkspaceTimelineSelectionKind.LogicalParameterPoint)
                return new("Choose a matching editor or lane.");
            target = objects.Family switch
            {
                Kind.LogicalParameterLane when Owner.Kind == ProjectTimelineOwnerKind.LogicalSegment =>
                    new(objects.Family, Owner.OwnerId),
                Kind.LogicalParameterLaneContent when Owner.Kind == ProjectTimelineOwnerKind.LogicalSegment =>
                    new(objects.Family, Owner.OwnerId, ParameterLane: ParameterId),
                Kind.OpaqueMidiEvents when Owner.Kind == ProjectTimelineOwnerKind.DirectMidiSegment => new(objects.Family, Owner.OwnerId),
                Kind.InstrumentChanges when Owner.Kind != ProjectTimelineOwnerKind.LogicalSegment =>
                    new(objects.Family, Owner.OwnerId, Owner.EventInstrumentId.GetValueOrDefault()),
                _ => default
            };
            return target == default ? new(Unsupported) : MusicTimelinePolicy.Paste(document, target, current, Tick, playing, mode);
        }
        var timeline = current.Timeline!.Value;
        var shape = timeline.Lane.Shape;
        bool notes = shape is MusicShape.Direct or MusicShape.Logical or MusicShape.TemplateNote;
        MusicLane? lane = null;
        if (Lane is { } explicitTarget)
        {
            switch (explicitTarget.Kind)
            {
                case WorkspaceTimelineSelectionKind.DirectMidiEventPoint when explicitTarget.DirectMidiEventKind is { } kind:
                    lane = MusicLane.From(new DirectMidiLaneKey(kind, explicitTarget.DirectMidiData1));
                    break;
                case WorkspaceTimelineSelectionKind.SubVoiceEventPoint when explicitTarget.MidiTarget is { } midi:
                    lane = MusicLane.From(midi);
                    break;
                case WorkspaceTimelineSelectionKind.DirectMidiNote or WorkspaceTimelineSelectionKind.LogicalNote
                    or WorkspaceTimelineSelectionKind.TemplateNote:
                    break;
                default: return new(Unsupported);
            }
            if (notes == lane.HasValue) return new("Choose the matching event lane or the note editor.");
        }
        target = Endpoint(notes, lane);
        return target == default ? new(Unsupported) : MusicTimelinePolicy.Paste(document, target, current, Tick, playing, mode);
    }
}
