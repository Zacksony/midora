using System.Buffers.Binary;
using System.Security.Cryptography;
using Kind = Midora.Application.ProjectObjectClipboardKind;
using static Midora.Application.MusicClipboard.MusicLimits;

namespace Midora.Application.MusicClipboard;

internal static partial class MusicCodec
{
    private const int TimelineTag = 5, TimelineWidth = 48;

    private static byte[] TimelineManifest(ReadOnlySpan<byte> scope, Guid generation,
        MusicDescriptor value, ReadOnlySpan<byte> hash)
    {
        byte[] bytes = new byte[Header];
        Span<byte> p = bytes;
        "MIDORAMS"u8.CopyTo(p);
        Put(p[8..], 2);  // protocol
        Put(p[12..], 2); // integer music domains
        Put(p[16..], 2); // independent timeline capability
        Put(p[20..], value.Family switch
        {
            Kind.DirectMidiNotes => 0x2001,
            Kind.LogicalNotes => 0x2002,
            Kind.DirectMidiEvents => 0x2003,
            Kind.SubVoiceTimelineEvents => value.Component == MusicComponent.None ? 0x2004 : 0x2005,
            _ => throw Unsupported()
        });
        scope.CopyTo(p[24..56]);
        generation.TryWriteBytes(p[56..]);
        value.Session.TryWriteBytes(p[72..]);
        Put(p[88..], value.Tpqn);
        Put(p[92..], (int)value.Lane.Shape);
        Put(p[96..], value.Anchor);
        Put(p[104..], value.Span);
        Put(p[112..], value.Revision);
        var section = new Section(TimelineTag, value.Count, TimelineWidth);
        Put(p[120..], section.PageCount);
        Put(p[124..], value.Count);
        Put(p[128..], section.Bytes);
        Put(p[136..], section.Tag);
        Put(p[140..], 1);
        Put(p[144..], section.Width);
        Put(p[148..], value.Lane.Number);
        Put(p[152..], value.Instrument);
        Put(p[160..], value.TemplateLength);
        Put(p[168..], (int)value.Component);
        Put(p[264..], Total(section.PageCount, section.Bytes));
        hash.CopyTo(p[272..304]);
        SHA256.HashData(p[..^32], p[^32..]);
        return bytes;
    }

    private static MusicLayout ParseTimeline(ReadOnlySpan<byte> p, long length)
    {
        if (I(p[8..]) != 2 || I(p[12..]) != 2 || I(p[16..]) != 2
            || I(p[136..]) != TimelineTag || I(p[140..]) != 1 || I(p[144..]) != TimelineWidth)
            throw Unsupported();
        Kind kind = I(p[20..]) switch
        {
            0x2001 => Kind.DirectMidiNotes,
            0x2002 => Kind.LogicalNotes,
            0x2003 => Kind.DirectMidiEvents,
            0x2004 or 0x2005 => Kind.SubVoiceTimelineEvents,
            _ => throw Unsupported()
        };
        Require(Total(I(p[120..]), L(p[128..])) == length && I(p[92..]) is >= 0 and <= ushort.MaxValue);
        MusicDescriptor music = new(kind, new((MusicShape)I(p[92..]), I(p[148..])), new Guid(p[72..88]),
            L(p[112..]), I(p[88..]), L(p[96..]), L(p[104..]), I(p[124..]), L(p[152..]), L(p[160..]))
            { Component = (MusicComponent)I(p[168..]) };
        Require((I(p[20..]) == 0x2005) == (music.Component != MusicComponent.None));
        music.Validate();
        Require(Size(music.Layout) == length);
        return music.Layout;
    }

    // State spans page boundaries. One sequential reader even for a spilled source.
    private sealed class TimelineTransfer : IDisposable
    {
        private readonly MusicDescriptor _music;
        private readonly IEnumerator<MusicRow>? _reader;
        private readonly MusicTimelineStaging? _sink;
        private MusicLane _lane;
        private long _last = -1, _span;
        private int _ordinal, _seen;

        internal TimelineTransfer(MusicDescriptor music, MusicSource? source, MusicStaging? staging, CancellationToken cancel)
        {
            _music = music;
            if (source is not null) _reader = ((FrozenMusic)source).Rows(cancel).GetEnumerator();
            _sink = (MusicTimelineStaging?)staging;
        }

        internal void Process(Span<byte> page, CancellationToken cancel)
        {
            for (int offset = 0; offset < page.Length; offset += TimelineWidth)
            {
                if ((_seen & 255) == 0) cancel.ThrowIfCancellationRequested();
                Span<byte> p = page.Slice(offset, TimelineWidth);
                MusicRow row;
                if (_reader is not null)
                {
                    Require(_reader.MoveNext());
                    row = _reader.Current;
                    row = row with { Tick = checked(row.Tick - _music.Anchor) };
                }
                else
                {
                    Require(I(p[44..]) == 0);
                    row = new(L(p), L(p[8..]), L(p[16..]), L(p[24..]),
                        (MusicShape)BinaryPrimitives.ReadUInt16LittleEndian(p[36..]),
                        BinaryPrimitives.ReadUInt16LittleEndian(p[38..]),
                        BinaryPrimitives.ReadInt16LittleEndian(p[40..]), p[42], p[43]);
                }
                row.Validate(_music.Family);
                Require((_seen == 0 ? row.Tick == 0 : row.Tick >= _last) && row.Tick + row.Duration <= _music.Span);
                _ordinal = row.Tick == _last ? _ordinal + 1 : 0;
                _last = row.Tick;
                _span = Math.Max(_span, row.Tick + row.Duration);
                _lane = _lane.Include(row.Lane);
                _seen++;
                if (_reader is not null)
                {
                    Put(p, row.Tick);
                    Put(p[8..], row.Gate);
                    Put(p[16..], row.Order);
                    Put(p[24..], row.EndOrder);
                    Put(p[32..], _ordinal);
                    BinaryPrimitives.WriteUInt16LittleEndian(p[36..], (ushort)row.Shape);
                    BinaryPrimitives.WriteUInt16LittleEndian(p[38..], checked((ushort)row.Number));
                    BinaryPrimitives.WriteInt16LittleEndian(p[40..], checked((short)row.Value));
                    p[42] = checked((byte)row.Secondary);
                    p[43] = checked((byte)row.Flags);
                }
                else
                {
                    Require(I(p[32..]) == _ordinal);
                    _sink?.Append(row, cancel);
                }
            }
            ReportTransfer(_seen, _music.Count, _reader != null, _sink != null);
        }

        internal void Complete() => Require(_seen == _music.Count && _span == _music.Span
            && _lane == _music.Lane && _reader?.MoveNext() != true);
        public void Dispose() => _reader?.Dispose();
    }

    // One update per page, never from the coordination gate.
    private static void ReportTransfer(int seen, int count, bool writing, bool decoding)
    {
        if (BulkEditPreparationContext.Current is not { } scope) return;
        var phase = writing ? TimelineEditPreparationPhase.WritingStorage
            : TimelineEditPreparationPhase.ReadingSelection;
        var update = new TimelineEditPreparationProgress(phase, seen, count)
        {
            Detail = writing ? "Writing music clipboard" : decoding
                ? "Receiving music clipboard" : "Verifying music clipboard"
        };
        scope.Report(update.InWorkRange(decoding ? 0 : writing ? 0.8 : 0.9, decoding ? 0.2 : 0.09));
    }
}
