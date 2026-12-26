// Test-only experiments. Never linked by the application or the other suites.
// Only WarmFixture may supply inputs; no external project or sampler is accepted.
using Midora.Application;
using Midora.Compiler;
using static Sample;

static partial class StartupCases
{
    sealed class WarmFixture
    {
        public readonly MidoraProject Source;
        public WarmFixture()
        {
            Source = Project(4, 16, 100);
            Require(Source.PureMidiTracks.Count == 16 && Source.PureMidiTracks.Sum(t =>
                t.Segments.Sum(s => s.Notes.Count)) == 1600, "unbounded fixture");
        }

        public MidiProjectImportResult Import() =>
            (MidiProjectImportResult)typeof(MidiProjectImportResult)
                .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single()
                .Invoke([Source, Array.Empty<MidiProjectImportDiagnostic>(), null]);
    }

    static MidoraProject CopySource(MidoraProject p)
    {
        var snapshot = typeof(MidoraProject).Assembly.GetType("Midora.Domain.ProjectCompilationSnapshot", true)!;
        var frozen = (MidoraProject)snapshot.GetMethod("Create")!.Invoke(null, [p, CancellationToken.None])!;
        Require(p.NextStableId == frozen.NextStableId && p.TicksPerQuarterNote == frozen.TicksPerQuarterNote,
            "capture changed TPQN or ID");
        return frozen;
    }

