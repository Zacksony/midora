using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler;

/// <summary>
/// Input is grouped by (absolute tick, file track), ordered within each file track.
/// Do not store all ticks, or all messages/pairs on a dense tick. Prefixes are only
/// needed for the first tick; even an otherwise empty routed sibling receives them.
/// </summary>
internal sealed class SmfOrderCheck
{
    private readonly TickSummary _tick = new();
    private readonly TickSummary? _fileStart;
    private readonly long _start;
    private readonly int _memberCount;
    private readonly SmfTrackInitialization _initialization;
    private MidoraId _track;
    private int _seen;
    private long _position;

    public SmfOrderCheck(long start, int memberCount, SmfTrackInitialization? initialization)
    {
        _position = _start = start;
        _memberCount = memberCount;
        if (initialization is { } prefix)
        {
            _fileStart = new();
            _initialization = prefix;
        }
    }

    public RiskSummary Canonical;
    public RiskSummary File;

    public void Channel(long position, MidoraId track, MidiMessage message)
    {
        Select(position, track);
        _tick.Accept(message);
        if (_position == _start) _fileStart?.Accept(message);
    }

    public void Mode(long position, MidoraId track, byte target, byte value, byte assignedChannel)
    {
        Select(position, track);
        _tick.Mode(target, value, target == assignedChannel);
        if (_position == _start) _fileStart?.Mode(target, value, target == assignedChannel);
    }

    private void Select(long tick, MidoraId track)
    {
        if (_position == tick && _track == track) return;
        if (_position != tick)
        {
            Finish();
            _tick.Reset();
            _position = tick;
        }
        else if (_track != default)
        {
            _tick.CommitTrack();
            if (_position == _start) _fileStart?.CommitTrack();
        }
        _track = track;
        if (_position == _start && _fileStart is not null)
        {
            _seen++;
            _fileStart.Prefix(_initialization);
        }
    }

    public void Finish()
    {
        _tick.CommitTrack();
        bool risk = _tick.HasRisk;
        if (risk) Canonical.Record(_position);
        if (_position == _start && _fileStart is not null)
        {
            _fileStart.CommitTrack();
            if (_seen < _memberCount)
            {
                // One representative suffices: identical prefixes commute.
                _fileStart.Prefix(_initialization);
                _fileStart.CommitTrack();
            }
            risk |= _fileStart.HasRisk;
        }
        if (risk) File.Record(_position);
    }

    internal struct RiskSummary
    {
        public long Count { get; private set; }
        public long FirstTick { get; private set; }

        public void Record(long tick)
        {
            if (Count++ == 0) FirstTick = tick;
        }

        public readonly CompilerDiagnostic Warning(MidiChannelRoot root) => new(
            "MIDORA2251", DiagnosticSeverity.Warning,
            FormattableString.Invariant($"MIDI Channel Root '{root.Name}': {Count} order-sensitive tick{(Count == 1 ? "" : "s")} across SMF tracks; first at project tick {FirstTick}. Players may process simultaneous events in a different order."),
            new(MidiChannelRootId: root.Id, Tick: FirstTick));
    }

    // Write-only conflicts depend on each track's FINAL write. Dependencies
    // (PC latching Bank, Note On, parameter data, etc.) can observe intermediate
    // values too. Compare one track with a union of the preceding siblings.
    private sealed class TickSummary
    {
        private const int Program = 128, Bend = 129, ChannelPressure = 130,
            KeyPressure = 131, PartMode = KeyPressure + 128, SelectorFamily = PartMode + 16;
        private const int Targets = SelectorFamily + 1;
        private readonly int[] _previous = new int[Targets];
        private readonly int[] _current = new int[Targets];
        private readonly int[] _trackTargets = new int[Targets];
        private readonly int[] _groupTargets = new int[Targets];
        private int _trackLength, _groupLength;
        private TrackFacts _earlier, _track;
        public bool HasRisk { get; private set; }

        public void Reset()
        {
            for (int i = 0; i < _groupLength; i++) _previous[_groupTargets[i]] = 0;
            _groupLength = 0;
            _earlier = default;
            HasRisk = false;
        }

        public void CommitTrack()
        {
            if (!HasRisk)
            {
                HasRisk = _earlier.DependsOn(_track) || _track.DependsOn(_earlier);
                _earlier.Union(_track);
            }
            for (int i = 0; i < _trackLength; i++)
            {
                int target = _trackTargets[i];
                int value = _current[target];
                _current[target] = 0;
                ref int prior = ref _previous[target];
                if (prior == 0)
                {
                    _groupTargets[_groupLength++] = target;
                    prior = value;
                }
                else if (prior != value) HasRisk = true;
            }
            _trackLength = 0;
            _track = default;
        }

