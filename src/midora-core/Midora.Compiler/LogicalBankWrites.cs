using Midora.Domain;

namespace Midora.Compiler;

public sealed partial class MidoraCompiler
{
    // Observe actual point writes, not changes to the final MIDI value. The
    // template clock can jump at Loop Start and at the entrance to the tail,
    // and a logical override can hide both writers from the final stream.
    private readonly record struct BankWrite(long Tick, MidoraId Source, int Controller, bool Dedicated, bool Curve)
    {
        public static bool TryCreate(long tick, MidiValueTarget target, MidoraId source, bool curve, out BankWrite write)
        {
            int cc = target.Kind switch
            {
                MidiValueKind.BankMsb => 0,
                MidiValueKind.BankLsb => 32,
                MidiValueKind.ControlChange when target.Number is 0 or 32 => target.Number,
                _ => -1
            };
            write = new(tick, source, cc, target.Kind != MidiValueKind.ControlChange, curve);
            return cc != -1;
        }
    }

    // One append-only store per expansion, sealed together with its patterns.
    // Incremental reuse and Cut Previous keep only the applicable slice.
    private sealed class BankCheckedSequence(RawEventPatternPool pool, IReadOnlyList<CompactRawEvent> events,
        SourceReference context, long sequence, CompilerValueStore<BankWrite> writes, long start, long length)
        : RawEventSequence(pool, events, context, sequence)
    {
        public IEnumerable<BankWrite> Writes(CancellationToken token) =>
            writes.EnumerateRange(start, length, cancellationToken: token);
    }

    private readonly record struct DispatchedBank(BankWrite Write, int Voice, int Instance, long Order)
    {
        public static readonly IComparer<DispatchedBank> ByTarget = Comparer<DispatchedBank>.Create((a, b) =>
        {
            int diff = a.Write.Tick.CompareTo(b.Write.Tick);
            if (diff == 0) diff = a.Voice.CompareTo(b.Voice);
            if (diff == 0) diff = a.Write.Controller.CompareTo(b.Write.Controller);
            return diff != 0 ? diff : a.Order.CompareTo(b.Order);
        });
    }

    // A single pair of source objects can clash on every loop iteration.
    // Retain the two write locations once per occurrence, not the expansion,
    // its storage budget, or two boxed diagnostics plus formatted text.
    private readonly record struct BankLocation(
        MidoraId Track, MidoraId Segment, MidoraId Note, MidoraId Object, bool Curve)
    {
        public static BankLocation From(AllocationGroup group, DispatchedBank item)
        {
            var voice = group.Instances[item.Instance].Voices[item.Voice].Events;
            return new(voice.TrackId, voice.SegmentId, voice.NoteId, item.Write.Source, item.Write.Curve);
        }
    }

    private readonly record struct BankConflictPair(
        long Tick, MidoraId Instrument, MidoraId Usage, MidoraId Voice,
        BankLocation Control, BankLocation Component, int Controller)
    {
        public CompilerDiagnostic Get(bool component)
        {
            var l = component ? Component : Control;
            return SemanticValidator.TemplateBankConflict(Controller, component,
                new(l.Track, l.Segment, l.Note, Instrument, Voice, l.Curve ? default : l.Object, Tick,
                    ValueCurveId: l.Curve ? l.Object : default,
                    Origin: l.Curve ? SourceOrigin.ValueCurve : SourceOrigin.TemplateEvent,
                    EventInstrumentUsageId: Usage));
        }
    }

    private sealed class BankConflictPage(BankConflictPair[] pairs) : CompilerDiagnosticList.DiagnosticSource
    {
        public override int Count => pairs.Length * 2;
        public override DiagnosticSeverity? UniformSeverity => DiagnosticSeverity.Error;
        public override CompilerDiagnostic Get(int index) => pairs[index / 2].Get((index & 1) != 0);

        public override void CollectRetainedStorage(Midora.Common.RetainedStorageCollector collector)
        {
            if (collector.Add(this, 32)) collector.Array(pairs);
        }
    }

    private static CompilerDiagnosticList CollectExpandedBankConflicts(AllocationGroup[] groups, long end,
        CompilerStorageBudget budget, CancellationToken token)
    {
        const int pageSize = 512;
        CompilerDiagnosticList.Builder? errors = null;
        List<BankConflictPair>? page = null;
        foreach (var group in groups)
        {
            CompilerExternalSorter<DispatchedBank>? sorter = null;
            try
            {
                long order = 0;
                for (int i = 0; i < group.Instances.Count; i++)
                {
                    if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                    var voices = group.Instances[i].Voices;
                    for (int v = 0; v < voices.Length; v++)
                    {
                        if (voices[v].Events is not BankCheckedSequence sequence) continue;
                        foreach (var write in sequence.Writes(token))
                        {
                            if (write.Tick >= end) continue;
                            sorter ??= new(budget, DispatchedBank.ByTarget, token, runSize: 4096);
                            sorter.Add(new(write, v, i, order++));
                        }
                    }
                }
                if (sorter == null) continue;
                using var reader = sorter.ReadSorted(token).GetEnumerator();
                bool more = reader.MoveNext();
                while (more)
                {
                    var first = reader.Current;
                    DispatchedBank? ordinary = null, dedicated = null;
                    do
                    {
                        if (reader.Current.Write.Dedicated) dedicated = reader.Current;
                        else ordinary = reader.Current;
                        more = reader.MoveNext();
                    } while (more && reader.Current.Write.Tick == first.Write.Tick
                        && reader.Current.Voice == first.Voice
                        && reader.Current.Write.Controller == first.Write.Controller);
                    if (ordinary.HasValue && dedicated.HasValue)
                    {
                        var voice = group.Instances[first.Instance].Voices[first.Voice].Events;
                        (page ??= []).Add(new(first.Write.Tick, voice.InstrumentId, voice.UsageId, voice.VoiceId,
                            BankLocation.From(group, ordinary.Value), BankLocation.From(group, dedicated.Value),
                            first.Write.Controller));
                        if (page.Count == pageSize) Flush();
                    }
                }
            }
            finally { sorter?.Dispose(); }
        }
        if (page is { Count: > 0 }) Flush();
        return errors?.Build() ?? CompilerDiagnosticList.Empty;

        void Flush()
        {
            var source = new BankConflictPage(page!.ToArray());
            errors ??= new();
            int index = errors.AddSource(source);
            errors.AddRange(index, 0, source.Count);
            page.Clear();
        }
    }
}
