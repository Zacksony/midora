using Midora.Domain;
using Block = Midora.Application.BoundedOpaqueMidiSource.PayloadBlock;
using Channel = Midora.Domain.DirectMidiChannelEventKind;

namespace Midora.Application.MusicClipboard;

internal sealed partial class MusicStructureCodec
{
    private MidiSegmentClipboardSnapshot MidiContent(MidiSegmentClipboardSnapshot? input, int offset,
        long start, long length, long crop)
    {
        var notes = Series(input?.Notes, 35, n =>
        {
            var note = new DirectMidiNoteClipboardSnapshot(L(n.StartOffset), L(n.LengthTicks), Byte(checked((byte)n.Key)),
                Byte(checked((byte)n.NoteOnVelocity)), Byte(checked((byte)n.NoteOffVelocity)),
                L(n.NoteOnOrder), L(n.NoteOffOrder), true);
            ProjectDomainEditCommands.ValidateDirectMidiNote(note.StartOffset, note.LengthTicks, note.Key,
                note.NoteOnVelocity, note.NoteOffVelocity);
            Require(note.NoteOnOrder >= 0 && note.NoteOffOrder >= 0 && (!Writing || n.PreserveOrders));
            return note;
        });
        var events = Series(input?.Events, 19, e =>
        {
            long tick = L(e.Tick);
            var tag = Writing ? MusicEvent.Channel(new(default, e.Tick, e.Kind, e.Data1, e.Data2, e.Order)).Code : default;
            var kind = new MusicEvent(tick, (MusicEventCode)Byte((byte)tag)).ChannelKind;
            var value = new DirectMidiEventClipboardSnapshot(tick, kind, Byte(checked((byte)e.Data1)),
                Byte(checked((byte)e.Data2)), L(e.Order));
            ProjectDomainEditCommands.ValidateDirectMidiEvent(tick, kind, value.Data1, value.Data2);
            Require(value.Order >= 0);
            return value;
        });
        var groups = Series(input?.InstrumentChanges, 12, g => new(I(g.BankOrdinal), I(g.LsbOrdinal), I(g.ProgramOrdinal)));
        if (!Writing && groups.Count != 0)
            ValidateGroups(groups, events, direct: true, static (row, part) =>
            {
                Require(part == MemberPart.Program ? row.Kind == Channel.ProgramChange
                    : row.Kind == Channel.ControlChange && row.Data1 == (part == MemberPart.Bank ? 0 : 32));
                return row.Tick;
            });
        var opaque = OpaqueContent(input?.OpaqueSource, input?.OpaqueOrders);
        return new(offset, start, length, crop, notes, events, [])
        {
            InstrumentChanges = groups, OpaqueContent = opaque, PreserveImportedDuplicates = true
        };
    }

    // Stream each message, including empty ones, without allocating an untrusted
    // length or retaining a view into the source project's content pages.
    private MusicOpaqueContent? OpaqueContent(OpaqueMidiEventObjectSource? source, IReadOnlyList<long>? explicitOrders)
    {
        int count = Count(source?.Count ?? 0, 22);
        if (count == 0) return null;
        var resources = BulkEditPreparationContext.Current!.Resources;
        if (Writing)
        {
            using var orders = explicitOrders?.GetEnumerator();
            for (int i = 0; i < count; i++)
            {
                _token.ThrowIfCancellationRequested();
                var e = source!.GetByOrdinal(i);
                using var lease = resources.BorrowPayload(e.Payload);
                L(e.Tick);
                Byte((byte)(e.Kind switch
                {
                    OpaqueMidiEventKind.Meta => MusicEventCode.Meta,
                    OpaqueMidiEventKind.SystemExclusive => MusicEventCode.SysEx,
                    OpaqueMidiEventKind.SystemExclusiveContinuation => MusicEventCode.Continuation,
                    _ => throw new InvalidDataException("Invalid opaque MIDI type.")
                }));
                Byte(e.MetaType);
                if (orders != null) Require(orders.MoveNext());
                L(orders?.Current ?? e.Order);
                int size = I(e.Payload.Length);
                Require(e.Tick >= 0 && e.Order >= 0 && size <= 0x0FFF_FFFF);
                for (int pos = 0; pos < size; pos += 64)
                {
                    Block block = default;
                    var bytes = block[..Math.Min(64, size - pos)];
                    e.Payload.Span.Slice(pos, bytes.Length).CopyTo(bytes);
                    Bytes(bytes);
                }
            }
            return null;
        }
        var blocks = ClipboardCaptureScope.Own(new BoundedEditRecordStore<Block>(resources));
        var headers = ClipboardCaptureScope.CaptureSeries(Read(), count, reportReadProgress: false);
        blocks.Seal();
        blocks.SpillResidentPages(_token);
        return new(headers, blocks);

        IEnumerable<MusicOpaqueHeader> Read()
        {
            for (int i = 0; i < count; ++i)
            {
                var h = new MusicOpaqueHeader(L(0), new MusicEvent(0, (MusicEventCode)Byte(0)).OpaqueKind,
                    Byte(0), L(0), I(0));
                Require(h.Tick >= 0 && h.Order >= 0 && h.Length is >= 0 and <= 0x0FFF_FFFF && h.Length <= _remaining);
                for (int pos = 0; pos < h.Length; pos += 64)
                {
                    Block block = default;
                    Bytes(block[..Math.Min(64, h.Length - pos)]);
                    blocks.Add(block, _token);
                }
                yield return h;
            }
        }
    }
}
