using Midora.Domain;
using CC = Midora.Domain.DirectMidiChannelEventKind;
using O = Midora.Domain.OpaqueMidiEventKind;
using P = Midora.Domain.LogicalParameterType;

namespace Midora.Application.MusicClipboard;

// These codes are stable even when a CLR enum changes. Tick and key come first;
// the remaining 20 bytes are typed, not a serialized domain object.
internal enum MusicEventCode
{
    Tempo = 1, Time = 2, Key = 3, Marker = 4,
    Meta = 5, SysEx = 6, Continuation = 7, Change = 8, Step = 9,
    Integer = 10, Double = 11, Enum = 12, Bounds = 13,
    Off = 0x80, On = 0x90, Poly = 0xA0, Controller = 0xB0,
    Program = 0xC0, Pressure = 0xD0, Bend = 0xE0
}

internal readonly record struct MusicEvent(long Tick, MusicEventCode Code,
    int A = 0, int B = 0, long Order = 0, int Auxiliary = 0)
{
    internal CC ChannelKind => Code switch
    {
        MusicEventCode.Off => CC.NoteOff, MusicEventCode.On => CC.NoteOn,
        MusicEventCode.Poly => CC.PolyphonicKeyPressure, MusicEventCode.Controller => CC.ControlChange,
        MusicEventCode.Program => CC.ProgramChange, MusicEventCode.Pressure => CC.ChannelPressure,
        MusicEventCode.Bend => CC.PitchBend, _ => throw new InvalidDataException("Invalid channel event.")
    };

    internal O OpaqueKind => Code switch
    {
        MusicEventCode.Meta => O.Meta, MusicEventCode.SysEx => O.SystemExclusive,
        MusicEventCode.Continuation => O.SystemExclusiveContinuation,
        _ => throw new InvalidDataException("Invalid opaque event.")
    };

    internal double Value => BitConverter.Int64BitsToDouble(Order);
    internal decimal Tempo => new(A, B, (int)Order, false, (byte)(Order >> 48));

    internal static MusicEvent Channel(DirectMidiChannelEventValue e) => new(e.Tick, e.Kind switch
    {
        CC.NoteOff => MusicEventCode.Off, CC.NoteOn => MusicEventCode.On,
        CC.PolyphonicKeyPressure => MusicEventCode.Poly, CC.ControlChange => MusicEventCode.Controller,
        CC.ProgramChange => MusicEventCode.Program, CC.ChannelPressure => MusicEventCode.Pressure,
        CC.PitchBend => MusicEventCode.Bend, _ => throw new InvalidDataException("Invalid channel event.")
    }, e.Data1, e.Data2, e.Order);
}

internal static partial class MusicCodec
{
    // Bytes 0..11: relative tick and dense key. Bytes 12..15: u16 type and
    // u16 auxiliary (meta type, or program). Bytes 16..31: typed union.
    internal static MusicCell EventCell(int key, MusicEvent item)
    {
        MusicCell cell = default;
        Span<byte> p = cell[..];
        Put(p, item.Tick);
        Put(p[8..], key);
        Require(item.Auxiliary is >= 0 and <= 255);
        Put(p[12..], (int)item.Code | item.Auxiliary << 16);
        Put(p[16..], item.A);
        Put(p[20..], item.B);
        Put(p[24..], item.Order);
        return cell;
    }

    internal static MusicEvent EventValue(MusicCell cell)
    {
        ReadOnlySpan<byte> p = cell[..];
        return new(L(p), (MusicEventCode)(I(p[12..]) & 65535), I(p[16..]), I(p[20..]), L(p[24..]), I(p[12..]) >>> 16);
    }

    internal static void AppendText(MusicCells cells, int key, MusicEvent item, string text, CancellationToken token)
    {
        ValidateName(text);
        Span<byte> bytes = stackalloc byte[MaxText];
        int size = Utf8.GetBytes(text, bytes);
        cells.Add(EventCell(key, item with { A = size }), token);
        AppendBytes(cells, bytes[..size], token);
    }

    internal static void AppendBytes(MusicCells cells, ReadOnlySpan<byte> bytes, CancellationToken cancel)
    {
        while (!bytes.IsEmpty)
        {
            int take = Math.Min(bytes.Length, MusicCell.Width);
            MusicCell cell = default;
            bytes[..take].CopyTo(cell[..]);
            cells.Add(cell, cancel);
            bytes = bytes[take..];
        }
    }

    internal static MusicEvent Bpm(long tick, decimal value)
    {
        ProjectDomainEditCommands.ValidateTempo(value);
        Span<int> words = stackalloc int[4];
        decimal.GetBits(value, words);
        return new(tick, MusicEventCode.Tempo, words[0], words[1], (long)words[3] << 32 | (uint)words[2]);
    }

    internal static string Text(ReadOnlySpan<byte> bytes)
    {
        string text;
        try { text = Utf8.GetString(bytes); }
        catch (ArgumentException ex) { throw new InvalidDataException("Invalid clipboard text.", ex); }
        ValidateName(text);
        return text;
    }

    private sealed class EventReader(MusicObjectDescriptor descriptor, MusicEventStaging? sink)
    {
        private readonly byte[] _text = new byte[MaxText];
        private int _cells, _keys, _remaining, _filled;
        private bool _parameter, _enumDigest, _hasRawNote, _hasZero;
        private P _type;
        private long _previous = -1, _max;
        private MusicEventCode _lastKind;

