using System.Numerics;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.MidiExport;

public static class CanonicalMidiFileExporter
{
    private const byte ReverbSendController = 91;
    private const byte ChorusSendController = 93;
    private static ReadOnlySpan<byte> RolandGsChannel10NormalPart =>
        [0x41, 0x10, 0x42, 0x12, 0x40, 0x10, 0x15, 0x00, 0x1b, 0xf7];
    private static ReadOnlySpan<byte> YamahaXgChannel10NormalPart =>
        [0x43, 0x10, 0x4c, 0x08, 0x09, 0x07, 0x00, 0xf7];

    public static MidiExportEncodingResult EncodeWholeProject(WholeProjectMidiEncodingRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request.CompiledResult);
        ArgumentNullException.ThrowIfNull(request.ConductorTrackName);
        ArgumentNullException.ThrowIfNull(request.LogicalTracks);

        return EncodeCore(
            request.CompiledResult,
            request.ConductorTrackName,
            request.LogicalTracks,
            includedPort: null,
            perPort: false, cancellationToken);
    }

    public static MidiExportEncodingResult EncodePort(PortMidiEncodingRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request.CompiledResult);
        ArgumentNullException.ThrowIfNull(request.ConductorTrackName);
        ArgumentNullException.ThrowIfNull(request.LogicalTracks);
        if (request.ZeroBasedOriginalPort > 15)
        {
            throw new ArgumentOutOfRangeException(nameof(request.ZeroBasedOriginalPort));
        }

        return EncodeCore(
            request.CompiledResult,
            request.ConductorTrackName,
            request.LogicalTracks,
            request.ZeroBasedOriginalPort,
            perPort: true, cancellationToken);
    }

    private static MidiExportEncodingResult EncodeCore(
        CanonicalCompiledResult compiledResult,
        string conductorTrackName,
        IReadOnlyList<MidiExportLogicalTrackLayout> logicalTracks,
        byte? includedPort,
        bool perPort,
        CancellationToken cancellationToken)
    {
        List<MidiExportDiagnostic> diagnostics = [];
        try
        {
            ValidateCompiledResult(compiledResult, diagnostics);
            StandardMidiFile.ValidateEncodingHeader(compiledResult.TicksPerQuarterNote, 1);
            Dictionary<MidoraId, MidiExportLogicalTrackLayout> layouts =
                BuildLayoutIndex(logicalTracks, diagnostics);
            Dictionary<MidiExportChannelUnit, string> unitTrackNames =
                BuildUnitTrackNameIndex(logicalTracks, diagnostics);
            if (diagnostics.Count != 0) return Failure(diagnostics);

            long duration = checked(compiledResult.EndTick - compiledResult.StartTick);
            StandardMidiFileTrack conductor = BuildConductorTrack(
                compiledResult,
                conductorTrackName,
                duration);
            List<StandardMidiFileTrackSource> tracks =
            [
                new(conductor.EndTick, conductor.Events, conductorTrackName)
            ];
            List<SourceReference> sources = [default];

            CanonicalSmfTrackDescriptor[] pureDescriptors = compiledResult.SmfTracks.ToArray()
                .Where(value => value.Kind == CanonicalSmfTrackKind.PureMidiTrack)
                .OrderBy(value => value.SourceTrackOrder)
                .ToArray();
            HashSet<MidoraId> pureTrackIds = pureDescriptors
                .Select(value => value.ExportTrackId)
                .ToHashSet();

            HashSet<MidiExportChannelUnit> allUnits = [];
            HashSet<MidiExportChannelUnit> usedUnits = [];
            Dictionary<MidiExportChannelUnit, SourceReference> unitSources = [];
            Dictionary<MidiExportChannelUnit, BankSequence> bankState = [];
            Dictionary<MidiExportChannelUnit, TerminalUnit>? terminal = null;
            foreach (CanonicalMidiEvent value in compiledResult.EnumerateResidentAndLogicalEvents(cancellationToken))
            {
                bool isPure = MidiExportFileLayout.IsPure(value, pureTrackIds);
                ValidateCanonicalEvent(compiledResult, value, diagnostics, isPure);
                if (isPure) continue;
                MidiExportChannelUnit unit = new(value.ZeroBasedPort, value.ZeroBasedChannel);
                allUnits.Add(unit);
                if (perPort && value.ZeroBasedPort != includedPort) continue;
                if (value.Source.TrackId == default && value.Tick == compiledResult.EndTick
                    && value.IsAllocationCleanup
                    && value.Source.Origin is SourceOrigin.ProjectResetDefaults or SourceOrigin.CompilerBoundaryCleanup)
                {
                    // Whole Project / Per Port have one output track per Unit,
                    // even when several logical tracks share its allocation.
                    terminal ??= TerminalUnits(compiledResult, layouts, cancellationToken);
                    if (!terminal.TryGetValue(unit, out var owner) || !owner.Consistent)
                    {
                        diagnostics.Add(new("MIDORA-MIDI-EXPORT-OWNER", MidiExportDiagnosticCategory.CanonicalConsistency,
                            "A final Reset must belong to one active Logical Unit allocation.", value.Source));
                        continue;
                    }
                    if (!owner.InLayout || !unitTrackNames.ContainsKey(unit))
                    {
                        diagnostics.Add(new("MIDORA-MIDI-EXPORT-UNIT-LAYOUT", MidiExportDiagnosticCategory.Encoding,
                            "The frozen layout does not cover all owners of the final Reset.", value.Source));
                        continue;
                    }
                    unitSources.TryAdd(unit, value.Source);
                }
                else
                {
                    MidoraId ownerTrackId = ResolveTrackId(compiledResult, value, diagnostics);
                    if (ownerTrackId == default)
                        continue;
                    if (!layouts.TryGetValue(ownerTrackId, out MidiExportLogicalTrackLayout? ownerLayout))
                    {
                        diagnostics.Add(new(
                            "MIDORA-MIDI-EXPORT-TRACK-LAYOUT",
                            MidiExportDiagnosticCategory.CanonicalConsistency,
                            $"Canonical event references Track {ownerTrackId}, but the export layout does not contain it.",
                            value.Source));
                        continue;
                    }
                    if (!ownerLayout.EventTrackNamesByUnit.ContainsKey(unit) || !unitTrackNames.ContainsKey(unit))
                    {
                        diagnostics.Add(new(
                            "MIDORA-MIDI-EXPORT-UNIT-LAYOUT",
                            MidiExportDiagnosticCategory.Encoding,
                            $"The frozen layout does not contain Port {unit.ZeroBasedPort + 1}, Channel {unit.ZeroBasedChannel + 1}.",
                            value.Source));
                        continue;
                    }
                    unitSources.TryAdd(unit, new SourceReference(TrackId: ownerTrackId));
                }
                usedUnits.Add(unit);
                if (BankSequence.IsTimbre(value.Message) || value.IsPendingBankRestore)
                {
                    var sequence = bankState.GetValueOrDefault(unit);
                    if (!sequence.Accept(value.Tick, value.Message, value.Role,
                        value.IsPendingBankRestore, value.IsAllocationCleanup))
                        diagnostics.Add(BankOrderFailure(value.Source));
                    bankState[unit] = sequence;
                }
            }
            if (diagnostics.Count != 0) return Failure(diagnostics);
            if (perPort)
            {
                var files = new MidiExportFileLayout(pureDescriptors, allUnits);
                pureDescriptors = pureDescriptors.Where(t => files.Includes(t, includedPort)).ToArray();
            }
            if (perPort && usedUnits.Count == 0 && pureDescriptors.Length == 0)
            {
                diagnostics.Add(new(
                    "MIDORA-MIDI-EXPORT-UNUSED-PORT",
                    MidiExportDiagnosticCategory.Encoding,
                    "Per-Port export does not create a file for a Port with no canonical events."));
                return Failure(diagnostics);
            }

            StandardMidiFile.ValidateEncodingHeader(compiledResult.TicksPerQuarterNote,
                checked(1 + pureDescriptors.Length + usedUnits.Count));
            foreach (CanonicalSmfTrackDescriptor descriptor in pureDescriptors)
            {
                cancellationToken.ThrowIfCancellationRequested();
                tracks.Add(BuildPureMidiTrackSource(
                    compiledResult,
                    descriptor with
                    {
                        Name = MidiExportFileLayout.PureTrackName(descriptor.Name, descriptor.SourceTrackOrder + 1)
                    },
                    includedPort.HasValue, cancellationToken));
                sources.Add(new(PureMidiTrackId: descriptor.SourceTrackId,
                    MidiChannelRootId: descriptor.MidiChannelRootId, ExportTrackId: descriptor.ExportTrackId));
            }
            foreach (MidiExportChannelUnit unit in usedUnits
                .OrderBy(value => value.ZeroBasedPort)
                .ThenBy(value => value.ZeroBasedChannel))
            {
                tracks.Add(new StandardMidiFileTrackSource(
                    duration,
                    EnumerateLogicalUnitEvents(compiledResult, unit, includedPort.HasValue ? (byte)0 : unit.ZeroBasedPort,
                        unitTrackNames[unit], cancellationToken), unitTrackNames[unit]));
                sources.Add(unitSources[unit]);
            }
            if (diagnostics.Count != 0) return Failure(diagnostics);

            return new MidiExportEncodingResult(
                (output, token, progress) => StandardMidiFile.WriteType1(
                    output,
                    compiledResult.TicksPerQuarterNote,
                    tracks, token, progress),
                [], sources, compiledResult.StartTick);
        }
        catch (Exception exception) when (exception is MidoraMidiException
            or ArgumentException
            or OverflowException
            or System.Text.EncoderFallbackException)
        {
            diagnostics.Add(MidiExportEncodingErrors.FromException(exception));
            return Failure(diagnostics);
        }
    }

    private static StandardMidiFileTrackSource BuildPureMidiTrackSource(
        CanonicalCompiledResult compiled,
        CanonicalSmfTrackDescriptor descriptor,
        bool normalizePort, CancellationToken cancellationToken = default) => new(
            descriptor.EndTick,
            EnumeratePureMidiTrackEvents(compiled, descriptor, normalizePort, cancellationToken), descriptor.Name);

    private static IEnumerable<StandardMidiFileEvent> EnumeratePureMidiTrackEvents(
        CanonicalCompiledResult compiled,
        CanonicalSmfTrackDescriptor descriptor,
        bool normalizePort, CancellationToken cancellationToken = default)
    {
        yield return StandardMidiFileEvent.Text(
            0,
            StandardMidiFile.TrackNameMetaType,
            descriptor.Name);
        if (descriptor.Unit is not { } unit)
        {
            if (descriptor.RoutingMode != MidiChannelRootRoutingMode.Auto || descriptor.EndTick != 0)
                throw new MidoraMidiException("An unassigned SMF track must be an empty Auto member.");
            yield return StandardMidiFileEvent.Meta(0, 0x7f, BuildMidoraTrackMetadata(descriptor, null));
            yield break;
        }
        byte outputPort = normalizePort ? (byte)0 : unit.ZeroBasedPort;
        yield return StandardMidiFileEvent.Meta(
            0,
            StandardMidiFile.MidiPortMetaType,
            [outputPort]);
        yield return StandardMidiFileEvent.Meta(
            0,
            0x7f,
            BuildMidoraTrackMetadata(descriptor, new(outputPort, unit.ZeroBasedChannel)));
        foreach (var value in InitializationEvents(unit.ZeroBasedChannel, descriptor.ChannelMode))
            yield return value;

        IEnumerable<CanonicalSmfTrackChannelEvent> channelSource = compiled
            .QuerySmfTrackChannelEventPages(descriptor.ExportTrackId, cancellationToken)
            .SelectMany(value => value.Items);
        IEnumerable<CanonicalOpaqueMidiEvent> opaqueSource = compiled
            .QuerySmfTrackOpaqueEventPages(descriptor.ExportTrackId, cancellationToken)
            .SelectMany(value => value.Items);
        using IEnumerator<CanonicalSmfTrackChannelEvent> channel = channelSource.GetEnumerator();
        using IEnumerator<CanonicalOpaqueMidiEvent> opaque = opaqueSource.GetEnumerator();
        bool hasChannel = channel.MoveNext();
        bool hasOpaque = opaque.MoveNext();
        BankSequence sequence = default;
        while (hasChannel || hasOpaque)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool takeChannel = !hasOpaque || hasChannel && CompareSmf(channel.Current, opaque.Current) <= 0;
            if (takeChannel)
            {
                CanonicalSmfTrackChannelEvent value = channel.Current;
                ValidatePagedPureMidiEvent(compiled, descriptor, value);
                // Raw events can intentionally use any order. Only validate
                // compiler-generated groups, in the existing streaming pass.
                if (value.Role != CanonicalEventRole.DirectMidi &&
                    !sequence.Accept(value.Tick, value.Message, value.Role, value.IsPendingBankRestore, false))
                {
                    var failure = BankOrderFailure(new(PureMidiTrackId: descriptor.SourceTrackId,
                        MidiChannelRootId: descriptor.MidiChannelRootId, ExportTrackId: value.ExportTrackId,
                        Tick: value.Tick, DirectMidiObjectId: value.SourceObjectId));
                    throw new MidiExportEncodingException(failure, new MidoraMidiException(failure.Message));
                }
                long tick = checked(value.Tick - compiled.StartTick);
                yield return StandardMidiFileEvent.ChannelVoice(tick, value.Message);
                hasChannel = channel.MoveNext();
            }
            else
            {
                CanonicalOpaqueMidiEvent value = opaque.Current;
                long tick = checked(value.Tick - compiled.StartTick);
                if (tick < 0 || tick > descriptor.EndTick)
                {
                    throw new MidoraMidiException(
                        $"Pure MIDI Track {descriptor.ExportTrackId} contains an opaque event outside its frozen Track range.");
                }
                yield return value.Kind switch
                {
                    OpaqueMidiEventKind.Meta => StandardMidiFileEvent.Meta(
                        tick, value.MetaType, value.Payload.Span),
                    OpaqueMidiEventKind.SystemExclusive => StandardMidiFileEvent.SystemExclusive(
                        tick, value.Payload.Span),
                    OpaqueMidiEventKind.SystemExclusiveContinuation => StandardMidiFileEvent.SystemExclusive(
                        tick, value.Payload.Span, continuation: true),
                    _ => throw new MidoraMidiException(
                        $"Unknown opaque MIDI event kind {value.Kind}.")
                };
                hasOpaque = opaque.MoveNext();
            }
        }
    }

    private static int CompareSmf(
        CanonicalSmfTrackChannelEvent channel,
        CanonicalOpaqueMidiEvent opaque)
    {
        int value = channel.Tick.CompareTo(opaque.Tick);
        if (value != 0) return value;
        return CanonicalMidiOrdering.OpaqueBeforeChannel(opaque.StableOrder, channel) ? 1 : -1;
    }

    private static void ValidatePagedPureMidiEvent(
        CanonicalCompiledResult compiled,
        CanonicalSmfTrackDescriptor descriptor,
        CanonicalSmfTrackChannelEvent value)
    {
        long tick = checked(value.Tick - compiled.StartTick);
        if (value.ExportTrackId != descriptor.ExportTrackId
            || descriptor.Unit is not { } unit
            || value.ZeroBasedPort != unit.ZeroBasedPort
            || value.ZeroBasedChannel != unit.ZeroBasedChannel
            || tick < 0
            || tick > descriptor.EndTick
            || !value.Message.IsChannelVoiceMessage
            || value.Message.ChannelNumber != unit.ZeroBasedChannel)
        {
            throw new MidoraMidiException(
                $"Pure MIDI Track {descriptor.ExportTrackId} contains an inconsistent canonical channel event.");
        }
    }

    internal static int ConvertTempoToMicrosecondsPerQuarterNote(decimal beatsPerMinute)
    {
        if (beatsPerMinute <= 0)
        {
            throw new MidoraMidiException("Tempo BPM must be greater than zero.");
        }
        decimal exact = 60_000_000m / beatsPerMinute;
        return RoundTempoMicrosecondsPerQuarterNote(exact);
    }

    internal static int RoundTempoMicrosecondsPerQuarterNote(decimal exact)
    {
        decimal rounded = decimal.Round(exact, 0, MidpointRounding.AwayFromZero);
        if (rounded is < 1m or > 16_777_215m)
        {
            throw new MidoraMidiException(
                $"Set Tempo value {exact} cannot be represented by the 24-bit SMF field.");
        }
        return decimal.ToInt32(rounded);
    }

    private static void ValidateCompiledResult(
        CanonicalCompiledResult compiled,
        List<MidiExportDiagnostic> diagnostics)
    {
        if (compiled.Purpose != CompilationPurpose.MidiExport)
        {
            diagnostics.Add(new(
                "MIDORA-MIDI-EXPORT-CONTEXT",
                MidiExportDiagnosticCategory.CanonicalConsistency,
                "MIDI export only accepts a dedicated MidiExport CompileContext result."));
        }
        if (!compiled.IsConsumable || compiled.IsPartial)
        {
            diagnostics.Add(new(
                "MIDORA-MIDI-EXPORT-NOT-CONSUMABLE",
                MidiExportDiagnosticCategory.CanonicalConsistency,
                "MIDI export cannot consume a failed, partial, or otherwise non-consumable canonical result."));
        }
        if (compiled.StartTick < 0 || compiled.EndTick < compiled.StartTick)
        {
            diagnostics.Add(new(
                "MIDORA-MIDI-EXPORT-RANGE",
                MidiExportDiagnosticCategory.CanonicalConsistency,
                "The canonical export range is invalid."));
        }
    }

    private static Dictionary<MidoraId, MidiExportLogicalTrackLayout> BuildLayoutIndex(
        IReadOnlyList<MidiExportLogicalTrackLayout> source,
        List<MidiExportDiagnostic> diagnostics)
    {
        Dictionary<MidoraId, MidiExportLogicalTrackLayout> result = [];
        foreach (MidiExportLogicalTrackLayout? value in source)
        {
            if (value is null)
            {
                diagnostics.Add(new(
                    "MIDORA-MIDI-EXPORT-TRACK-LAYOUT",
                    MidiExportDiagnosticCategory.Encoding,
                    "The MIDI export Track layout cannot contain null."));
                continue;
            }
            if (!result.TryAdd(value.TrackId, value))
            {
                diagnostics.Add(new(
                    "MIDORA-MIDI-EXPORT-TRACK-LAYOUT",
                    MidiExportDiagnosticCategory.Encoding,
                    $"The MIDI export Track layout contains duplicate Track ID {value.TrackId}."));
            }
        }
        return result;
    }

    private static Dictionary<MidiExportChannelUnit, string> BuildUnitTrackNameIndex(
        IReadOnlyList<MidiExportLogicalTrackLayout> source,
        List<MidiExportDiagnostic> diagnostics)
    {
        Dictionary<MidiExportChannelUnit, string> result = [];
        foreach (MidiExportLogicalTrackLayout? layout in source)
        {
            if (layout is null)
            {
                continue;
            }
            foreach ((MidiExportChannelUnit unit, string trackName) in layout.EventTrackNamesByUnit)
            {
                if (result.TryGetValue(unit, out string? existingTrackName))
                {
                    if (!string.Equals(existingTrackName, trackName, StringComparison.Ordinal))
                    {
                        diagnostics.Add(new(
                            "MIDORA-MIDI-EXPORT-UNIT-LAYOUT",
                            MidiExportDiagnosticCategory.Encoding,
                            $"Port {unit.ZeroBasedPort + 1}, Channel {unit.ZeroBasedChannel + 1} has conflicting MIDI Track Names in the frozen layout."));
                    }
                    continue;
                }
                result.Add(unit, trackName);
            }
        }
        return result;
    }

    private static StandardMidiFileTrack BuildConductorTrack(
        CanonicalCompiledResult compiled,
        string trackName,
        long duration)
    {
        List<(long Tick, int KindOrder, MidoraId StableId, StandardMidiFileEvent Event)> timed = [];
        foreach (CanonicalTempo value in compiled.Conductor.Tempos)
        {
            int microseconds = ConvertTempoToMicrosecondsPerQuarterNote(value.BeatsPerMinute);
            timed.Add((
                RelativeTick(compiled, value.Tick),
                0,
                value.SourceId,
                StandardMidiFileEvent.Meta(
                    RelativeTick(compiled, value.Tick),
                    StandardMidiFile.SetTempoMetaType,
                    [
                        (byte)((microseconds >> 16) & 0xff),
                        (byte)((microseconds >> 8) & 0xff),
                        (byte)(microseconds & 0xff)
                    ])));
        }
        foreach (CanonicalTimeSignature value in compiled.Conductor.TimeSignatures)
        {
            if (value.Numerator is < 1 or > 99
                || value.Denominator is not (1 or 2 or 4 or 8 or 16 or 32 or 64))
            {
                throw new MidoraMidiException(
                    $"Time Signature {value.Numerator}/{value.Denominator} cannot be encoded in SMF.");
            }
            int exponent = BitOperations.TrailingZeroCount(checked((uint)value.Denominator));
            timed.Add((
                RelativeTick(compiled, value.Tick),
                1,
                value.SourceId,
                StandardMidiFileEvent.Meta(
                    RelativeTick(compiled, value.Tick),
                    StandardMidiFile.TimeSignatureMetaType,
                    [checked((byte)value.Numerator), checked((byte)exponent), 24, 8])));
        }
        foreach (CanonicalKeySignature value in compiled.Conductor.KeySignatures)
        {
            if (value.SharpsFlats is < -7 or > 7)
            {
                throw new MidoraMidiException(
                    $"Key Signature sf value {value.SharpsFlats} is outside the SMF range -7..7.");
            }
            timed.Add((
                RelativeTick(compiled, value.Tick),
                2,
                value.SourceId,
                StandardMidiFileEvent.Meta(
                    RelativeTick(compiled, value.Tick),
                    StandardMidiFile.KeySignatureMetaType,
                    [unchecked((byte)(sbyte)value.SharpsFlats), value.IsMinor ? (byte)1 : (byte)0])));
        }
        foreach (CanonicalMarker value in compiled.Conductor.Markers)
        {
            timed.Add((
                RelativeTick(compiled, value.Tick),
                3,
                value.Id,
                StandardMidiFileEvent.Text(
                    RelativeTick(compiled, value.Tick),
                    StandardMidiFile.MarkerMetaType,
                    value.Name)));
        }

        List<StandardMidiFileEvent> events =
            [StandardMidiFileEvent.Text(0, StandardMidiFile.TrackNameMetaType, trackName)];
        events.AddRange(timed
            .OrderBy(value => value.Tick)
            .ThenBy(value => value.KindOrder)
            .ThenBy(value => value.StableId)
            .Select(value => value.Event));
        return new(duration, events);
    }

    private static IEnumerable<StandardMidiFileEvent> EnumerateLogicalUnitEvents(
        CanonicalCompiledResult compiled, MidiExportChannelUnit unit, byte port, string trackName,
        CancellationToken cancellationToken)
    {
        yield return StandardMidiFileEvent.Text(0, StandardMidiFile.TrackNameMetaType, trackName);
        yield return StandardMidiFileEvent.Meta(0, StandardMidiFile.MidiPortMetaType, [port]);
        foreach (var value in InitializationEvents(unit.ZeroBasedChannel, MidiChannelMode.Melodic))
            yield return value;
        foreach (CanonicalMidiEvent value in compiled.EnumerateResidentAndLogicalUnitEvents(
            unit.ZeroBasedPort, unit.ZeroBasedChannel, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (value.Source.PureMidiTrackId != default || value.Source.MidiChannelRootId != default) continue;
            yield return StandardMidiFileEvent.ChannelVoice(checked(value.Tick - compiled.StartTick), value.Message);
        }
    }

    private static MidiExportDiagnostic BankOrderFailure(SourceReference source) => new(
        "MIDORA-MIDI-EXPORT-BANK-ORDER", MidiExportDiagnosticCategory.CanonicalConsistency,
        "Each prepared timbre must follow CC0, CC32, Program Change order. Only pending Bank may follow a restored Program.", source);

    private enum BankGroup : byte { Restore, Pending, Cleanup, Baseline, Activation, Terminal }

    // A CC0 in a fresh activation is legal after a restored Program. A CC0
    // simply belonging to another source role in that activation is not.
    private struct BankSequence
    {
        private long _tick;
        private BankGroup _group;
        private int _last;

        public static bool IsTimbre(MidiMessage message) => message.MessageType == MidiMessageType.ProgramChange
            || message.MessageType == MidiMessageType.ControlChange && message.Byte1 is 0 or 32;

        public bool Accept(long tick, MidiMessage message, CanonicalEventRole role, bool pending, bool cleanup)
        {
            if (!IsTimbre(message)) return !pending;
            int component = message.MessageType == MidiMessageType.ProgramChange ? 3 : message.Byte1 == 0 ? 1 : 2;
            BankGroup group = role switch
            {
                CanonicalEventRole.RangeRestore => pending ? BankGroup.Pending : BankGroup.Restore,
                CanonicalEventRole.Reset => cleanup ? BankGroup.Cleanup : BankGroup.Baseline,
                CanonicalEventRole.RootBoundaryCleanup => BankGroup.Terminal,
                _ => BankGroup.Activation
            };
            if (pending && (group != BankGroup.Pending || component == 3 || _tick != tick
                || !(_group == BankGroup.Restore && _last == 3 || _group == BankGroup.Pending)))
                return false;
            if (tick == _tick && (group < _group || group == _group && component <= _last))
                return false;
            (_tick, _group, _last) = (tick, group, component);
            return true;
        }
    }

    internal static SmfTrackInitialization Initialization(byte channel, MidiChannelMode mode) => new(
        channel == 9 && mode == MidiChannelMode.Melodic,
        MidiMessage.ControlChange(channel, ReverbSendController, 0),
        MidiMessage.ControlChange(channel, ChorusSendController, 0));

    private static IEnumerable<StandardMidiFileEvent> InitializationEvents(byte channel, MidiChannelMode mode)
    {
        var prefix = Initialization(channel, mode);
        if (prefix.NormalPart)
        {
            yield return StandardMidiFileEvent.SystemExclusive(0, RolandGsChannel10NormalPart);
            yield return StandardMidiFileEvent.SystemExclusive(0, YamahaXgChannel10NormalPart);
        }
        yield return StandardMidiFileEvent.ChannelVoice(0, prefix.Reverb);
        yield return StandardMidiFileEvent.ChannelVoice(0, prefix.Chorus);
    }

    private static readonly System.Text.UTF8Encoding StrictUtf8 = new(false, true);

    private static byte[] BuildMidoraTrackMetadata(
        CanonicalSmfTrackDescriptor descriptor,
        CanonicalSmfUnit? outputUnit)
    {
        byte[] name = StrictUtf8.GetBytes(descriptor.MidiChannelRootName);
        if (name.Length > ushort.MaxValue)
        {
            throw new MidoraMidiException("MIDI Channel Root name is too long for Midora private metadata.");
        }
        using MemoryStream output = new();
        using BinaryWriter writer = new(output, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write("MIDORA"u8);
        writer.Write(outputUnit.HasValue ? (byte)2 : (byte)3);
        writer.Write(descriptor.MidiChannelRootId.Value);
        writer.Write(descriptor.SourceTrackId.Value);
        writer.Write(descriptor.MidiChannelRootOrder);
        writer.Write(descriptor.SourceTrackOrder);
        writer.Write((byte)descriptor.RoutingMode);
        writer.Write((byte)descriptor.ChannelMode);
        if (outputUnit is { } unit)
        {
            writer.Write(unit.ZeroBasedPort);
            writer.Write(unit.ZeroBasedChannel);
        }
        else writer.Write((byte)1); // v3: explicitly unassigned, no Port/Channel fields.
        writer.Write(checked((ushort)name.Length));
        writer.Write(name);
        return output.ToArray();
    }

    private static void ValidateCanonicalEvent(
        CanonicalCompiledResult compiled,
        CanonicalMidiEvent value,
        List<MidiExportDiagnostic> diagnostics,
        bool isPureMidi)
    {
        MidiMessage message = value.Message;
        if (value.Tick < compiled.StartTick || value.Tick > compiled.EndTick)
        {
            Add("Canonical MIDI event lies outside the export range.");
        }
        if (value.ZeroBasedPort > 15 || value.ZeroBasedChannel > 15
            || !message.IsChannelVoiceMessage
            || message.ChannelNumber != value.ZeroBasedChannel)
        {
            Add("Canonical MIDI routing or status/channel data is inconsistent.");
            return;
        }
        if (!isPureMidi && message.MessageType == MidiMessageType.NoteOff && message.Byte2 != 0)
        {
            Add("Canonical Note Off must use velocity 0 for MIDI export.");
        }
        if (message.MessageType == MidiMessageType.NoteOn && message.Byte2 == 0)
        {
            Add("Canonical Note On velocity 0 is not an exportable Midora Note On.");
        }
        if (!isPureMidi
            && message.MessageType == MidiMessageType.ControlChange
            && message.Byte1 is 91 or 93)
        {
            Add($"Unsupported CC{message.Byte1} reached the MIDI exporter.");
        }
        if (!isPureMidi && message.MessageType is not MidiMessageType.NoteOff
            and not MidiMessageType.NoteOn
            and not MidiMessageType.ControlChange
            and not MidiMessageType.ProgramChange
            and not MidiMessageType.PitchWheelChange)
        {
            Add($"Unknown or unsupported canonical MIDI event type {message.MessageType}.");
        }

        void Add(string messageText) => diagnostics.Add(new(
            "MIDORA-MIDI-EXPORT-CANONICAL",
            MidiExportDiagnosticCategory.CanonicalConsistency,
            messageText,
            value.Source));
    }

    private readonly record struct TerminalUnit(
        ChannelUnitAllocation First, bool Consistent, bool InLayout);

    // O(allocations) once per file, not once per channel or per controller.
    private static Dictionary<MidiExportChannelUnit, TerminalUnit> TerminalUnits(
        CanonicalCompiledResult result, Dictionary<MidoraId, MidiExportLogicalTrackLayout> layouts,
        CancellationToken cancellationToken)
    {
        Dictionary<MidiExportChannelUnit, TerminalUnit> units = [];
        foreach (ref readonly var row in result.Allocations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.MidiChannelRootId != default || row.StartTick >= result.EndTick || row.EndTick < result.EndTick)
                continue;
            MidiExportChannelUnit key = new(row.ZeroBasedPort, row.ZeroBasedChannel);
            bool valid = row.TrackId != default;
            bool covered = layouts.TryGetValue(row.TrackId, out var layout)
                && layout.EventTrackNamesByUnit.ContainsKey(key);
            if (!units.TryGetValue(key, out var previous))
                units.Add(key, new(row, valid, covered));
            else
            {
                var first = previous.First;
                valid &= first.InstanceGroupId == row.InstanceGroupId && first.SubVoiceId == row.SubVoiceId
                    && first.EventInstrumentId == row.EventInstrumentId && first.EventInstrumentUsageId == row.EventInstrumentUsageId
                    && first.StartTick == row.StartTick && first.EndTick == row.EndTick
                    && (first.TrackId == row.TrackId || row.InstanceGroupId != default && row.SubVoiceId != default
                        && row.EventInstrumentUsageId != default && row.EventInstrumentId != default);
                units[key] = new(first, valid && previous.Consistent, covered && previous.InLayout);
            }
        }
        return units;
    }

    private static MidoraId ResolveTrackId(
        CanonicalCompiledResult compiled,
        CanonicalMidiEvent value,
        List<MidiExportDiagnostic> diagnostics)
    {
        if (value.Source.TrackId != default)
        {
            return value.Source.TrackId;
        }

        // No captured CanonicalMidiEvent on the common source-owned path above.
        // Only uniqueness matters for synthetic cleanup ownership, not the
        // order of allocations or their number within the same Track.
        MidoraId candidate = default;
        bool found = false, ambiguous = false;
        foreach (ChannelUnitAllocation allocation in compiled.Allocations)
        {
            if (allocation.ZeroBasedPort != value.ZeroBasedPort
                || allocation.ZeroBasedChannel != value.ZeroBasedChannel
                || !(value.Tick == compiled.EndTick
                    ? allocation.StartTick < value.Tick && allocation.EndTick >= value.Tick
                    : allocation.StartTick <= value.Tick && allocation.EndTick > value.Tick))
                continue;
            if (found && candidate != allocation.TrackId) { ambiguous = true; break; }
            candidate = allocation.TrackId;
            found = true;
        }
        if (found && !ambiguous) return candidate;

        diagnostics.Add(new(
            "MIDORA-MIDI-EXPORT-OWNER",
            MidiExportDiagnosticCategory.CanonicalConsistency,
            !found
                ? "A generated canonical event has no resolvable Logical Track owner."
                : "A generated canonical event has more than one possible Logical Track owner.",
            value.Source));
        return default;
    }

    private static long RelativeTick(CanonicalCompiledResult compiled, long tick)
    {
        if (tick < compiled.StartTick || tick > compiled.EndTick)
        {
            throw new MidoraMidiException(
                $"Conductor event tick {tick} lies outside [{compiled.StartTick}, {compiled.EndTick}].");
        }
        return checked(tick - compiled.StartTick);
    }

    private static MidiExportEncodingResult Failure(List<MidiExportDiagnostic> diagnostics) =>
        new([], diagnostics.ToArray());

}
