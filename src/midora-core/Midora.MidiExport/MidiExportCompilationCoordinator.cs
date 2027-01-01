using System.Collections.ObjectModel;
using Midora.Compiler;
using Midora.Domain;
using Midora.OutputPlanning;

namespace Midora.MidiExport;

public sealed class MidiExportCompilationRequest
{
    public required MidoraProject Project { get; init; }
    public required MidiExportMode Mode { get; init; }
    public required MidiExportRoutingStrategy Routing { get; init; }
    public long StartTick { get; init; }
    public long? EndTick { get; init; }
    public IReadOnlySet<MidoraId>? SelectedTrackIds { get; init; }
    public bool TreatWarningsAsErrors { get; init; }
}

public sealed record MidiExportTrackSnapshot(
    MidoraId TrackId,
    string StableSourceKey,
    int ProjectDisplayOrder,
    string DisplayName,
    bool Participates,
    string? ExclusionReason)
{
    public bool IsUnassigned { get; init; }
}

public sealed class MidiExportCompilationResult
{
    internal MidiExportCompilationResult(
        MidiExportMode mode,
        MidiExportRoutingStrategy routing,
        string conductorTrackName,
        CanonicalCompiledResult compiledResult,
        MidiExportLogicalTrackLayout[] layouts,
        MidiExportTrackSnapshot[] tracks,
        MidiExportFileLayout fileLayout,
        CompilerDiagnosticList? fileDiagnostics = null)
    {
        Mode = mode;
        Routing = routing;
        ConductorTrackName = conductorTrackName;
        CompiledResult = compiledResult;
        Layouts = Array.AsReadOnly(layouts);
        Tracks = Array.AsReadOnly(tracks);
        FileLayout = fileLayout;
        Diagnostics = fileDiagnostics ?? compiledResult.Diagnostics;
        BlockedByWarnings = compiledResult.FailureStage == CompilationFailureStage.WarningPolicy
            || compiledResult.IsConsumable && compiledResult.Context.TreatWarningsAsErrors
            && CompilerDiagnosticList.CountSeverity(Diagnostics, DiagnosticSeverity.Warning) != 0;
    }

    public bool BlockedByWarnings { get; }
    public bool Succeeded => CompiledResult.IsConsumable && !CompiledResult.IsPartial && !BlockedByWarnings;
    public MidiExportMode Mode { get; }
    public MidiExportRoutingStrategy Routing { get; }
    public string ConductorTrackName { get; }
    public CanonicalCompiledResult CompiledResult { get; }
    public ReadOnlyCollection<MidiExportLogicalTrackLayout> Layouts { get; }
    public ReadOnlyCollection<MidiExportTrackSnapshot> Tracks { get; }
    internal MidiExportFileLayout FileLayout { get; }
    public ReadOnlyCollection<byte> UsedZeroBasedPorts => FileLayout.UsedPorts;
    public string? UnassignedArchiveSourceKey => FileLayout.ArchiveKey(Mode);
    public ICompilerDiagnosticSequence Diagnostics { get; }
}

public sealed class MidiExportCompilationCoordinator
{
    private readonly MidoraCompiler _compiler;

    public MidiExportCompilationCoordinator(MidoraCompiler compiler)
    {
        _compiler = compiler ?? throw new ArgumentNullException(nameof(compiler));
    }

    public MidiExportCompilationResult Compile(MidiExportCompilationRequest request) =>
        Compile(request, CancellationToken.None);

    public MidiExportCompilationResult Compile(MidiExportCompilationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Project);
        if (!Enum.IsDefined(request.Routing)) throw new ArgumentOutOfRangeException(nameof(request.Routing));
        if (!Enum.IsDefined(request.Mode))
            throw new ArgumentOutOfRangeException(nameof(request.Mode));
        if (request.StartTick < 0 || request.EndTick < request.StartTick)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "The MIDI export range is invalid.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        HashSet<MidoraId>? selected = request.SelectedTrackIds?.ToHashSet();
        LogicalTrack[] logicalTracks = request.Project.LogicalTracksInArrangementOrder().ToArray();
        SmfExportPreflight preflight = new(CanonicalMidiFileExporter.Initialization);
        CanonicalCompiledResult compiled = _compiler.CompileFull(
            request.Project,
            new CompilationRequest
            {
                Purpose = CompilationPurpose.MidiExport,
                StartTick = request.StartTick,
                EndTick = request.EndTick,
                IncludedTrackIds = selected,
                TreatWarningsAsErrors = request.TreatWarningsAsErrors,
                FilePreflight = preflight
            }, cancellationToken);

