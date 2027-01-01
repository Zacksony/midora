using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler;

/// <summary>Encoding-only prefixes. The exporter supplies the very same plan it writes.</summary>
internal readonly record struct SmfTrackInitialization(
    bool NormalPart, MidiMessage Reverb, MidiMessage Chorus);

/// <summary>
/// One preparation, never retained by the compiler. Only the ordinary MIDORA2251
/// interval can differ. Keep the possibly enormous overlap list compact and in place.
/// </summary>
internal sealed class SmfExportPreflight(Func<byte, MidiChannelMode, SmfTrackInitialization> prefix)
{
    private readonly List<CompilerDiagnostic> _fileRisks = [];
    public CompilerDiagnosticList? FileDiagnostics { get; private set; }
    public CanonicalSmfTrackDescriptor[]? BlockedTracks { get; private set; }
    public IReadOnlySet<CanonicalSmfUnit>? BlockedLogicalUnits { get; private set; }

    public void CaptureBlockedLayout(CanonicalSmfTrackDescriptor[] tracks, HashSet<CanonicalSmfUnit> units)
    {
        BlockedTracks = tracks;
        BlockedLogicalUnits = units;
    }

    public SmfTrackInitialization Initialization(byte channel, MidiChannelMode mode) => prefix(channel, mode);

    public void Add(CompilerDiagnostic risk) => _fileRisks.Add(risk);

    public void Freeze(List<CompilerDiagnostic> ordinary, int riskStart, int riskCount,
        int overlapStart, CompilerDiagnosticList overlaps, int bankStart, CompilerDiagnosticList? bank)
    {
        if (ordinary.Skip(riskStart).Take(riskCount).SequenceEqual(_fileRisks)) return;
        var file = new List<CompilerDiagnostic>(ordinary);
        file.RemoveRange(riskStart, riskCount);
        file.InsertRange(riskStart, _fileRisks);
        int additional = _fileRisks.Count - riskCount;
        FileDiagnostics = CompilerDiagnosticList.Insert(file, checked(overlapStart + additional), overlaps,
            bankStart < 0 ? -1 : checked(bankStart + additional), bank);
    }
}
