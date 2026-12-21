using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Midora.Domain;

namespace Midora.Persistence;

/// <summary>Independent of navigation: hidden and closed pages need not be materialized to remember them.</summary>
public readonly record struct ProjectPresentationTrackSidebarV5(MidoraId TrackId, bool Visible, double Width);

public readonly record struct ProjectPresentationSegmentStripV5(
    MidoraId SegmentId, bool Expanded, double Height, long StartTick, long TickSpan, long EditCursorTick);

/// <summary>Shared cost model for remembering editor state. This is not the JSON byte limit.</summary>
public static class ProjectPresentationWorkspaceLimits
{
    public const long MaximumChargedBytes = 64L * 1024 * 1024;
    public const int MaximumEntries = 131_072;
    public const int MaximumLaneTargets = 65_536;
    public const int ProfileCharge = 768, ViewCharge = 192, StripCharge = 64, LaneCharge = 192, TargetCharge = 128;
}

internal static partial class ProjectPresentationCodecV4
{
    // A sidebar overlays a profile; an initialized strip overlays a local view.
    // An independent record can legitimately survive recovery of the base section.
    internal static ProjectPresentationWorkspaceStateV4 FitWorkspace(
        ProjectPresentationWorkspaceStateV4 state, ICollection<string>? skipped,
        long byteLimit = ProjectPresentationWorkspaceLimits.MaximumChargedBytes,
        int entryLimit = ProjectPresentationWorkspaceLimits.MaximumEntries)
    {
        bool Fits(string section, int entries, long cost)
        {
            if (entryLimit < entries || byteLimit < cost)
            {
                if (skipped is null)
                    throw new InvalidDataException($"The {section} section exceeds the editor memory budget.");
                skipped.Add(section);
                return false;
            }
            entryLimit -= entries;
            byteLimit -= cost;
            return true;
        }

        int profiles = state.Profiles.Count;
        if (!Fits("workspaceState.profiles", profiles, (long)profiles * ProjectPresentationWorkspaceLimits.ProfileCharge))
            state = state with { Profiles = [] };
        int views = state.Views.Count;
        if (!Fits("workspaceState.views", views, (long)views * ProjectPresentationWorkspaceLimits.ViewCharge))
            state = state with { Views = [] };
        long laneTargets = state.Lanes.Sum(x => (long)x.Targets.Count + x.ExplicitMidiTargets.Count);
        if (!Fits("workspaceState.lanes", state.Lanes.Count,
                (long)state.Lanes.Count * ProjectPresentationWorkspaceLimits.LaneCharge
                    + laneTargets * ProjectPresentationWorkspaceLimits.TargetCharge))
            state = state with { Lanes = [] };

        if (state.TrackSidebars.Count > 0)
        {
            var owners = state.Profiles.Where(x => x.Owner.Kind == ProjectPresentationWorkspaceOwnerKindV4.Track)
                .Select(x => x.Owner.Id).ToHashSet();
            int extra = state.TrackSidebars.Count(x => !owners.Contains(x.TrackId));
            if (!Fits(Sidebars, extra, (long)extra * ProjectPresentationWorkspaceLimits.ProfileCharge))
                state = state with { TrackSidebars = [] };
        }
        if (state.SegmentStrips.Count > 0)
        {
            var owners = state.Views.Where(x => x.Owner.Kind == ProjectPresentationWorkspaceOwnerKindV4.Segment)
                .Select(x => x.Owner.Id).ToHashSet();
            int extra = state.SegmentStrips.Count(x => !owners.Contains(x.SegmentId));
            if (!Fits(Strips, extra, (long)extra * ProjectPresentationWorkspaceLimits.ViewCharge
                    + (long)state.SegmentStrips.Count * ProjectPresentationWorkspaceLimits.StripCharge))
                state = state with { SegmentStrips = [] };
        }
        return state;
    }

    private const string Sidebars = "trackSidebars";
    private const string Strips = "segmentStrips";

    private static ProjectPresentationTrackSidebarV5[] ValidateSidebars(
        IReadOnlyList<ProjectPresentationTrackSidebarV5>? values, WorkspaceValidationContext context)
    {
        if (values is null || values.Count > MaximumSectionEntries)
            throw new InvalidDataException("Track sidebar section exceeds its entry budget.");
        if (values.Count == 0) return [];
        HashSet<MidoraId> seen = [];
        foreach (var entry in values)
            if (!context.TrackIds.Contains(entry.TrackId) || !seen.Add(entry.TrackId)
                || !double.IsFinite(entry.Width) || entry.Width is < 164 or > 600)
                throw new InvalidDataException("Invalid or duplicate Track sidebar.");
        return values.OrderBy(entry => entry.TrackId).ToArray();
    }

