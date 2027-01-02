using System.Collections.Frozen;
using System.Diagnostics;
using System.Text.Json;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Common;
using Midora.Compiler;
using Midora.Domain;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.CoordinationProbe;

// Measure in a registered child, never in the controller. A fresh fixture and
// project per operation keep the source and history depth reproducible.
internal static partial class BulkProbe
{
    internal static async Task<int> RunAsync(Fixtures files, string size, string[] cases)
    {
        int count = int.Parse(size);
        Require(count is >= 4097 and <= 1_000_000, "Expected 4097..1000000 selected records for the bounded path.");
        Console.WriteLine($"runtime={Environment.Version}");
        var paths = MidoraProgramData.Resolve(files.A);
        MidoraProgramData.EnsureReadyAndProbe(paths);
        using var barrier = new EventWaitHandle(false, EventResetMode.ManualReset, files.Barrier);
        using var guard = new MusicTreeGuard();
        List<Peer> peers = [];
        try
        {
            foreach (string name in cases)
            {
                bool warm = name.StartsWith("warm-", StringComparison.Ordinal);
                string key = warm ? name[5..] : name;
                bool cross = key.Contains(":cross", StringComparison.Ordinal);
                await Run(0, key);
                if (cross) await Run(1, key.Replace(":cross", ":receive", StringComparison.Ordinal));

                async Task Run(int i, string operation)
                {
                    if (peers.Count <= i)
                    {
                        var peer = new Peer(files, i * 2);
                        peers.Add(peer);
                        guard.Register(peer);
                        await peer.ReadyAsync();
                        Require(peer.Root == peers[0].Root, "Mismatched installation.");
                    }
                    guard.Check(operation);
                    await peers[i].ExpectAsync($"bulk {operation} {(warm ? 8192 : count)}", "ACK");
                    var row = await peers[i].ReadAsync(600);
                    guard.Check();
                    if (!row.StartsWith('{')) throw new InvalidDataException(row);
                    Console.WriteLine((warm ? "WARM " : "BULK ") + row);
                }
            }
            guard.Report("bulk");
            // Only after all timed commands, never between cases in a group.
            for (int i = 0; i < peers.Count; i++)
            {
                guard.Check("retained");
                await peers[i].ExpectAsync("bulk retained", "ACK");
                var row = await peers[i].ReadAsync(60);
                if (!row.StartsWith('{')) throw new InvalidDataException(row);
                Console.WriteLine("RETAINED " + row);
            }
        }
        finally
        {
            List<Exception> errors = [];
            foreach (var peer in peers)
            {
                guard.Unregister(peer);
                try { await peer.DisposeAsync(); }
                catch (Exception ex) { errors.Add(ex); }
            }
            if (errors.Count != 0) throw new AggregateException(errors);
        }
        using (var storage = new MusicSlotFiles(paths))
        {
            using var gate = storage.Enter();
            var (used, reserved) = new MusicStorageBudget(storage, MusicLimits.Quota, false).Check(0);
            Require(used == 0 && reserved == 0, $"Slot not released: {used}/{reserved}.");
        }
        MusicProbe.CleanupStorage(files);
        return 0;
    }

    private static void Require(bool valid, string detail)
    {
        if (!valid) throw new InvalidDataException(detail);
    }

    // The protocol processes one group sequentially in each participant.
    // Keep probes weak: capturing an edit, clock or scope would retain the fixture.
    private static readonly List<(WeakReference Project, WeakReference Session, WeakReference Document)> Lifetimes = [];

    private static void Watch(MidoraProject project, ProjectCompilationSession session, ProjectDocumentSession document)
        => Lifetimes.Add((new(project), new(session), new(document)));

