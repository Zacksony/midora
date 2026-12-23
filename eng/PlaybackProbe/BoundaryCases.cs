using Midora.Compiler;
using static Sample;

// VI-b2 counterexamples. Never turn the observed omission or internal exception
// into a success condition: retain expected and actual, separately.
internal static class BoundaryCases
{
    static MidoraProject Score(int ppqn = 32767, decimal tempo = 300)
    {
        var p = new MidoraProject(ppqn);
        p.Conductor.Tempos[0] = p.Conductor.Tempos[0] with { BeatsPerMinute = tempo };
        return p;
    }

    static MidiSegment Add(MidoraProject p, long start, long duration, MidiChannelRoot? shared = null)
    {
        var track = new PureMidiTrack(p) { Name = "Test" };
        ProjectGraphConstruction.AddPureMidiTrack(p, shared ?? new MidiChannelRoot(p) { Name = "Root" }, track, addRoot: shared is null);
        var m = new MidiSegment(p) { ProjectStartTick = start, LengthTicks = duration };
        track.Segments.Add(m);
        return m;
    }

    static void AddNote(MidoraProject p, MidiSegment s, long position, long length, int key = 60, int order = 0)
    {
        s.Notes.Add(new(p)
        {
            StartTick = position,
            LengthTicks = length,
            Key = key,
            NoteOnVelocity = 64,
            NoteOffVelocity = 50,
            NoteOnOrder = order,
            NoteOffOrder = order + 1
        });
    }

    static void AddExpression(MidoraProject p, MidiSegment s, long position, int value, int order = 0) =>
        s.ChannelEvents.Add(new(p) { Tick = position, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = value, Order = order });

