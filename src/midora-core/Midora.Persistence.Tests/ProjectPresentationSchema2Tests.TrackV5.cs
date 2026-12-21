using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Midora.Domain;
using static Midora.Domain.ProjectGraphConstruction;

namespace Midora.Persistence.Tests;

public sealed partial class ProjectPresentationSchema2Tests
{
    private sealed class SameSaveTime : TimeProvider
    {
        private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private static ProjectPresentationStateV3 TrackState(MidoraProject project)
    {
        var track = project.Tracks[0];
        var other = new PureMidiTrack(project) { Name = "M" };
        AddPureMidiTrack(project, new(project) { Name = "Root", RoutingMode = MidiChannelRootRoutingMode.Auto }, other, addRoot: true);
        var logical = new Segment(project) { ProjectStartTick = 768, LengthTicks = 384 };
        track.Segments.Add(logical);
        var midi = new MidiSegment(project) { ProjectStartTick = 128, LengthTicks = 384 };
        other.Segments.Add(midi);
        var profile = new ProjectPresentationEditorSettingsV4(new(1, 4, "1/4"), true, true, 100, 92);
        var arr = new ProjectPresentationNavigationKeyV4(ProjectPresentationNavigationKindV4.Arrangement);
        var tab = new ProjectPresentationNavigationKeyV4(ProjectPresentationNavigationKindV4.SegmentEditor, logical.Id);
        return State(project, OnionSourceMode.Next) with
        {
            WorkspaceState = new(
                [new(new(ProjectPresentationWorkspaceOwnerKindV4.Track, track.Id), profile, profile,
                    3060, 12, 0, 0, true, 190, false, 300)],
                [new(new(ProjectPresentationWorkspaceOwnerKindV4.Segment, logical.Id), 355, 48, 23)],
                [], new([track.Id], [other.Id], [], []))
            {
                TrackSidebars = [new(track.Id, true, 164), new(other.Id, false, 600)],
                SegmentStrips = [new(logical.Id, true, 64, 0, 1L << 50, long.MaxValue),
                    new(midi.Id, false, 240, long.MaxValue - 16, 16, 0)]
            },
            Navigation = new([arr, tab], tab, [new(tab, StartTick: 355, FirstLane: 48)])
        };
    }

    [Fact]
    public async Task Schema5CanonicalBytesPreserveAllOwnersAndOnlyApprovedFields()
    {
        using var project = CreateProject();
        var state = TrackState(project);
        var settings = state.WorkspaceState!;
        var reversed = state with
        {
            WorkspaceState = settings with
            {
                TrackSidebars = [.. settings.TrackSidebars.Reverse()],
                SegmentStrips = [.. settings.SegmentStrips.Reverse()]
            }
        };
        var bytes = ProjectPresentationCodecV3.Serialize(state, project);
        Assert.Equal(bytes, ProjectPresentationCodecV3.Serialize(reversed, project));
        var parsed = ProjectPresentationCodecV3.ParseWithRecovery(bytes, project, 5);
        Assert.Empty(parsed.RecoveredSections);
        Assert.Equal(settings.TrackSidebars, parsed.State.WorkspaceState!.TrackSidebars);
        Assert.Equal(settings.SegmentStrips, parsed.State.WorkspaceState.SegmentStrips);
        Assert.Equal(bytes, ProjectPresentationCodecV3.Serialize(parsed.State, project));
        Assert.Equal((byte)'\n', bytes[^1]);
        Assert.DoesNotContain((byte)'\r', bytes);
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        Assert.Equal(5, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(["trackId", "visible", "width"],
            root.GetProperty("trackSidebars")[0].EnumerateObject().Select(x => x.Name));
        Assert.Equal(["segmentId", "expanded", "height", "startTick", "tickSpan", "editCursorTick"],
            root.GetProperty("segmentStrips")[0].EnumerateObject().Select(x => x.Name));
        Assert.False(root.GetProperty("workspaceState").TryGetProperty("segmentStrips", out _));
        using var dir = new TestDirectory();
        string first = Path.Combine(dir.Path, "first.midora"), second = Path.Combine(dir.Path, "second.midora");
        var packages = new MidoraProjectPackageV1("1.0.0-dev-test", new SameSaveTime());
        await packages.SaveCopyAsync(project, reversed, first);
        await packages.SaveCopyAsync(project, state, second);
        Assert.Equal(await File.ReadAllBytesAsync(first), await File.ReadAllBytesAsync(second));
        using var archive = ZipFile.OpenRead(second);
        var manifest = ManifestCodecV4.Parse(ReadEntry(archive, "manifest.json"));
        var entry = manifest.Files.Single(x => x.Path == MidoraPackagePathsV1.ProjectPresentation);
        Assert.Equal(4, manifest.FileFormatVersion);
        Assert.Equal(5, entry.SchemaVersion);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), entry.Sha256);
        Assert.Equal(bytes, ReadEntry(archive, entry.Path));
    }

