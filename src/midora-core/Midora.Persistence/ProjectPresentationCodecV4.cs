using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Midora.Domain;

namespace Midora.Persistence;

/// <summary>
/// Presentation schemas 3–5. The reader is deliberately section-oriented: a bad
/// workspace section is isolated from valid Onion/All-Tracks data and from the
/// Project source package.
/// </summary>
internal static partial class ProjectPresentationCodecV4
{
    internal const int SchemaVersion = PersistenceContractV4.ProjectPresentationSchemaVersion;
    private const int FirstNavigationSchema = 4;
    private const int FirstTrackSchema = 5;
    private const int MaximumSectionEntries = ProjectPresentationWorkspaceLimits.MaximumEntries;
    private const int MaximumLaneTargets = ProjectPresentationWorkspaceLimits.MaximumLaneTargets;
    private const int MaximumLabelLength = 64;
    internal const int MaximumNavigationTabs = 4_096;
    internal const int MaximumNavigationViews = 4_096;
    internal const int MaximumNavigationTextLength = 256;
    // This is a presentation-file budget, not a Project/package budget.  Save
    // admits complete sections only; it never truncates an array or a string.
    internal const int MaximumSerializedBytes = 64 * 1024 * 1024;

    private static bool IsRecoverablePresentationValidationFailure(Exception exception) =>
        exception is InvalidDataException or ArgumentException or OverflowException;

    internal static byte[] Serialize(ProjectPresentationStateV3 state, MidoraProject project)
    {
        ProjectPresentationStateV3 canonical = ProjectPresentationCodecV3.ValidateAndCanonicalize(
            state,
            project);
        return TrySerialize(canonical, MaximumSerializedBytes, default)
            ?? throw new InvalidDataException("The project presentation exceeds its byte budget.");
    }

    internal static ProjectPresentationSerializationResultV4 PrepareForSave(
        ProjectPresentationStateV3 state,
        MidoraProject project,
        CancellationToken cancellation = default,
        int byteBudget = MaximumSerializedBytes)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(project);
        if (byteBudget is <= 0 or > MaximumSerializedBytes) throw new ArgumentOutOfRangeException(nameof(byteBudget));
        cancellation.ThrowIfCancellationRequested();

        List<string> omitted = [];
        ProjectPresentationStateV3 baseState;
        try
        {
            // Validate the music-adjacent presentation section independently.
            baseState = ProjectPresentationCodecV3.ValidateAndCanonicalize(
                state with
                {
                    WorkspaceState = ProjectPresentationWorkspaceStateV4.Empty,
                    Navigation = ProjectPresentationNavigationStateV4.Empty
                },
                project);
        }
        catch (Exception exception) when (IsRecoverablePresentationValidationFailure(exception))
        {
            omitted.Add("onionAndAllTracks");
            baseState = ProjectPresentationCodecV3.ValidateAndCanonicalize(
                new(ProjectPresentationAllTracksModeV3.Raw, [], [], ProjectPresentationWorkspaceStateV4.Empty,
                    ProjectPresentationNavigationStateV4.Empty),
                project);
        }

