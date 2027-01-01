using System.Collections.ObjectModel;
using Midora.Compiler;
using Midora.Domain;
using Midora.OutputPlanning;

namespace Midora.MidiExport;

/// <summary>
/// Original ports, before per-file normalization. An address-free member is archived
/// exactly once; it neither creates nor occupies an output Unit. Logical allocations
/// without events do not create files. Keep this independent of the mutable project.
/// </summary>
internal sealed class MidiExportFileLayout
{
    internal static string PureTrackName(string name, int arrangementPosition) =>
        string.IsNullOrWhiteSpace(name)
            ? FormattableString.Invariant($"MIDI Track {Math.Max(1, arrangementPosition)}") : name;

    private readonly int[] _routedCounts = new int[16];
    private readonly HashSet<MidoraId> _unassigned = [];

    public MidiExportFileLayout(ReadOnlySpan<CanonicalSmfTrackDescriptor> tracks,
        IReadOnlySet<MidiExportChannelUnit> logicalUnits)
    {
        foreach (var unit in logicalUnits) _routedCounts[unit.ZeroBasedPort]++;
        foreach (var track in tracks)
        {
            if (track.Kind != CanonicalSmfTrackKind.PureMidiTrack) continue;
            if (track.Unit is { } unit) _routedCounts[unit.ZeroBasedPort]++;
            else _unassigned.Add(track.SourceTrackId);
        }
        UsedPorts = Array.AsReadOnly(Enumerable.Range(0, 16)
            .Where(i => _routedCounts[i] != 0).Select(i => (byte)i).ToArray());
    }

    public ReadOnlyCollection<byte> UsedPorts { get; }
    public bool HasUnassignedTracks => _unassigned.Count > 0;
    public bool IsUnassigned(MidoraId track) => _unassigned.Contains(track);
    public IEnumerable<byte?> PerPortTargets => UsedPorts.Count == 0 && HasUnassignedTracks
        ? [null] : UsedPorts.Select(port => (byte?)port);

    private byte? ArchivePort => UsedPorts.Count == 0 ? null : UsedPorts[0];
    public bool Includes(CanonicalSmfTrackDescriptor track, byte? port) =>
        track.Unit is { } unit ? port == unit.ZeroBasedPort : port == ArchivePort;

    public static string SourceKey(byte? port) => port is byte original
        ? InitialReleaseOutputNaming.PortMidiSourceKey(original + 1)
        : InitialReleaseOutputNaming.UnassignedMidiSourceKey;

    public string? ArchiveKey(MidiExportMode mode) => !HasUnassignedTracks ? null :
        mode == MidiExportMode.WholeProject ? InitialReleaseOutputNaming.WholeProjectMidiSourceKey :
        SourceKey(ArchivePort);

    public IEnumerable<(string Key, int TrackCount)> Files(MidiExportMode mode)
    {
        if (mode == MidiExportMode.WholeProject)
        {
            yield return (InitialReleaseOutputNaming.WholeProjectMidiSourceKey,
                checked(1 + _routedCounts.Sum() + _unassigned.Count));
            yield break;
        }
        foreach (byte? port in PerPortTargets)
            yield return (SourceKey(port), checked(1 + (port is byte p ? _routedCounts[p] : 0)
                + (port == ArchivePort ? _unassigned.Count : 0)));
    }

    public static bool IsPure(CanonicalMidiEvent value, HashSet<MidoraId> pureIds) =>
        value.Source.PureMidiTrackId != default || value.Source.MidiChannelRootId != default
        || value.ExportTrackId != default && pureIds.Contains(value.ExportTrackId);
}
