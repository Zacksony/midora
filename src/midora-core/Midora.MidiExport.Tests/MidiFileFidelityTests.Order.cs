using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;

namespace Midora.MidiExport.Tests;

public sealed partial class MidiFileFidelityTests
{
    private static void Channel(MidoraProject p, MidiSegment s, long tick, int n, int value,
        DirectMidiChannelEventKind kind = DirectMidiChannelEventKind.ControlChange) =>
        s.ChannelEvents.Add(new DirectMidiChannelEvent(p)
        {
            Tick = tick, Kind = kind, Data1 = n, Data2 = value, Order = s.ChannelEvents.Count + 1
        });

    private static void Program(MidoraProject p, MidiSegment s, long tick, int n = 12) =>
        Channel(p, s, tick, n, 0, DirectMidiChannelEventKind.ProgramChange);

    private static void Note(MidoraProject p, MidiSegment s, long tick, long length = 4, int key = 60) =>
        s.Notes.Add(new DirectMidiNote(p)
        {
            StartTick = tick, LengthTicks = length, Key = key, NoteOnVelocity = 90, NoteOnOrder = 10, NoteOffOrder = 11
        });

    private static CompilerDiagnostic? CheckRisk(IEnumerable<CompilerDiagnostic> diagnostics,
        MidiChannelRoot root, int count, long first)
    {
        var rows = diagnostics.Where(d => d.Code == "MIDORA2251" && d.Source.MidiChannelRootId == root.Id).ToArray();
        if (count == 0)
        {
            Assert.Empty(rows);
            return null;
        }
        var warning = Assert.Single(rows);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal(first, warning.Source.Tick);
        Assert.Contains($"{count} order-sensitive tick", warning.Message);
        Assert.Contains($"first at project tick {first}", warning.Message);
        return warning;
    }

    public static TheoryData<bool, string, int, int> Cases
    {
        get
        {
            var data = new TheoryData<bool, string, int, int>();
            foreach (bool auto in new[] { false, true })
            {
                data.Add(auto, "restored", 1, 22);
                data.Add(auto, "direct", 1, 22);
                data.Add(auto, "later", 0, -1);
                data.Add(auto, "bank", 1, 31);
                data.Add(auto, "excluded", 0, -1);
                data.Add(auto, "two", 2, 38);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ActualProjectionDrivesExportOnlyPolicy(bool auto, string name, int count, int first)
    {
        using MidoraProject p = new(480);
        var r = Root(p, auto ? -1 : 0, 0);
        var a = Span(p, Member(p, r, "A"));
        var b = Span(p, Member(p, r, "B"));
        long start = name == "later" ? 21 : 22;
        long end = name == "excluded" ? 38 : 96;
        switch (name)
        {
            case "restored":
                Channel(p, a, 1, 0, 5);
                Channel(p, a, 1, 32, 7);
                Program(p, a, 1);
                Note(p, b, 22);
                break;
            case "direct":
                Program(p, a, 22);
                Note(p, b, 22);
                break;
            case "later":
                Note(p, b, 22);
                break;
            case "bank":
                Channel(p, a, 31, 0, 5);
                Program(p, b, 31);
                break;
            default:
                foreach (long tick in new[] { 38, 40 })
                {
                    Channel(p, a, tick, 11, 19);
                    Channel(p, b, tick, 11, 80);
                }
                break;
        }
        using MidoraCompiler compiler = new();
        CanonicalCompiledResult Compile(CompilationPurpose purpose, bool strict) =>
            compiler.CompileFull(p, new() { Purpose = purpose, StartTick = start, EndTick = end, TreatWarningsAsErrors = strict });
        var regular = Compile(CompilationPurpose.MidiExport, false);
        var strict = Compile(CompilationPurpose.MidiExport, true);
        var playback = Compile(CompilationPurpose.Playback, true);
        var export = Plan(compiler, p, start, end);
        var file = StandardMidiFile.ParseType0Or1(Whole(export));
        Assert.Equal(3, file.Tracks.Count);
        var channels = file.Tracks.Skip(1).Select(t => t.Events.Where(e =>
            e.Kind == StandardMidiFileEventKind.ChannelVoice).ToArray()).ToArray();
        if (name is "restored" or "direct")
        {
            Assert.Contains(channels[0], e => e.Tick == 0 && e.Message.MessageType == MidiMessageType.ProgramChange);
            Assert.Contains(channels[1], e => e.Tick == 0 && e.Message.MessageType == MidiMessageType.NoteOn);
        }
        if (name == "excluded")
            Assert.DoesNotContain(channels.SelectMany(t => t), e =>
                e.Message is { MessageType: MidiMessageType.ControlChange, Byte1: 11, Byte2: 19 or 80 });
        output.WriteLine($"raw={string.Join(" | ", regular.Diagnostics.Select(d => d.Message))}; strict={strict.IsConsumable}; playback={playback.IsConsumable}");
        Assert.True(regular.IsConsumable);
        Assert.True(playback.IsConsumable);
        CheckRisk(playback.Diagnostics, r, 0, -1);
        CheckRisk(regular.Diagnostics, r, count, first);
        CheckRisk(strict.Diagnostics, r, count, first);
        CheckRisk(export.Diagnostics, r, count, first);
        Assert.Equal(count == 0, strict.IsConsumable);
        if (count > 0) Assert.Equal(CompilationFailureStage.WarningPolicy, strict.FailureStage);
    }
}
