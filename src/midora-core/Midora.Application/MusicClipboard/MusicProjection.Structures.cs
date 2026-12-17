using Midora.Domain;
using static Midora.Application.MusicClipboard.MusicTimeScale;

namespace Midora.Application.MusicClipboard;

internal sealed partial class MusicProjection
{
    // This operates on each unique Definition in the source directory, not on
    // individual track bindings, instances or generated MIDI events.
    internal MusicStructure Structure(MusicStructure source, BulkEditPreparationContext scope, bool chainEnabled = true)
    {
        scope.Token.ThrowIfCancellationRequested();
        InspectMappings(source, chainEnabled, scope);
        if (Scale.Mode == MusicTimingMode.KeepTicks) return source with { Projected = true };

        var definition = source.Definition is { } d ? Template(d) : null;
        var envelopes = ConvertAll(source.Envelopes, Envelope);
        var template = new TemplateProjection(this, scope, source.Definition, definition);
        var voices = ConvertAll(source.Voices, template.Voice);
        if (definition != null && template.RequiredLength > definition.Length)
            throw new InvalidOperationException($"{definition.Name}: converted content needs {template.RequiredLength} ticks, " +
                $"but the template has {definition.Length}. Try Keep Original Ticks.");
        var curve = source.Curve is { } c ? c with { Points = template.Points(c.Points, relative: true) } : null;
        return source with { Definition = definition, Voices = voices, Envelopes = envelopes, Curve = curve,
            RequiredTemplateLength = template.RequiredLength, Projected = true };

        T[] ConvertAll<T>(T[] input, Func<T, T> convert)
        {
            if (input.Length == 0) return input;
            ClipboardCaptureScope.ReserveMetadata(input.Length);
            var result = new T[input.Length];
            for (int i = 0; i < input.Length; ++i)
            {
                scope.Token.ThrowIfCancellationRequested();
                result[i] = convert(input[i]);
            }
            return result;
        }
    }

    private MusicDefinition Template(MusicDefinition original)
    {
        var length = Tick(Scale.Map(original.Length));
        var preRoll = Tick(Scale.Map(original.PreRoll));
        long? start = original.LoopStart is { } s ? Tick(Scale.Map(s)) : null;
        long? end = original.LoopEnd is { } e ? Tick(Scale.Map(e)) : null;
        if (length == 0)
            throw new InvalidOperationException($"{original.Name}: the template would have zero length. Try Keep Original Ticks.");
        if (start >= length || end <= 0 || end > length || start >= end)
            throw new InvalidOperationException($"{original.Name}: Loop [{original.LoopStart}, {original.LoopEnd}) " +
                $"would become invalid [{start}, {end}). Try Keep Original Ticks.");
        if (original.PreRoll != 0 && preRoll == 0)
        {
            Risks.LostPreRolls++;
            Risks.Example(original.Name, "Pre-Roll becomes zero");
        }
        return original with { Length = length, PreRoll = preRoll, LoopStart = start, LoopEnd = end };
    }

    private InstrumentEnvelopeClipboardSnapshot Envelope(InstrumentEnvelopeClipboardSnapshot input)
    {
        Int128 elapsed = 0, boundary = 0;
        long Stage(long duration, string name)
        {
            elapsed += duration;
            var next = Scale.Map(elapsed);
            long delta = Tick(next - boundary);
            boundary = next;
            if (duration > 0 && delta == 0)
            {
                Risks.InstantStages++;
                Risks.Example(input.Name ?? "Envelope", name);
            }
            return delta;
        }

        var envelope = input with
        {
            DelayTicks = Stage(input.DelayTicks, "Delay"), AttackTicks = Stage(input.AttackTicks, "Attack"),
            HoldTicks = Stage(input.HoldTicks, "Hold"), DecayTicks = Stage(input.DecayTicks, "Decay")
        };
        // Release starts at NoteOff, not at the end of Decay.
        elapsed = boundary = 0;
        envelope = envelope with { ReleaseTicks = Stage(input.ReleaseTicks, "Release") };
        ProjectDomainEditCommands.ValidateStructureEnvelope(envelope);
        return envelope;
    }
}
