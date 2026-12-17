using System.Collections.Frozen;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Midora.Playback;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.CoordinationProbe;

// Only the case name goes through stdin. The two peers have separate documents
// and the sender has actually exited before a fresh reader starts.
internal static class TimelineProbe
{
    internal static async Task<int> RunAsync(Fixtures files)
    {
        foreach (string sample in new[] { "direct", "logical", "channel", "template-note", "template-point" })
        {
            await using (var source = new Peer(files, 0))
            {
                await source.ReadyAsync();
                await source.ExpectAsync("music-send-timeline " + sample, "Copied");
            }
            await using var destination = new Peer(files, 1);
            await destination.ReadyAsync();
            await destination.ExpectAsync("music-verify-timeline " + sample, "Verified");
            Console.WriteLine($"PASS {sample}: detached values after sender exit");
        }
        return 0;
    }

    internal static async Task<int> TransactionsAsync(Fixtures files, EventWaitHandle barrier)
    {
        foreach (string sample in new[] { "direct", "logical", "channel", "template-note", "template-point" })
        {
            await using (var source = new Peer(files, 0))
            {
                await source.ReadyAsync();
                await source.ExpectAsync("music-cut " + sample, "Cut");
            }
            await using var destination = new Peer(files, 1);
            await destination.ReadyAsync();
            await destination.ExpectAsync("music-paste " + sample, "Redone");
            Console.WriteLine($"PASS {sample}: cut/undo/redo, source exit, paste/clear/undo/redo");
        }

        await MusicEventProbe.RunAsync(files);
        await MusicStructureProbe.RunAsync(files);
        await MusicArrangementProbe.RunAsync(files);
        await MarkerProbe.RunAsync(files, barrier);
        await using var survivor = new Peer(files, 0);
        await survivor.ReadyAsync();
        foreach (var stage in new[] { MusicStage.Reserved, MusicStage.FirstPage, MusicStage.Verified,
            MusicStage.BeforeSwitch, MusicStage.Switched, MusicStage.Reading, MusicStage.ReadComplete })
        {
            barrier.Reset();
            bool reading = stage is MusicStage.Reading or MusicStage.ReadComplete;
            await survivor.ExpectAsync("music-cut logical", "Cut");
            await using var victim = new Peer(files, 1);
            await victim.ReadyAsync();
            string action = reading ? "paste logical" : "cut direct";
            await victim.ExpectAsync($"music-{action} {stage}", "ARMED");
            if (reading) await survivor.ExpectAsync("music-cut direct", "Cut");
            await victim.AbortAsync();
            var expected = reading || stage == MusicStage.Switched ? "direct" : "logical";
            await survivor.ExpectAsync("music-paste " + expected, "Redone");
            var slot = new MusicSlot(Midora.Common.MidoraProgramData.Resolve(files.A));
            using var paths = new MusicSlotFiles(Midora.Common.MidoraProgramData.Resolve(files.A));
            await MusicFaultProbe.CheckReclamationAsync(slot, paths, 0);
            if (Directory.GetFiles(paths.Work).Length != 0 || Directory.GetFiles(paths.Data, "*.music").Length != 0)
                throw new InvalidDataException("Abandoned transaction retained files.");
            Console.WriteLine($"PASS abrupt peer exit: {stage}, recovered {expected}");
        }
        return 0;
    }

    private static string Transaction(MusicSlot slot, string sample, bool send, MusicEndpoint endpoint,
        ProjectDocumentSession document, List<MidoraId> ids, bool replaced)
    {
        var project = document.Project;
        MidiSegment Midi() => project.PureMidiTracks.Single().Segments.Single();
        Segment Logical() => project.Tracks.Single().Segments.Single();
        SubVoice Voice() => project.EventInstruments.Single(i => i.Id == endpoint.Instrument).SubVoices.Single();
        int Count() => sample switch
        {
            "direct" => Midi().Notes.Count,
            "logical" => Logical().Notes.Count,
            "channel" => Midi().ChannelEvents.Count,
            _ => Voice().Events.Count
        };
        if (send)
        {
            using var receipt = new MusicCopyRequest(document, endpoint, ids.ToFrozenSet(), cut: true).Publish(slot);
            var cut = receipt.Complete(document);
            if (cut.Outcome != MusicOutcome.Cut || Count() != 0) return "Not cut";
            document.Undo();
            if (Count() != ids.Count || slot.Query().Change != cut.Change) return "Not restored";
            document.Redo();
            return Count() == 0 && document.History.Count == 1 ? "Cut" : "Bad cut history";
        }

        var observed = slot.Query();
        using var paste = new MusicPasteRequest(document, endpoint, observed, 7).Prepare(slot);
        var selected = paste.ResultIds.ToHashSet();
        if (!paste.Commit(document).Changed || slot.Clear(observed.Change) == replaced) return "Not pasted";
        document.Undo();
        if (Count() != 0) return "Not undone";
        document.Redo();
        bool valid = sample switch
        {
            "direct" => Midi().Notes.Count == 128 && Midi().Notes.All(n =>
                n.StartTick == 7 && n.NoteOffVelocity == 73 && n.NoteOnOrder == n.Key &&
                n.NoteOffOrder == n.Key + 9000 && selected.Contains(n.Id)),
            "logical" => Logical().Notes.Single() is { StartTick: 7, LengthTicks: 21, Note: 122, Velocity: 39 } l
                && selected.Contains(l.Id),
            "channel" => Midi().ChannelEvents.Single() is { Tick: 7, Data1: 6, Data2: 127, Order: 201 } e
                && selected.Contains(e.Id),
            "template-note" => Voice().Events.Single() is { Tick: 7, LengthTicks: 22, Number: 44, Value: 66,
                FollowPitchDelta: false } n && selected.Contains(n.Id),
            "template-point" => Voice().Events.Single() is { Tick: 7, Value: -7001 } p && selected.Contains(p.Id),
            _ => false
        };
        return valid && Count() == selected.Count && slot.Query().Empty != replaced ? "Redone" : "Bad paste history";
    }