    [Theory]
    [InlineData("trackSidebars", "missing")]
    [InlineData("trackSidebars", "unknown")]
    [InlineData("trackSidebars", "null")]
    [InlineData("trackSidebars", "missingField")]
    [InlineData("trackSidebars", "badFlag")]
    [InlineData("trackSidebars", "duplicateField")]
    [InlineData("trackSidebars", "duplicateOwner")]
    [InlineData("trackSidebars", "missingOwner")]
    [InlineData("trackSidebars", "wrongOwnerKind")]
    [InlineData("trackSidebars", "widthLow")]
    [InlineData("trackSidebars", "widthHigh")]
    [InlineData("trackSidebars", "notFinite")]
    [InlineData("trackSidebars", "oversized")]
    [InlineData("segmentStrips", "missing")]
    [InlineData("segmentStrips", "unknown")]
    [InlineData("segmentStrips", "null")]
    [InlineData("segmentStrips", "missingField")]
    [InlineData("segmentStrips", "badFlag")]
    [InlineData("segmentStrips", "duplicateField")]
    [InlineData("segmentStrips", "duplicateOwner")]
    [InlineData("segmentStrips", "missingOwner")]
    [InlineData("segmentStrips", "wrongOwnerKind")]
    [InlineData("segmentStrips", "heightLow")]
    [InlineData("segmentStrips", "heightHigh")]
    [InlineData("segmentStrips", "overflow")]
    [InlineData("segmentStrips", "negative")]
    [InlineData("segmentStrips", "fractional")]
    [InlineData("segmentStrips", "cursor")]
    [InlineData("segmentStrips", "spanLow")]
    [InlineData("segmentStrips", "spanHigh")]
    [InlineData("segmentStrips", "oversized")]
    public void Schema5InvalidFieldIsIsolatedToOneEntirePartition(string section, string damage)
    {
        using var project = CreateProject();
        var state = TrackState(project);
        var node = JsonNode.Parse(ProjectPresentationCodecV3.Serialize(state, project))!.AsObject();
        bool tracks = section == "trackSidebars";
        string id = tracks ? "trackId" : "segmentId";
        string flag = tracks ? "visible" : "expanded";
        JsonArray rows = node[section]!.AsArray();
        JsonObject row = rows[1]!.AsObject();
        switch (damage)
        {
            case "missing": node.Remove(section); break;
            case "unknown": row["snapshot"] = "never"; break;
            case "null": rows[1] = null; break;
            case "missingField": row.Remove(flag); break;
            case "badFlag": row[flag] = 1; break;
            case "duplicateOwner": row[id] = rows[0]![id]!.DeepClone(); break;
            case "missingOwner": row[id] = long.MaxValue; break;
            case "wrongOwnerKind": row[id] = tracks ? project.Tracks[0].Segments[0].Id.Value : project.Tracks[0].Id.Value; break;
            case "widthLow": row["width"] = 163.999; break;
            case "widthHigh": row["width"] = 600.001; break;
            case "heightLow": row["height"] = 63.999; break;
            case "heightHigh": row["height"] = 240.001; break;
            case "overflow": row["startTick"] = long.MaxValue - 15; break;
            case "negative": row["startTick"] = -1; break;
            case "fractional": row["tickSpan"] = 16.5; break;
            case "cursor": row["editCursorTick"] = -1; break;
            case "spanLow": row["tickSpan"] = 15; break;
            case "spanHigh": row["startTick"] = 0; row["tickSpan"] = (1L << 50) + 1; break;
            case "oversized": case "duplicateField": case "notFinite": break;
            default: throw new InvalidOperationException();
        }
        string json = node.ToJsonString();
        if (damage == "oversized") json = json.Replace(rows.ToJsonString(), "[0" + string.Concat(Enumerable.Repeat(",0", 131_072)) + "]");
        if (damage == "duplicateField") json = json.Replace($"\"{flag}\":false", $"\"{flag}\":true,\"{flag}\":false");
        if (damage == "notFinite") json = json.Replace("\"width\":600", "\"width\":1e999");
        var result = ProjectPresentationCodecV3.ParseWithRecovery(Encoding.UTF8.GetBytes(json), project, 5);
        Assert.Equal(section, Assert.Single(result.RecoveredSections));
        var workspace = result.State.WorkspaceState!;
        Assert.Equal(tracks ? 0 : 2, workspace.TrackSidebars.Count);
        Assert.Equal(tracks ? 2 : 0, workspace.SegmentStrips.Count);
        Assert.Equal(state.WorkspaceState!.Profiles, workspace.Profiles);
        Assert.Equal(state.WorkspaceState.Views, workspace.Views);
        AssertState(state, result.State, OnionSourceMode.Next);
        Assert.Equal(state.Navigation!.Tabs, result.State.Navigation!.Tabs);
        Assert.Single(workspace.Monitoring.MutedTrackIds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Schema5DamageRecoveryAndSaveCopyDoNotChangeOriginal(bool rootFailure)
    {
        using var project = CreateProject();
        var state = TrackState(project);
        using var dir = new TestDirectory();
        string source = Path.Combine(dir.Path, "broken.midora");
        string copy = Path.Combine(dir.Path, "copy.midora");
        var packages = new MidoraProjectPackageV1("1.0.0-dev-test");
        await packages.SaveCopyAsync(project, state, source);
        var json = Encoding.UTF8.GetString(ProjectPresentationCodecV3.Serialize(state, project));
        if (rootFailure)
            json = json.Replace("\"trackSidebars\": [", "\"trackSidebars\": [], \"trackSidebars\": [");
        else
            json = json.Replace("\"height\": 240", "\"height\": 248");
        RewritePresentation(source, Encoding.UTF8.GetBytes(json), 5);
        byte[] original = await File.ReadAllBytesAsync(source);
        using (var opened = await packages.OpenAsync(source))
        {
            Assert.False(opened.IsModified || opened.RequiresFormatUpgrade);
            Assert.True(opened.IsPresentationModified);
            var warning = Assert.Single(opened.Diagnostics);
            Assert.Equal(rootFailure ? "MIDORA-PERSIST-PRESENTATION-RECOVERED"
                : "MIDORA-PERSIST-PRESENTATION-SECTION-RECOVERED", warning.Code);
            if (!rootFailure) Assert.Equal("segmentStrips", Assert.Single(warning.RecoveredPresentationSections));
            Assert.Single(opened.Project.PureMidiTracks);
            Assert.Empty(opened.Presentation.WorkspaceState!.SegmentStrips);
            Assert.Equal(rootFailure ? 0 : 2, opened.Presentation.WorkspaceState.TrackSidebars.Count);
            Assert.Equal(rootFailure ? 1 : 2, opened.Presentation.Navigation!.Tabs.Count);
            Assert.Single(opened.Project.Tracks[0].Segments);
            await packages.SaveCopyAsync(opened.Project, opened.Presentation, copy);
        }
        Assert.Equal(original, await File.ReadAllBytesAsync(source));
        using var saved = await packages.OpenAsync(copy);
        Assert.Empty(saved.Diagnostics);
        Assert.Empty(saved.Presentation.WorkspaceState!.SegmentStrips);
        Assert.Equal(rootFailure ? 0 : 2, saved.Presentation.WorkspaceState.TrackSidebars.Count);
    }

    [Fact]
    public void Schema5BudgetsAccountForSharedOwnersAndNeverRoundDownOrTruncate()
    {
        using var project = CreateProject();
        var state = TrackState(project);
        var workspace = state.WorkspaceState!;
        Assert.Equal(64 * 1024 * 1024, ProjectPresentationCodecV4.MaximumSerializedBytes);
        Assert.Equal(64L * 1024 * 1024, ProjectPresentationWorkspaceLimits.MaximumChargedBytes);
        Assert.Equal(131_072, ProjectPresentationWorkspaceLimits.MaximumEntries);
        // One existing and one new owner per section. Strips add charges but not owners.
        const int cost = (768 + 192 + 64) * 2;
        var omitted = new List<string>();
        Assert.Same(workspace, ProjectPresentationCodecV4.FitWorkspace(workspace, omitted, cost, 4));
        Assert.Empty(omitted);
        foreach (var (budget, count) in new[] { (cost - 1, 4), (cost, 3) })
        {
            omitted.Clear();
            var admitted = ProjectPresentationCodecV4.FitWorkspace(workspace, omitted, budget, count);
            Assert.Equal("segmentStrips", Assert.Single(omitted));
            Assert.Empty(admitted.SegmentStrips);
            Assert.Equal(2, admitted.TrackSidebars.Count);
            Assert.Single(admitted.Views);
        }
        omitted.Clear();
        var recovered = ProjectPresentationCodecV4.FitWorkspace(workspace, omitted, 768 + 192 + 192 + 128);
        Assert.Equal("trackSidebars", Assert.Single(omitted));
        Assert.Empty(recovered.TrackSidebars);
        Assert.Equal(2, recovered.SegmentStrips.Count);

        var full = ProjectPresentationCodecV3.Serialize(state, project);
        var exact = ProjectPresentationCodecV4.PrepareForSave(state, project, byteBudget: full.Length);
        Assert.Equal(full, exact.Bytes);
        Assert.Empty(exact.OmittedSections);
        var limited = ProjectPresentationCodecV4.PrepareForSave(state, project, byteBudget: full.Length - 1);
        Assert.Equal("segmentStrips", Assert.Single(limited.OmittedSections));
        Assert.Empty(limited.State.WorkspaceState!.SegmentStrips);
        Assert.Equal(2, limited.State.WorkspaceState.TrackSidebars.Count);
        Assert.Equal(ProjectPresentationCodecV3.Serialize(limited.State, project), limited.Bytes);
        Assert.True(limited.Bytes.Length < full.Length);
        var reduced = ProjectPresentationCodecV4.PrepareForSave(state, project, byteBudget: limited.Bytes.Length - 1);
        Assert.Equal(["trackSidebars", "segmentStrips"], reduced.OmittedSections);
        Assert.Empty(reduced.State.WorkspaceState!.TrackSidebars);
        Assert.Empty(reduced.State.WorkspaceState.SegmentStrips);
        Assert.Equal(state.Navigation!.Tabs, reduced.State.Navigation!.Tabs);
        Assert.Throws<OperationCanceledException>(() => ProjectPresentationCodecV4.PrepareForSave(
            state, project, new CancellationToken(true)));
    }

    [Fact]
    public async Task InvalidPreferenceSectionsAreNamedOnSaveAndIndependentFromOtherViews()
    {
        using var project = CreateProject();
        var state = TrackState(project);
        using var dir = new TestDirectory();
        string path = Path.Combine(dir.Path, "omissions.midora");
        var packages = new MidoraProjectPackageV1("1.0.0-dev-test");
        var workspace = state.WorkspaceState!;
        var damaged = state with
        {
            WorkspaceState = workspace with
            {
                TrackSidebars = [.. workspace.TrackSidebars, workspace.TrackSidebars[0]],
                SegmentStrips = [workspace.SegmentStrips[0] with { Height = double.NaN }]
            }
        };
        Assert.Throws<InvalidDataException>(() => ProjectPresentationCodecV3.Serialize(damaged, project));
        var saved = await packages.SaveCopyAsync(project, damaged, path);
        Assert.Equal(["trackSidebars", "segmentStrips"], saved.OmittedPresentationSections);
        var warning = Assert.Single(saved.Diagnostics, x => x.Code == "MIDORA-PERSIST-PRESENTATION-SECTION-OMITTED");
        Assert.Contains("trackSidebars", warning.Message);
        Assert.Contains("segmentStrips", warning.Message);
        using var opened = await packages.OpenAsync(path);
        Assert.Empty(opened.Diagnostics);
        Assert.Empty(opened.Presentation.WorkspaceState!.TrackSidebars);
        Assert.Empty(opened.Presentation.WorkspaceState.SegmentStrips);
        Assert.Equal(workspace.Profiles, opened.Presentation.WorkspaceState.Profiles);
        Assert.Equal(workspace.Views, opened.Presentation.WorkspaceState.Views);
        Assert.Equal(state.Navigation!.Tabs, opened.Presentation.Navigation!.Tabs);
    }

    [Fact]
    public void MissingRequiredArrangementCannotGrowTheSerializedTabDirectoryBeyondItsLimit()
    {
        using var project = CreateProject();
        var state = TrackState(project);
        var track = project.Tracks[0];
        var tabs = Enumerable.Range(0, ProjectPresentationCodecV4.MaximumNavigationTabs).Select(i =>
        {
            var segment = new Segment(project) { ProjectStartTick = 1920L + i * 384L, LengthTicks = 384 };
            track.Segments.Add(segment);
            return new ProjectPresentationNavigationKeyV4(ProjectPresentationNavigationKindV4.SegmentEditor, segment.Id);
        }).ToArray();
        var exact = ProjectPresentationCodecV4.PrepareForSave(state with { Navigation = new(tabs[..^1], tabs[0], []) }, project);
        Assert.Empty(exact.OmittedSections);
        Assert.Equal(tabs.Length, exact.State.Navigation!.Tabs.Count);
        Assert.Equal(ProjectPresentationNavigationKindV4.Arrangement, exact.State.Navigation.Tabs[0].Kind);
        var over = ProjectPresentationCodecV4.PrepareForSave(state with { Navigation = new(tabs, tabs[0], []) }, project);
        Assert.Equal("workspaceNavigation", Assert.Single(over.OmittedSections));
        var parsed = ProjectPresentationCodecV3.ParseWithRecovery(over.Bytes, project, 5);
        Assert.Empty(parsed.RecoveredSections);
        Assert.Single(parsed.State.Navigation!.Tabs);
        Assert.Equal(state.WorkspaceState!.SegmentStrips, parsed.State.WorkspaceState!.SegmentStrips);
    }

    [Theory]
    [InlineData("profiles")]
    [InlineData("views")]
    [InlineData("lanes")]
    [InlineData("monitoring")]
    public void OversizedBaseArrayDoesNotDiscardTheNewTrackSections(string section)
    {
        using var project = CreateProject();
        var state = TrackState(project);
        var root = JsonNode.Parse(ProjectPresentationCodecV3.Serialize(state, project))!;
        var workspace = root["workspaceState"]!;
        if (section == "monitoring")
            workspace[section]!["mutedTrackIds"] = "oversized-array";
        else if (section == "lanes")
        {
            // Each field would fit on its own; the two counts share one owner cap.
            workspace[section] = JsonNode.Parse(
                """[{"targets":"oversized-array","explicitMidiTargets":[null]}]""");
        }
        else workspace[section] = "oversized-array";
        int size = section == "lanes" ? 65_536 : 131_073;
        string json = root.ToJsonString().Replace("\"oversized-array\"", "[" + string.Join(',', Enumerable.Repeat("null", size)) + "]");
        var parsed = ProjectPresentationCodecV3.ParseWithRecovery(Encoding.UTF8.GetBytes(json), project, 5);
        Assert.Equal("workspaceState." + section, Assert.Single(parsed.RecoveredSections));
        Assert.Equal(state.WorkspaceState!.TrackSidebars, parsed.State.WorkspaceState!.TrackSidebars);
        Assert.Equal(state.WorkspaceState.SegmentStrips, parsed.State.WorkspaceState.SegmentStrips);
        Assert.Equal(state.Navigation!.ActiveTab, parsed.State.Navigation!.ActiveTab);
    }
}
