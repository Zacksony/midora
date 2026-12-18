using System.Collections.Frozen;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Domain;
using Midora.Playback;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.CoordinationProbe;

// Peer commands exchange only scenario labels. The payload must traverse the
// production slot and paste commands, never a test transport or OS clipboard.
internal static class MusicFaultProbe
{
    private const int Notes = MusicLimits.Rows + 1;

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }

    internal static string Execute(MidoraProgramDataPaths paths, string[] parts, Action pause)
    {
        string operation = parts[1], sample = parts[2], stop = parts.Length > 3 ? parts[3] : "";
        var slot = new MusicSlot(paths)
        {
            Checkpoint = stage => { if (stop == stage.ToString()) pause(); },
            PageRead = page => { if (stop == "page" + page) pause(); },
            RecoveryCheckpoint = stage => { if (stop == stage.ToString()) pause(); }
        };
        if (operation == "reset")
        {
            slot.ResetDamage(slot.InspectDamage());
            return "Reset";
        }
        if (operation == "collect")
        {
            slot.Collect();
            return slot.Query().Empty ? "Empty" : "Ready";
        }
        if (operation == "clear") return slot.Clear(slot.Query()) ? "Cleared" : "Stale";
        if (operation == "observe")
        {
            var observed = slot.Query();
            pause();
            Require(!slot.Clear(observed), "Stale Clear changed current.");
            try { using var read = slot.Acquire(observed); }
            catch (InvalidOperationException) { return "Stale"; }
            throw new InvalidDataException("Stale Paste retargeted.");
        }

        bool write = operation == "write", structure = sample[0] == 'S';
        int key = sample[1] == 'X' ? 60 : 71;
        using MidoraProject project = new(480);
        var ids = new List<MidoraId>();
        MusicEndpoint endpoint;
        var segment = new MidiSegment(project) { LengthTicks = Notes + 16 };
        if (structure)
        {
            endpoint = new(Kind.EventInstrument, default);
            if (write)
            {
                var instrument = EventInstrumentLibrary.Create(project, "Same");
                instrument.RootNote = key;
                ids.Add(instrument.Id);
            }
        }
        else
        {
            var track = new PureMidiTrack(project) { Name = "Same" };
            ProjectGraphConstruction.AddPureMidiTrack(project, new(project) { Name = "Root" }, track, addRoot: true);
            track.Segments.Add(segment);
            endpoint = new(Kind.DirectMidiNotes, segment.Id);
            if (write)
                for (int i = 0; i < Notes; ++i)
                {
                    var note = new DirectMidiNote(project) { StartTick = i, Key = key, LengthTicks = 1,
                        NoteOnVelocity = 89, NoteOffVelocity = 97, NoteOnOrder = i, NoteOffOrder = Notes + i };
                    segment.Notes.Add(note);
                    ids.Add(note.Id);
                }
        }

        using ProjectCompilationSession session = new(project);
        using ProjectDocumentSession doc = new(session);
        MidiSegment Current() => doc.Project.PureMidiTracks.Single().Segments.Single();
        int Count() => structure ? doc.Project.EventInstruments.Count : Current().Notes.Count;
        int total = structure ? 1 : Notes;
        if (write)
        {
            using var receipt = new MusicCopyRequest(doc, endpoint, ids.ToFrozenSet(), cut: true,
                deletionConfirmed: true).Publish(slot);
            var cut = receipt.Complete(doc);
            Require(cut.Outcome == MusicOutcome.Cut && Count() == 0, $"Cut failed: {cut}, remaining={Count()}.");
            doc.Undo();
            Require(Count() == total, "Cut Undo failed.");
            doc.Redo();
            Require(Count() == 0 && doc.History.Count == 1, "Cut Redo failed.");
            return "Cut";
        }
        using var paste = new MusicPasteRequest(doc, endpoint, slot.Query(), 0).Prepare(slot, confirmStructure: _ => true);
        if (stop == "prepared") pause();
        Require(paste.Commit(doc).Changed && Count() == total, "Paste failed.");
        doc.Undo();
        Require(Count() == 0, "Paste Undo failed.");
        doc.Redo();
        Require(doc.History.Count == 1 && Count() == total, "Paste Redo failed.");
        if (structure) Require(doc.Project.EventInstruments.Single().RootNote == key, "Wrong instrument.");
        else Require(Current().Notes.OrderBy(n => n.StartTick).Select((n, i) =>
            n.StartTick == i && n.Key == key && n.NoteOffVelocity == 97 && n.NoteOnOrder == i &&
            n.NoteOffOrder == i + Notes).All(b => b), "Wrong notes.");
        return "Verified";
    }

    internal static async Task<int> RunAsync(bool resetOnly = false)
    {
        var files = new Fixtures(Guid.NewGuid());
        files.Create();
        try
        {
            var paths = MidoraProgramData.Resolve(files.A);
            MidoraProgramData.EnsureReadyAndProbe(paths);
            using var barrier = new EventWaitHandle(false, EventResetMode.ManualReset, files.Barrier);
            if (!resetOnly)
            {
                await Writers(files, paths);
                await Readers(files, paths, barrier);
            }
            await Reset(files, paths);
        }
        catch
        {
            Console.Error.WriteLine($"Preserved failed fixture c1-{files.Id:N}; do not reuse it.");
            throw;
        }
        MusicProbe.CleanupStorage(files);
        files.Cleanup();
        return 0;
    }

    private static void Sample(MusicSlotFiles view, string step, int? bodies = null)
    {
        using var gate = view.Enter();
        var budget = new MusicStorageBudget(view, MusicLimits.Quota, false);
        var (used, reserved) = budget.Check(0);
        var data = Directory.GetFiles(view.Data);
        var work = Directory.GetFiles(view.Work);
        var sizes = data.Concat(work).Order().Select(path =>
            $"{(path == view.Index ? "current" : Path.GetExtension(path))}:{new FileInfo(path).Length}");
        Console.WriteLine($"  {step}: {string.Join(',', sizes)} used={used} reserved={reserved}");
        if (bodies != null)
        {
            Require(Directory.GetFiles(view.Data, "*.music").Length == bodies && work.Length == 0 &&
                reserved == 0 && used == data.Where(p => p != view.Index).Sum(p => new FileInfo(p).Length),
                "Unreclaimed data, unexpected deletion or reservation.");
        }
    }

    // The peers are stopped or idle. First use the production collector without
    // waiting. A retained file is an error unless the pass observed a real blocker.
    internal static async Task CheckReclamationAsync(MusicSlot slot, MusicSlotFiles view, int expected)
    {
        var first = new MusicStorageBudget(view, MusicLimits.Quota, false);
        var current = slot.Query();
        using (view.Enter())
        {
            using var index = view.Open(view.Index);
            var version = MusicCodec.ReadIndex(index, view.Scope);
            Require(current.Change == version.Change && version.Empty == (expected == 0), "Unexpected pointer.");
            first.Collect(version.Generation);
        }
        Require(!first.Unverified, "Could not verify ownership during cleanup.");
        Sample(view, $"first occupied={first.Occupied} sharing={first.SharingConflict}",
            first.NeedsRetry ? null : expected);
        if (first.NeedsRetry)
        {
            var pending = Directory.GetFiles(view.Work).Concat(Directory.GetFiles(view.Data, "*.music"));
            foreach (var generation in pending.Select(p => Guid.ParseExact(Path.GetFileNameWithoutExtension(p), "N")).Distinct())
                await MusicBaselineProbe.ObserveReleaseAsync(view, generation);
            slot.Collect();
            Sample(view, "after release", expected);
        }
        await slot.CollectInactiveAsync();
        Sample(view, "maintained", expected);
        Require(current == slot.Query(), "Cleanup changed the clipboard.");
    }

    private static async Task Writers(Fixtures files, MidoraProgramDataPaths paths)
    {
        var slot = new MusicSlot(paths);
        using var view = new MusicSlotFiles(paths);
        foreach (string family in new[] { "T", "S" })
        foreach (var stage in Enum.GetValues<MusicStage>().Where(s => s <= MusicStage.Switched))
        {
            string expected = family + (stage == MusicStage.Switched ? "Y" : "X");
            await using (var source = new Peer(files, 0))
            await using (var observer = new Peer(files, 1))
            {
                await Task.WhenAll(source.ReadyAsync(), observer.ReadyAsync());
                await observer.ExpectAsync("music-fault write " + family + "X", "Cut");
                var old = slot.Query();
                await source.ExpectAsync($"music-fault write {family}Y {stage}", "ARMED");
                Console.WriteLine($"{family} kill={source.ProcessId} barrier={stage}");
                Sample(view, "armed");
                await source.AbortAsync();
                Sample(view, "exit");
                Require((old == slot.Query()) == (stage != MusicStage.Switched), "Partial publication.");
                await CheckReclamationAsync(slot, view, 1);
                await observer.ExpectAsync("music-fault read " + expected, "Verified");
            }
            await using var restart = new Peer(files, 2);
            await restart.ReadyAsync();
            await restart.ExpectAsync("music-fault read " + expected, "Verified");
            Sample(view, "restart", 1);
            Console.WriteLine($"PASS {family} {stage} -> {expected}");
        }
    }

    private static async Task Readers(Fixtures files, MidoraProgramDataPaths paths, EventWaitHandle barrier)
    {
        using var view = new MusicSlotFiles(paths);
        var slot = new MusicSlot(paths);
        await using var a = new Peer(files, 0);
        await using var c = new Peer(files, 2);
        await using var d = new Peer(files, 3);
        await Task.WhenAll(a.ReadyAsync(), c.ReadyAsync(), d.ReadyAsync());
        foreach (string step in new[] { "stale", "stale-clear", "page1", "page2", "ReadComplete", "prepared", "resume" })
        {
            barrier.Reset();
            await using var b = new Peer(files, 1);
            await b.ReadyAsync();
            await a.ExpectAsync("music-fault write TX", "Cut");
            bool stale = step.StartsWith("stale", StringComparison.Ordinal);
            string stage = step == "resume" ? "page1" : step;
            await b.ExpectAsync(stale ? "music-fault observe TX" : $"music-fault read TX {stage}", "ARMED");
            await a.ExpectAsync("music-fault write TY", "Cut");
            if (step != "stale") await c.ExpectAsync("music-fault clear TY", "Cleared");
            await d.ExpectAsync("music-fault collect TX", step == "stale" ? "Ready" : "Empty");
            Sample(view, "held", step is "prepared" or "stale-clear" ? 0 : 1);
            if (stale || step == "resume")
            {
                barrier.Set();
                Require(await b.ReadAsync() == (stale ? "Stale" : "Verified"), "Reader switched generation.");
            }
            else await b.AbortAsync();
            Sample(view, "exit/released");
            await slot.CollectInactiveAsync();
            if (step == "stale") await d.ExpectAsync("music-fault read TY", "Verified");
            else Require(slot.Query().Empty, "Reader resurrected old data.");
            Sample(view, "final", step == "stale" ? 1 : 0);
            Console.WriteLine($"PASS four peers {step}");
        }
        barrier.Reset();
        await using (var waiting = new Peer(files, 1))
        {
            await waiting.ReadyAsync();
            await a.ExpectAsync("music-structure SubVoice cut", "Cut");
            await waiting.ExpectAsync("music-confirm", "ARMED");
            await c.ExpectAsync("music-fault write SX", "Cut");
            await d.ExpectAsync("music-fault collect SX", "Ready");
            Sample(view, "during confirmation", 1);
            await waiting.AbortAsync();
            await d.ExpectAsync("music-fault read SX", "Verified");
            Console.WriteLine("PASS target confirmation has no slot lock");
        }
        foreach (string stop in new[] { "BeforeSwitch", "Switched" })
        {
            barrier.Reset();
            await using var writer = new Peer(files, 1);
            await writer.ReadyAsync();
            await a.ExpectAsync("music-fault write TX", "Cut");
            await writer.ExpectAsync($"music-fault write TY {stop}", "ARMED");
            await d.ExpectAsync("music-fault read " + (stop == "Switched" ? "TY" : "TX"), "Verified");
            await c.ExpectAsync("music-fault write SX", "Cut");
            await writer.AbortAsync();
            await slot.CollectInactiveAsync();
            await d.ExpectAsync("music-fault read SX", "Verified");
            Sample(view, "final", 1);
            Console.WriteLine($"PASS competing writer {stop} -> Z");
        }
    }

    private static async Task Reset(Fixtures files, MidoraProgramDataPaths paths)
    {
        using var view = new MusicSlotFiles(paths);
        foreach (var stage in Enum.GetValues<RecoveryStage>())
        {
            await using var victim = new Peer(files, 0);
            await victim.ReadyAsync();
            await victim.ExpectAsync("music-fault write SY", "Cut");
            var path = Directory.GetFiles(view.Data, "*.music").Single();
            using (var body = File.OpenWrite(path)) body.SetLength(body.Length - 1);
            var original = File.ReadAllBytes(path);
            var index = File.ReadAllBytes(view.Index);
            var damage = new MusicSlot(paths).InspectDamage();
            await victim.ExpectAsync($"music-fault reset SY {stage}", "ARMED");
            await victim.AbortAsync();
            var restart = new MusicSlot(paths);
            await restart.MaintainAfterStartupAsync(default);
            if (stage != RecoveryStage.Switched)
            {
                Require(index.SequenceEqual(File.ReadAllBytes(view.Index)), "Damaged index silently overwritten.");
                restart.ResetDamage(restart.InspectDamage());
            }
            Require(restart.Query().Empty && original.SequenceEqual(File.ReadAllBytes(view.Isolated(damage.Generation))) &&
                index.SequenceEqual(File.ReadAllBytes(view.Evidence(damage.IndexHash))), "Lost reset evidence.");
            Sample(view, "recovered", 0);
            Console.WriteLine($"PASS reset {stage}");
        }
    }
}
