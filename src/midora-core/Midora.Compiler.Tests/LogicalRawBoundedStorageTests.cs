using System.Collections;
using System.Reflection;
using Midora.Domain;

namespace Midora.Compiler.Tests;

public sealed class LogicalRawBoundedStorageTests
{
    [Theory]
    [InlineData(63)]
    [InlineData(16_385)]
    public void RawSequencesRoundTripUnderZeroResidentBudget(int count)
    {
        CompilerStorageBudget budget = new(maximumResidentBytes: 0);
        object pool = Pool(budget);
        SourceReference context = new(TrackId: new(1), SegmentId: new(2), LogicalNoteId: new(3),
            EventInstrumentId: new(4), SubVoiceId: new(5), Tick: 900,
            EventInstrumentUsageId: new(6));
        Array events = Array.CreateInstance(RawEventType, count);
        for (int index = 0; index < count; index++)
        {
            SourceReference source = context with
            {
                SourceEventId = new(70 + index % 3),
                Tick = context.Tick + index,
                LogicalParameterId = new(90),
                Origin = SourceOrigin.TemplateEvent
            };
            events.SetValue(Event(context.Tick + index, index, index / 4, 11, index % 128, source), index);
        }
        object sequence = pool.GetType().GetMethod("Freeze")!.Invoke(pool,
            [events, context, 0L, CancellationToken.None])!;
        pool.GetType().GetMethod("Seal")!.Invoke(pool, null);
        Assert.True(budget.SpillBytes > 0);
        Assert.Equal(0, budget.ResidentBytes);
        Assert.Equal(events.Cast<object>(), ((IEnumerable)sequence).Cast<object>());
        Assert.Equal(events.Cast<object>(), ((IEnumerable)sequence).Cast<object>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RawBufferCanReadPrefixBeforeContinuingAndSealing(bool checkBank)
    {
        CompilerStorageBudget budget = new(maximumResidentBytes: 0);
        object pool = Pool(budget);
        SourceReference context = new(Tick: 0);
        object buffer = CreateBuffer(pool, context, checkBank);
        MethodInfo add = buffer.GetType().GetMethod("Add")!;
        List<object> expected = [];
        using ((IDisposable)buffer)
        {
            for (int i = 0; i < 8200; i++)
            {
                object value = Event(i, i, i, 11, i % 128, context with { Tick = i });
                add.Invoke(buffer, [value]);
                expected.Add(value);
            }
            Assert.Equal(expected, ((IEnumerable)buffer).Cast<object>());
            object last = Event(9000, 9000, 9000, 11, 25, context with { Tick = 9000 });
            add.Invoke(buffer, [last]);
            expected.Add(last);
            object frozen = buffer.GetType().GetMethod("Freeze")!.Invoke(buffer, null)!;
            pool.GetType().GetMethod("Seal")!.Invoke(pool, null);
            Assert.Equal(expected, ((IEnumerable)frozen).Cast<object>());
            Assert.Null(PoolType.GetProperty("BankWrites")!.GetValue(pool));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RepeatedLargePatternsStillShareOneBoundedResidentPattern(bool checkBank)
    {
        CompilerStorageBudget budget = new();
        object pool = Pool(budget);
        SourceReference context = new(Tick: 0);
        object? first = null;
        for (int repeat = 0; repeat < 3; repeat++)
        {
            object buffer = CreateBuffer(pool, context, checkBank);
            using ((IDisposable)buffer)
            {
                MethodInfo add = buffer.GetType().GetMethod("Add")!;
                for (int index = 0; index < 8200; index++)
                    add.Invoke(buffer, [Event(index, index, index, 11, index % 128, context with { Tick = index })]);
                object sequence = buffer.GetType().GetMethod("Freeze")!.Invoke(buffer, null)!;
                object records = sequence.GetType().GetField("_events", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(sequence)!;
                if (first is null) first = records;
                else Assert.Same(first, records);
            }
        }
        pool.GetType().GetMethod("Seal")!.Invoke(pool, null);
        Assert.InRange(budget.ResidentBytes, 1, 1L << 20);
        Assert.Equal(0, budget.SpillBytes);
    }

    [Fact]
    public void BoundedNumericInputsPreserveTargetTickTieOrderAndWholeParameterData()
    {
        // Target reduction now takes typed scalar inputs, before any CC bytes exist.
        // Adversarial ties and non-contiguous inputs straddle two 4096-row runs.
        var f = CompilerTestProject.Create();
        using var project = f.Project;
        CompilerStorageBudget budget = new(maximumResidentBytes: 0);
        var targets = new[] { MidiValueTarget.ControlChange(11), MidiValueTarget.Nrpn(16383) };
        foreach (var target in targets)
            f.Instrument.ParameterMappings.Add(new(project) { SubVoiceId = f.Voice.Id, Target = target });
        MidoraCompiler.ScalarPlan plan = new(f.Instrument, f.Voice, []);
        List<MidoraCompiler.ScalarInput> expected = [];
        using (MidoraCompiler.ScalarInputs inputs = new(plan, budget, default))
        {
            for (int i = 0; i < 8400; i++)
            {
                int group = i % 2;
                long tick = (i % 37) * 3;
                int value = group == 0 ? i % 128 : 16383 - i;
                MidoraId id = new(70 + i);
                bool curve = i < 4200;
                Assert.True(inputs.Capture(targets[group], tick, value, id, curve));
                Assert.False(inputs.Capture(MidiValueTarget.ControlChange(7), tick, 42, id, curve));
                expected.Add(new(group, tick, i, value, id, curve));
            }
            using var reader = inputs.Read()!;
            var ordered = expected.OrderBy(e => e.Index).ThenBy(e => e.Tick).ThenBy(e => e.Ordinal);
            foreach (var item in ordered)
            {
                Assert.True(reader.MoveNext());
                Assert.Equal(item, reader.Current);
            }
            Assert.False(reader.MoveNext());
            Assert.True(budget.SpillBytes > 0);
            Assert.Equal(0, budget.ResidentBytes);
        }
        Assert.Equal(0, budget.SpillBytes);
        Assert.Equal(0, budget.MetadataBytes);
        using var allWorking = budget.ReserveWorking(budget.MaximumWorkingBytes);
    }

    private static readonly Type PoolType = typeof(MidoraCompiler).GetNestedType("RawEventPatternPool", BindingFlags.NonPublic)!;
    private static readonly Type RawEventType = typeof(MidoraCompiler).GetNestedType("RawMidiEvent", BindingFlags.NonPublic)!;
    private static object Pool(CompilerStorageBudget budget) => Activator.CreateInstance(PoolType, [budget])!;
    private static object CreateBuffer(object pool, SourceReference context, bool checkBank) => PoolType.GetMethod("CreateBuffer")!
        .Invoke(pool, [context, 0L, CancellationToken.None, checkBank])!;
    private static object Event(long tick, long sequence, long group, int controller, int value, SourceReference source)
    {
        return RawEventType.GetMethod("Control", BindingFlags.Static | BindingFlags.Public)!
            .Invoke(null, [tick, controller, value, CanonicalEventRole.ControlChange, sequence, source, long.MinValue, group])!;
    }
}