    internal static string RetentionSample()
    {
        using var process = Process.GetCurrentProcess();
        long natural = GC.GetTotalMemory(false);
        long naturalCache = BoundedEditPageCache.ResidentBytes;
        long before = process.PrivateMemorySize64;
        long committed = GC.GetGCMemoryInfo().TotalCommittedBytes;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long live = GC.GetTotalMemory(false);
        long retained = GC.GetGCMemoryInfo().TotalCommittedBytes;
        long liveCache = BoundedEditPageCache.ResidentBytes;
        process.Refresh();
        var sample = JsonSerializer.Serialize(new
        {
            Fixtures = Lifetimes.Count, LiveProjects = Lifetimes.Count(v => v.Project.IsAlive),
            LiveSessions = Lifetimes.Count(v => v.Session.IsAlive), LiveDocuments = Lifetimes.Count(v => v.Document.IsAlive),
            NaturalEditCacheBytes = naturalCache, RetainedEditCacheBytes = liveCache,
            NaturalManagedBytes = natural, NaturalPrivateBytes = before, NaturalCommittedBytes = committed,
            RetainedManagedBytes = live, RetainedCommittedBytes = retained, RetainedPrivateBytes = process.PrivateMemorySize64
        });
        Lifetimes.Clear();
        return sample;
    }

    private sealed class Timer : IProgress<TimelineEditPreparationProgress>
    {
        private readonly Stopwatch _watch = new();
        private long _allocated;
        private readonly Dictionary<string, double> _checkpoints = [];
        internal double PreparationMs, DoneMs, UndoMs, RedoMs;
        internal double ImportMs, SessionMs, SelectMs;
        internal string? ImportedFields;
        internal long Allocated;
        internal double Elapsed => _watch.Elapsed.TotalMilliseconds;
        internal void Start()
        {
            _checkpoints.Clear();
            _allocated = GC.GetTotalAllocatedBytes(true);
            _watch.Restart();
        }
        internal void Mark(string stage) => _checkpoints.TryAdd(stage, Elapsed);
        public void Report(TimelineEditPreparationProgress value) => Mark(value.Phase.ToString());
        internal void Done()
        {
            DoneMs = Elapsed;
            Allocated = GC.GetTotalAllocatedBytes(true) - _allocated;
        }
        internal void History(ProjectDocumentSession document, Func<int> count, int before, int after, Action? checkUndo = null)
        {
            long start = Stopwatch.GetTimestamp();
            document.Undo();
            UndoMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Require(!document.CanUndo && count() == before, "Undo count/history");
            checkUndo?.Invoke();
            start = Stopwatch.GetTimestamp();
            document.Redo();
            RedoMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Require(!document.CanRedo && count() == after, "Redo count/history");
        }

        internal string Result(string name, int count, int result, int selected, string hash, BoundedEditResources resources)
        {
            Require(resources.WorkingBytes == 0 && resources.ResidentBytes == 0 &&
                resources.SpillBytes == 0 && resources.BorrowedPayloadBytes == 0, "Live staging after close");
            using var process = Process.GetCurrentProcess();
            return JsonSerializer.Serialize(new
            {
                Name = name, Count = count, Result = result, Selected = selected, Hash = hash,
                DoneMs, PreparationMs, UndoMs, RedoMs, Allocated, resources.PeakWorkingBytes,
                resources.PeakResidentBytes, resources.PeakSpillBytes, resources.PeakBorrowedPayloadBytes,
                FirstMs = _checkpoints,
                ImportMs, SessionMs, SelectMs, ImportedFields,
                Closed = new
                {
                    ManagedBytes = GC.GetTotalMemory(false), CommittedBytes = GC.GetGCMemoryInfo().TotalCommittedBytes,
                    Gen2 = GC.CollectionCount(2), PrivateBytes = process.PrivateMemorySize64
                }
            });
        }
    }