    private static ProjectPresentationSegmentStripV5[] ValidateStrips(
        IReadOnlyList<ProjectPresentationSegmentStripV5>? values, WorkspaceValidationContext context)
    {
        if (values is null || values.Count > MaximumSectionEntries)
            throw new InvalidDataException("Segment strip section exceeds its entry budget.");
        if (values.Count == 0) return [];
        HashSet<MidoraId> seen = [];
        foreach (var entry in values)
            if (!context.SegmentIds.Contains(entry.SegmentId) || !seen.Add(entry.SegmentId)
                || !double.IsFinite(entry.Height) || entry.Height is < 64 or > 240
                || entry.StartTick < 0 || entry.TickSpan is < 16 or > (1L << 50)
                || entry.StartTick > long.MaxValue - entry.TickSpan || entry.EditCursorTick < 0)
                throw new InvalidDataException("Invalid or duplicate Segment strip.");
        return values.OrderBy(entry => entry.SegmentId).ToArray();
    }

    private static T[] RecoverSection<T>(string name, Func<T[]> read, ICollection<string>? failed)
    {
        try { return read(); }
        catch (Exception error) when (failed is not null && (error is JsonException || IsRecoverablePresentationValidationFailure(error)))
        {
            failed.Add(name);
            return [];
        }
    }

    private static T[] ReadRows<T>(JsonElement root, string name, JsonTypeInfo<T[]> type) where T : struct
    {
        if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array
            || array.GetArrayLength() > MaximumSectionEntries)
            throw new InvalidDataException($"Invalid {name} array.");
        StrictJsonV1.ValidateNoDuplicateProperties(array, "$." + name);
        return array.Deserialize(type) ?? throw new InvalidDataException($"Missing {name} array.");
    }

    private static ProjectPresentationWorkspaceStateV4 ReadTrackSections(
        JsonElement root, ProjectPresentationWorkspaceStateV4 workspace,
        ICollection<string> recovered)
    {
        var json = ProjectPresentationJsonContextV4.Default;
        return workspace with
        {
            TrackSidebars = RecoverSection(Sidebars, () =>
                ReadRows(root, Sidebars, json.TrackSidebarJsonV5Array).Select(item => item.ToState()).ToArray(), recovered),
            SegmentStrips = RecoverSection(Strips, () =>
                ReadRows(root, Strips, json.SegmentStripJsonV5Array).Select(item => item.ToState()).ToArray(), recovered)
        };
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal readonly struct TrackSidebarJsonV5
{
    [JsonPropertyOrder(0)] public required StableIdJsonV1 TrackId { get; init; }
    [JsonPropertyOrder(1)] public required bool Visible { get; init; }
    [JsonPropertyOrder(2)] public required double Width { get; init; }

    internal ProjectPresentationTrackSidebarV5 ToState() => new(TrackId.ToDomain(), Visible, Width);
    internal static TrackSidebarJsonV5 From(ProjectPresentationTrackSidebarV5 value) =>
        new() { TrackId = new(value.TrackId.Value), Visible = value.Visible, Width = value.Width };
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal readonly struct SegmentStripJsonV5
{
    [JsonPropertyOrder(0)] public required StableIdJsonV1 SegmentId { get; init; }
    [JsonPropertyOrder(1)] public required bool Expanded { get; init; }
    [JsonPropertyOrder(2)] public required double Height { get; init; }
    [JsonPropertyOrder(3)] public required long StartTick { get; init; }
    [JsonPropertyOrder(4)] public required long TickSpan { get; init; }
    [JsonPropertyOrder(5)] public required long EditCursorTick { get; init; }

    internal ProjectPresentationSegmentStripV5 ToState() =>
        new(SegmentId.ToDomain(), Expanded, Height, StartTick, TickSpan, EditCursorTick);
    internal static SegmentStripJsonV5 From(ProjectPresentationSegmentStripV5 value) => new()
    {
        SegmentId = new(value.SegmentId.Value), Expanded = value.Expanded, Height = value.Height,
        StartTick = value.StartTick, TickSpan = value.TickSpan, EditCursorTick = value.EditCursorTick
    };
}