    static void AddLogic(MidoraProject p)
    {
        EventInstrument instrument = new(p) { Name = "Definition", TemplateLengthTicks = 480 };
        SubVoice voice = new(p);
        voice.Events.Add(TemplateEvent.Note(p, 0, 480, 60, 100));
        instrument.SubVoices.Add(voice); p.EventInstruments.Add(instrument);
        LogicalTrack track = new(p) { Name = "Logical" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(p, track, instrument.Id);
        Segment segment = new(p) { ProjectStartTick = 830, LengthTicks = 1 };
        segment.Notes.Add(new(p) { StartTick = 0, LengthTicks = 1, Note = 60, Velocity = 100 });
        track.Segments.Add(segment);
    }

    static long Frame(long ticks, int rate, int ppqn = 32767, int tempo = 300)
    {
        long denominator = (long)ppqn * tempo;
        return checked((ticks * 60 * rate + denominator / 2) / denominator);
    }

    public static void Run()
    {
        foreach (int hz in new[] { 48000, 96000, 192000 })
            foreach (string kind in new[] { "covered", "later" })
                Capture(kind, 830, 831, hz);
        Capture("covered", 830, 832);
        Capture("half", 10, 11, 8000);
        foreach (var kind in new[]{"short","empty","logic","other","one-positive","trim","tiny-note",
                  "overlap","abut","apart","controller","gap"})
            Capture(kind, kind == "trim" ? 830 : 0, 10000);
        Capture("short", 829, 10000);
        Capture("short", 830, 10000);
        Windows(32767, 300);
        Windows(960, 120);
    }
    static void Capture(string kind, long start, long end, int hz = 48000)
    {
        SessionId = $"{kind}-{start}-{end}-{hz}";
        int ppqn = kind == "half" ? 4000 : 32767;
        int tempo = kind == "half" ? 240 : 300;
        using var p = Score(ppqn, tempo);
        if (kind == "logic") AddLogic(p);
        else if (kind == "later") AddNote(p, Add(p, 840, 1000), 0, 100);
        else if (kind is "covered" or "half" or "tiny-note" or "trim")
        {
            var segment = Add(p, 0, kind == "trim" ? 831 : 10000);
            AddNote(p, segment, kind == "tiny-note" ? 830 : 0, kind == "tiny-note" ? 1 : segment.LengthTicks);
        }
        else
        {
            var segment = Add(p, kind == "one-positive" ? 831 : 830, kind == "gap" ? 9170 : 1);
            if (kind == "controller") AddExpression(p, segment, 0, 40);
            else if (kind != "empty") AddNote(p, segment, 0, segment.LengthTicks);
            if (kind is "overlap" or "abut" or "apart" or "controller" or "gap" or "other")
            {
                int t = kind switch { "abut" => 831, "apart" => 832, _ => 0 };
                var second = Add(p, t, kind == "gap" ? 829 : t == 0 ? 10000 : 400, kind == "other" ? null : p.MidiChannelRoots[0]);
                AddNote(p, second, 0, second.LengthTicks, 63);
            }
        }
        p.Conductor.EndMarker = new(p, Math.Max(end, 11000));
        using var compiler = new MidoraCompiler();
        var r = compiler.CompileFull(p, new() { Purpose = CompilationPurpose.Playback, StartTick = start, EndTick = end });
        Require(r.IsConsumable && r.StartTick == start && r.EndTick == end, $"Wrong task bounds {kind}: {r.StartTick}:{r.EndTick}, {string.Join(";", r.Diagnostics.Take(2))}");
        long expected = Frame(end - start, hz, ppqn, tempo);
        foreach (bool file in new[] { false, true })
        {
            MidiRenderPlan? plan = null;
            string? observed = null;
            try { plan = file ? MidiRenderPlanAdapter.Create(r, hz) : MidiRenderPlanAdapter.CreateRealtime(r, hz); }
            catch (ArgumentOutOfRangeException e) when (e.ParamName == "startFrame") { observed = e.ParamName; }
            var spans = plan?.Segments.ToArray().Select(x => new { x.StartFrame, x.EndFrame }).ToArray();
            var cc = plan is null ? null : Source.Events(plan).Where(x => x.Message.Byte0 == 176 && x.Message.Byte1 == 11).Select(x => new { x.SampleFrame, value = x.Message.Byte2 }).ToArray();
            bool matches = plan?.TotalFrameCount == expected;
            if (kind == "controller" && plan != null)
                matches &= cc!.Select(x => (x.SampleFrame, (int)x.value)).SequenceEqual([(0L, 127), (243L, 40), (2930L, 127)]);
            Log(new { test = "boundary", kind, file, start, end, hz, expected, actual = plan?.TotalFrameCount, observed, spans, cc, matches });
            CheckHealth(matches, SessionId, "VI-b2: collapsed segment / state");
        }
    }

    static void Windows(int ppqn, int tempo)
    {
        SessionId = "windows-" + ppqn;
        using var p = Score(ppqn, tempo);
        var s = Add(p, 0, 60000);
        long[] ticks = [829, 830, 831, 40958, 40959, 40960];
        AddNote(p, s, 0, 25);
        for (int i = 0; i < ticks.Length; i++)
        {
            AddNote(p, s, ticks[i], 25, 70 + i, 3 + i * 3);
            AddExpression(p, s, ticks[i], 40 + i, 2 + i * 3);
        }
        using var writer = new PureMidiContentPackWriter(Path.Combine(Root, SessionId + ".mpk"));
        foreach (var n in s.Notes)
            writer.AddNote(s.Id, new(n.Id, n.StartTick, n.LengthTicks, n.Key, n.NoteOnVelocity, n.NoteOffVelocity, n.NoteOnOrder, n.NoteOffOrder));
        foreach (var e in s.ChannelEvents)
            writer.AddChannelEvent(s.Id, new(e.Id, e.Tick, e.Kind, e.Data1, e.Data2, e.Order));
        using var pack = writer.Complete();
        foreach (bool paged in new[] { false, true })
        {
            if (paged) { s.Notes.Clear(); s.ChannelEvents.Clear(); s.AttachPagedContent(pack.GetSegmentSource(s.Id)); }
            using var compiler = new MidoraCompiler();
            var result = compiler.CompileFull(p, new() { Purpose = CompilationPurpose.Playback, StartTick = 0, EndTick = 60000 });
            Require(result.IsConsumable && result.HasPagedPureMidiEvents == paged, "Wrong storage path");
            var plan = MidiRenderPlanAdapter.CreateRealtime(result, 48000);
            var ids = plan.SourceIds.ToArray();
            long end = Frame(60000, 48000, ppqn, tempo);
            Require(plan.TotalFrameCount == end, "Projection changed the duration");
            // Only CC11 of interest and the test notes, not initialization or final cleanup.
            static bool Relevant(ScheduledPortMidiMessage v)
            {
                var m = v.Scheduled.Message;
                return m.Byte0 is 144 or 128 || m.Byte0 == 176 && m.Byte1 == 11 && m.Byte2 is >= 40 and <= 45;
            }
            var canonical = paged ? result.QueryMidiRenderEventPages(0, 60000, true).SelectMany(x => x.Items) :
                result.Events.ToArray().Select(x => new CanonicalMidiRenderEvent(x.Tick, x.ZeroBasedPort, x.Message, x.Source.TrackId, x.Source.TrackId));
            var gold = canonical
                .Select(x => new ScheduledPortMidiMessage(x.ZeroBasedPort, new(Frame(x.Tick, 48000, ppqn, tempo), x.Message,
                         Array.IndexOf(ids, x.MonitoringSourceId.Value)))).Where(Relevant).ToArray();
            Require(gold.Length == 20 && gold.All(x => x.Scheduled.SourceIndex >= 0), $"Incomplete canonical event source: {paged} {gold.Length}");
            void Compare(string path, IEnumerable<ScheduledPortMidiMessage> source)
            {
                var actual = source.Where(Relevant).ToArray();
                bool matches = actual.SequenceEqual(gold);
                static string[] Rows(IEnumerable<ScheduledPortMidiMessage> items) => items.Select(x =>
                    $"{x.Scheduled.SampleFrame}:{x.ZeroBasedPortNumber}:{x.Scheduled.SourceIndex}:{x.Scheduled.Message.PackedValue:X}").ToArray();
                Log(new { test = "window", ppqn, tempo, paged, path, end, matches, expected = Rows(gold), actual = Rows(actual) });
                CheckHealth(matches, SessionId + path, "VI-b2: note, event or order mismatch");
            }
            if (!paged)
            {
                Compare("resident", Source.Events(plan).Select(x => new ScheduledPortMidiMessage(0, x)));
                continue;
            }
            var provider = (IMidiRenderEventDemandAwarePageProvider)plan.EventPageProvider!;
            var capture = QueryCost.Demand(plan);
            Compare("wide", provider.Query(0, end));
            foreach (long cut in new[] { Frame(830, 48000, ppqn, tempo), Frame(40959, 48000, ppqn, tempo) })
            {
                Compare("split-" + cut, provider.Query(0, cut).Concat(provider.Query(cut, end)));
                Compare("demand-" + cut, provider.Query(0, cut, capture()).Concat(provider.Query(cut, end, capture())));
            }
        }
    }
}