        private void Write(int target, int value)
        {
            if (_current[target] == 0) _trackTargets[_trackLength++] = target;
            _current[target] = value + 1;
        }

        public void Prefix(SmfTrackInitialization initial)
        {
            if (initial.NormalPart)
                Mode(9, 0, true); // GS and XG both set the same part to Normal.
            Accept(initial.Reverb);
            Accept(initial.Chorus);
        }

        public void Mode(byte target, byte value, bool addressed)
        {
            if (HasRisk) return;
            Write(PartMode + target, value);
            if (!addressed) return;
            _track.PartWrites |= 1 << value;
            _track.CurrentPart = value + 1;
        }

        public void Accept(MidiMessage message)
        {
            if (HasRisk) return;
            byte a = message.Byte1;
            byte b = message.Byte2;
            switch (message.MessageType)
            {
                case MidiMessageType.NoteOff:
                case MidiMessageType.NoteOn when b == 0:
                    _track.Off |= UInt128.One << a;
                    return;
                case MidiMessageType.NoteOn:
                    _track.On |= UInt128.One << a;
                    _track.RequirePart();
                    return;
                case MidiMessageType.PolyphonicKeyPressure:
                    Write(KeyPressure + a, b);
                    _track.Pressure |= UInt128.One << a;
                    _track.Resettable = true;
                    return;
                case MidiMessageType.PitchWheelChange:
                    Write(Bend, a | b << 7);
                    _track.Resettable = true;
                    return;
                case MidiMessageType.ChannelPressure:
                    Write(ChannelPressure, a);
                    _track.Resettable = true;
                    return;
                case MidiMessageType.ProgramChange:
                    Write(Program, a);
                    _track.Program = true;
                    _track.RequirePart();
                    return;
                case MidiMessageType.ControlChange:
                    Controller(a, b);
                    return;
            }
        }


        private void Controller(byte number, byte value)
        {
            switch (number)
            {
                case 0 or 32:
                    _track.Bank = true;
                    break;
                case 120:
                case >= 123:
                    _track.Silences = true;
                    if (number >= 124)
                        Write(number & ~1, (number & 1) * 128 + value);
                    return;
                case 121:
                    _track.Reset = true;
                    return;
                case 98 or 99 or 100 or 101:
                    Write(SelectorFamily, number < 100 ? 1 : 2);
                    _track.Select = true;
                    _track.Resettable = true;
                    break;
                case 6 or 38:
                    _track.Data = true;
                    _track.Resettable = true;
                    break;
                case 96 or 97:
                    _track.Steps |= 1 << (number - 96);
                    _track.Resettable = true;
                    return;
                case 1 or 2 or 4 or 11 or 33 or 34 or 36 or 43 or >= 64 and <= 69:
                    _track.Resettable = true;
                    break;
            }
            Write(number, value);
        }

        private struct TrackFacts
        {
            public UInt128 On, Off, Pressure;
            public bool Reset, Resettable, Silences, Program, Bank, Select, Data;
            public int Steps, PartReads, PartWrites, CurrentPart;

            // The file may set Normal on *both* tracks before a local attack.
            // Another identical Normal cannot change what that attack observes.
            public void RequirePart() =>
                PartReads |= CurrentPart == 0 ? 7 : 7 ^ (1 << (CurrentPart - 1));

            public readonly bool DependsOn(in TrackFacts other) =>
                (On != 0 && (other.Program || other.Bank || other.Reset || other.Silences
                    || (On & (other.Off | other.Pressure)) != 0))
                || (Program && other.Bank)
                || (Reset && other.Resettable)
                || (Select && (other.Data || other.Steps != 0))
                || (Steps != 0 && (other.Data || (Steps | other.Steps) == 3 && other.Steps != 0))
                || (PartReads & other.PartWrites) != 0;

            public void Union(in TrackFacts sibling)
            {
                On |= sibling.On;
                Off |= sibling.Off;
                Pressure |= sibling.Pressure;
                Reset |= sibling.Reset;
                Resettable |= sibling.Resettable;
                Silences |= sibling.Silences;
                Program |= sibling.Program;
                Bank |= sibling.Bank;
                Select |= sibling.Select;
                Data |= sibling.Data;
                Steps |= sibling.Steps;
                PartReads |= sibling.PartReads;
                PartWrites |= sibling.PartWrites;
            }
        }
    }
}
