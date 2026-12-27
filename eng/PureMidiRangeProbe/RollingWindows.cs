using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Midora.Audio;
using Midora.Compiler;
using Midora.Domain;
using Midora.Playback;

// Optional, offline-only extension. Compile the same probe against the two
// Release products. No device, PCM, persisted source notes or whole-file array.
internal static class RollingWindows
{
    private delegate IEnumerable<ScheduledPortMidiMessage> Query(long from, long to,
        MidiRenderEventDemandSnapshot snapshot, int activeCount, CancellationToken token);

    public static void Verify(string output, MidoraProject project, bool candidate)
    {
        string path = Path.Combine(output, "windows.jsonl");
        using var log = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write));
        using var compiler = new MidoraCompiler();
        foreach (var (kind, start, end) in new (string, long, long)[] {
            ("opening", 0, 192), ("dense", 168960, 169056), ("raw", 181200, 181400),
            ("edited", 168960, 169056) })
        {
            if (kind == "edited")
            {
                var track = project.PureMidiTracks.Single(t => t.Name == "MIDI Out #23");
                track.Segments.Single().Notes.Add(new(project)
                    { StartTick = 168970, LengthTicks = 80, Key = 60, NoteOnVelocity = 99 });
            }
            var result = compiler.CompileFull(project, new CompilationRequest
                { Purpose = CompilationPurpose.Playback, StartTick = start, EndTick = end });
            if (!result.IsConsumable) throw new InvalidDataException("Unexpected range failure.");
            var plan = MidiRenderPlanAdapter.CreateRealtime(result, 48000);
            var source = (IMidiRenderEventDemandAwarePageProvider)plan.EventPageProvider!;
            var endings = (IMidiRenderTerminalEventProvider)source;
            Type state = typeof(MidiRenderPlan).Assembly.GetType("Midora.Audio.MidiRenderEventDemandState", true)!;
            object owner = Activator.CreateInstance(state, plan)!;
            var mask = (MidiRenderEventDemandSnapshot)state.GetMethod("Capture")!.Invoke(owner, null)!;
            var rolling = source.GetType().GetNestedType("RollingReader", BindingFlags.NonPublic);
            if (candidate && rolling is null) throw new InvalidOperationException("Wrong product.");
            IEnumerable<ScheduledPortMidiMessage> Reference() =>
                source.Query(0, plan.TotalFrameCount, mask).Concat(endings.QueryTerminal(mask));

            // Separate exact checks from measurement. Keep one bounded page per
            // iterator and fail at the first mismatch, including a terminal flag.
            foreach (int step in new[] {512, 2400, 12000})
            {
                (Query query, Func<object?> stats) Reader()
                {
                    if (rolling is null)
                        return ((a, b, demand, _, token) => source.Query(a, b, demand, token), () => null);
                    var r = Activator.CreateInstance(rolling, BindingFlags.Instance | BindingFlags.NonPublic,
                        null, [source, 12000L, 8192], null)!;
                    return (rolling.GetMethod("Query")!.CreateDelegate<Query>(r),
                        () => rolling.GetProperty("Statistics")!.GetValue(r));
                }
                IEnumerable<ScheduledPortMidiMessage> Sliced(Query read)
                {
                    for (long lo = 0; lo < plan.TotalFrameCount; lo += step)
                    {
                        long hi = Math.Min(plan.TotalFrameCount, lo + step);
                        foreach (var x in read(lo, hi, mask, mask.CountDemandedSources(lo, hi), default))
                        {
                            if (x.IsTerminal || x.Scheduled.SampleFrame < lo || x.Scheduled.SampleFrame >= hi)
                                throw new InvalidDataException("Event outside requested frames.");
                            yield return x;
                        }
                    }
                    foreach (var x in endings.QueryTerminal(mask))
                    {
                        if (!x.IsTerminal || x.Scheduled.SampleFrame != plan.TotalFrameCount)
                            throw new InvalidDataException("Invalid endpoint.");
                        yield return x;
                    }
                }
                var (digest, expected, closures) = VerifyRecords(plan, Reference(), Sliced(Reader().query));
                var (query, stats) = Reader();
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                long begin = Stopwatch.GetTimestamp();
                long actual = Sliced(query).LongCount();
                var elapsed = Stopwatch.GetElapsedTime(begin);
                allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
                if (actual != expected || expected == 0) throw new InvalidDataException("Event count changed.");
                log.WriteLine(JsonSerializer.Serialize(new
                {
                    kind, start, end, frames = plan.TotalFrameCount, step, events = expected, closures,
                    digest, ms = elapsed.TotalMilliseconds, allocated, stats = stats(),
                    playback = typeof(MidiRenderPlanAdapter).Assembly.ManifestModule.ModuleVersionId,
                    audio = typeof(MidiRenderPlan).Assembly.ManifestModule.ModuleVersionId
                }));
            }
        }
    }

    private static (string Digest, long Events, long Closures) VerifyRecords(MidiRenderPlan plan,
        IEnumerable<ScheduledPortMidiMessage> reference, IEnumerable<ScheduledPortMidiMessage> actual)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> bytes = stackalloc byte[26];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, plan.SourceIds.Length);
        hash.AppendData(bytes[..4]);
        foreach (long id in plan.SourceIds)
        {
            BinaryPrimitives.WriteInt64LittleEndian(bytes, id);
            hash.AppendData(bytes[..8]);
        }
        using var reader = reference.GetEnumerator();
        long count = 0, closures = 0;
        foreach (var x in actual)
        {
            if (!reader.MoveNext() || x != reader.Current)
                throw new InvalidDataException($"Mismatched event at ordinal {count}.");
            var m = x.Scheduled;
            BinaryPrimitives.WriteInt64LittleEndian(bytes, m.SampleFrame);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[8..], m.Message.PackedValue);
            BinaryPrimitives.WriteInt32LittleEndian(bytes[12..], m.SourceIndex);
            BinaryPrimitives.WriteInt32LittleEndian(bytes[16..], m.EndingFragmentOrdinal);
            var sysex = m.ChannelModeSystemExclusive.GetValueOrDefault();
            bytes[20] = x.ZeroBasedPortNumber;
            bytes[21] = x.IsTerminal ? (byte)1 : (byte)0;
            bytes[22] = (byte)sysex.Kind;
            bytes[23] = sysex.TargetChannel;
            bytes[24] = sysex.DeviceId;
            bytes[25] = sysex.ModeValue;
            hash.AppendData(bytes);
            count++;
            if (x.IsTerminal) closures++;
        }
        if (reader.MoveNext()) throw new InvalidDataException("Missing events.");
        return (Convert.ToHexString(hash.GetHashAndReset()), count, closures);
    }
}
