using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.Application;

public sealed record MidiProjectImportDiagnostic(
    string Code,
    DiagnosticSeverity Severity,
    string Message,
    int? SourceTrackIndex = null,
    long? SourceByteOffset = null,
    long? Tick = null,
    byte? ZeroBasedPort = null,
    byte? ZeroBasedChannel = null);

public enum MidiProjectImportPhase
{
    ScanningSource,
    ImportingEvents,
    ValidatingProject,
    FinalizingProject,
    Completed
}

public readonly record struct MidiProjectImportProgress(
    MidiProjectImportPhase Phase,
    long ProcessedEventCount,
    long TotalEventCount,
    long ProcessedSourceBytes,
    long TotalSourceBytes,
    double Fraction);

public sealed class MidiProjectImportResult
{
    internal MidiProjectImportResult(
        MidoraProject project,
        MidiProjectImportDiagnostic[] diagnostics,
        MidiProjectImportMetrics? metrics = null)
    {
        Project = project;
        Diagnostics = diagnostics;
        Metrics = metrics;
    }

    public MidoraProject Project { get; }
    public IReadOnlyList<MidiProjectImportDiagnostic> Diagnostics { get; }
    public MidiProjectImportMetrics? Metrics { get; }
}

public sealed record MidiProjectImportMetrics(
    long SourceFileBytes,
    long ScannedEventCount,
    long ScannedPayloadBytes,
    long ImportedNoteCount,
    long ImportedDirectEventCount,
    int ContentPageCount,
    long ContentPackBytes,
    TimeSpan FirstPassElapsed,
    TimeSpan SecondPassElapsed,
    long ManagedHeapBytesAfterImport,
    long WorkingSetBytesAfterImport);

internal readonly record struct MidiImportRoute(int SourceTrack, byte Port, byte Channel, string? GroupName)
{
    public int DisplayChannel => Channel + 1;
}

public sealed class MidiImportPortMappingRequiredException : IOException
{
    public MidiImportPortMappingRequiredException(IEnumerable<byte> sourcePorts)
        : base("The MIDI file uses Port values outside Midora's 1..16 Port range and requires an explicit one-to-one Port mapping review.")
    {
        SourcePorts = sourcePorts.Distinct().Order().ToArray();
    }

    public IReadOnlyList<byte> SourcePorts { get; }
    internal IReadOnlyList<MidiImportRoute> Routes { get; init; } = [];
}