    static MidoraProject CopyInstrument(MidoraProject p)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var snapshot = typeof(MidoraProject).Assembly.GetType("Midora.Domain.ProjectCompilationSnapshot", true)!;
        var shell = (MidoraProject)typeof(PreviewCompiler).GetMethod("CreateContextShell", flags)!.Invoke(null, [p])!;
        var copy = (EventInstrument)snapshot.GetMethod("CloneInstrument", flags)!.Invoke(null,
            [shell, p.EventInstruments.Single(), CancellationToken.None])!;
        shell.EventInstruments.Add(copy);
        Require(p.NextStableId == shell.NextStableId && copy.SubVoices.Count is > 0 and <= 8 &&
            p.EventInstruments[0].Id == copy.Id && p.EventInstruments[0].SubVoices
                .Zip(copy.SubVoices).All(pair => !ReferenceEquals(pair.First, pair.Second)), "aliased instrument");
        return shell;
    }

    static CanonicalCompiledResult Range(MidoraProject p, long from, long? end, CancellationToken token)
    {
        using var compiler = new MidoraCompiler();
        return compiler.CompileFull(p, new CompilationRequest {
            Purpose = CompilationPurpose.Playback, StartTick = from, EndTick = end
        }, token);
    }

    static void Match(CanonicalCompiledResult left, CanonicalCompiledResult right)
    {
        static IEnumerable<CanonicalMidiEvent> Events(CanonicalCompiledResult r) =>
            r.QueryEventPages(r.StartTick, r.EndTick, true).SelectMany(page => page.Items);
        static string Info(CanonicalCompiledResult x) =>
            $"{x.IsConsumable} {x.Fingerprint} {x.TotalEventCount} {x.Allocations.Length} {string.Join(", ",x.Diagnostics.Take(2))}";
        if (!left.IsConsumable || !right.IsConsumable || left.Fingerprint != right.Fingerprint ||
            !left.Tempos.SequenceEqual(right.Tempos) || !left.Allocations.SequenceEqual(right.Allocations) ||
            !Events(left).SequenceEqual(Events(right)))
            Log(new { test = "diverged", left = Info(left), right = Info(right),
                diff = !left.IsConsumable || !right.IsConsumable ? null :
                    Events(left).Zip(Events(right)).Where(x => x.First != x.Second)
                    .Select(x => x.First + " -> " + x.Second).FirstOrDefault() });

        Require(left.IsConsumable && right.IsConsumable && !left.IsPartial && !right.IsPartial &&
            left.TicksPerQuarterNote == right.TicksPerQuarterNote && left.Fingerprint == right.Fingerprint &&
            left.Purpose == right.Purpose && left.StartTick == right.StartTick && left.EndTick == right.EndTick &&
            left.TotalEventCount == right.TotalEventCount && left.Tempos.SequenceEqual(right.Tempos) &&
            left.Allocations.SequenceEqual(right.Allocations) && Events(left).SequenceEqual(Events(right)),
            "warm source, timing, allocation or events diverged");
    }

    // One running item and one debounced replacement. No Task.Run per intent,
    // no waiting on the producer when the foreground requests service.
    sealed class Anticipation : IDisposable
    {
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] static extern bool GetThreadTimes(IntPtr thread,
            out long created, out long exited, out long kernel, out long user);
        static long Cpu() => GetThreadTimes(GetCurrentThread(), out _, out _, out long k, out long u)
            ? k + u : throw new InvalidOperationException("Thread clock unavailable.");

        readonly object gate = new();
        readonly AutoResetEvent changed = new(false);
        readonly Thread thread;
        readonly ProjectCompilationSession owner;
        readonly long revision;
        readonly CanonicalCompiledResult publication;
        readonly long next;
        readonly string mode;
        readonly bool attached;
        bool closed;
        int pending;
        Job? latest, admitted;
        public sealed class Job
        {
            public required MidoraProject Source;
            public long Update, Begin, Finish, Canceled, Capture, MatchAt, Wall, Alloc, CpuTicks, FreezeBytes;
            public Exception? Error;
            public long Start;
            public long? End;
            public long Window;
            public EventInstrumentPreviewRequest? Request;
            public readonly CancellationTokenSource Token = new();
            public string Outcome = "new";
            public readonly Dictionary<int, CanonicalCompiledResult> Keys = new(128);
            public CanonicalCompiledResult? Landing;
            public int Voices, Maps, KnownPrograms;
            public bool Used, Exact;
        }
        public Anticipation(ProjectCompilationSession session, WarmFixture bounded, string option, bool hook = true)
        {
            owner = session;
            Require(ReferenceEquals(session.Project, bounded.Source) && session.IsCompilationCurrent, "fixture not published");
            Require(owner.Project.PureMidiTracks.Count + owner.Project.Tracks.Count <= 16, "speculation track budget");
            mode = option;
            revision = owner.SourceRevision;
            publication = owner.LastAttempt;
            next = owner.Project.NextStableId;
            thread = new(Produce) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            attached = hook;
            if (hook)
            {
                Hook("CandidateRange", (Func<ProjectCompilationSession, long, long?, int, CanonicalCompiledResult?>)TakeRange);
                Hook("CandidateKey", (Func<ProjectCompilationSession, EventInstrumentPreviewRequest, long, CanonicalCompiledResult?>)TakeKey);
            }
            thread.Start();
        }

        static void Hook(string name, Delegate? value)
        {
            var field = typeof(PlaybackController).GetField(name)
                ?? throw new InvalidOperationException("Missing isolated startup hook " + name);
            if (value != null) Require(field.GetValue(null) == null, "duplicate startup owner");
            field.SetValue(null, value);
        }
        bool Current(ProjectCompilationSession session) => ReferenceEquals(owner, session) &&
            owner.IsCompilationCurrent && revision == owner.SourceRevision &&
            ReferenceEquals(publication, owner.LastAttempt) && next == owner.Project.NextStableId;

        public Job? Offer(long from, long? end = null, EventInstrumentPreviewRequest? key = null, long window = 16000)
        {
            Clear();
            if (mode is "Original" or "A" or "PW0" || !Current(owner)) return null;
            // The detached preview shell intentionally has no conductor.
            // Only a caller that has frozen the real cursor tempo is eligible.
            if (key != null && (key.Tempo is not > 0 || key.DirectSubVoicePitchPreview ||
                key.MutedSubVoiceIds != null || key.SoloSubVoiceIds != null)) return null;
            long begin = Stopwatch.GetTimestamp(), bytes = GC.GetAllocatedBytesForCurrentThread();
            var j = new Job { Update = begin, Start = from, End = end, Request = key, Window = window,
                Source = key == null ? CopySource(owner.Project) : CopyInstrument(owner.Project) };
            j.Capture = Stopwatch.GetTimestamp() - begin;
            j.FreezeBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            lock (gate) { latest = j; pending = 1; }
            changed.Set();
            return j;
        }

        public void Clear()
        {
            lock (gate)
            {
                Job? old = latest;
                latest = null;
                pending = 0;
                admitted = null;
                if (old != null && old.Finish == 0)
                {
                    old.Canceled = Stopwatch.GetTimestamp();
                    old.Token.Cancel();
                    if (old.Begin == 0) { old.Outcome = "replaced"; old.Finish = old.Canceled; }
                }
            }
        }

        void Produce()
        {
            while (true)
            {
                Job? job;
                int wait = Timeout.Infinite;
                lock (gate)
                {
                    if (closed) return;
                    job = pending == 0 ? null : latest;
                    if (job != null)
                    {
                        wait = Math.Max(0, (int)Math.Ceiling(80 - Stopwatch.GetElapsedTime(job.Update).TotalMilliseconds));
                        if (wait == 0)
                        {
                            job.Begin = Stopwatch.GetTimestamp();
                            pending = 0;
                        }
                    }
                }
                if (wait != 0) { changed.WaitOne(wait); continue; }
                Work(job!);
            }
        }

        void Work(Job j)
        {
            long startAlloc = GC.GetAllocatedBytesForCurrentThread();
            long startCpu = Cpu();
            bool Budget()
            {
                j.Token.Token.ThrowIfCancellationRequested();
                j.Alloc = GC.GetAllocatedBytesForCurrentThread() - startAlloc + j.FreezeBytes;
                j.CpuTicks = Cpu() - startCpu;
                j.Wall = Stopwatch.GetTimestamp() - j.Begin + j.Capture;
                return j.CpuTicks <= TimeSpan.TicksPerMillisecond * 100 && j.Alloc <= 32L << 20 &&
                    j.Wall <= Stopwatch.Frequency / 4;
            }
            string outcome = "rejected";
            try
            {
                if (!Budget()) return;
                if (j.Request is { } key)
                {
                    var instrument = j.Source.EventInstruments.Single(x => x.Id == key.EventInstrumentId);
                    j.Voices = instrument.SubVoices.Count(v => key.SubVoiceId is null || key.SubVoiceId == v.Id);
                    j.Maps = instrument.MappingFunctions.Count;
                    // Only this generated, non-dynamic initial state is a known Program.
                    // No inference from a key, no font or preset load at this stage.
                    j.KnownPrograms = j.Maps == 0 ? 1 : 0;
                    if (mode is "PW2" or "Both")
                    {
                        var compiler = new PreviewCompiler();
                        for (int i = 0; i < 128; ++i)
                        {
                            if (!Budget()) return;
                            var value = compiler.CompileHeldEventInstrumentGateOpen(j.Source,
                                key with { Pitch = i }, j.Window);
                            if (!Budget()) return;
                            if (!value.IsConsumable || value.IsPartial) continue;
                            j.Keys.Add(i, value);
                            // Stop with headroom for a whole compilation or release work.
                            if (j.Alloc > 24L << 20 || j.CpuTicks >= 750000 ||
                                j.Wall >= Stopwatch.Frequency / 5) break;
                        }
                    }
                }
                else
                {
                    j.Landing = Range(j.Source, j.Start, j.End, j.Token.Token);
                    if (!j.Landing.IsConsumable || j.Landing.IsPartial) return;
                }
                if (Budget()) outcome = "ready";
            }
            catch (OperationCanceledException) when (j.Token.IsCancellationRequested) { }
            catch (Exception ex) { j.Error = ex; }
            finally
            {
                j.Alloc = GC.GetAllocatedBytesForCurrentThread() - startAlloc + j.FreezeBytes;
                j.CpuTicks = Cpu() - startCpu;
                j.Wall = Stopwatch.GetTimestamp() - j.Begin + j.Capture;
                lock (gate)
                {
                    j.Outcome = latest != j ? "canceled" :
                        j.Alloc > 32L << 20 || j.CpuTicks > 1000000 || j.Wall > Stopwatch.Frequency / 4
                            ? "over" : outcome;
                    Volatile.Write(ref j.Finish, Stopwatch.GetTimestamp());
                }
            }
        }

        // Called at input, not during later output negotiation. Anything still
        // running at T0 loses; we must never wait for it or credit a late hit.
        public void Foreground()
        {
            lock (gate)
            {
                if (latest is { Finish: > 0, Outcome: "ready" } j) admitted = j;
                else Clear();
            }
        }

        public CanonicalCompiledResult? TakeRange(ProjectCompilationSession session, long from, long? end, int hz)
        {
            if (!Current(session)) return null;
            lock (gate)
            {
                if (admitted is not { Landing: { } value } j || j.Start != from || j.End != end || hz <= 0)
                    return null;
                j.MatchAt = Stopwatch.GetTimestamp();
                j.Used = j.Exact = true;
                admitted = null;
                return value;
            }
        }

        public CanonicalCompiledResult? TakeKey(ProjectCompilationSession session, EventInstrumentPreviewRequest key, long window)
        {
            if (!Current(session) || key.Pitch is not { } pitch ||
                key.MutedSubVoiceIds != null || key.SoloSubVoiceIds != null) return null;
            Job job;
            lock (gate)
            {
                if (admitted is not { Request: { } original } j || j.Window != window ||
                    original != (key with { Pitch = original.Pitch })) return null;
                j.MatchAt = Stopwatch.GetTimestamp();
                j.Used = true;
                admitted = null;
                job = j;
                if (job.Keys.TryGetValue(pitch, out var value))
                {
                    j.Exact = true;
                    return value;
                }
            }
            return new PreviewCompiler().CompileHeldEventInstrumentGateOpen(job.Source, key, window);
        }

        public void Report(string name, Job? j)
        {
            Require(j == null || Volatile.Read(ref j.Finish) != 0, "producer still active");
            Log(new { test = "warm", mode, name, j?.Outcome, j?.Used, j?.Exact, j?.MatchAt, j?.Canceled, j?.Begin,
                j?.Update, j?.Finish, j?.Alloc, j?.CpuTicks, j?.Wall, j?.Capture, j?.FreezeBytes,
                coverage = j?.Keys.Count, j?.Maps, j?.Voices, j?.KnownPrograms, error = j?.Error?.GetType().Name });
            Require(j == null || (j.Error == null && j.Outcome is "replaced" or "canceled" or "ready" &&
                (j.Canceled == 0 || Stopwatch.GetElapsedTime(j.Canceled, j.Finish).TotalMilliseconds <= 100)), "warm limits");
        }

        public void Dispose()
        {
            if (attached) { Hook("CandidateRange", null); Hook("CandidateKey", null); }
            lock (gate) { Clear(); closed = true; }
            changed.Set();
            Require(thread.Join(2000), "warm thread timeout");
            changed.Dispose();
        }
    }

    public static void Proof()
    {
        Require(TestBank == null, "no fonts in anticipation proof");
        var f = new WarmFixture();
        var p = f.Source;
        using (var session = new ProjectCompilationSession(p))
        using (var range = new Anticipation(session, f, "Landing", false))
        {
            long id = p.NextStableId;
            var replaced = range.Offer(400)!;
            var j = range.Offer(2000, 6000)!;
            Require(SpinWait.SpinUntil(() => Volatile.Read(ref j.Finish) > 0, 2000), "no producer");
            range.Foreground();
            range.Report("superseded", replaced);
            Require(!replaced.Used && range.TakeRange(session, 2001, 6000, 48000) == null &&
                range.TakeRange(session, 2000, null, 48000) == null, "wrong landing accepted");
            var chosen = range.TakeRange(session, 2000, 6000, 48000);
            range.Report("matched", j);
            Match(chosen!, session.CompileForPlayback(2000, 6000));
            var dropped = range.Offer(100)!;
            range.Foreground();
            Require(range.TakeRange(session, 100, null, 48000) == null, "deferred start");
            var more = range.Offer(400)!;
            Require(SpinWait.SpinUntil(() => Volatile.Read(ref more.Begin) > 0, 2000), "no second producer");
            range.Clear();
            Require(SpinWait.SpinUntil(() => Volatile.Read(ref more.Finish) > 0, 2000) &&
                range.TakeRange(session, 400, null, 44100) == null, "late promotion");
            range.Report("stop", dropped);
            range.Report("interrupt", more);
            Require(p.NextStableId == id, "source ID consumed");
        }
        var def = new EventInstrument(p) { Name = "Test", TemplateLengthTicks = 1200 };
        var voice = new SubVoice(p);
        voice.Events.Add(TemplateEvent.Note(p, 0, 1200, 60, 80));
        def.SubVoices.Add(voice);
        p.EventInstruments.Add(def);
        var v2 = new SubVoice(p);
        v2.Events.Add(TemplateEvent.Note(p, 1, 50, 61, 50));
        def.SubVoices.Add(v2);
        var compiler = new PreviewCompiler();
        long next = p.NextStableId;
        using (var session = new ProjectCompilationSession(p))
        {
            foreach (bool one in new[] { false, true })
            {
                var key = new EventInstrumentPreviewRequest(def.Id, one ? voice.Id : null, 60, 80, Tempo: 120);
                var frozen = CopyInstrument(p);
                int tests = 0;
                foreach (int velocity in new[] { 1, 80, 127 })
                for (int i = 0; i < 128; ++i)
                {
                    var actual = key with { Pitch = i, Velocity = velocity };
                    var baseline = compiler.CompileHeldEventInstrumentGateOpen(p, actual, 16000);
                    var copy = compiler.CompileHeldEventInstrumentGateOpen(frozen, actual, 16000);
                    if (i == 127 && !baseline.IsConsumable)
                        Require(!baseline.IsConsumable && !copy.IsConsumable &&
                            baseline.Diagnostics.Any(x => x.Code == "MIDORA2101") &&
                            baseline.Diagnostics.SequenceEqual(copy.Diagnostics), "transposition refusal changed");
                    else Match(baseline, copy);
                    tests++;
                }
                Log(new { test = "keys", one, tests });
                foreach (var mode in new[] { "PW1", "PW2" })
                {
                    using var pw = new Anticipation(session, f, mode, false);
                    var job = pw.Offer(0, key: key)!;
                    Require(SpinWait.SpinUntil(() => Volatile.Read(ref job.Finish) > 0, 2000), "PW timeout");
                    pw.Foreground();
                    foreach (var wrong in new[] { key with { Velocity = 81 }, key with { Tempo = 119 },
                        key with { CursorTick = 2 }, key with { SubVoiceId = v2.Id },
                        key with { DirectSubVoicePitchPreview = true }, key with { SoloSubVoiceIds = [voice.Id] },
                        key with { MutedSubVoiceIds = [voice.Id] } })
                        Require(pw.TakeKey(session, wrong, 16000) == null, "PW identity");
                    Require(pw.TakeKey(session, key, 32000) == null, "window changed");
                    var prepared = pw.TakeKey(session, key, 16000);
                    pw.Report(one ? "sub" : "instrument", job);
                    Match(prepared!, compiler.CompileHeldEventInstrumentGateOpen(p, key, 16000));
                    foreach (var pair in job.Keys)
                        Match(pair.Value, compiler.CompileHeldEventInstrumentGateOpen(p, key with { Pitch = pair.Key }, 16000));
                    Require(pw.TakeKey(session, key, 16000) == null, "borrowed twice");
                    string old = def.Name;
                    def.Name += ".";
                    Require(job.Source.EventInstruments.Single().Name != def.Name, "source not detached");
                    def.Name = old;
                }
            }
            Require(p.NextStableId == next, "preview consumed source ID");
        }
        ProofOfCausalKey();
        ProofOfInvalidation();
        CheckPreload();
        MeasureUnusedPreparation();
    }

    // Deliberately no listening, no hook, no device. Charge every incoming
    // gesture, even if the producer saw only the last intent in a burst.
    static void MeasureUnusedPreparation()
    {
        var apply = typeof(ProjectCompilationSession).GetMethod("ApplyEdit", BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (var mode in new[] { "Original", "Landing", "PW1", "PW2", "Both" })
        {
            var f = new WarmFixture();
            var project = f.Source;
            AddLogical(project, bind: false);
            var def = project.EventInstruments.Single();
            var key = new EventInstrumentPreviewRequest(def.Id, null, 60, 80, Tempo: 120);
            using var session = new ProjectCompilationSession(project);
            long id = project.NextStableId;
            for (int i = 0; i < 9; ++i)
            {
                var queue = new List<Anticipation.Job>();
                long before = Stopwatch.GetTimestamp();
                apply.Invoke(session, [(Action<MidoraProject>)(p => p.EventInstruments.Single().RootNote = 61 + i % 2),
                    ProjectChangeSet.Everything]);
                Require(session.IsCompilationCurrent, "unpublished edit");
                long edited = Stopwatch.GetTimestamp();
                var warm = new Anticipation(session, f, mode, false);
                long offered, ready, close;
                using (warm)
                {
                    offered = Stopwatch.GetTimestamp();
                    for (int j = 0; j < 8; ++j)
                    {
                        bool point = mode == "Landing" || mode == "Both" && ((i+j) & 1) == 0;
                        var job = point ? warm.Offer(50 + j) : warm.Offer(0, key: key);
                        if (job != null) queue.Add(job);
                    }
                    Require(queue.Count == (mode == "Original" ? 0 : 8), "offer lost");
                    ready = Stopwatch.GetTimestamp();
                    if (queue.Count != 0)
                    {
                        var last = queue[^1];
                        if (i % 3 == 1)
                            Require(SpinWait.SpinUntil(() => Volatile.Read(ref last.Begin) != 0, 2000), "dispatch timeout");
                        if (i % 3 == 2)
                            Require(SpinWait.SpinUntil(() => Volatile.Read(ref last.Finish) != 0, 2000), "production timeout");
                    }
                    close = Stopwatch.GetTimestamp();
                    warm.Clear();
                }
                long done = Stopwatch.GetTimestamp();
                Require(project.NextStableId == id && queue.All(x => !x.Used && x.Error == null && x.Finish > 0 &&
                    (x.Outcome is "ready" or "canceled" or "replaced") && (x.Canceled == 0 ||
                    Stopwatch.GetElapsedTime(x.Canceled, x.Finish).TotalMilliseconds <= 100)), $"late or failed work {mode}/{i} id={project.NextStableId - id}: " +
                    string.Join("; ", queue.Select(x => $"{x.Outcome}: {x.Alloc}, {x.CpuTicks}, {x.Wall}, {x.Finish - x.Canceled}, {x.Error}")));
                Log(new { test = "edit-only", mode, i, revision = session.SourceRevision, edits = edited-before,
                    freeze = ready-offered, start = offered-edited, settle = done-close, count = queue.Count,
                    captures = queue.Sum(x => x.FreezeBytes), cpu = queue.Sum(x => x.CpuTicks),
                    allocated = queue.Sum(x => x.Begin == 0 ? x.FreezeBytes : x.Alloc),
                    began = queue.Count(x => x.Begin != 0), completed = queue.Count(x => x.Outcome == "ready"),
                    hits = queue.Count(x => x.Used) });
            }
        }
    }

    // An entirely separate fixture keeps the timing inputs and each of
    // their warm budgets unchanged. Exercise mappings, loop expansion,
    // tempo, the window following a renewal, Gate End and release.
    static void ProofOfCausalKey()
    {
        var fixture = new WarmFixture();
        var p = fixture.Source;
        var instrument = new EventInstrument(p)
        {
            Name = "Causal", TemplateLengthTicks = 2000, RequiresChannelIsolation = true,
            PreRollTicks = 12, LoopStartTick = 192, LoopEndTick = 720
        };
        var voice = new SubVoice(p);
        var other = new SubVoice(p);
        p.EventInstruments.Add(instrument);
        instrument.SubVoices.Add(voice);
        instrument.SubVoices.Add(other);
        p.GlobalInitialState.Controllers[1] = 55;
        p.GlobalResetDefaults.Controllers[1] = 12;
        instrument.InitialState.Controllers[7] = 99;
        voice.InitialState.Controllers[10] = 21;
        instrument.Envelopes.Add(new InstrumentEnvelope(p) { Name = "Closure", ReleaseTicks = 255 });
        voice.Events.Add(TemplateEvent.Note(p, 0, 2000, 60, 100));
        other.Events.Add(TemplateEvent.Note(p, 200, 120, 59, 30));
        foreach (var (tick, cc, from) in new[] {
            (12, 11, MappingSource.GateLength), (200, 12, MappingSource.TriggerVelocity),
            (280, 13, MappingSource.TriggerNote) })
        {
            var point = TemplateEvent.ControlChange(p, tick, cc, 1);
            point.ValueMappings.Add(new ValueMappingStep(p) { Source = from, Operation = MappingOperation.Override });
            point.ValueTargetSettings.Overflow = MappingOverflow.Clamp;
            voice.Events.Add(point);
        }
        var before = p.NextStableId;
        var shadow = CopyInstrument(p);
        var compiler = new PreviewCompiler();
        int n = 0;
        foreach (int pitch in new[] { 48, 60, 71 })
        foreach (int velocity in new[] { 1, 80, 127 })
        foreach (int mode in new[] { 0, 1, 2, 3 })
        {
            var key = new EventInstrumentPreviewRequest(instrument.Id, mode == 1 ? voice.Id : null,
                pitch, velocity, Tempo: 108.75m, CursorTick: 477)
            {
                MutedSubVoiceIds = mode == 2 ? [other.Id] : null,
                SoloSubVoiceIds = mode == 3 ? [voice.Id] : null
            };
            foreach (int window in new[] { 800, 1600 })
            {
                var live = compiler.CompileHeldEventInstrumentGateOpen(p, key, window);
                Match(live, compiler.CompileHeldEventInstrumentGateOpen(shadow, key, window));
                Require(live.Events.ToArray().Any(x => x.Role == CanonicalEventRole.ControlChange &&
                    x.Message.Byte1 == 11 && x.Message.Byte2 == 127), "open sentinel was changed");
                n++;
            }
            foreach (var (length, frontier) in new[] { (48, 750), (96, 82), (1, 1234), (65000, 301) })
            {
                var live = compiler.CompileHeldEventInstrumentGateEnd(p, key, length, frontier);
                Match(live, compiler.CompileHeldEventInstrumentGateEnd(shadow, key, length, frontier));
                Require(live.Events.ToArray().Any(x=>x.Role==CanonicalEventRole.ControlChange &&
                    x.Message.Byte1 == 11 && x.Message.Byte2 == Math.Min(length,127)), "gate duration != frontier");
                n++;
            }
        }
        Require(p.NextStableId == before, "preview changed source identity");
        Log(new { test="key-expansion", checkedCases=n });
    }

    static void ProofOfInvalidation()
    {
        var f = new WarmFixture();
        var p = f.Source;
        var def = new EventInstrument(p) { Name = "Tempo", TemplateLengthTicks = 1000 };
        var voice = new SubVoice(p);
        def.SubVoices.Add(voice);
        p.EventInstruments.Add(def);
        voice.Events.Add(TemplateEvent.Note(p, 3, 910, 60, 95));
        for (int i = 1; i <= 64; ++i)
            p.Conductor.Tempos.Add(new TempoChange(p, i * 7, 90m + i * .25m));
        using var session = new ProjectCompilationSession(p);
        using var other = new ProjectCompilationSession(CopySource(p));
        using var warm = new Anticipation(session, f, "PW1", false);
        var key = new EventInstrumentPreviewRequest(def.Id, null, 60, 80, CursorTick: 447);
        var frozen = CopyInstrument(p);
        var compiler = new PreviewCompiler();
        Require(warm.Offer(0, key: key) == null, "implicit cursor tempo reused");
        int n = 0;
        foreach (var tick in new long[] { 0, 6, 7, 8, 447, 448, 449, 920 })
        {
            var actual = key with { CursorTick = tick };
            var bpm = p.Conductor.Tempos.Where(x => x.Tick <= tick).MaxBy(x => x.Tick)!.BeatsPerMinute;
            Match(compiler.CompileHeldEventInstrumentGateOpen(p, actual, 16000),
                compiler.CompileHeldEventInstrumentGateOpen(frozen, actual with { Tempo = bpm }, 16000));
            n++;
        }
        key = key with { Tempo = 105.75m };
        // Switching between edit/preview modes must displace the one landing slot too.
        var stale = warm.Offer(1, 300)!;
        var job = warm.Offer(0, key: key)!;
        Require(SpinWait.SpinUntil(() => Volatile.Read(ref job.Finish) > 0, 2000), "warm deadline");
        warm.Foreground();
        Require(job.Outcome == "ready" && warm.TakeKey(other, key, 16000) == null &&
            warm.TakeRange(session, 1, 300, 48000) == null && !stale.Used, "foreign or stale item");
        long revision = session.SourceRevision;
        var apply = typeof(ProjectCompilationSession).GetMethod("ApplyEdit", BindingFlags.Instance | BindingFlags.NonPublic)!;
        void Change(string name) => apply.Invoke(session,
            [(Action<MidoraProject>)(x => x.EventInstruments.Single().Name = name), ProjectChangeSet.Everything]);
        Change("revised");
        Require(session.SourceRevision != revision && warm.TakeKey(session, key, 16000) == null &&
            warm.Offer(0, key: key) == null && !job.Used, "obsolete generation");
        // Undo restores the input, never the owning publication.
        Change("Tempo");
        Require(warm.TakeKey(session, key, 16000) == null, "resurrected item");
        using var active = new Anticipation(session, f, "PW1", false);
        var beforeClose = active.Offer(0, key: key)!;
        Require(SpinWait.SpinUntil(() => Volatile.Read(ref beforeClose.Finish) > 0, 2000), "late close");
        active.Foreground();
        active.Clear();
        Require(active.TakeKey(session, key, 16000) == null && !beforeClose.Used, "post-clear promotion");
        Log(new { test = "revision-and-cursor", checks = n, stale.Outcome, job.Used });
    }

    // Admission only, never dispatch a speculative BASS request. Model the
    // single command owner and a load with no proven upper bound or rollback.
    // Synthetic "bytes" below are counterexamples, never real allocations.
    sealed class PreloadProxy
    {
        public bool Dispatched, Revoked, Published, Closed;
        public long Resident, Read;
        public int Attempts;
        public readonly HashSet<int> Required = [0];
        public void Apply(string command)
        {
            Revoked = true;
            Published = false;
            switch (command)
            {
                case "key": case "play": Required.Add(12); break;
                case "settings": case "reset": case "adopt": case "close": Closed = true; break;
                case "cancel": break;
                default: throw new ArgumentException(command);
            }
            // Revoking an experiment must not free a bank in formal use.
        }

        public void Load(string profile, Action revoke)
        {
            if (Revoked) return;
            Attempts++;
            Dispatched = true;
            revoke(); // deterministic interleaving at native call boundary
            bool success = false;
            switch (profile)
            {
                case "huge": Resident = Read = 1L << 32; success = true; break;
                case "slow": Resident = Read = 16384; success = true; break;
                case "partial": Read = 1L << 22; Resident = 1L << 20; break;
                case "not-available": break; // no speculative all-bank retry
                case "fault": Read = 512; break;
                default: throw new ArgumentException(profile);
            }
            Published = success && !Revoked;
        }
    }

    static void CheckPreload()
    {
        int transitions = 0, blocked = 0, outstanding = 0, partial = 0, skipped = 0;
        string[] commands = ["key", "play", "cancel", "settings", "reset", "adopt", "close"];
        string[] profiles = ["huge", "slow", "partial", "not-available", "fault"];
        foreach (string command in commands)
        foreach (string profile in profiles)
        foreach (int phase in new[] { 0, 1, 2 })
        {
            var p = new PreloadProxy();
            if (phase == 0) p.Apply(command);
            p.Load(profile, () =>
            {
                if (phase != 1) return;
                p.Apply(command);
                ++blocked; // owner still inside native load when needed
            });
            Require(p.Published == (phase == 2 && profile is "huge" or "slow"), "false hit");
            if (phase == 2) p.Apply(command);
            Require(p.Revoked && !p.Published && p.Attempts == (phase == 0 ? 0 : 1)
                && p.Closed == (command is "settings" or "reset" or "adopt" or "close")
                && p.Required.Contains(0) && p.Required.Contains(12) == (command is "play" or "key"),
                "revoke or redispatch " + command);
            if (p.Resident > 0) ++outstanding;
            if (!p.Dispatched && p.Read == 0) ++skipped;
            if (p.Resident > 0 && p.Read != p.Resident) ++partial;
            ++transitions;
        }
        Require(transitions == 105 && blocked == 35 && skipped == 35 &&
                outstanding == 42 && partial == 14, "dispatch coverage");
        Log(new { test = "font-eligibility", transitions, blocked, skipped, outstanding, partial,
            commands, profiles, nativeCalls = 0 });
        CheckBlockedDispatch();
    }

    static void CheckBlockedDispatch()
    {
        // No native call. Model an already-dispatched FontLoad on the only
        // command thread. Revoking a request before dispatch is insufficient.
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var foreground = new ManualResetEventSlim();
        using var revoked = new CancellationTokenSource();
        long bytes = 0;
        int installed = 0;
        var thread = new Thread(() =>
        {
            entered.Set();
            if (!release.Wait(3000)) return;
            bytes = 1; // token for a native allocation which may outlive cancellation
            if (!revoked.IsCancellationRequested) installed++;
            foreground.Set();
        }) { IsBackground = true };
        thread.Start();
        try
        {
            Require(entered.Wait(2000), "no fake dispatch");
            revoked.Cancel();
            long start = Stopwatch.GetTimestamp();
            bool delayed = !foreground.Wait(125);
            Log(new { test = "font-proxy", delayed, queuedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds });
            Require(delayed, "front service was not obstructed");
        }
        finally { release.Set(); thread.Join(3000); }
        Require(foreground.IsSet && bytes == 1 && installed == 0, "revoked preload recorded");
    }
}
