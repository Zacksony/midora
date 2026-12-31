using Midora.Domain;
using Midora.Midi;

namespace Midora.Compiler.Tests;

public sealed partial class EffectiveParameterTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LogicalProgramAdoptsOnlyTheBankActiveAtExecution(bool repeat, bool explicitPc)
    {
        using Score f = new();
        f.Voice.InitialState.BankMsb = 5;
        f.Voice.InitialState.BankLsb = 7;
        f.Voice.InitialState.Program = 12;
        var pending = TemplateEvent.ControlChange(f.Project, 12, 32, 9);
        f.Voice.Events.Add(pending);
        f.Voice.Events.Add(TemplateEvent.Note(f.Project, 22, 4, 67, 100));
        if (explicitPc || !repeat) f.Voice.Events.Add(TemplateEvent.Program(f.Project, 36, repeat ? 12 : 14));
        if (repeat) f.Lane(f.Map(MidiValueTarget.Program, 12), (36, 12));
        bool applied = !repeat || explicitPc;
        foreach (long cut in new long[] { 0, 11, 12, 13, 22, 36, 37 })
        foreach (var purpose in new[] { CompilationPurpose.Playback, CompilationPurpose.AudioRender, CompilationPurpose.MidiExport })
        {
            var request = new CompilationRequest { Purpose = purpose, StartTick = cut, EndTick = 70 };
            var result = f.Compiler.CompileFull(f.Project, request);
            var rows = Output(result).Where(e => e.Tick == cut).ToArray();
            var restore = rows.Where(e => e.Role == CanonicalEventRole.RangeRestore);
            string final = repeat ? "P12" : "P14";
            string[] expected = cut switch
            {
                0 => [],
                <= 12 => ["0:5", "32:7", "P12"],
                37 when applied => ["0:5", "32:9", final],
                _ => ["0:5", "32:7", "P12", "32:9"]
            };
            Assert.Equal(expected, Timbres(restore));
            Assert.Equal(cut switch
            {
                0 => new[] { "0:5", "32:7", "P12" },
                12 => ["32:9"],
                36 when applied => [final],
                _ => []
            }, Timbres(rows.Where(e => e.Role != CanonicalEventRole.RangeRestore)));
            if (cut > 12 && (cut <= 36 || !applied))
                Assert.Equal(pending.Id, Assert.Single(rows, e => e.IsPendingBankRestore).Source.SourceEventId);
            else Assert.DoesNotContain(rows, e => e.IsPendingBankRestore);
            var cached = f.Compiler.CompileIncremental(f.Project, new(), request);
            Assert.Equal(result.Events.ToArray(), cached.Events.ToArray());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APreRollBankWriteIsPendingEvenBeforeTheTriggerAnchor(bool isolated)
    {
        using Score f = new(isolated);
        f.Instrument.PreRollTicks = 16;
        f.Trigger.StartTick = 120; // Project anchor 20, activation 4.
        f.Project.GlobalInitialState.Controllers[0] = 5;
        f.Project.GlobalInitialState.BankLsb = 7;
        f.Voice.InitialState.Program = 12;
        f.Voice.Events.Add(TemplateEvent.Bank(f.Project, 4, 9, null));
        f.Voice.Events.Add(TemplateEvent.Program(f.Project, 24, 12));
        f.Voice.Events.Add(TemplateEvent.Note(f.Project, 33, 4, 62, 100));
        foreach (var purpose in new[] { CompilationPurpose.Playback, CompilationPurpose.AudioRender, CompilationPurpose.MidiExport })
        foreach (long cut in new long[] { 0, 3, 4, 5, 8, 9, 19, 20, 21, 28, 29, 37 })
        {
            var request = new CompilationRequest { Purpose = purpose, StartTick = cut, EndTick = 44 };
            var full = f.Compiler.CompileFull(f.Project, request);
            Assert.True(full.IsConsumable, string.Join("; ", full.Diagnostics));
            var output = Output(full);
            Assert.Equal(cut switch
            {
                <= 4 => Array.Empty<string>(),
                <= 8 => ["0:5", "32:7", "P12"],
                <= 28 => ["0:5", "32:7", "P12", "0:9"],
                _ => ["0:9", "32:7", "P12"]
            }, Timbres(output.Where(e => e.Role == CanonicalEventRole.RangeRestore)));
            Assert.Equal(cut <= 28 ? new[] { "P12" } : [], Timbres(output.Where(e =>
                e.Role != CanonicalEventRole.RangeRestore && e.Tick == 28)));
            Assert.Equal(full.Events.ToArray(), f.Compiler.CompileIncremental(f.Project, new(), request).Events.ToArray());
            if (cut == 20)
            {
                var empty = f.Compiler.CompileFull(f.Project,
                    new() { Purpose = purpose, StartTick = cut, EndTick = cut });
                Assert.True(empty.IsConsumable);
                Assert.Empty(empty.Events.ToArray());
            }
        }
    }

    [Fact]
    public void LastBankComponentsNotEqualToTheirAdoptedValuesAreRestoredInDependencyOrder()
    {
        using Score f = new();
        f.Voice.InitialState.Program = 8;
        f.Voice.InitialState.BankMsb = 2;
        f.Voice.InitialState.BankLsb = 4;
        f.Voice.Events.Add(TemplateEvent.Bank(f.Project, 2, 50, 31));
        f.Voice.Events.Add(TemplateEvent.ControlChange(f.Project, 4, 0, 9));
        f.Voice.Events.Add(TemplateEvent.Bank(f.Project, 6, null, 4));
        f.Voice.Events.Add(TemplateEvent.Program(f.Project, 10, 8));
        Assert.Equal(["0:2", "32:4", "P8", "0:9", "32:31"], At(5));
        Assert.Equal(["0:2", "32:4", "P8", "0:9"], At(7));
        Assert.Equal(["0:9", "32:4", "P8"], At(11));

        string[] At(long cut) => Timbres(Output(f.Compiler.CompileFull(f.Project,
            new() { StartTick = cut, EndTick = 40 })).Where(e => e.Role == CanonicalEventRole.RangeRestore));
    }
}