public static partial class MidiProjectImportService
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Encoding StrictWindows31J =
        CodePagesEncodingProvider.Instance.GetEncoding(
            932,
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback)
        ?? throw new InvalidOperationException("Windows-31J encoding is unavailable.");
    private static ReadOnlySpan<byte> RolandGsChannel10NormalPart =>
        [0x41, 0x10, 0x42, 0x12, 0x40, 0x10, 0x15, 0x00, 0x1b, 0xf7];
    private static ReadOnlySpan<byte> YamahaXgChannel10NormalPart =>
        [0x43, 0x10, 0x4c, 0x08, 0x09, 0x07, 0x00, 0xf7];

    public static MidiProjectImportResult Import(
        ReadOnlySpan<byte> file,
        string projectName,
        IReadOnlyDictionary<byte, byte>? zeroBasedPortMapping = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(projectName);
        var plan = new PreparedMidiImport(null, file, cancellationToken, null);
        return plan.Import(projectName, file, zeroBasedPortMapping, cancellationToken, null);
    }

    private static Dictionary<byte, byte> ValidatePortMap(
        IReadOnlyList<byte> sourcePorts,
        IReadOnlyList<StreamingBucket> buckets,
        IReadOnlyDictionary<byte, byte>? requested)
    {
        byte[] outOfRange = sourcePorts.Where(value => value > 15).ToArray();
        if (outOfRange.Length != 0 && requested is null)
        {
            throw new MidiImportPortMappingRequiredException(sourcePorts)
            {
                Routes = buckets.Where(b => b.HasAddress).Select(b => new MidiImportRoute(b.Key.SourceTrackIndex,
                    b.Key.SourcePort, b.Key.Channel, b.Track.AcceptedMetadata?.RootName)).ToArray()
            };
        }
        Dictionary<byte, byte> result = [];
        foreach (byte source in sourcePorts)
        {
            byte target = requested is not null && requested.TryGetValue(source, out byte mapped)
                ? mapped
                : source;
            if (target > 15)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(requested),
                    "Every imported MIDI Port must map to a Midora Port in the range 1..16.");
            }
            result.Add(source, target);
        }
        if (result.Values.Distinct().Count() != result.Count)
        {
            throw new ArgumentException(
                "MIDI import Port mapping must be one-to-one; source Ports cannot be silently merged.",
                nameof(requested));
        }
        return result;
    }

    private static void ImportMarker(
        MidoraProject project,
        StreamedStandardMidiFileEvent value,
        int trackIndex,
        ref int windows31JCount,
        ref ImportedTextLocation? firstWindows31J,
        ref int invalidCount,
        ref ImportedTextLocation? firstInvalid)
    {
        ImportedTextLocation location = new(trackIndex, value.SourceByteOffset, value.Tick);
        if (!TryDecodeImportedText(
                value.Data.Span,
                out string marker,
                out ImportedTextEncoding encoding))
        {
            invalidCount++;
            firstInvalid ??= location;
            return;
        }

        if (encoding == ImportedTextEncoding.Windows31J)
        {
            windows31JCount++;
            firstWindows31J ??= location;
        }
        project.Conductor.Markers.Add(new(project, value.Tick, marker));
    }

    private static bool TryDecodeImportedText(
        ReadOnlySpan<byte> value,
        out string result,
        out ImportedTextEncoding encoding)
    {
        try
        {
            result = StrictUtf8.GetString(value);
            encoding = ImportedTextEncoding.Utf8;
            return true;
        }
        catch (DecoderFallbackException)
        {
        }

        try
        {
            result = StrictWindows31J.GetString(value);
            encoding = ImportedTextEncoding.Windows31J;
            return true;
        }
        catch (DecoderFallbackException)
        {
            result = string.Empty;
            encoding = default;
            return false;
        }
    }

    private static void AppendMarkerEncodingDiagnostics(
        ICollection<MidiProjectImportDiagnostic> diagnostics,
        int windows31JCount,
        ImportedTextLocation? firstWindows31J,
        int invalidCount,
        ImportedTextLocation? firstInvalid)
    {
        if (windows31JCount != 0)
        {
            ImportedTextLocation first = firstWindows31J
                ?? throw new InvalidOperationException(
                    "A Windows-31J Marker count has no source location.");
            diagnostics.Add(new(
                "MIDORA-MIDI-IMPORT-WINDOWS-31J-MARKER",
                DiagnosticSeverity.Info,
                $"Decoded {windows31JCount} non-UTF-8 Marker Meta event(s) as "
                + "Windows-31J (code page 932). MIDI export will encode the imported text as UTF-8.",
                first.SourceTrackIndex,
                first.SourceByteOffset,
                first.Tick));
        }
        if (invalidCount != 0)
        {
            ImportedTextLocation first = firstInvalid
                ?? throw new InvalidOperationException(
                    "An invalid Marker count has no source location.");
            diagnostics.Add(new(
                "MIDORA-MIDI-IMPORT-INVALID-MARKER",
                DiagnosticSeverity.Warning,
                $"Discarded {invalidCount} Marker Meta event(s) whose payload was neither "
                + "strict UTF-8 nor valid Windows-31J; the remaining MIDI content was imported.",
                first.SourceTrackIndex,
                first.SourceByteOffset,
                first.Tick));
        }
    }

    private static string FormatBpm(decimal value) =>
        value.ToString("0.######", CultureInfo.InvariantCulture);

    private static void AppendConductorDuplicateDiagnostic(
        ICollection<MidiProjectImportDiagnostic> diagnostics,
        string codeStem,
        string displayName,
        int duplicateCount,
        int conflictingCount,
        int tickCount,
        ImportedConductorDuplicate? firstDuplicate)
    {
        if (duplicateCount == 0) return;
        ImportedConductorDuplicate first = firstDuplicate
            ?? throw new InvalidOperationException(
                $"A duplicate {displayName} count has no source event.");
        diagnostics.Add(new(
            $"MIDORA-MIDI-IMPORT-DUPLICATE-{codeStem}",
            conflictingCount == 0 ? DiagnosticSeverity.Info : DiagnosticSeverity.Warning,
            $"Resolved {duplicateCount} duplicate {displayName} event(s) at {tickCount} tick position(s) "
            + "by retaining the last event in source MTrk/event order. "
            + (conflictingCount == 0
                ? "All discarded duplicates had the same value."
                : $"{conflictingCount} discarded event(s) conflicted with the value retained at their tick."),
            first.SourceTrackIndex,
            first.SourceByteOffset,
            first.Tick));
    }

    private static bool TryParseMidoraMetadata(
        ReadOnlySpan<byte> data,
        out MidoraTrackMetadata? metadata)
    {
        metadata = null;
        const int v1FixedLength = 6 + 1 + 8 + 8 + 4 + 4 + 1 + 1 + 2;
        const int v2FixedLength = v1FixedLength + 2;
        if (data.Length < 7 || !data[..6].SequenceEqual("MIDORA"u8))
        {
            return false;
        }
        int offset = 6;
        byte version = data[offset++];
        int fixedLength = version switch
        {
            1 => v1FixedLength,
            2 => v2FixedLength,
            3 => v1FixedLength + 1,
            _ => int.MaxValue
        };
        if (data.Length < fixedLength)
        {
            return false;
        }
        long rootId = BinaryPrimitives.ReadInt64LittleEndian(data[offset..]);
        offset += 8;
        long trackId = BinaryPrimitives.ReadInt64LittleEndian(data[offset..]);
        offset += 8;
        int rootOrder = BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
        offset += 4;
        int trackOrder = BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
        offset += 4;
        MidiChannelRootRoutingMode routing = (MidiChannelRootRoutingMode)data[offset++];
        MidiChannelMode channelMode = (MidiChannelMode)data[offset++];
        byte? sourcePort = null;
        byte? sourceChannel = null;
        if (version == 2)
        {
            sourcePort = data[offset++];
            sourceChannel = data[offset++];
        }
        // v3 has an explicit kind, not a pair of reserved address bytes.
        else if (version == 3 && (data[offset++] != 1 || routing != MidiChannelRootRoutingMode.Auto))
            return false;
        ushort nameLength = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
        offset += 2;
        if (rootId <= 0
            || trackId <= 0
            || rootOrder < 0
            || trackOrder < 0
            || !Enum.IsDefined(routing)
            || !Enum.IsDefined(channelMode)
            || sourcePort > 15
            || sourceChannel > 15
            || data.Length - offset != nameLength)
        {
            return false;
        }
        try
        {
            string rootName = StrictUtf8.GetString(data.Slice(offset, nameLength));
            if (string.IsNullOrWhiteSpace(rootName) || rootName != rootName.Trim()) return false;
            metadata = new(
                version,
                rootId,
                trackId,
                rootOrder,
                trackOrder,
                routing,
                channelMode,
                sourcePort,
                sourceChannel,
                rootName);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private enum ImportedTextEncoding
    {
        Utf8,
        Windows31J
    }

    private readonly record struct ImportedTextLocation(
        int SourceTrackIndex,
        long SourceByteOffset,
        long Tick);

    private readonly record struct ImportedTempo(
        long Tick,
        int MicrosecondsPerQuarterNote,
        decimal BeatsPerMinute,
        int SourceTrackIndex,
        long SourceOrder,
        long SourceByteOffset);

    private readonly record struct ImportedTimeSignature(
        long Tick,
        int Numerator,
        int Denominator,
        int SourceTrackIndex,
        long SourceOrder,
        long SourceByteOffset);

    private readonly record struct ImportedKeySignature(
        long Tick,
        int SharpsFlats,
        bool IsMinor,
        int SourceTrackIndex,
        long SourceOrder,
        long SourceByteOffset);

    private readonly record struct ImportedConductorDuplicate(
        long Tick,
        int SourceTrackIndex,
        long SourceByteOffset);

    private sealed record MidoraTrackMetadata(
        byte Version,
        long SourceRootId,
        long SourceTrackId,
        int RootOrder,
        int TrackOrder,
        MidiChannelRootRoutingMode RoutingMode,
        MidiChannelMode ChannelMode,
        byte? SourcePort,
        byte? SourceChannel,
        string RootName);
}
