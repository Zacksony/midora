using Midora.Compiler;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Fact]
    public void StructureLargeVoiceRollsBackPagesOnCancellationStorageAndIdExhaustion()
    {
        using Song a = new(), b = new();
        a.Instrument.TemplateLengthTicks = 6000;
        for (int i = 0; i < 4097; i++)
            a.Voice.Events.Add(TemplateEvent.Note(a.Project, i, 5, i % 128, 90));
        var current = Share(a, Structure(a, Kind.EventInstrument), a.Instrument.Id);
        var target = Structure(b, Kind.EventInstrument);
        b.Project.AdvanceNextStableId(long.MaxValue - 3000);
        long first = b.Project.NextStableId;
        var original = b.Project.EventInstruments.ToArray();

        void Verify(BoundedEditResources resources)
        {
            Assert.Equal(0, resources.SpillBytes);
            Assert.Equal(0, resources.WorkingBytes);
            Assert.Equal(0, resources.ResidentBytes);
            Assert.Equal(first, b.Project.NextStableId);
            Assert.Equal(original, b.Project.EventInstruments);
            Assert.Same(b.Instrument, Live(b));
            Assert.False(b.Doc.CanUndo);
            Assert.Equal(current, _slot.Query());
        }

        var tiny = new BoundedEditResources(new(maximumResidentBytes: 0, maximumSpillBytes: 1),
            _paths.CompilerRunsDirectory);
        using (BulkEditPreparationContext.Enter(resources: tiny))
        {
            Assert.Contains("budget", Assert.Throws<InvalidOperationException>(() =>
                Request(b, target).Prepare(_slot)).Message);
            Verify(tiny);
        }

        var normal = new BoundedEditResources(new(maximumResidentBytes: 0, pageRecordCount: 64), _paths.CompilerRunsDirectory);
        using var context = BulkEditPreparationContext.Enter(resources: normal);
        using var stop = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => Request(b, target).Prepare(_slot,
            stop.Token, new CancelOnLastPage(stop)));
        Assert.True(normal.PeakSpillBytes > 0);
        Verify(normal);
        Assert.Contains("exhausted", Assert.Throws<InvalidOperationException>(() =>
            Request(b, target).Prepare(_slot)).Message);
        Verify(normal);
    }

    [Fact]
    public void StructureManyShortCurvesAndSharedStepsRetainFormalOrderAndOneResource()
    {
        using Song a = new(), b = new();
        var source = Populate(a);
        for (int i = 0; i < 4097; i++)
            source.Chain.Add(new(a.Project) { Operation = MappingOperation.CustomCSharp,
                MappingFunctionId = source.Function.Id, IsEnabled = i % 2 == 0 });
        for (int i = 0; i < 128; i++)
        {
            ValueCurve curve = new(a.Project) { Target = MidiValueTarget.Nrpn(i) };
            curve.Points.Add(new(a.Project, i, i, CurveInterpolation.Step));
            a.Voice.Curves.Add(curve);
        }
        Share(a, Structure(a, Kind.EventInstrument), a.Instrument.Id);
        using var command = Request(b, Structure(b, Kind.EventInstrument)).Prepare(_slot);
        command.Commit(b.Doc);
        var target = b.Project.EventInstruments[^1];
        var function = Assert.Single(target.MappingFunctions);
        var voice = Assert.Single(target.SubVoices);
        var chain = voice.EventMappings.Single(v => v.Steps.Count > 0).Steps;
        Assert.Equal(4100, chain.Count);
        for (int i = 0; i < 4097; i++)
        {
            Assert.Equal(i % 2 == 0, chain[i + 3].IsEnabled);
            Assert.Equal(function.Id, chain[i + 3].MappingFunctionId);
        }
        Assert.Equal(128, voice.Curves.Count);
        for (int i = 0; i < 128; i++)
        {
            var curve = voice.Curves[i];
            Assert.Equal(MidiValueTarget.Nrpn(i), curve.Target);
            Assert.Equal(i, Assert.Single(curve.Points).Tick);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StructureCrossDocumentVoiceChecksActualContentNotSourceTemplateLength(bool curve)
    {
        using Song a = new(), b = new();
        a.Instrument.TemplateLengthTicks = 5000;
        if (curve)
        {
            var lane = new ValueCurve(a.Project) { Target = MidiValueTarget.PitchBend };
            lane.Points.Add(new(a.Project, 480, 2));
            a.Voice.Curves.Add(lane);
        }
        else a.Voice.Events.Add(TemplateEvent.Note(a.Project, 479, 2, 60, 90));
        Share(a, Structure(a, Kind.SubVoice), a.Voice.Id);
        var target = Structure(b, Kind.SubVoice);
        long next = b.Project.NextStableId;
        Assert.Contains("template", Assert.Throws<InvalidOperationException>(() =>
            Request(b, target).Prepare(_slot)).Message);
        Assert.Equal(next, b.Project.NextStableId);
        Assert.False(b.Doc.CanUndo);
        Assert.Equal(480, Live(b).TemplateLengthTicks);
        using Song exact = new();
        exact.Instrument.TemplateLengthTicks = 481;
        Insert(exact, Structure(exact, Kind.SubVoice), 0);
        Assert.Equal(481, Live(exact).TemplateLengthTicks);
        Assert.Equal(2, Live(exact).SubVoices.Count);
    }

    [Fact]
    public void StructureBoundVoicePasteMatchesFullCompilationAndSurvivesHistory()
    {
        using Song a = new(), b = new();
        a.Voice.Events.Add(TemplateEvent.Note(a.Project, 3, 8, 66, 100));
        b.Voice.Events.Add(TemplateEvent.Note(b.Project, 0, 15, 60, 100));
        b.Segment.Notes.Add(new LogicalNote(b.Project) { Note = 60, LengthTicks = 64, Velocity = 90 });
        Share(a, Structure(a, Kind.SubVoice), a.Voice.Id);
        using var compiler = new MidoraCompiler();
        void Verify(int notes)
        {
            var actual = b.Doc.Compilation.LastAttempt;
            var expected = compiler.CompileFull(b.Project);
            Assert.True(actual.IsConsumable);
            Assert.True(expected.IsConsumable);
            Assert.Equal(notes, actual.TotalNoteOnEventCount);
            Assert.Equal(expected.Fingerprint, actual.Fingerprint);
            Assert.Equal(expected.Events.ToArray(), actual.Events.ToArray());
        }

        Verify(1);
        Insert(b, Structure(b, Kind.SubVoice), 0);
        Verify(2);
        b.Doc.Undo();
        Verify(1);
        b.Doc.Redo();
        Verify(2);
    }
}