    internal static string Exchange(MusicSlot slot, string sample, bool send, bool transaction = false, bool replaced = false, bool local = false)
    {
        using MidoraProject project = new(480);
        if (!send) EventInstrumentLibrary.Create(project, "Unrelated");
        var instrument = EventInstrumentLibrary.Create(project, "Instrument");
        var voice = instrument.SubVoices[0];
        LogicalTrack logical = new(project) { Name = "Logical" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, logical, instrument.Id);
        Segment segment = new(project) { LengthTicks = 480 };
        logical.Segments.Add(segment);
        PureMidiTrack track = new(project) { Name = "MIDI" };
        ProjectGraphConstruction.AddPureMidiTrack(project, new(project) { Name = "Root" }, track, addRoot: true);
        MidiSegment midi = new(project) { LengthTicks = 480 };
        track.Segments.Add(midi);
        MusicEndpoint endpoint = sample switch
        {
            "direct" => new(Kind.DirectMidiNotes, midi.Id),
            "logical" => new(Kind.LogicalNotes, segment.Id),
            "channel" => new(Kind.DirectMidiEvents, midi.Id),
            "template-note" or "template-point" => new(Kind.SubVoiceTimelineEvents, voice.Id, instrument.Id),
            _ => throw new ArgumentException(nameof(sample))
        };
        List<MidoraId> ids = [];
        if (send)
        {
            switch (sample)
            {
                case "direct":
                    for (int i = 0; i <= MusicLimits.Rows; ++i)
                    {
                        var n = new DirectMidiNote(project) { StartTick = 11, LengthTicks = 19, Key = i % 128,
                            NoteOnVelocity = 127, NoteOffVelocity = 73, NoteOnOrder = i, NoteOffOrder = 9000 + i };
                        midi.Notes.Add(n);
                        ids.Add(n.Id);
                    }
                    ids.Reverse();
                    break;
                case "logical":
                    var note = new LogicalNote(project) { StartTick = 11, LengthTicks = 21, Note = 122, Velocity = 39 };
                    segment.Notes.Add(note);
                    ids.Add(note.Id);
                    break;
                case "channel":
                    var e = new DirectMidiChannelEvent(project) { Tick = 11, Kind = DirectMidiChannelEventKind.PitchBend,
                        Data1 = 6, Data2 = 127, Order = 201 };
                    midi.ChannelEvents.Add(e);
                    ids.Add(e.Id);
                    break;
                default:
                    var point = sample == "template-note" ? TemplateEvent.Note(project, 11, 22, 44, 66)
                        : new TemplateEvent(project) { Tick = 11, Kind = TemplateEventKind.PitchBend, Value = -7001 };
                    point.FollowPitchDelta = false;
                    voice.Events.Add(point);
                    ids.Add(point.Id);
                    break;
            }
        }

        using ProjectCompilationSession compilation = new(project);
        using ProjectDocumentSession document = new(compilation);
        if (local) return MusicInPlace.Check(slot, document, endpoint, ids);
        if (transaction) return Transaction(slot, sample, send, endpoint, document, ids, replaced);
        if (send)
        {
            using var frozen = FrozenMusic.Capture(document, endpoint, ids);
            return slot.Publish(frozen, document).Outcome.ToString();
        }
        using var read = slot.Acquire(slot.Query().Change);
        using var result = read.Stage(document, endpoint, 7);
        bool valid = sample switch
        {
            "direct" => result.DirectNotes.Count == 4097 && result.DirectNotes.Select((n, i) =>
                n == new DirectMidiNoteClipboardSnapshot(0, 19, i % 128, 127, 73, i, 9000 + i, true)).All(x => x),
            "logical" => result.LogicalNotes.Single() == new LogicalNoteClipboardSnapshot(0, 21, 122, 39),
            "channel" => result.DirectEvents.Single() ==
                new DirectMidiEventClipboardSnapshot(0, DirectMidiChannelEventKind.PitchBend, 6, 127, 201),
            "template-note" => result.TemplateEvents.Single() is { Kind: TemplateEventKind.Note,
                TickOffset: 0, LengthTicks: 22, Number: 44, Value: 66, FollowPitchDelta: false },
            "template-point" => result.TemplateEvents.Single() is { Kind: TemplateEventKind.PitchBend, TickOffset: 0, Value: -7001 },
            _ => false
        };
        return valid && result.Descriptor.Anchor == 11 && result.Descriptor.Session != document.MusicSessionId
            && document.PublicationRevision == 0 ? "Verified" : "Mismatch";
    }
}