        var context = new WorkspaceValidationContext(project);
        var workspace = PrepareWorkspace(state.WorkspaceState, context, omitted);
        var navigation = PrepareNavigationForSave(state.Navigation, context, omitted);
        ProjectPresentationStateV3 prepared = baseState with
        {
            WorkspaceState = workspace,
            Navigation = navigation
        };
        return SerializeWithBudget(prepared, omitted, byteBudget, cancellation);
    }

    private static ProjectPresentationWorkspaceStateV4 PrepareWorkspace(
        ProjectPresentationWorkspaceStateV4? value,
        WorkspaceValidationContext context,
        ICollection<string>? omitted)
    {
        value ??= ProjectPresentationWorkspaceStateV4.Empty;
        var profiles = RecoverSection("workspaceState.profiles", () => ValidateWorkspaceProfiles(value.Profiles, context), omitted);
        var views = RecoverSection("workspaceState.views", () => ValidateWorkspaceViews(value.Views, context), omitted);
        var lanes = RecoverSection("workspaceState.lanes", () => ValidateWorkspaceLanes(value.Lanes, context), omitted);
        ProjectPresentationMonitoringV4 monitoring;
        try
        {
            monitoring = ValidateMonitoring(value.Monitoring, context);
        }
        catch (Exception exception) when (omitted is not null && IsRecoverablePresentationValidationFailure(exception))
        {
            omitted.Add("workspaceState.monitoring");
            monitoring = ProjectPresentationMonitoringV4.Empty;
        }
        return FitWorkspace(new(profiles, views, lanes, monitoring)
        {
            TrackSidebars = RecoverSection(Sidebars, () => ValidateSidebars(value.TrackSidebars, context), omitted),
            SegmentStrips = RecoverSection(Strips, () => ValidateStrips(value.SegmentStrips, context), omitted)
        }, omitted);
    }

    private static ProjectPresentationNavigationStateV4 PrepareNavigationForSave(
        ProjectPresentationNavigationStateV4? value,
        WorkspaceValidationContext context,
        ICollection<string> omitted)
    {
        try
        {
            return ValidateNavigation(value, context);
        }
        catch (Exception exception) when (IsRecoverablePresentationValidationFailure(exception))
        {
            omitted.Add("workspaceNavigation");
            return ProjectPresentationNavigationStateV4.Empty;
        }
    }

    private static ProjectPresentationEditorProfileV4[] ValidateWorkspaceProfiles(
        IReadOnlyList<ProjectPresentationEditorProfileV4>? values,
        WorkspaceValidationContext context)
    {
        if (values is null || values.Count > MaximumSectionEntries)
            throw new InvalidDataException("Workspace profile section exceeds its entry budget.");
        HashSet<ProjectPresentationWorkspaceOwnerV4> owners = [];
        return values.Select(item => ValidateProfile(
                item, context, owners))
            .OrderBy(item => item.Owner.Kind)
            .ThenBy(item => item.Owner.InstrumentId)
            .ThenBy(item => item.Owner.Id)
            .ToArray();
    }

    private static ProjectPresentationEditorLocalViewV4[] ValidateWorkspaceViews(
        IReadOnlyList<ProjectPresentationEditorLocalViewV4>? values,
        WorkspaceValidationContext context)
    {
        if (values is null || values.Count > MaximumSectionEntries)
            throw new InvalidDataException("Workspace view section exceeds its entry budget.");
        HashSet<ProjectPresentationWorkspaceOwnerV4> owners = [];
        return values.Select(item => ValidateView(
                item, context, owners))
            .OrderBy(item => item.Owner.Kind)
            .ThenBy(item => item.Owner.InstrumentId)
            .ThenBy(item => item.Owner.Id)
            .ToArray();
    }

    private static ProjectPresentationLaneMemoryV4[] ValidateWorkspaceLanes(
        IReadOnlyList<ProjectPresentationLaneMemoryV4>? values,
        WorkspaceValidationContext context)
    {
        if (values is null || values.Count > MaximumSectionEntries)
            throw new InvalidDataException("Workspace lane section exceeds its entry budget.");
        HashSet<ProjectPresentationWorkspaceOwnerV4> owners = [];
        return values.Select(item => ValidateLanes(
                item, context, owners))
            .OrderBy(item => item.Owner.Kind)
            .ThenBy(item => item.Owner.InstrumentId)
            .ThenBy(item => item.Owner.Id)
            .ToArray();
    }

    // Shared throughout one validation pass. No content collections or
    // long-lived references; a default view need not index any Segments.
    private sealed class WorkspaceValidationContext(MidoraProject project)
    {
        private HashSet<MidoraId>? _tracks, _segments, _groups;
        private Dictionary<MidoraId, EventInstrument>? _instruments;
        internal IReadOnlySet<MidoraId> TrackIds => _tracks ??=
            project.ArrangementTracks.Select(entry => entry.TrackId).ToHashSet();
        internal IReadOnlySet<MidoraId> GroupIds => _groups ??=
            project.EventInstrumentUsages.Select(item => item.Id)
                .Concat(project.MidiChannelRoots.Select(item => item.Id)).ToHashSet();
        internal IReadOnlySet<MidoraId> SegmentIds => _segments ??=
            project.Tracks.SelectMany(track => track.Segments.Select(segment => segment.Id))
                .Concat(project.PureMidiTracks.SelectMany(track => track.Segments.Select(segment => segment.Id)))
                .ToHashSet();
        internal IReadOnlyDictionary<MidoraId, EventInstrument> Instruments => _instruments ??=
            project.EventInstruments.ToDictionary(value => value.Id);
    }

    private static ProjectPresentationSerializationResultV4 SerializeWithBudget(
        ProjectPresentationStateV3 prepared, List<string> omitted, int byteBudget, CancellationToken cancellation)
    {
        // Normal path: one encode. Only retry individual, complete sections
        // when the actual UTF-8 stream (including its final LF) does not fit.
        if (TrySerialize(prepared, byteBudget, cancellation) is { } full)
            return new(prepared, full, omitted.ToArray());

        var accepted = ProjectPresentationStateV3.Empty;
        byte[] current = TrySerialize(accepted, byteBudget, cancellation)
            ?? throw new InvalidDataException("The minimal project presentation exceeds its byte budget.");
        void Admit(string section, ProjectPresentationStateV3 candidate)
        {
            if (TrySerialize(candidate, byteBudget, cancellation) is { } bytes)
            {
                accepted = candidate;
                current = bytes;
            }
            else omitted.Add(section);
        }

        Admit("onionAndAllTracks", prepared with
        {
            WorkspaceState = ProjectPresentationWorkspaceStateV4.Empty,
            Navigation = ProjectPresentationNavigationStateV4.Empty
        });
        var source = prepared.WorkspaceState!;
        void AdmitWorkspace(string name, ProjectPresentationWorkspaceStateV4 candidate) =>
            Admit(name, accepted with { WorkspaceState = candidate });
        AdmitWorkspace("workspaceState.profiles", accepted.WorkspaceState! with { Profiles = source.Profiles });
        AdmitWorkspace("workspaceState.views", accepted.WorkspaceState! with { Views = source.Views });
        AdmitWorkspace("workspaceState.lanes", accepted.WorkspaceState! with { Lanes = source.Lanes });
        AdmitWorkspace("workspaceState.monitoring", accepted.WorkspaceState! with { Monitoring = source.Monitoring });
        Admit("workspaceNavigation", accepted with { Navigation = prepared.Navigation });
        AdmitWorkspace(Sidebars, accepted.WorkspaceState! with { TrackSidebars = source.TrackSidebars });
        AdmitWorkspace(Strips, accepted.WorkspaceState! with { SegmentStrips = source.SegmentStrips });
        return new(accepted, current, omitted.ToArray());
    }

    private sealed class BudgetExceededException : Exception;

    private sealed class BoundedJsonStream(int limit, CancellationToken cancellation) : MemoryStream
    {
        private void Check(int size)
        {
            cancellation.ThrowIfCancellationRequested();
            if (size > limit - Position) throw new BudgetExceededException();
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Check(buffer.Length);
            base.Write(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(count);
            base.Write(buffer, offset, count);
        }

        public override void WriteByte(byte value)
        {
            Check(1);
            base.WriteByte(value);
        }
    }

    private static byte[]? TrySerialize(ProjectPresentationStateV3 state, int limit, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        try
        {
            using var output = new BoundedJsonStream(limit, cancellation);
            JsonSerializer.Serialize(output, ToDto(state), ProjectPresentationJsonContextV4.Default.ProjectPresentationJsonV5);
            output.WriteByte((byte)'\n');
            return output.ToArray();
        }
        catch (BudgetExceededException) { return null; }
    }

    private static ProjectPresentationJsonV5 ToDto(ProjectPresentationStateV3 state)
    {
        ProjectPresentationWorkspaceStateV4 workspace = state.WorkspaceState
            ?? ProjectPresentationWorkspaceStateV4.Empty;
        ProjectPresentationNavigationStateV4 navigation = state.Navigation
            ?? ProjectPresentationNavigationStateV4.Empty;
        return new ProjectPresentationJsonV5
        {
            SchemaVersion = SchemaVersion,
            AllTracksMode = state.AllTracksMode switch
            {
                ProjectPresentationAllTracksModeV3.Raw => "raw",
                ProjectPresentationAllTracksModeV3.Compiled => "compiled",
                _ => throw new InvalidDataException("Unknown all-tracks presentation mode.")
            },
            TrackOnionPresets = state.TrackOnionPresets.Select(value => new TrackOnionPresetJsonV2
            {
                TargetTrackId = new(value.TargetTrackId.Value),
                Enabled = value.Enabled,
                Opacity = value.Opacity,
                SourceMode = ProjectPresentationCodecV2.FormatMode(value.SourceMode),
                SourceTrackIds = value.SourceTrackIds.Select(id => new StableIdJsonV1(id.Value)).ToArray()
            }).ToArray(),
            SubVoiceOnionPresets = state.SubVoiceOnionPresets.Select(value => new SubVoiceOnionPresetJsonV2
            {
                EventInstrumentId = new(value.EventInstrumentId.Value),
                TargetSubVoiceId = new(value.TargetSubVoiceId.Value),
                Enabled = value.Enabled,
                Opacity = value.Opacity,
                SourceMode = ProjectPresentationCodecV2.FormatMode(value.SourceMode),
                SourceSubVoiceIds = value.SourceSubVoiceIds.Select(id => new StableIdJsonV1(id.Value)).ToArray()
            }).ToArray(),
            WorkspaceState = ToDto(workspace),
            WorkspaceNavigation = ToDto(navigation),
            TrackSidebars = workspace.TrackSidebars.Select(TrackSidebarJsonV5.From).ToArray(),
            SegmentStrips = workspace.SegmentStrips.Select(SegmentStripJsonV5.From).ToArray()
        };
    }

    internal static ProjectPresentationParseResultV4 Read(
        JsonElement root,
        MidoraProject project,
        int schemaVersion)
    {
        EnsureKnownRootProperties(root, schemaVersion);
        var context = new WorkspaceValidationContext(project);

        List<string> recovered = [];
        ProjectPresentationAllTracksModeV3 mode = ProjectPresentationAllTracksModeV3.Raw;
        if (!TryReadMode(root, out mode)) recovered.Add("onionAndAllTracks");

        TrackOnionPresetV3[] tracks = [];
        SubVoiceOnionPresetV3[] voices = [];
        if (!TryReadOnionPresets(root, project, out tracks, out voices))
        {
            recovered.Add("onionAndAllTracks");
            // All-Tracks mode and the two Onion preset arrays are one logical
            // section. Do not retain a mode that points at a discarded preset
            // section after recovery.
            mode = ProjectPresentationAllTracksModeV3.Raw;
        }

        ProjectPresentationWorkspaceStateV4 workspace = ProjectPresentationWorkspaceStateV4.Empty;
        if (!root.TryGetProperty("workspaceState", out JsonElement workspaceElement)
            || workspaceElement.ValueKind != JsonValueKind.Object)
        {
            recovered.Add("workspaceState");
        }
        else
        {
            try
            {
                StrictJsonV1.ValidateNoDuplicateProperties(workspaceElement, "$.workspaceState");
                workspace = ReadWorkspace(workspaceElement, recovered);
            }
            catch (InvalidDataException)
            {
                recovered.Add("workspaceState");
                workspace = ProjectPresentationWorkspaceStateV4.Empty;
            }
        }

        ProjectPresentationNavigationStateV4 navigation = ProjectPresentationNavigationStateV4.Empty;
        if (schemaVersion >= FirstNavigationSchema)
        {
            if (!root.TryGetProperty("workspaceNavigation", out JsonElement navigationElement)
                || navigationElement.ValueKind != JsonValueKind.Object)
            {
                recovered.Add("workspaceNavigation");
            }
            else
            {
                try
                {
                    navigation = ReadNavigation(navigationElement, context, recovered);
                }
                catch (Exception exception) when (exception is JsonException || IsRecoverablePresentationValidationFailure(exception))
                {
                    recovered.Add("workspaceNavigation");
                    navigation = ProjectPresentationNavigationStateV4.Empty;
                }
            }
        }
        // Validate the music-adjacent presentation section independently from
        // workspace state. A malformed owner in a remembered view must not
        // discard valid Onion/All-Tracks state (or the Project itself).
        ProjectPresentationStateV3 canonicalBase;
        try
        {
            canonicalBase = ProjectPresentationCodecV3.ValidateAndCanonicalize(
                new(mode, tracks, voices, ProjectPresentationWorkspaceStateV4.Empty,
                    ProjectPresentationNavigationStateV4.Empty),
                project);
        }
        catch (Exception exception) when (IsRecoverablePresentationValidationFailure(exception))
        {
            recovered.Add("onionAndAllTracks");
            canonicalBase = ProjectPresentationCodecV3.ValidateAndCanonicalize(
                new(ProjectPresentationAllTracksModeV3.Raw, [], [], ProjectPresentationWorkspaceStateV4.Empty,
                    ProjectPresentationNavigationStateV4.Empty),
                project);
        }

        ProjectPresentationWorkspaceStateV4 canonicalWorkspace;
        if (schemaVersion >= FirstTrackSchema)
        {
            workspace = ReadTrackSections(root, workspace, recovered);
            canonicalWorkspace = PrepareWorkspace(workspace, context, recovered);
        }
        else
        {
            // Preserve schemas 3/4's existing recovery boundary.
            try { canonicalWorkspace = PrepareWorkspace(workspace, context, null); }
            catch (Exception error) when (IsRecoverablePresentationValidationFailure(error))
            {
                recovered.Add("workspaceState");
                canonicalWorkspace = ProjectPresentationWorkspaceStateV4.Empty;
            }
        }

        ProjectPresentationNavigationStateV4 canonicalNavigation;
        try
        {
            canonicalNavigation = ValidateNavigation(navigation, context);
        }
        catch (Exception exception) when (IsRecoverablePresentationValidationFailure(exception))
        {
            recovered.Add("workspaceNavigation");
            canonicalNavigation = ProjectPresentationNavigationStateV4.Empty;
        }

        ProjectPresentationStateV3 state = canonicalBase with
        {
            WorkspaceState = canonicalWorkspace,
            Navigation = canonicalNavigation
        };
        return new(state, recovered.Count != 0, recovered.Distinct(StringComparer.Ordinal).ToArray());
    }

    internal static ProjectPresentationWorkspaceStateV4 ValidateWorkspace(
        ProjectPresentationWorkspaceStateV4? value,
        MidoraProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return PrepareWorkspace(value, new WorkspaceValidationContext(project), null);
    }

    private static WorkspaceStateJsonV4 ToDto(ProjectPresentationWorkspaceStateV4 value) => new()
    {
        Profiles = value.Profiles.Select(ToDto).ToArray(),
        Views = value.Views.Select(ToDto).ToArray(),
        Lanes = value.Lanes.Select(ToDto).ToArray(),
        Monitoring = new MonitoringJsonV4
        {
            MutedTrackIds = value.Monitoring.MutedTrackIds.Select(id => new StableIdJsonV1(id.Value)).ToArray(),
            SoloTrackIds = value.Monitoring.SoloTrackIds.Select(id => new StableIdJsonV1(id.Value)).ToArray(),
            MutedGroupIds = value.Monitoring.MutedGroupIds.Select(id => new StableIdJsonV1(id.Value)).ToArray(),
            SoloGroupIds = value.Monitoring.SoloGroupIds.Select(id => new StableIdJsonV1(id.Value)).ToArray()
        }
    };

    private static WorkspaceNavigationJsonV4 ToDto(ProjectPresentationNavigationStateV4 value) => new()
    {
        Tabs = value.Tabs.Select(ToDto).ToArray(),
        ActiveTab = ToDto(value.ActiveTab),
        Views = value.Views.Select(ToDto).ToArray()
    };

    private static NavigationKeyJsonV4 ToDto(ProjectPresentationNavigationKeyV4 value) => new()
    {
        Kind = value.Kind switch
        {
            ProjectPresentationNavigationKindV4.Arrangement => "arrangement",
            ProjectPresentationNavigationKindV4.EventInstrumentLibrary => "eventInstrumentLibrary",
            ProjectPresentationNavigationKindV4.ProjectSettings => "projectSettings",
            ProjectPresentationNavigationKindV4.Diagnostics => "diagnostics",
            ProjectPresentationNavigationKindV4.ConductorTrack => "conductorTrack",
            ProjectPresentationNavigationKindV4.SegmentEditor => "segmentEditor",
            ProjectPresentationNavigationKindV4.EventInstrumentEditor => "eventInstrumentEditor",
            ProjectPresentationNavigationKindV4.AllTracks => "allTracks",
            _ => throw new InvalidDataException("Unknown workspace navigation kind.")
        },
        ObjectId = value.ObjectId is { } id ? new StableIdJsonV1(id.Value) : null
    };

    private static WorkspaceNavigationViewJsonV4 ToDto(ProjectPresentationNavigationViewV4 value) => new()
    {
        Key = ToDto(value.Key),
        Page = value.Page,
        SecondaryId = value.SecondaryId is { } secondary ? new StableIdJsonV1(secondary.Value) : null,
        SearchText = value.SearchText,
        PrimaryFilter = value.PrimaryFilter,
        SecondaryFilter = value.SecondaryFilter,
        TertiaryFilter = value.TertiaryFilter,
        SortMode = value.SortMode,
        StartTick = value.StartTick,
        TickSpan = value.TickSpan,
        FirstLane = value.FirstLane,
        FirstRow = value.FirstRow,
        LaneHeight = value.LaneHeight,
        FollowPlayback = value.FollowPlayback,
        LowerEditorVisible = value.LowerEditorVisible,
        LowerEditorHeight = value.LowerEditorHeight
    };

    private static ProfileJsonV4 ToDto(ProjectPresentationEditorProfileV4 value) => new()
    {
        Owner = ToDto(value.Owner),
        Piano = ToDto(value.Piano),
        Event = ToDto(value.Event),
        TickSpan = value.TickSpan,
        KeyHeight = value.KeyHeight,
        Tool = value.Tool,
        Shape = value.Shape,
        LanesVisible = value.LanesVisible,
        LanesHeight = value.LanesHeight,
        ListVisible = value.ListVisible,
        ListWidth = value.ListWidth
    };

    private static ViewJsonV4 ToDto(ProjectPresentationEditorLocalViewV4 value) => new()
    {
        Owner = ToDto(value.Owner),
        StartTick = value.StartTick,
        FirstLane = value.FirstLane,
        FirstRow = value.FirstRow
    };

    private static LaneMemoryJsonV4 ToDto(ProjectPresentationLaneMemoryV4 value) => new()
    {
        Owner = ToDto(value.Owner),
        Active = ToDto(value.Active),
        Targets = value.Targets.Select(item => new LaneTargetJsonV4
        {
            Key = ToDto(item.Key),
            Hidden = item.Hidden,
            Minimum = item.Minimum,
            Maximum = item.Maximum
        }).ToArray(),
        ExplicitMidiTargets = value.ExplicitMidiTargets.Select(ToDto).ToArray()
    };

    private static OwnerJsonV4 ToDto(ProjectPresentationWorkspaceOwnerV4 value) => new()
    {
        Kind = value.Kind switch
        {
            ProjectPresentationWorkspaceOwnerKindV4.Track => "track",
            ProjectPresentationWorkspaceOwnerKindV4.Segment => "segment",
            ProjectPresentationWorkspaceOwnerKindV4.SubVoice => "subVoice",
            _ => throw new InvalidDataException("Unknown presentation workspace owner kind.")
        },
        Id = new(value.Id.Value),
        InstrumentId = value.InstrumentId is { } id ? new StableIdJsonV1(id.Value) : null
    };

    private static EditorSettingsJsonV4 ToDto(ProjectPresentationEditorSettingsV4 value) => new()
    {
        Operation = new SubdivisionJsonV4
        {
            Numerator = value.Operation.Numerator,
            Denominator = value.Operation.Denominator,
            Label = value.Operation.Label,
            IsBar = value.Operation.IsBar
        },
        Snap = value.Snap,
        Grid = value.Grid,
        Length = value.Length,
        Velocity = value.Velocity
    };

    private static LaneKeyJsonV4 ToDto(ProjectPresentationLaneKeyV4 value) => new()
    {
        Type = value.Type,
        Parameter = value.Parameter is { } id ? new StableIdJsonV1(id.Value) : null,
        Kind = value.Kind,
        Number = value.Number
    };

    private static ProjectPresentationWorkspaceStateV4 ReadWorkspace(
        JsonElement element,
        List<string> recovered)
    {
        EnsureKnownWorkspaceProperties(element);
        List<ProjectPresentationEditorProfileV4> profiles = [];
        List<ProjectPresentationEditorLocalViewV4> views = [];
        List<ProjectPresentationLaneMemoryV4> lanes = [];
        ProjectPresentationMonitoringV4 monitoring = ProjectPresentationMonitoringV4.Empty;

        if (TryDeserialize(element, "profiles", ProjectPresentationJsonContextV4.Default.ProfileJsonV4Array,
                out ProfileJsonV4[]? profileDtos))
        {
            try
            {
                profiles.AddRange(profileDtos!.Select(FromDto));
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException or ArgumentException)
            {
                recovered.Add("workspaceState.profiles");
                profiles.Clear();
            }
        }
        else recovered.Add("workspaceState.profiles");

        if (TryDeserialize(element, "views", ProjectPresentationJsonContextV4.Default.ViewJsonV4Array,
                out ViewJsonV4[]? viewDtos))
        {
            try { views.AddRange(viewDtos!.Select(FromDto)); }
            catch (Exception exception) when (exception is InvalidDataException or JsonException or ArgumentException)
            { recovered.Add("workspaceState.views"); views.Clear(); }
        }
        else recovered.Add("workspaceState.views");

        if (TryDeserialize(element, "lanes", ProjectPresentationJsonContextV4.Default.LaneMemoryJsonV4Array,
                out LaneMemoryJsonV4[]? laneDtos))
        {
            try { lanes.AddRange(laneDtos!.Select(FromDto)); }
            catch (Exception exception) when (exception is InvalidDataException or JsonException or ArgumentException)
            { recovered.Add("workspaceState.lanes"); lanes.Clear(); }
        }
        else recovered.Add("workspaceState.lanes");

        if (TryDeserialize(element, "monitoring", ProjectPresentationJsonContextV4.Default.MonitoringJsonV4,
                out MonitoringJsonV4? monitoringDto))
        {
            try { monitoring = FromDto(monitoringDto!); }
            catch (Exception exception) when (exception is InvalidDataException or JsonException or ArgumentException)
            { recovered.Add("workspaceState.monitoring"); monitoring = ProjectPresentationMonitoringV4.Empty; }
        }
        else recovered.Add("workspaceState.monitoring");

        // The final project-aware validation is intentionally outside the local
        // section readers, so a dangling owner only invalidates the section that
        // contains it.
        return new(profiles, views, lanes, monitoring);
    }

    private static ProjectPresentationNavigationStateV4 ReadNavigation(
        JsonElement element,
        WorkspaceValidationContext context,
        ICollection<string> recovered)
    {
        EnsureKnownNavigationProperties(element);
        if (!element.TryGetProperty("tabs", out JsonElement tabs)
            || tabs.ValueKind != JsonValueKind.Array
            || tabs.GetArrayLength() is < 1 or > MaximumNavigationTabs
            || !element.TryGetProperty("views", out JsonElement views)
            || views.ValueKind != JsonValueKind.Array
            || views.GetArrayLength() > MaximumNavigationViews
            || !element.TryGetProperty("activeTab", out JsonElement activeTab))
        {
            throw new InvalidDataException("Workspace navigation is incomplete or exceeds its entry budget.");
        }

        // Deserialize only after checking the raw counts. A bad DTO must not
        // invalidate the other descriptors before owner validation can run.
        List<ProjectPresentationNavigationKeyV4> validTabs = [];
        HashSet<ProjectPresentationNavigationKeyV4> tabSet = [];
        foreach (JsonElement item in tabs.EnumerateArray())
        {
            if (!TryReadNavigationKey(item, context, out ProjectPresentationNavigationKeyV4 key)
                || !tabSet.Add(key))
            {
                recovered.Add("workspaceNavigation.tabs");
                continue;
            }
            validTabs.Add(key);
        }

        ProjectPresentationNavigationKeyV4 arrangement =
            new(ProjectPresentationNavigationKindV4.Arrangement);
        if (tabSet.Add(arrangement))
        {
            validTabs.Insert(0, arrangement);
            recovered.Add("workspaceNavigation.tabs");
        }
        else if (validTabs[0] != arrangement)
        {
            validTabs.Remove(arrangement);
            validTabs.Insert(0, arrangement);
            recovered.Add("workspaceNavigation.tabs");
        }

        if (!TryReadNavigationKey(activeTab, context, out ProjectPresentationNavigationKeyV4 active)
            || !tabSet.Contains(active))
        {
            recovered.Add("workspaceNavigation.activeTab");
            active = arrangement;
        }

        HashSet<ProjectPresentationNavigationKeyV4> seenViews = [];
        List<ProjectPresentationNavigationViewV4> validViews = [];
        foreach (JsonElement item in views.EnumerateArray())
        {
            if (!TryReadNavigationView(item, context, tabSet, out ProjectPresentationNavigationViewV4 view)
                || !seenViews.Add(view.Key))
            {
                recovered.Add("workspaceNavigation.views");
                continue;
            }
            validViews.Add(view);
        }
        return new(validTabs, active, validViews);
    }

    private static bool TryReadNavigationKey(
        JsonElement element,
        WorkspaceValidationContext context,
        out ProjectPresentationNavigationKeyV4 key)
    {
        try
        {
            StrictJsonV1.ValidateNoDuplicateProperties(element, "workspaceNavigation.key");
            NavigationKeyJsonV4? value = element.Deserialize(ProjectPresentationJsonContextV4.Default.NavigationKeyJsonV4);
            if (value is null) throw new InvalidDataException("A workspace navigation key cannot be null.");
            key = FromDto(value);
            ValidateNavigationKey(key, context);
            return true;
        }
        catch (Exception exception) when (exception is JsonException || IsRecoverablePresentationValidationFailure(exception))
        {
            key = default;
            return false;
        }
    }

    private static bool TryReadNavigationView(
        JsonElement element,
        WorkspaceValidationContext context,
        IReadOnlySet<ProjectPresentationNavigationKeyV4> tabs,
        out ProjectPresentationNavigationViewV4 view)
    {
        try
        {
            StrictJsonV1.ValidateNoDuplicateProperties(element, "workspaceNavigation.views");
            WorkspaceNavigationViewJsonV4? value =
                element.Deserialize(ProjectPresentationJsonContextV4.Default.WorkspaceNavigationViewJsonV4);
            if (value?.Key is null) throw new InvalidDataException("A workspace navigation view requires a key.");
            view = FromDto(value);
            if (!tabs.Contains(view.Key))
                throw new InvalidDataException("A workspace navigation view is not present in the tab list.");
            ValidateNavigationView(view, context);
            return true;
        }
        catch (Exception exception) when (exception is JsonException || IsRecoverablePresentationValidationFailure(exception))
        {
            view = null!;
            return false;
        }
    }

    private static ProjectPresentationNavigationKeyV4 FromDto(NavigationKeyJsonV4 value)
    {
        ProjectPresentationNavigationKindV4 kind = value.Kind switch
        {
            "arrangement" => ProjectPresentationNavigationKindV4.Arrangement,
            "eventInstrumentLibrary" => ProjectPresentationNavigationKindV4.EventInstrumentLibrary,
            "projectSettings" => ProjectPresentationNavigationKindV4.ProjectSettings,
            "diagnostics" => ProjectPresentationNavigationKindV4.Diagnostics,
            "conductorTrack" => ProjectPresentationNavigationKindV4.ConductorTrack,
            "segmentEditor" => ProjectPresentationNavigationKindV4.SegmentEditor,
            "eventInstrumentEditor" => ProjectPresentationNavigationKindV4.EventInstrumentEditor,
            "allTracks" => ProjectPresentationNavigationKindV4.AllTracks,
            _ => throw new InvalidDataException("Unknown workspace navigation kind.")
        };
        return new(kind, value.ObjectId?.ToDomain());
    }

    private static ProjectPresentationNavigationViewV4 FromDto(WorkspaceNavigationViewJsonV4 value) =>
        new(
            FromDto(value.Key),
            value.Page,
            value.SecondaryId?.ToDomain(),
            value.SearchText,
            value.PrimaryFilter,
            value.SecondaryFilter,
            value.TertiaryFilter,
            value.SortMode,
            value.StartTick,
            value.TickSpan,
            value.FirstLane,
            value.FirstRow,
            value.LaneHeight,
            value.FollowPlayback,
            value.LowerEditorVisible,
            value.LowerEditorHeight);

    internal static ProjectPresentationNavigationStateV4 ValidateNavigation(
        ProjectPresentationNavigationStateV4? value,
        MidoraProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return ValidateNavigation(value, new WorkspaceValidationContext(project));
    }

    private static ProjectPresentationNavigationStateV4 ValidateNavigation(
        ProjectPresentationNavigationStateV4? value, WorkspaceValidationContext context)
    {
        value ??= ProjectPresentationNavigationStateV4.Empty;
        if (value.Tabs is null || value.Views is null)
            throw new InvalidDataException("Workspace navigation sections cannot be null.");
        if (value.Tabs.Count is < 1 or > MaximumNavigationTabs)
            throw new InvalidDataException("Workspace navigation tab count is outside its bounded range.");
        if (value.Views.Count > MaximumNavigationViews)
            throw new InvalidDataException("Workspace navigation view count exceeds its bounded range.");

        HashSet<ProjectPresentationNavigationKeyV4> tabs = [];
        foreach (ProjectPresentationNavigationKeyV4 key in value.Tabs)
        {
            ValidateNavigationKey(key, context);
            if (!tabs.Add(key)) throw new InvalidDataException("Workspace navigation contains duplicate tabs.");
        }
        ValidateNavigationKey(value.ActiveTab, context);
        if (!tabs.Contains(value.ActiveTab))
            throw new InvalidDataException("The active workspace tab is not present in the tab list.");

        HashSet<ProjectPresentationNavigationKeyV4> views = [];
        foreach (ProjectPresentationNavigationViewV4 view in value.Views)
        {
            ValidateNavigationKey(view.Key, context);
            if (!views.Add(view.Key)) throw new InvalidDataException("Workspace navigation contains duplicate views.");
            ValidateNavigationView(view, context);
        }

        ProjectPresentationNavigationKeyV4 arrangement =
            new(ProjectPresentationNavigationKindV4.Arrangement);
        if (!tabs.Contains(arrangement) && tabs.Count == MaximumNavigationTabs)
            throw new InvalidDataException("Workspace navigation has no room for the required Arrangement tab.");
        ProjectPresentationNavigationKeyV4[] canonicalTabs = new[] { arrangement }
            .Concat(value.Tabs.Where(key => key != arrangement))
            .ToArray();
        ProjectPresentationNavigationViewV4[] canonicalViews = value.Views
            .OrderBy(view => view.Key.Kind)
            .ThenBy(view => view.Key.ObjectId)
            .ToArray();
        return new(canonicalTabs, value.ActiveTab, canonicalViews);
    }

    private static void ValidateNavigationKey(
        ProjectPresentationNavigationKeyV4 key,
        WorkspaceValidationContext context)
    {
        if (!Enum.IsDefined(key.Kind)) throw new InvalidDataException("Unknown workspace navigation kind.");
        bool objectKind = key.Kind is ProjectPresentationNavigationKindV4.SegmentEditor
            or ProjectPresentationNavigationKindV4.EventInstrumentEditor;
        if (!objectKind && key.ObjectId is not null)
            throw new InvalidDataException("A type-only workspace navigation key cannot have an object ID.");
        if (key.Kind == ProjectPresentationNavigationKindV4.SegmentEditor)
        {
            if (key.ObjectId is not MidoraId segmentId
                || !context.SegmentIds.Contains(segmentId))
                throw new InvalidDataException("A remembered segment workspace no longer exists.");
        }
        else if (key.Kind == ProjectPresentationNavigationKindV4.EventInstrumentEditor)
        {
            if (key.ObjectId is not MidoraId instrumentId
                || !context.Instruments.ContainsKey(instrumentId))
                throw new InvalidDataException("A remembered Event Instrument workspace no longer exists.");
        }
    }

    private static void ValidateNavigationView(
        ProjectPresentationNavigationViewV4 value,
        WorkspaceValidationContext context)
    {
        if (value.Page is < 0) throw new InvalidDataException("Workspace navigation page cannot be negative.");
        if (value.PrimaryFilter is < 0 or > 4095
            || value.SecondaryFilter is < 0 or > 4095
            || value.TertiaryFilter is < 0 or > 4095
            || value.SortMode is < 0 or > 4095)
            throw new InvalidDataException("Workspace navigation filter is outside its bounded range.");
        if (value.StartTick is < 0)
            throw new InvalidDataException("Workspace navigation start tick cannot be negative.");
        if (value.TickSpan is <= 0 or > (1L << 50))
            throw new InvalidDataException("Workspace navigation tick span is outside its bounded range.");
        if (value.FirstLane is < 0 or > 127 || value.FirstRow is < 0)
            throw new InvalidDataException("Workspace navigation vertical position is outside its bounded range.");
        if (value.LaneHeight is { } laneHeight
            && (!double.IsFinite(laneHeight) || laneHeight <= 0 || laneHeight > 128))
            throw new InvalidDataException("Workspace navigation lane height is invalid.");
        if (value.LowerEditorHeight is { } lowerHeight
            && (!double.IsFinite(lowerHeight) || lowerHeight < 110 || lowerHeight > 720))
            throw new InvalidDataException("Workspace navigation lower-editor height is invalid.");
        if (value.SearchText is { Length: > MaximumNavigationTextLength })
            throw new InvalidDataException("Workspace navigation search text exceeds its bounded length.");
        if (value.SecondaryId is { } secondary)
        {
            if (secondary == default)
                throw new InvalidDataException("Workspace navigation secondary ID cannot be empty.");
            if (value.Key.Kind != ProjectPresentationNavigationKindV4.EventInstrumentEditor
                || value.Key.ObjectId is not MidoraId instrumentId
                || !context.Instruments.TryGetValue(instrumentId, out var instrument)
                || !instrument.SubVoices.Any(item => item.Id == secondary))
                throw new InvalidDataException("Workspace navigation secondary owner is invalid.");
        }
    }

    // The JSON byte budget alone is not an allocation bound: a short
    // "null" or "0" can expand to a sizeable element in a generated array.
    // Enforce the same limits as semantic validation before allocating DTOs.
    private static bool HasBoundedWorkspaceShape(string section, JsonElement element)
    {
        if (section == "monitoring")
        {
            if (element.ValueKind != JsonValueKind.Object) return false;
            foreach (var item in element.EnumerateObject())
                if (item.Value.ValueKind != JsonValueKind.Array || item.Value.GetArrayLength() > MaximumSectionEntries)
                    return false;
            return true;
        }

        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > MaximumSectionEntries)
            return false;
        if (section != "lanes") return true;
        foreach (var lane in element.EnumerateArray())
            if (lane.ValueKind != JsonValueKind.Object ||
                !lane.TryGetProperty("targets"u8, out var targets) || targets.ValueKind != JsonValueKind.Array ||
                !lane.TryGetProperty("explicitMidiTargets"u8, out var direct) || direct.ValueKind != JsonValueKind.Array ||
                (long)targets.GetArrayLength() + direct.GetArrayLength() > MaximumLaneTargets)
                return false;
        return true;
    }

    private static bool TryDeserialize<T>(
        JsonElement parent,
        string property,
        JsonTypeInfo<T> typeInfo,
        out T? value)
    {
        value = default;
        if (!parent.TryGetProperty(property, out JsonElement element) ||
            !HasBoundedWorkspaceShape(property, element)) return false;
        try
        {
            value = JsonSerializer.Deserialize(element, typeInfo);
            return value is not null;
        }
        catch (JsonException) { return false; }
    }

    private static ProjectPresentationEditorProfileV4 FromDto(ProfileJsonV4 value) => new(
        FromDto(value?.Owner ?? throw new InvalidDataException("A workspace profile requires an owner.")),
        FromDto(value.Piano),
        FromDto(value.Event),
        value.TickSpan,
        value.KeyHeight,
        value.Tool,
        value.Shape,
        value.LanesVisible,
        value.LanesHeight,
        value.ListVisible,
        value.ListWidth);

    private static ProjectPresentationEditorLocalViewV4 FromDto(ViewJsonV4 value) => new(
        FromDto(value?.Owner ?? throw new InvalidDataException("A workspace view requires an owner.")),
        value.StartTick, value.FirstLane, value.FirstRow);

    private static ProjectPresentationLaneMemoryV4 FromDto(LaneMemoryJsonV4 value) => new(
        FromDto(value?.Owner ?? throw new InvalidDataException("Workspace lanes require an owner.")),
        FromDto(value.Active),
        (value.Targets ?? throw new InvalidDataException("Lane targets are required.")).Select(item =>
            new ProjectPresentationLaneTargetV4(
                FromDto(item?.Key ?? throw new InvalidDataException("A lane target requires a key.")),
                item.Hidden, item.Minimum, item.Maximum)).ToArray(),
        (value.ExplicitMidiTargets ?? throw new InvalidDataException("Explicit MIDI targets are required."))
            .Select(FromDto).ToArray());

    private static ProjectPresentationWorkspaceOwnerV4 FromDto(OwnerJsonV4 value)
    {
        ProjectPresentationWorkspaceOwnerKindV4 kind = value.Kind switch
        {
            "track" => ProjectPresentationWorkspaceOwnerKindV4.Track,
            "segment" => ProjectPresentationWorkspaceOwnerKindV4.Segment,
            "subVoice" => ProjectPresentationWorkspaceOwnerKindV4.SubVoice,
            _ => throw new InvalidDataException("Unknown presentation workspace owner kind.")
        };
        return new(kind, value.Id.ToDomain(), value.InstrumentId?.ToDomain());
    }

    private static ProjectPresentationEditorSettingsV4 FromDto(EditorSettingsJsonV4 value)
    {
        SubdivisionJsonV4 operation = value?.Operation
            ?? throw new InvalidDataException("Editor operation subdivision is required.");
        return new(new(operation.Numerator, operation.Denominator, operation.Label, operation.IsBar),
            value.Snap, value.Grid, value.Length, value.Velocity);
    }

    private static ProjectPresentationLaneKeyV4 FromDto(LaneKeyJsonV4 value) => new(
        value?.Type ?? throw new InvalidDataException("A lane key cannot be null."),
        value.Parameter?.ToDomain(), value.Kind, value.Number);

    private static ProjectPresentationMonitoringV4 FromDto(MonitoringJsonV4 value) => new(
        ToIds(value.MutedTrackIds), ToIds(value.SoloTrackIds),
        ToIds(value.MutedGroupIds), ToIds(value.SoloGroupIds));

    private static MidoraId[] ToIds(StableIdJsonV1[]? values) =>
        (values ?? throw new InvalidDataException("Monitoring ID arrays are required."))
            .Select(value => value.ToDomain()).ToArray();

    private static ProjectPresentationEditorProfileV4 ValidateProfile(
        ProjectPresentationEditorProfileV4 value,
        WorkspaceValidationContext context,
        ISet<ProjectPresentationWorkspaceOwnerV4> owners)
    {
        ValidateOwner(value.Owner, context, requireProfile: true);
        if (!owners.Add(value.Owner)) throw new InvalidDataException("Duplicate workspace profile owner.");
        ValidateSettings(value.Piano); ValidateSettings(value.Event);
        if (value.TickSpan <= 0 || !double.IsFinite(value.KeyHeight) || value.KeyHeight is < .25 or > 128
            || value.Tool is < 0 or > 3 || value.Shape is < 0 or > 2
            || !double.IsFinite(value.LanesHeight) || value.LanesHeight is < 110 or > 520
            || !double.IsFinite(value.ListWidth) || value.ListWidth is < 240 or > 700)
            throw new InvalidDataException("Workspace profile contains an out-of-range value.");
        return value;
    }

    private static ProjectPresentationEditorLocalViewV4 ValidateView(
        ProjectPresentationEditorLocalViewV4 value,
        WorkspaceValidationContext context,
        ISet<ProjectPresentationWorkspaceOwnerV4> owners)
    {
        ValidateOwner(value.Owner, context, requireProfile: false);
        if (!owners.Add(value.Owner) || value.StartTick < 0 || value.FirstLane is < 0 or > 127 || value.FirstRow < 0)
            throw new InvalidDataException("Workspace local view is invalid or duplicated.");
        return value;
    }

    private static ProjectPresentationLaneMemoryV4 ValidateLanes(
        ProjectPresentationLaneMemoryV4 value,
        WorkspaceValidationContext context,
        ISet<ProjectPresentationWorkspaceOwnerV4> owners)
    {
        ValidateOwner(value.Owner, context, requireProfile: false);
        if (value.Owner.Kind == ProjectPresentationWorkspaceOwnerKindV4.Track
            || !owners.Add(value.Owner)
            || value.Targets is null || value.ExplicitMidiTargets is null
            || (long)value.Targets.Count + value.ExplicitMidiTargets.Count > MaximumLaneTargets)
            throw new InvalidDataException("Workspace lane memory is invalid or duplicated.");
        ValidateLaneKey(value.Active);
        HashSet<ProjectPresentationLaneKeyV4> targets = [];
        foreach (ProjectPresentationLaneTargetV4 target in value.Targets)
        {
            ValidateLaneKey(target.Key);
            if (!targets.Add(target.Key) || !double.IsFinite(target.Minimum) || !double.IsFinite(target.Maximum)
                || target.Minimum < 0 || target.Maximum > 1 || target.Minimum >= target.Maximum)
                throw new InvalidDataException("Workspace lane target is invalid or duplicated.");
        }
        HashSet<ProjectPresentationLaneKeyV4> explicitTargets = [];
        foreach (ProjectPresentationLaneKeyV4 target in value.ExplicitMidiTargets)
        {
            ValidateLaneKey(target);
            if (target.Type != 3 || !explicitTargets.Add(target))
                throw new InvalidDataException("Workspace explicit MIDI lane target is invalid or duplicated.");
        }
        return value;
    }

    private static void ValidateOwner(
        ProjectPresentationWorkspaceOwnerV4 owner,
        WorkspaceValidationContext context,
        bool requireProfile)
    {
        if (!Enum.IsDefined(owner.Kind) || owner.Id.Value <= 0)
            throw new InvalidDataException("Workspace owner identity is invalid.");
        switch (owner.Kind)
        {
            case ProjectPresentationWorkspaceOwnerKindV4.Track:
                if (!requireProfile || owner.InstrumentId is not null || !context.TrackIds.Contains(owner.Id))
                    throw new InvalidDataException("Workspace Track owner is missing.");
                break;
            case ProjectPresentationWorkspaceOwnerKindV4.Segment:
                if (owner.InstrumentId is not null || !context.SegmentIds.Contains(owner.Id))
                    throw new InvalidDataException("Workspace Segment owner is missing.");
                if (requireProfile) throw new InvalidDataException("Segments do not own shared profiles.");
                break;
            case ProjectPresentationWorkspaceOwnerKindV4.SubVoice:
                if (owner.InstrumentId is not { } instrumentId
                    || !context.Instruments.TryGetValue(instrumentId, out EventInstrument? instrument)
                    || !instrument.SubVoices.Any(value => value.Id == owner.Id))
                    throw new InvalidDataException("Workspace SubVoice owner is missing.");
                break;
        }
    }

    private static void ValidateSettings(ProjectPresentationEditorSettingsV4 value)
    {
        if (value.Length <= 0 || value.Velocity is < 1 or > 127
            || value.Operation.Numerator <= 0 || value.Operation.Denominator <= 0
            || value.Operation.Label is null || value.Operation.Label.Length > MaximumLabelLength)
            throw new InvalidDataException("Workspace editor settings are invalid.");
    }

    private static void ValidateLaneKey(ProjectPresentationLaneKeyV4 value)
    {
        if (value.Parameter is { Value: <= 0 } || value.Number is < 0 or > 16_383)
            throw new InvalidDataException("Workspace lane key is invalid.");
        bool valid = value.Type switch
        {
            0 or 1 or 4 => value.Parameter is null && value.Kind == 0 && value.Number == 0,
            2 => value.Parameter is not null && value.Kind == 0 && value.Number == 0,
            3 => value.Parameter is null
                && Enum.IsDefined(typeof(DirectMidiChannelEventKind), value.Kind)
                && value.Number <= 127,
            5 => value.Parameter is null
                && Enum.IsDefined(typeof(MidiValueKind), value.Kind),
            _ => false
        };
        if (!valid) throw new InvalidDataException("Workspace lane key is invalid.");
    }

    private static ProjectPresentationMonitoringV4 ValidateMonitoring(
        ProjectPresentationMonitoringV4 value,
        WorkspaceValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(value);
        var tracks = context.TrackIds;
        var groups = context.GroupIds;
        return new(
            ValidateIds(value.MutedTrackIds, tracks, "muted Track"),
            ValidateIds(value.SoloTrackIds, tracks, "solo Track"),
            ValidateIds(value.MutedGroupIds, groups, "muted group"),
            ValidateIds(value.SoloGroupIds, groups, "solo group"));
    }

    private static MidoraId[] ValidateIds(
        IReadOnlyList<MidoraId>? values,
        IReadOnlySet<MidoraId> valid,
        string label)
    {
        if (values is null || values.Count > MaximumSectionEntries)
            throw new InvalidDataException($"The {label} list is invalid.");
        HashSet<MidoraId> result = [];
        foreach (MidoraId id in values)
            if (!valid.Contains(id) || !result.Add(id))
                throw new InvalidDataException($"The {label} list contains an invalid or duplicate ID.");
        return result.OrderBy(id => id).ToArray();
    }

    private static bool TryReadMode(JsonElement root, out ProjectPresentationAllTracksModeV3 mode)
    {
        mode = ProjectPresentationAllTracksModeV3.Raw;
        if (!root.TryGetProperty("allTracksMode", out JsonElement value)
            || value.ValueKind != JsonValueKind.String)
            return false;
        if (value.ValueEquals("raw"u8)) return true;
        if (!value.ValueEquals("compiled"u8)) return false;
        mode = ProjectPresentationAllTracksModeV3.Compiled;
        return true;
    }

    private static bool TryReadOnionPresets(
        JsonElement root,
        MidoraProject project,
        out TrackOnionPresetV3[] tracks,
        out SubVoiceOnionPresetV3[] voices)
    {
        tracks = []; voices = [];
        try
        {
            if (!root.TryGetProperty("trackOnionPresets", out JsonElement trackElement)
                || !root.TryGetProperty("subVoiceOnionPresets", out JsonElement voiceElement)) return false;
            TrackOnionPresetJsonV2[] trackDtos = JsonSerializer.Deserialize(
                trackElement,
                ProjectPresentationJsonContextV4.Default.TrackOnionPresetJsonV2Array)
                ?? throw new InvalidDataException("Track onion presets are required.");
            SubVoiceOnionPresetJsonV2[] voiceDtos = JsonSerializer.Deserialize(
                voiceElement,
                ProjectPresentationJsonContextV4.Default.SubVoiceOnionPresetJsonV2Array)
                ?? throw new InvalidDataException("SubVoice onion presets are required.");
            if (Array.IndexOf(trackDtos, null) >= 0 || Array.IndexOf(voiceDtos, null) >= 0) return false;
            tracks = trackDtos.Select(value => new TrackOnionPresetV3(
                value.TargetTrackId.ToDomain(), value.Enabled, value.Opacity,
                (value.SourceTrackIds ?? throw new InvalidDataException("Track onion sources are required."))
                    .Select(id => id.ToDomain()).ToArray(), ProjectPresentationCodecV2.ParseModeForCodec(value.SourceMode)))
                .ToArray();
            voices = voiceDtos.Select(value => new SubVoiceOnionPresetV3(
                value.EventInstrumentId.ToDomain(), value.TargetSubVoiceId.ToDomain(), value.Enabled, value.Opacity,
                (value.SourceSubVoiceIds ?? throw new InvalidDataException("SubVoice onion sources are required."))
                    .Select(id => id.ToDomain()).ToArray(), ProjectPresentationCodecV2.ParseModeForCodec(value.SourceMode)))
                .ToArray();
            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or ArgumentException)
        {
            tracks = []; voices = []; return false;
        }
    }

    private static void EnsureKnownRootProperties(JsonElement root, int schemaVersion)
    {
        string[] known = ["schemaVersion", "allTracksMode", "trackOnionPresets", "subVoiceOnionPresets", "workspaceState"];
        if (schemaVersion >= FirstNavigationSchema) known = [.. known, "workspaceNavigation"];
        if (schemaVersion >= FirstTrackSchema) known = [.. known, Sidebars, Strips];
        EnsureKnownProperties(root, known, "project-presentation.json");
        // B2, B3 and TRACK have their own recovery boundaries. All other data,
        // including duplicate top-level names, remains strict at the root.
        foreach (JsonProperty property in root.EnumerateObject())
            if (property.Name is not ("workspaceState" or "workspaceNavigation" or Sidebars or Strips))
                StrictJsonV1.ValidateNoDuplicateProperties(property.Value, "$." + property.Name);
    }

    private static void EnsureKnownWorkspaceProperties(JsonElement element) => EnsureKnownProperties(
        element, ["profiles", "views", "lanes", "monitoring"], "workspaceState");

    private static void EnsureKnownNavigationProperties(JsonElement element) => EnsureKnownProperties(
        element, ["tabs", "activeTab", "views"], "workspaceNavigation");

    private static void EnsureKnownProperties(JsonElement element, IReadOnlyCollection<string> known, string scope)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            string name = StrictJsonV1.ReadPropertyName(property);
            if (!known.Contains(name))
                throw new InvalidDataException($"Unknown presentation property '{name}' in {scope}.");
            if (!seen.Add(name))
                throw new InvalidDataException($"Duplicate presentation property '{name}' in {scope}.");
        }
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class ProjectPresentationJsonV5
{
    [JsonPropertyOrder(0)] public required int SchemaVersion { get; init; }
    [JsonPropertyOrder(1)] public required string AllTracksMode { get; init; }
    [JsonPropertyOrder(2)] public required TrackOnionPresetJsonV2[] TrackOnionPresets { get; init; }
    [JsonPropertyOrder(3)] public required SubVoiceOnionPresetJsonV2[] SubVoiceOnionPresets { get; init; }
    [JsonPropertyOrder(4)] public required WorkspaceStateJsonV4 WorkspaceState { get; init; }
    [JsonPropertyOrder(5)] public required WorkspaceNavigationJsonV4 WorkspaceNavigation { get; init; }
    [JsonPropertyOrder(6)] public required TrackSidebarJsonV5[] TrackSidebars { get; init; }
    [JsonPropertyOrder(7)] public required SegmentStripJsonV5[] SegmentStrips { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class WorkspaceNavigationJsonV4
{
    [JsonPropertyOrder(0)] public required NavigationKeyJsonV4[] Tabs { get; init; }
    [JsonPropertyOrder(1)] public required NavigationKeyJsonV4 ActiveTab { get; init; }
    [JsonPropertyOrder(2)] public required WorkspaceNavigationViewJsonV4[] Views { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class NavigationKeyJsonV4
{
    [JsonPropertyOrder(0)] public required string Kind { get; init; }
    [JsonPropertyOrder(1)] public StableIdJsonV1? ObjectId { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class WorkspaceNavigationViewJsonV4
{
    [JsonPropertyOrder(0)] public required NavigationKeyJsonV4 Key { get; init; }
    [JsonPropertyOrder(1)] public int? Page { get; init; }
    [JsonPropertyOrder(2)] public StableIdJsonV1? SecondaryId { get; init; }
    [JsonPropertyOrder(3)] public string? SearchText { get; init; }
    [JsonPropertyOrder(4)] public int? PrimaryFilter { get; init; }
    [JsonPropertyOrder(5)] public int? SecondaryFilter { get; init; }
    [JsonPropertyOrder(6)] public int? TertiaryFilter { get; init; }
    [JsonPropertyOrder(7)] public int? SortMode { get; init; }
    [JsonPropertyOrder(8)] public long? StartTick { get; init; }
    [JsonPropertyOrder(9)] public long? TickSpan { get; init; }
    [JsonPropertyOrder(10)] public int? FirstLane { get; init; }
    [JsonPropertyOrder(11)] public int? FirstRow { get; init; }
    [JsonPropertyOrder(12)] public double? LaneHeight { get; init; }
    [JsonPropertyOrder(13)] public bool? FollowPlayback { get; init; }
    [JsonPropertyOrder(14)] public bool? LowerEditorVisible { get; init; }
    [JsonPropertyOrder(15)] public double? LowerEditorHeight { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class WorkspaceStateJsonV4
{
    [JsonPropertyOrder(0)] public required ProfileJsonV4[] Profiles { get; init; }
    [JsonPropertyOrder(1)] public required ViewJsonV4[] Views { get; init; }
    [JsonPropertyOrder(2)] public required LaneMemoryJsonV4[] Lanes { get; init; }
    [JsonPropertyOrder(3)] public required MonitoringJsonV4 Monitoring { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class OwnerJsonV4
{
    [JsonPropertyOrder(0)] public required string Kind { get; init; }
    [JsonPropertyOrder(1)] public required StableIdJsonV1 Id { get; init; }
    [JsonPropertyOrder(2)] public StableIdJsonV1? InstrumentId { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class SubdivisionJsonV4
{
    [JsonPropertyOrder(0)] public required int Numerator { get; init; }
    [JsonPropertyOrder(1)] public required int Denominator { get; init; }
    [JsonPropertyOrder(2)] public required string Label { get; init; }
    [JsonPropertyOrder(3)] public bool IsBar { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class EditorSettingsJsonV4
{
    [JsonPropertyOrder(0)] public required SubdivisionJsonV4 Operation { get; init; }
    [JsonPropertyOrder(1)] public required bool Snap { get; init; }
    [JsonPropertyOrder(2)] public required bool Grid { get; init; }
    [JsonPropertyOrder(3)] public required long Length { get; init; }
    [JsonPropertyOrder(4)] public required int Velocity { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class ProfileJsonV4
{
    [JsonPropertyOrder(0)] public required OwnerJsonV4 Owner { get; init; }
    [JsonPropertyOrder(1)] public required EditorSettingsJsonV4 Piano { get; init; }
    [JsonPropertyOrder(2)] public required EditorSettingsJsonV4 Event { get; init; }
    [JsonPropertyOrder(3)] public required long TickSpan { get; init; }
    [JsonPropertyOrder(4)] public required double KeyHeight { get; init; }
    [JsonPropertyOrder(5)] public required int Tool { get; init; }
    [JsonPropertyOrder(6)] public required int Shape { get; init; }
    [JsonPropertyOrder(7)] public required bool LanesVisible { get; init; }
    [JsonPropertyOrder(8)] public required double LanesHeight { get; init; }
    [JsonPropertyOrder(9)] public required bool ListVisible { get; init; }
    [JsonPropertyOrder(10)] public required double ListWidth { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class ViewJsonV4
{
    [JsonPropertyOrder(0)] public required OwnerJsonV4 Owner { get; init; }
    [JsonPropertyOrder(1)] public required long StartTick { get; init; }
    [JsonPropertyOrder(2)] public required int FirstLane { get; init; }
    [JsonPropertyOrder(3)] public required int FirstRow { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class LaneKeyJsonV4
{
    [JsonPropertyOrder(0)] public required int Type { get; init; }
    [JsonPropertyOrder(1)] public StableIdJsonV1? Parameter { get; init; }
    [JsonPropertyOrder(2)] public required int Kind { get; init; }
    [JsonPropertyOrder(3)] public required int Number { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class LaneTargetJsonV4
{
    [JsonPropertyOrder(0)] public required LaneKeyJsonV4 Key { get; init; }
    [JsonPropertyOrder(1)] public required bool Hidden { get; init; }
    [JsonPropertyOrder(2)] public required double Minimum { get; init; }
    [JsonPropertyOrder(3)] public required double Maximum { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class LaneMemoryJsonV4
{
    [JsonPropertyOrder(0)] public required OwnerJsonV4 Owner { get; init; }
    [JsonPropertyOrder(1)] public required LaneKeyJsonV4 Active { get; init; }
    [JsonPropertyOrder(2)] public required LaneTargetJsonV4[] Targets { get; init; }
    [JsonPropertyOrder(3)] public required LaneKeyJsonV4[] ExplicitMidiTargets { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class MonitoringJsonV4
{
    [JsonPropertyOrder(0)] public required StableIdJsonV1[] MutedTrackIds { get; init; }
    [JsonPropertyOrder(1)] public required StableIdJsonV1[] SoloTrackIds { get; init; }
    [JsonPropertyOrder(2)] public required StableIdJsonV1[] MutedGroupIds { get; init; }
    [JsonPropertyOrder(3)] public required StableIdJsonV1[] SoloGroupIds { get; init; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    NewLine = "\n",
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(ProjectPresentationJsonV5))]
[JsonSerializable(typeof(TrackSidebarJsonV5[]))]
[JsonSerializable(typeof(SegmentStripJsonV5[]))]
[JsonSerializable(typeof(ProfileJsonV4[]))]
[JsonSerializable(typeof(ViewJsonV4[]))]
[JsonSerializable(typeof(LaneMemoryJsonV4[]))]
[JsonSerializable(typeof(MonitoringJsonV4))]
[JsonSerializable(typeof(TrackOnionPresetJsonV2[]))]
[JsonSerializable(typeof(SubVoiceOnionPresetJsonV2[]))]
[JsonSerializable(typeof(WorkspaceNavigationJsonV4))]
[JsonSerializable(typeof(NavigationKeyJsonV4))]
[JsonSerializable(typeof(NavigationKeyJsonV4[]))]
[JsonSerializable(typeof(WorkspaceNavigationViewJsonV4))]
[JsonSerializable(typeof(WorkspaceNavigationViewJsonV4[]))]
internal sealed partial class ProjectPresentationJsonContextV4 : JsonSerializerContext;
