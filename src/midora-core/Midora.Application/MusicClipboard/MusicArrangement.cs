using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;
using Block = Midora.Application.BoundedOpaqueMidiSource.PayloadBlock;

namespace Midora.Application.MusicClipboard;

internal sealed record MusicArrangementQuestion(SegmentConversionLossSummary Losses, int MissingReferences);
internal sealed record MusicLaneCopy(MidoraId Definition, MidoraId Parameter, LogicalParameterClipboardSnapshot? Contract);
internal sealed record MusicInstrumentCopy(MidoraId Id, MusicStructure Instrument);
internal sealed record MusicRootCopy(MidoraId Id, MidiRouteClipboardSnapshot Route);
internal sealed record MusicTrackCopy(MidoraId Id, int Offset, bool Direct,
    ArrangementSegmentClipboardSnapshot[] Segments, string Name = "", MidoraColor? Color = null,
    string? LastBound = null, MidoraId? UsageOrRoot = null, MidoraId? Definition = null);

internal sealed partial record MusicArrangement(MusicType Type, MidoraId Primary, long Anchor,
    MusicTrackCopy[] Tracks, MusicInstrumentCopy[] Instruments, MusicRootCopy[] Roots,
    MusicLaneCopy[] Parameters)
{
    internal const string StripOnly = "Paste Segments from a single source track here. Use Arrangement for multiple tracks.";
    internal bool Whole => Type is MusicType.LogicalTrack or MusicType.PureMidiTrack;
    internal IEnumerable<ArrangementSegmentClipboardSnapshot> Segments => Tracks.SelectMany(t => t.Segments);
    internal static bool Header(Kind kind) => kind is Kind.LogicalTrack or Kind.PureMidiTrack;
    private static bool Segment(Kind kind) => kind is Kind.Segments or Kind.MidiSegments or Kind.ArrangementSegments;

    internal static MusicDecision CheckTarget(MidoraProject project, MusicEndpoint target, MusicObjectDescriptor info,
        bool local, long tick)
    {
        var owner = target.Owner;
        if (Header(info.Family))
        {
            if (!Header(target.Family)) return new("Select an Arrangement track or blank header area.");
            if (owner == default) return default;
            var track = project.ArrangementTracks.Find(t => t.TrackId == owner);
            if (track.TrackId != owner) return new("The target track is no longer available.");
            if (local && (track.Kind == ArrangementTrackKind.PureMidiTrack) != (info.Family == Kind.PureMidiTrack))
                return new("Select a track of the same type to share its binding.");
            return default;
        }
        if (!Segment(target.Family) || !project.ArrangementTracks.Any(t => t.TrackId == owner))
            return new("Select a target track for the Segments.");
        return tick < 0 || tick > long.MaxValue - info.LastOffset
            ? new("The pasted Segments would exceed the tick range.") : default;
    }

    internal static IProjectEditCommand Delete(MidoraProject project, MusicEndpoint source,
        IReadOnlySet<MidoraId> ids, bool confirmed)
    {
        List<Func<MidoraProject, IProjectEditCommand>> edits = [];
        if (Header(source.Family))
        {
            foreach (var row in project.ArrangementTracks.Where(t => ids.Contains(t.TrackId)))
                edits.Add(_ => row.Kind == ArrangementTrackKind.LogicalTrack
                    ? ProjectDomainEditCommands.DeleteLogicalTrack(row.TrackId, confirmed)
                    : ProjectDomainEditCommands.DeletePureMidiTrack(row.TrackId, confirmed));
        }
        else
        {
            var logical = project.Tracks.SelectMany(t => t.Segments).Select(s => s.Id).Where(ids.Contains).ToArray();
            var direct = project.PureMidiTracks.SelectMany(t => t.Segments).Select(s => s.Id).Where(ids.Contains).ToArray();
            if (logical.Length != 0) edits.Add(_ => ProjectDomainEditCommands.DeleteSegments(logical));
            if (direct.Length != 0) edits.Add(_ => ProjectDomainEditCommands.DeleteMidiSegments(direct));
        }
        return new SequentialProjectEditCommand("Cut Arrangement selection", edits);
    }
}

internal readonly record struct MusicOpaqueHeader(long Tick, OpaqueMidiEventKind Kind, byte MetaType, long Order, int Length);
internal sealed record MusicOpaqueContent(IReadOnlyList<MusicOpaqueHeader> Headers, IReadOnlyList<Block> Payloads)
{
    internal IEnumerable<DirectMidiChannelEventValue> Restore(MidoraProject project,
        BoundedOpaqueMidiSource.PayloadWriter writer, CancellationToken token)
    {
        using var cursor = Payloads.GetEnumerator();
        Block Read() => cursor.MoveNext() ? cursor.Current : throw new InvalidDataException("Missing MIDI payload.");
        foreach (var h in Headers)
        {
            token.ThrowIfCancellationRequested();
            yield return new(project.AllocateStableId(), h.Tick, (DirectMidiChannelEventKind)h.Kind, h.MetaType,
                writer.AddBlocks(h.Length, Read), h.Order);
        }
        if (cursor.MoveNext()) throw new InvalidDataException("Unexpected extra MIDI payload.");
    }
}
