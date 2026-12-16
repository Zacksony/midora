using Midora.Compiler;
using Midora.Domain;

namespace Midora.Application.MusicClipboard;

internal sealed partial class MusicStructureCodec
{
    // References are 1-based keys into this generation's typed directory.
    // Source IDs never grant authority to bind a cross-document reference.
    private MusicReference[] _directory = [], _missing = [];
    private readonly Dictionary<MusicReference, int> _keys = [];
    private int _owned;

    private MusicStructure Structure(MusicType type, MusicStructure? source)
    {
        Require(I(1) == 1 && I((int)type) == (int)type && L(_host) == _host);
        Require(_items < BulkEditPreparationContext.Current!.Resources.Budget.MaximumRecordCount
            && _items < PagedEditResourceBudget.DefaultMaximumRecordCount);
        _items++;
        _owned = 0;
        _requiredLength = 0;
        _keys.Clear();
        var entries = source?.Resources().ToArray();
        int owners = I(entries?.Length ?? 0);
        Require(owners is >= 0 and <= 100_000_000);
        _directory = ArrayOf(Writing ? entries!.Concat(source!.Missing()).ToArray() : null, DirectoryEntry);
        Require(owners <= _directory.Length);
        _missing = _directory[owners..];
        HashSet<MidoraId> identities = [new(_host)];
        for (int i = 0; i < _directory.Length; ++i)
        {
            var item = _directory[i];
            Require(identities.Add(item.Id));
            _keys.Add(item, i + 1);
        }

        var definition = type == MusicType.EventInstrument ? Definition(source?.Definition) : null;
        var parameters = ArrayOf(source?.Parameters, Parameter);
        var envelopes = ArrayOf(source?.Envelopes, Envelope);
        var functions = ArrayOf(source?.Functions, Function);
        var voices = ArrayOf(source?.Voices, Voice, 2048);
        var routes = ArrayOf(source?.Routes, Route);
        var settings = type == MusicType.LogicalParameterMapping ? Settings(source?.Settings ?? default) : (IntegerTargetSettingsClipboardSnapshot?)null;
        var chain = type is MusicType.MappingChain or MusicType.MappingStep or MusicType.LogicalParameterMapping
            ? Chain(source?.Chain) : null;
        var curve = type == MusicType.ValueCurveContent ? new ValueCurveContentClipboardData(new(_host),
            Target(source?.Curve?.Target ?? default), Points(source?.Curve?.Points, relative: true)) : null;
        var result = new MusicStructure(type, parameters, envelopes, functions, voices, routes, definition, chain, settings, curve)
            { RequiredTemplateLength = _requiredLength };
        Require(definition == null || definition.Length >= _requiredLength);
        Require(_owned == owners && result.Missing().SequenceEqual(_missing));
        Require(voices.Length <= 256 && (definition != null ? voices.Length > 0 : routes.Length == 0));
        if (curve != null) ProjectDomainEditCommands.ValidateStructureCurve(curve.Target);
        Require(parameters.Select(v => v.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == parameters.Length
            && functions.Select(v => v.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == functions.Length);
        if (definition == null)
        {
            Require(voices.Length == (type == MusicType.SubVoice ? 1 : 0));
            if (type == MusicType.MappingStep) Require(chain!.IsEnabled && chain.Steps.Length == 1);
            if (chain != null || type == MusicType.SubVoice)
            {
                var reached = result.References().ToHashSet();
                Require(result.Resources().All(r => r.Type == MusicDependency.Voice || reached.Contains(r)));
            }
            else
            {
                Require(parameters.Length == (type == MusicType.LogicalParameterDefinition ? 1 : 0)
                    && envelopes.Length == (type == MusicType.EnvelopePreset ? 1 : 0)
                    && functions.Length == (type == MusicType.MappingFunction ? 1 : 0));
            }
        }
        return result;
    }

    private MusicReference DirectoryEntry(MusicReference value)
    {
        var type = (MusicDependency)Byte((byte)value.Type);
        Require(Enum.IsDefined(type));
        return new(type, new(L(value.Id.Value)));
    }

    private MidoraId Owned(MusicDependency kind)
    {
        Require(_owned < _directory.Length && _directory[_owned].Type == kind);
        return _directory[_owned++].Id;
    }

    private MidoraId? Reference(MusicDependency kind, MidoraId? id, bool required = false)
    {
        int key = I(Writing && id.HasValue ? _keys[new(kind, id.Value)] : 0);
        if (!required && key == 0) return null;
        Require(key > 0 && key <= _directory.Length && _directory[key - 1].Type == kind);
        return _directory[key - 1].Id;
    }

    private MusicDefinition Definition(MusicDefinition? value)
    {
        string name = Name(value?.Name);
        string? description = Flag(value?.Description != null)
            ? Text(value?.Description, ProjectTextRules.DescriptionMaximumScalars) : null;
        ProjectTextRules.ValidateDescription(description, nameof(description));
        var color = value?.Color ?? default;
        var result = new MusicDefinition(name, description, new(Byte(color.Red), Byte(color.Green), Byte(color.Blue)),
            I(value?.RootNote ?? 0), L(value?.Length ?? 0), L(value?.PreRoll ?? 0), Flag(value?.Isolation ?? false),
            Code(value?.Policy ?? default), Code(value?.Scope ?? default), Code(value?.Short ?? default),
            Code(value?.Long ?? default), Tick(value?.LoopStart), Tick(value?.LoopEnd), State(value?.InitialState));
        Require(result.RootNote is >= 0 and <= 127 && result.Length > 0 && result.PreRoll >= 0 && result.PreRoll <= result.Length
            && (result.LoopStart is not { } start || start >= 0 && start < result.Length)
            && (result.LoopEnd is not { } end || end > 0 && end <= result.Length)
            && !(result.LoopStart >= result.LoopEnd));
        return result;
    }

    private LogicalParameterClipboardSnapshot Parameter(LogicalParameterClipboardSnapshot? p) =>
        ParameterValue(Owned(MusicDependency.Parameter), p);

    private LogicalParameterClipboardSnapshot ParameterValue(MidoraId id, LogicalParameterClipboardSnapshot? p)
    {
        var result = new LogicalParameterClipboardSnapshot(id, Name(p?.Name),
            Code(p?.Type ?? default), D(p?.Minimum ?? 0), D(p?.Maximum ?? 0), D(p?.DisplayMinimum ?? 0),
            D(p?.DisplayMaximum ?? 0), D(p?.DefaultValue ?? 0), Flag(p?.UsesExplicitEnumValues ?? false),
            ArrayOf(p?.EnumItems, x => new LogicalParameterEnumClipboardSnapshot(Name(x?.Name), I(x?.Value ?? 0)), 128));
        ProjectDomainEditCommands.ValidateStructureParameter(result);
        return result;
    }

    private InstrumentEnvelopeClipboardSnapshot Envelope(InstrumentEnvelopeClipboardSnapshot? v)
    {
        var result = new InstrumentEnvelopeClipboardSnapshot(Owned(MusicDependency.Envelope), NullableName(v?.Name),
            L(v?.DelayTicks ?? 0), L(v?.AttackTicks ?? 0), L(v?.HoldTicks ?? 0), L(v?.DecayTicks ?? 0),
            D(v?.StartValue ?? 0), D(v?.PeakValue ?? 0), D(v?.SustainValue ?? 0), L(v?.ReleaseTicks ?? 0),
            D(v?.EndValue ?? 0));
        ProjectDomainEditCommands.ValidateStructureEnvelope(result);
        return result;
    }

    private MappingFunctionClipboardSnapshot Function(MappingFunctionClipboardSnapshot? v)
    {
        var result = new MappingFunctionClipboardSnapshot(Owned(MusicDependency.Function), Name(v?.Name),
            Text(v?.Body, ProjectTextRules.MappingBodyMaximumScalars), I(v?.AbiVersion ?? 0),
            ArrayOf(v?.DeclaredContextFields, Name, 64));
        var inspected = CSharpMappingDraftCompiler.Inspect(result.AbiVersion, result.Body, _token);
        if (!inspected.Succeeded || !inspected.ReferencedContextFields.SequenceEqual(result.DeclaredContextFields))
            throw new InvalidDataException(inspected.ErrorMessage ?? "Mapping Function context dependencies do not match.");
        return result;
    }

    private MappingChainClipboardSnapshot Chain(MappingChainClipboardSnapshot? value) =>
        new(Flag(value?.IsEnabled ?? false), ArrayOf(value?.Steps, Step));

    private MappingStepClipboardSnapshot Step(MappingStepClipboardSnapshot? s) =>
        new(Flag(s?.IsEnabled ?? false), Code(s?.Source ?? default), Code(s?.Operation ?? default),
            Reference(MusicDependency.Parameter, s?.LogicalParameterId), Reference(MusicDependency.Envelope, s?.EnvelopeId),
            Reference(MusicDependency.Function, s?.MappingFunctionId), D(s?.Constant ?? 0),
            D(s?.SourceMinimum ?? 0), D(s?.SourceMaximum ?? 0), D(s?.TargetMinimum ?? 0), D(s?.TargetMaximum ?? 0),
            Code(s?.InputOverflow ?? default), Code(s?.DivideByZero ?? default));

    private IntegerTargetSettingsClipboardSnapshot Settings(IntegerTargetSettingsClipboardSnapshot value) =>
        new(Code(value.Rounding), Code(value.Overflow));

    private MusicRoute Route(MusicRoute? value) => new(
        Reference(MusicDependency.Parameter, value?.Parameter, true)!.Value,
        Reference(MusicDependency.Voice, value?.Voice, true)!.Value,
        Target(value?.Target ?? default), Settings(value?.Settings ?? default), Chain(value?.Steps));

    private MidiValueTarget Target(MidiValueTarget target)
    {
        var result = new MidiValueTarget(Code(target.Kind), I(target.Number));
        _ = MidiStateValueRules.GetRange(result);
        return result;
    }
}