        internal void Accept(MusicCell cell, CancellationToken token)
        {
            _cells++;
            if (_enumDigest)
            {
                sink?.SetEnumDigest(cell[..]);
                _enumDigest = false;
                return;
            }
            if (_remaining != 0)
            {
                int take = Math.Min(_remaining, MusicCell.Width);
                Require(cell[take..].IndexOfAnyExcept((byte)0) == -1);
                if (descriptor.Type != MusicType.Opaque)
                {
                    cell[..take].CopyTo(_text.AsSpan(_filled));
                    _filled += take;
                }
                _remaining -= take;
                if (_remaining == 0 && descriptor.Type != MusicType.Opaque)
                {
                    string name = Text(_text.AsSpan(0, _filled));
                    if (descriptor.IsParameter)
                    {
                        Require(!string.IsNullOrWhiteSpace(name));
                        sink?.SetParameter(name, _type);
                        _enumDigest = _type == P.Enum;
                    }
                }
                if (!descriptor.IsParameter) sink?.Data(cell, token);
                return;
            }

            var e = EventValue(cell);
            int key = I(cell[8..]);
            if (descriptor.IsParameter && !_parameter)
            {
                _parameter = true;
                Require(e.Tick == 0 && key == (descriptor.Type == MusicType.ParameterLane ? 1 : 0)
                    && e.A is > 0 and <= MaxText && e.B == 0 && e.Auxiliary == 0 && e.Order == 0);
                _keys = key;
                _type = e.Code switch
                {
                    MusicEventCode.Integer => P.Integer, MusicEventCode.Double => P.Double,
                    MusicEventCode.Enum => P.Enum, _ => throw new InvalidDataException("Invalid parameter type.")
                };
                _remaining = e.A;
                return;
            }
            Require(key == ++_keys && key <= descriptor.Count && e.Tick >= 0 && e.Tick <= descriptor.LastOffset);
            Require(e.Tick >= _previous);
            if (e.Tick == 0) _hasZero = true;
            _max = Math.Max(e.Tick, _max);
            switch (descriptor.Type)
            {
                case MusicType.Conductor:
                    Require(e.Auxiliary == 0 && (e.Tick != _previous || e.Code >= _lastKind));
                    Conductor(e);
                    break;
                case MusicType.Instrument:
                    Require(e.Code == MusicEventCode.Change && e.A is >= 0 and <= 127 && e.B is >= 0 and <= 127
                        && e.Auxiliary <= 127 && e.Order >= 0 && (e.Tick != _previous || e.Order >= _lastOrder));
                    _lastOrder = e.Order;
                    break;
                case MusicType.RawChannel:
                    Require(e.Order >= 0 && e.Auxiliary == 0 && e.A is >= 0 and <= 127 && e.B is >= 0 and <= 127
                        && (e.ChannelKind is not (CC.ProgramChange or CC.ChannelPressure) || e.B == 0));
                    _hasRawNote |= e.Code is MusicEventCode.Off or MusicEventCode.On;
                    break;
                case MusicType.Opaque:
                    _ = e.OpaqueKind;
                    Require(e.B == 0 && e.Order >= 0 && e.A is >= 0 and <= 0x0FFF_FFFF && e.Auxiliary <= 255
                        && e.A <= (descriptor.Cells - _cells) * (long)MusicCell.Width);
                    _remaining = e.A;
                    break;
                case MusicType.ParameterPoints:
                case MusicType.ParameterLane:
                    Require(e.Code == MusicEventCode.Step && e.A == 0 && e.B == 0 && e.Auxiliary == 0
                        && double.IsFinite(e.Value) && (_type == P.Double || e.Value == Math.Truncate(e.Value))
                        && (_type != P.Enum || e.Value is >= int.MinValue and <= int.MaxValue));
                    break;
                default: throw new InvalidDataException("Unknown music event.");
            }
            _previous = e.Tick;
            _lastKind = e.Code;
            sink?.Append(e, token);
        }

        private long _lastOrder;
        private void Conductor(MusicEvent e)
        {
            switch (e.Code)
            {
                case MusicEventCode.Tempo:
                    Require((e.Order >> 32 & ~0x00ff0000L) == 0 && (e.Order >> 48) <= 28);
                    try { ProjectDomainEditCommands.ValidateTempo(e.Tempo); }
                    catch (ArgumentException ex) { throw new InvalidDataException("Invalid tempo.", ex); }
                    break;
                case MusicEventCode.Time:
                    Require(e.Order == 0 && e.A is >= 1 and <= 99 && e.B is 1 or 2 or 4 or 8 or 16 or 32 or 64);
                    try { ProjectTimeSignatureRules.ValidateCompatibility(descriptor.Tpqn, e.B, nameof(e)); }
                    catch (ArgumentException ex) { throw new InvalidDataException("Invalid meter.", ex); }
                    break;
                case MusicEventCode.Key:
                    Require(e.Order == 0 && e.A is >= -7 and <= 7 && e.B is 0 or 1);
                    break;
                case MusicEventCode.Marker:
                    Require(e.Order == 0 && e.B == 0 && e.A is >= 0 and <= MaxText);
                    _remaining = e.A;
                    _filled = 0;
                    break;
                default: throw new InvalidDataException("Invalid Conductor event.");
            }
        }

        internal void Complete() => Require(_remaining == 0 && !_enumDigest && _cells == descriptor.Cells
            && _keys == descriptor.Count && _max == descriptor.LastOffset
            && (_hasZero || descriptor.Type == MusicType.ParameterLane && descriptor.Count == 1 && descriptor.Anchor == 0)
            && (descriptor.Type != MusicType.RawChannel || _hasRawNote));
    }
}
