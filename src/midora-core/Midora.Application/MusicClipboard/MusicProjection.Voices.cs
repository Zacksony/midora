using Midora.Domain;
using static Midora.Application.MusicClipboard.MusicTimeScale;

namespace Midora.Application.MusicClipboard;

internal sealed partial class MusicProjection
{
    private sealed class TemplateProjection(MusicProjection plan, BulkEditPreparationContext scope,
        MusicDefinition? original, MusicDefinition? converted)
    {
        private string _name = "SubVoice";
        internal long RequiredLength { get; private set; }

        private long Map(long value) => Tick(plan.Scale.Map(value));

        internal MusicVoice Voice(MusicVoice voice)
        {
            var source = voice.Value;
            _name = source.Name ?? original?.Name ?? "SubVoice";
            using var removed = plan.Scale.Reduces && source.Events.Count > 1
                ? Rejected(source.Events, Identity, Collision.Template, scope) : null;
            var groups = source.InstrumentChanges;
            if (removed is { Count: > 0 } && groups.Count > 0)
            {
                var kept = RemapGroups(groups, removed, scope, direct: false);
                plan._wrappers += groups.Count - kept.Count;
                groups = kept;
            }
            var events = ClipboardCaptureScope.CaptureSeries(
                Survivors(source.Events, removed, scope.Token, Drop).Select(Event),
                source.Events.Count - (removed?.Count ?? 0), reportReadProgress: false);
            ClipboardCaptureScope.ReserveMetadata(source.Curves.Length);
            var curves = new ValueCurveClipboardSnapshot[source.Curves.Length];
            for (int i = 0; i < curves.Length; i++)
            {
                scope.Token.ThrowIfCancellationRequested();
                var curve = source.Curves[i];
                curves[i] = curve with { Points = Points(curve.Points, relative: false) };
            }
            return voice with { Value = source with { Events = events, InstrumentChanges = groups, Curves = curves } };
        }

        private CollisionKey? Identity(TemplateEventClipboardSnapshot row)
        {
            var key = TemplateEventExactCollision.Details(new(default, row.Kind, row.TickOffset, row.LengthTicks,
                row.Number, row.Value, row.SecondaryValue, row.HasBankMsb, row.HasBankLsb, row.FollowPitchDelta));
            return new(Map(row.TickOffset), row.TickOffset, key.Count == 2 ? 0 : key.First);
        }

        private void Drop(TemplateEventClipboardSnapshot row)
        {
            bool note = row.Kind == TemplateEventKind.Note;
            if (note) { plan._notes++; plan.Risks.TemplateNotes++; }
            else { plan._events++; plan.Risks.TemplateEvents++; }
            plan.Risks.Example(_name, note ? "Note removed" : "Event removed", row.TickOffset);
        }

        private TemplateEventClipboardSnapshot Event(TemplateEventClipboardSnapshot row)
        {
            long start = Map(row.TickOffset);
            bool note = row.Kind == TemplateEventKind.Note;
            long length = note ? plan.Gate(start, plan.Scale.Map((Int128)row.TickOffset + row.LengthTicks)) : 0;
            Include(row.TickOffset, start, note ? row.LengthTicks : 0, length);
            return row with { TickOffset = start, LengthTicks = note ? length : row.LengthTicks };
        }

        private void Include(long tick, long target, long gate = 0, long duration = 0)
        {
            long end = Tick((Int128)target + Math.Max(1, duration));
            RequiredLength = Math.Max(RequiredLength, end);
            if (original?.LoopStart is not { } s || original.LoopEnd is not { } e) return;
            long start = converted!.LoopStart!.Value, stop = converted.LoopEnd!.Value;
            if ((tick < s) != (target < start) || (tick < e) != (target < stop) ||
                gate > 0 && tick < e && (tick + gate > e) != (end > stop))
            {
                plan.Risks.LoopChanges++;
                plan.Risks.Example(_name, "Loop boundary", tick);
            }
        }

        internal IReadOnlyList<CurvePointClipboardSnapshot> Points(
            IReadOnlyList<CurvePointClipboardSnapshot> points, bool relative)
        {
            // Standalone content is strictly ordered by the decoder. A nested
            // curve may arrive in storage order, so check all keys, not neighbors.
            if (!relative && plan.Scale.Reduces && points.Count > 1)
            {
                using var duplicates = Rejected(points, p => new(Map(p.Tick), p.Tick, 0), Collision.Channel, scope);
                if (duplicates.Count > 0) throw Ambiguous();
            }
            return ClipboardCaptureScope.CaptureSeries(Convert(), points.Count, reportReadProgress: false);

            InvalidOperationException Ambiguous() =>
                new($"{_name}: curve points would coincide. Try Keep Original Ticks.");

            IEnumerable<CurvePointClipboardSnapshot> Convert()
            {
                long previous = -1;
                foreach (var point in points)
                {
                    scope.Token.ThrowIfCancellationRequested();
                    long tick = Map(point.Tick);
                    if (relative && tick <= previous) throw Ambiguous();
                    if (!relative) Include(point.Tick, tick);
                    previous = tick;
                    yield return point with { Tick = tick };
                }
            }
        }
    }
}
