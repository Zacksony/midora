using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Security.Cryptography;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.Application.Tests;

public sealed partial class MusicTimelineTests
{
    [Theory]
    [InlineData("value", 1)]
    [InlineData("value", 2)]
    [InlineData("System.IO.File.Delete(\"bad\")", 3)]
    [InlineData("value; while (true) {}", 3)]
    [InlineData("context.TriggerNote", 3)]
    [InlineData("value", 3)]
    [InlineData("depth", 3)]
    [InlineData("nodes", 3)]
    [InlineData("length", 3)]
    public void StructureInvalidFunctionCannotBeCutOrDisplaceCurrentGeneration(string body, int abi)
    {
        using Song a = new(), b = new();
        var old = Send(b, b.DirectNotes, b.Note());
        var function = new CSharpMappingFunction(a.Project)
        {
            Name = "Broken", AbiVersion = abi, Body = body switch
            {
                "depth" => new string('(', 80) + "value" + new string(')', 80),
                "length" => "value" + new string(' ', 8192),
                "nodes" => LargeExpression(9),
                _ => body
            }
        };
        static string LargeExpression(int depth) => depth == 0 ? "1" : $"({LargeExpression(depth - 1)}+{LargeExpression(depth - 1)})";
        if (body == "value") function.DeclaredContextFields.Add("TriggerNote");
        a.Instrument.MappingFunctions.Add(function);
        Assert.Throws<InvalidDataException>(() => CutRequest(a, Structure(a, Kind.MappingFunction), function.Id).Publish(_slot));
        Assert.Equal(old, _slot.Query());
        Assert.Same(function, Assert.Single(Live(a).MappingFunctions));
        Assert.False(a.Doc.CanUndo);
    }

    [Fact]
    public void StructureReceiverRechecksDigestValidButHostileCountsTypesAndAbi()
    {
        using Song a = new();
        var item = new CSharpMappingFunction(a.Project) { Name = "F", Body = "value" };
        a.Instrument.MappingFunctions.Add(item);
        using var context = BulkEditPreparationContext.Enter(project: a.Project);
        using var frozen = ProjectObjectClipboard.FreezeStructure(a.Doc, a.Doc.PublicationRevision,
            Structure(a, Kind.MappingFunction), new[] { item.Id }.ToFrozenSet(), context);
        using MemoryStream stream = new();
        var version = MusicCodec.Write(stream, Scope, Generation, frozen, default);
        var good = stream.ToArray();
        const int data = 1216;
        int body = good.AsSpan(data).IndexOf("value"u8) + data;
        Assert.True(body > data);
        foreach (var (offset, value) in new[]
        {
            (data + 4, (int)MusicType.SubVoice), (data + 16, 0), (data + 20, int.MaxValue),
            (data + 24, (int)MusicDependency.Parameter), (data + 33, int.MaxValue),
            (body - 4, 5000000), (body, 0x2020203b), (body + 5, 2), (body + 9, int.MaxValue),
            (good.Length - 4, 1)
        })
        {
            var bytes = (byte[])good.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
            SHA256.HashData(bytes.AsSpan(data), bytes.AsSpan(1184, 32));
            SHA256.HashData([.. bytes.AsSpan(1024, 80), .. bytes.AsSpan(1136, 80)], bytes.AsSpan(272, 32));
            var resigned = Resign(bytes, version);
            using var file = new MemoryStream(bytes);
            Assert.Throws<InvalidDataException>(() => MusicCodec.Read(file, Scope, resigned, null, default));
        }
    }