    internal static string Measure(MidoraProgramDataPaths paths, string request, Fixtures files)
    {
        var parts = request.Split(' ');
        int count = int.Parse(parts[1]);
        var (type, action) = parts[0].Split(':') switch
        {
            [var source, var op] => (source, op),
            _ => throw new ArgumentException(request)
        };
        var resources = new BoundedEditResources(temporaryRoot: paths.CompilerRunsDirectory);
        using var scope = BulkEditPreparationContext.Enter(resources: resources);
        var timer = new Timer();
        using var hash = new Fingerprint();
        (int result, int selected) = type switch
        {
            "note" or "cc" or "dense-cc" or "sparse-cc" or "point-cc" or "point-bend" =>
                Direct(paths, type, action, count, timer, hash),
            "partial-note" or "partial-cc" => Partial(paths, type, action, count, timer, hash),
            "9kx2" => Imported(files, action, count, timer, hash),
            _ => Other(type, action, count, timer, hash)
        };
        return timer.Result(parts[0], count, result, selected, hash.Finish(), resources);
    }

    private static (int, int) Direct(MidoraProgramDataPaths paths, string type, string action, int n, Timer timer, Fingerprint hash)
    {
        bool events = type != "note";
        bool convert = type is "point-cc" or "point-bend";
        bool bend = type == "point-bend";
        bool send = action is "cross" or "crosscut" or "crossreplace";
        bool receive = action is "receive" or "receivecut" or "receivereplace";
        bool cut = action == "crosscut";
        bool overwrite = action == "receivereplace";
        bool local = action == "local";
        bool paste = receive || local || action == "same";
        bool join = action == "join";
        long Tick(int i) => join ? 8L * (i / 2) + 2 * (i % 2)
            : type == "sparse-cc" ? 480L * i : type == "dense-cc" ? i : 4L * i;
        int Key(int i) => (join ? i / 2 : i) % 96 + 12;

        using MidoraProject project = new(480);
        PureMidiTrack track = new(project) { Name = "Track" };
        ProjectGraphConstruction.AddPureMidiTrack(project, new(project) { Name = "Root" }, track, addRoot: true);
        long length = Tick(n) * 3 + 100;
        MidiSegment source = new(project) { LengthTicks = length };
        MidiSegment target = new(project) { ProjectStartTick = length, LengthTicks = length };
        track.Segments.Add(source);
        track.Segments.Add(target);
        long first = project.NextStableId;
        if (!receive || overwrite)
        {
            Directory.CreateDirectory(paths.SessionContentDirectory);
            using var writer = new PureMidiContentPackWriter(Path.Combine(paths.SessionContentDirectory, $"{Guid.NewGuid():N}.mpk"));
            var owner = receive ? target : source;
            for (int i = 0; i < n; i++)
            {
                if (events)
                    writer.AddChannelEvent(owner.Id, new(project.AllocateStableId(), Tick(i),
                        DirectMidiChannelEventKind.ControlChange, receive && convert ? 74 : 11, receive ? 127 : i % 100, i));
                else
                    writer.AddNote(owner.Id, new(project.AllocateStableId(), Tick(i), 2, Key(i), 90, 73, 2L * i, 2L * i + 1));
            }
            var pack = writer.Complete();
            project.RegisterRuntimeResource(pack);
            owner.AttachPagedContent(pack.GetSegmentSource(owner.Id));
        }

        using ProjectCompilationSession compilation = new(project, executionMode: ProjectCompilationExecutionMode.Background,
            backgroundDebounce: TimeSpan.FromMinutes(10));
        using ProjectDocumentSession document = new(compilation);
        Watch(project, compilation, document);
        var ids = Enumerable.Range(0, receive ? 0 : n).Select(i => new MidoraId(first + i)).ToFrozenSet();
        var kind = events ? Kind.DirectMidiEvents : Kind.DirectMidiNotes;
        MusicEndpoint from = new(kind, source.Id), to = new(kind, target.Id);
        if (convert) to = to with { PointDestination = true,
            Lane = bend ? new(MusicShape.Bend) : new(MusicShape.Controller, 74) };
        MusicSlot slot = new(paths) { Checkpoint = stage => timer.Mark("slot." + stage) };
        MidiSegment Current() => project.PureMidiTracks.Single().Segments[paste ? 1 : 0];
        int Count() => events ? Current().ChannelEvents.Count : Current().Notes.Count;
        int originalCount = Count();
        long firstResult = project.NextStableId;
        PreparedTimelineSelection? selection = null;
        ProjectChangeSet? trace = null;
        using var expression = action == "batch" ? BatchEditExpressionProgram.Compile(events ?
            new Dictionary<BatchEditField, string?> { [BatchEditField.PointValue] = "=p0+1", [BatchEditField.Tick] = null } :
            new Dictionary<BatchEditField, string?> { [BatchEditField.Velocity] = "=v0+1", [BatchEditField.Tick] = null,
                [BatchEditField.Gate] = null, [BatchEditField.KeyNumber] = null }) : null;
        ProjectEditExecution Commit(StagedProjectEdit edit)
        {
            trace = edit.Prepared.Changes;
            selection = edit.PreparedSelection;
            timer.PreparationMs = timer.Elapsed;
            return document.ExecutePrepared(edit);
        }
        if (send || action == "same")
        {
            timer.Start();
            using var receipt = new MusicCopyRequest(document, from, ids, cut: cut).Publish(slot);
            var outcome = receipt.Complete(document);
            Require(outcome.Outcome == (cut ? MusicOutcome.Cut : MusicOutcome.Copied), $"Copy: {outcome.Reason}");
        }
        if (receive || action == "same")
        {
            timer.Start();
            int choices = 0, confirmations = 0;
            using var prepared = new MusicPasteRequest(document, to, slot.Query(), 0).Prepare(slot, progress: timer,
                chooseValues: _ => { choices++; return MusicPointPolicy.Proportional; },
                confirmPoints: _ => { confirmations++; return true; });
            if (convert)
                Require(choices == (bend ? 1 : 0) && confirmations == (overwrite ? 1 : 0)
                    && prepared.PointReview is { Merged: 0, Dropped: 0, Clamped: 0 } review && review.Result == n
                    && review.Replaced == (overwrite ? n : 0), "Incorrect point conversion or impact review");
            Require(prepared.Commit(document, Commit).Changed, "Empty paste");
        }
        else if (!send)
        {
            using var transfer = local ? ProjectObjectClipboard.PrepareTransfer(document, () => events ?
                ProjectObjectClipboard.CopyDirectMidiEvents(document, source.Id, ids) :
                ProjectObjectClipboard.CopyDirectMidiNotes(document, source.Id, ids)) : null;
            using var payload = transfer?.TakePayload();
            timer.Start();
            var command = local ? events ?
                ProjectObjectClipboard.CreatePasteDirectMidiEventsCommand(document, payload!, target.Id, 0) :
                ProjectObjectClipboard.CreatePasteNotesCommand(document, payload!, target.Id, 0, true)
                : Command(events, action, source.Id, ids, expression!);
            using var lease = command as IDisposable;
            using var edit = document.PrepareEdit(command, progress: timer);
            Require(Commit(edit).Changed, "Empty edit");
        }
        timer.Done();
        int count = Count();
        if (!send || cut) timer.History(document, Count, originalCount, count);
        int expected = cut || action == "delete" ? 0 : action is "duplicate" or "split" ? 2 * n
            : join || action == "collapse" ? (n + 1) / 2 : n;
        Require(count == expected, $"Result count {count} != {expected}");
        if (paste || action is "quant" or "collapse" or "split" or "join" or "human" or "duplicate")
            Require(selection?.ResultSelectionIds.Count == (action == "duplicate" ? n : count), "Surviving selection");
        hash.SelectionAndTrace(selection, trace);
        if (events)
        {
            var values = Current().ChannelEvents.CreateObjectSource();
            for (int i = 0; i < count; i++)
            {
                var v = values.GetByOrdinal(i);
                if (paste && bend)
                    Require(v.Id.Value == firstResult + i && v.Tick == Tick(i) && v.Kind == DirectMidiChannelEventKind.PitchBend
                        && v.Data1 + 128 * v.Data2 == (i % 100 * 16383 + 63) / 127, "Pitch bend paste payload");
                else if (paste)
                    Require(v.Id.Value == firstResult + i && v.Tick == Tick(i) && v.Data1 == (convert ? 74 : 11) &&
                        v.Data2 == i % 100 && v.Kind == DirectMidiChannelEventKind.ControlChange, "CC paste payload");
                hash.Add(v.Id.Value, v.Tick, (long)v.Kind, v.Data1, v.Data2, v.Order);
            }
        }
        else
        {
            var values = Current().Notes.CreateObjectSource();
            for (int i = 0; i < count; i++)
            {
                var v = values.GetByOrdinal(i);
                if (paste)
                    Require(v.Id.Value == firstResult + i && v.StartTick == Tick(i) && v.Key == Key(i)
                        && v.NoteOffVelocity == 73 && v.NoteOnVelocity == 90 && v.LengthTicks == 2, "Note paste payload");
                hash.Add(v.Id.Value, v.StartTick, v.LengthTicks, v.Key, v.NoteOnVelocity, v.NoteOffVelocity,
                    v.NoteOnOrder, v.NoteOffOrder);
            }
        }
        if (receive || action == "same")
        {
            Require(slot.Clear(slot.Query().Change), "Clear failed");
            slot.Collect();
        }
        return (count, selection?.ResultSelectionIds.Count ?? -1);
    }