        HashSet<MidoraId> instrumentIds = request.Project.EventInstruments
            .Select(instrument => instrument.Id)
            .ToHashSet();
        List<MidiExportTrackSnapshot> trackSnapshots = [];
        List<MidiExportLogicalTrackLayout> layouts = [];
        Dictionary<MidoraId, HashSet<MidiExportChannelUnit>> unitsByTrack = [];
        HashSet<MidiExportChannelUnit> logicalUnits = [];
        HashSet<MidoraId> pureIds = [];
        foreach (var descriptor in compiled.SmfTracks)
            if (descriptor.Kind == CanonicalSmfTrackKind.PureMidiTrack) pureIds.Add(descriptor.ExportTrackId);
        foreach (ChannelUnitAllocation allocation in compiled.Allocations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!unitsByTrack.TryGetValue(allocation.TrackId, out var units))
                unitsByTrack[allocation.TrackId] = units = [];
            units.Add(new(allocation.ZeroBasedPort, allocation.ZeroBasedChannel));
        }
        foreach (CanonicalMidiEvent value in compiled.EnumerateResidentAndLogicalEvents(cancellationToken))
        {
            if (MidiExportFileLayout.IsPure(value, pureIds)) continue;
            if (!unitsByTrack.TryGetValue(value.Source.TrackId, out var units))
                unitsByTrack[value.Source.TrackId] = units = [];
            units.Add(new(value.ZeroBasedPort, value.ZeroBasedChannel));
            logicalUnits.Add(new(value.ZeroBasedPort, value.ZeroBasedChannel));
        }
        // Strict compiler rejection does not expose events. Only the file
        // inventory survives for Review; every execution path remains blocked.
        if (preflight.BlockedLogicalUnits is { } blocked)
            foreach (var unit in blocked) logicalUnits.Add(new(unit.ZeroBasedPort, unit.ZeroBasedChannel));
        var files = new MidiExportFileLayout(preflight.BlockedTracks ?? compiled.SmfTracks, logicalUnits);
        Dictionary<MidoraId, int> order = [];
        int position = 0;
        foreach (var track in request.Project.ArrangementTracks)
            order.TryAdd(track.TrackId, ++position);
        for (int index = 0; index < logicalTracks.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LogicalTrack track = logicalTracks[index];
            bool selectedForTask = selected is null || selected.Contains(track.Id);
            MidoraId? instrumentId = request.Project.ResolveEventInstrumentDefinitionId(track);
            bool bound = instrumentId.HasValue && instrumentIds.Contains(instrumentId.Value);
            bool participates = selectedForTask && bound;
            int projectDisplayOrder = order[track.Id];
            string displayName = InitialReleaseOutputNaming.GetLogicalTrackDisplayName(
                track.Name,
                projectDisplayOrder);
            string? exclusion = participates
                ? null
                : !selectedForTask
                    ? "Not selected"
                    : "No valid Event Instrument binding";
            trackSnapshots.Add(new(
                track.Id,
                track.Id.ToString(),
                projectDisplayOrder,
                displayName,
                participates,
                exclusion));
            if (!participates)
            {
                continue;
            }

            HashSet<MidiExportChannelUnit> unitSet = unitsByTrack.GetValueOrDefault(track.Id) ?? [];
            MidiExportChannelUnit[] units = unitSet
                .OrderBy(unit => unit.ZeroBasedPort)
                .ThenBy(unit => unit.ZeroBasedChannel)
                .ToArray();
            Dictionary<MidiExportChannelUnit, string> names = units.ToDictionary(
                unit => unit,
                unit => InitialReleaseOutputNaming.GetEventTrackName(
                    unit.ZeroBasedPort + 1,
                    unit.ZeroBasedChannel + 1));
            layouts.Add(new(track.Id, names));
        }

        PureMidiTrack[] pureTracks = request.Project.PureMidiTracksInArrangementOrder().ToArray();
        for (int index = 0; index < pureTracks.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PureMidiTrack track = pureTracks[index];
            bool participates = selected is null || selected.Contains(track.Id);
            trackSnapshots.Add(new(
                track.Id,
                track.Id.ToString(),
                order[track.Id],
                MidiExportFileLayout.PureTrackName(track.Name, order[track.Id]),
                participates,
                participates ? null : "Not selected") { IsUnassigned = files.IsUnassigned(track.Id) });
        }

        trackSnapshots.Sort((a, b) => a.ProjectDisplayOrder.CompareTo(b.ProjectDisplayOrder));
        return new(
            request.Mode,
            request.Routing,
            InitialReleaseOutputNaming.GetConductorTrackName(
                request.Project.Metadata.ProjectName),
            compiled,
            layouts.ToArray(),
            trackSnapshots.ToArray(),
            files,
            preflight.FileDiagnostics);
    }
}