    [Fact]
    public void StructureNoPasteOnStalePageCancelledReadOrChangedTargetDuringConfirmation()
    {
        using Song a = new(), b = new();
        Populate(a);
        var endpoint = Structure(b, Kind.SubVoice);
        var seen = Share(a, Structure(a, Kind.SubVoice), a.Voice.Id);
        var stale = Request(b, endpoint);
        var next = Share(a, Structure(a, Kind.SubVoice), a.Voice.Id);
        Assert.NotEqual(seen.Change, next.Change);
        long first = b.Project.NextStableId;
        Assert.Throws<InvalidOperationException>(() => stale.Prepare(_slot));
        using var stop = new CancellationTokenSource();
        var slot = new MusicSlot(_paths) { Checkpoint = state => { if (state == MusicStage.ReadComplete) stop.Cancel(); } };
        Assert.ThrowsAny<OperationCanceledException>(() => Request(b, endpoint).Prepare(slot, stop.Token));
        Assert.False(b.Doc.CanUndo);
        Assert.Throws<InvalidOperationException>(() => Request(b, endpoint).Prepare(_slot,
            confirmStructure: _ => { b.Edit(); return true; }));
        Assert.Equal(first, b.Project.NextStableId);
        Assert.Single(Live(b).SubVoices);
        Assert.Equal(next, _slot.Query());
    }

    [Theory]
    [InlineData(91)]
    [InlineData(93)]
    public void StructureDoesNotAdmitEffectControllersOrMissingNoteMappings(int controller)
    {
        using Song a = new(), b = new();
        var old = Send(b, b.DirectNotes, b.Note());
        a.Voice.InitialState.Controllers.Add(controller, 87);
        var source = Structure(a, Kind.SubVoice);
        Assert.Throws<ArgumentOutOfRangeException>(() => CopyRequest(a, source, a.Voice.Id).Publish(_slot));
        a.Voice.InitialState.Controllers.Clear();
        a.Voice.Events.Add(TemplateEvent.Note(a.Project, 0, 20, 60, 99));
        a.Voice.EventMappings.Clear();
        Assert.Throws<InvalidDataException>(() => CopyRequest(a, source, a.Voice.Id).Publish(_slot));
        Assert.Equal(old, _slot.Query());
    }

    [Theory]
    [InlineData(MappingRounding.Floor, 1635.8, true)]
    [InlineData(MappingRounding.Round, 1635.8, false)]
    [InlineData(MappingRounding.Ceiling, 1663.5, true)]
    [InlineData(MappingRounding.Floor, 1663.5, false)]
    public void StructureBendCurveHonorsStoredRoundingBeforeChangingTheSlot(
        MappingRounding rounding, double value, bool valid)
    {
        using Song a = new(), b = new();
        var previous = Send(b, b.DirectNotes, b.Note());
        var curve = new ValueCurve(a.Project) { Target = MidiValueTarget.Rpn(0) };
        curve.TargetSettings.Rounding = rounding;
        curve.Points.Add(new(a.Project, 2, 256, CurveInterpolation.Step));
        curve.Points.Add(new(a.Project, 5, value, CurveInterpolation.Step));
        a.Voice.Curves.Add(curve);
        var source = Structure(a, Kind.SubVoice);
        if (!valid)
        {
            Assert.Throws<InvalidDataException>(() => CopyRequest(a, source, a.Voice.Id).Publish(_slot));
            Assert.Equal(previous, _slot.Query());
            Assert.False(a.Doc.CanUndo);
            Assert.False(b.Doc.CanUndo);
            return;
        }
        Share(a, source, a.Voice.Id);
        var id = Assert.Single(Insert(b, Structure(b, Kind.SubVoice), 0));
        var copy = Assert.Single(Live(b).SubVoices.Single(v => v.Id == id).Curves);
        Assert.Equal(rounding, copy.TargetSettings.Rounding);
        Assert.Equal(value, copy.Points[1].Value);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(51)]
    public void StructureRejectsDuplicateAndOutOfRangeEnumValuesBeforePublication(int number)
    {
        using Song a = new();
        var p = Populate(a).Parameter;
        p.EnumItems[1].Value = number;
        Assert.Throws<InvalidDataException>(() =>
            CopyRequest(a, Structure(a, Kind.LogicalParameterDefinition), p.Id).Publish(_slot));
        Assert.True(_slot.Query().Empty);
        Assert.False(a.Doc.CanUndo);
    }
}