    private static IProjectEditCommand Command(bool events, string action, MidoraId id, IReadOnlyCollection<MidoraId> ids,
        BatchEditExpressionProgram expr) => events ? action switch
    {
        "move" => AdjustDirectMidiEventPoints(id, ids, 1, 0, 0, false),
        "duplicate" => AdjustDirectMidiEventPoints(id, ids, 1, 0, 0, true),
        "props" => SetDirectMidiEventValues(id, ids, data2: 101),
        "quant" => QuantizeDirectMidiEvents(id, ids, TimelineQuantizeGrid.FromCustomTicks(3)),
        "collapse" => QuantizeDirectMidiEvents(id, ids, TimelineQuantizeGrid.FromCustomTicks(8)),
        "flip" => FlipDirectMidiEventPointsHorizontal(id, ids),
        "scale" => ScaleDirectMidiEventPoints(id, ids, 2),
        "batch" => BatchEditDirectMidiEventPoints(id, ids, expr),
        "delete" => DeleteDirectMidiEvents(id, ids),
        _ => throw new ArgumentException(action)
    } : action switch
    {
        "move" => MoveDirectMidiNotes(id, ids, 1, 0),
        "duplicate" => DuplicateDirectMidiNotes(id, ids, 1, 0),
        "props" => SetDirectMidiNoteValues(id, ids, noteOnVelocity: 101),
        "quant" => QuantizeDirectMidiNotes(id, ids, new(TimelineQuantizeGrid.FromCustomTicks(3))),
        "flip" => FlipDirectMidiNotesHorizontal(id, ids),
        "vflip" => FlipDirectMidiNotesVertical(id, ids),
        "scale" => ScaleDirectMidiNotes(id, ids, 2),
        "transpose" => TransposeDirectMidiNotes(id, ids, 2),
        "left" => AdjustDirectMidiNoteEdges(id, ids, 1, 0),
        "right" => AdjustDirectMidiNoteEdges(id, ids, 0, 1),
        "batch" => BatchEditDirectMidiNotes(id, ids, expr),
        "delete" => DeleteDirectMidiNotes(id, ids),
        "human" => HumanizeDirectMidiNotes(id, ids, new(TimelineHumanizeField.Disabled, TimelineHumanizeField.Disabled, TimelineHumanizeField.Add(-5, 5), 123)),
        "split" => SplitDirectMidiNotes(id, ids, new() { Mode = NoteSplitMode.FixedPieceLength, FixedPieceLengthTicks = 1 }),
        "join" => JoinDirectMidiNotes(id, ids, new()),
        _ => throw new ArgumentException(action)
    };
}
