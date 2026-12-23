global using System.Diagnostics;
global using System.IO;
global using System.Reflection;
global using System.Text.Json;
global using System.Runtime.InteropServices;
global using Midora.Domain;
global using Midora.Audio;
global using Midora.Audio.Bass;
global using Midora.Playback;
global using Midora.Playback.BassWasapi;
global using Midora.Testing;
static class Sample
{
    public static readonly string Root = AppContext.BaseDirectory;
    public static readonly string Native = Path.Combine(Root, "audio-worker");
    public static readonly string Cache = Path.Combine(Root, ".tmp", "AudioCache");
    public static int Ahead = 100, Request = 50;
    public static string SessionId = "";
    private static int sequence;
    public static string? TestBank { get; set; }
    public static void Log(object obj)
    {
        string row = JsonSerializer.Serialize(new { seq = ++sequence, session = SessionId, timestamp = Stopwatch.GetTimestamp(), utc = DateTime.UtcNow, data = obj });
        Console.WriteLine(row);
    }
    public static string Font()
    {
        string dir = Directory.CreateDirectory(Path.Combine(Root, "generated")).FullName;
        string font = Path.Combine(dir, "test.sfz");
        if (File.Exists(font)) return font;
        using (var w = new BinaryWriter(File.Create(Path.Combine(dir, "tone.wav"))))
        {
            const int n = 9600;
            w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8);
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(48000); w.Write(96000); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(n * 2);
            for (int i = 0; i < n; i++) w.Write((short)(11500 * Math.Sin(2 * Math.PI * 261.63 * i / 48000) * Math.Min(1, Math.Min(i, n - i) / 100d)));
        }
        File.WriteAllText(font, "<region> sample=tone.wav lokey=0 hikey=127 pitch_keycenter=60 ampeg_release=0.002\n");
        return font;
    }
    public static SoundFontConfiguration[] Fonts() => TestBank is null ? [new(Font(), new SoundFontTarget(0, 0, 0))] : [new(TestBank, null)];
    public static MidoraProject Project(int seconds, int tracks, int count, int channels = 16, string kind = "active", string tail = "normal")
    {
        var p = new MidoraProject(1000);
        for (int ch = 0; ch < channels; ch++)
        {
            var root = new MidiChannelRoot(p) { Name = "R" + ch, RoutingMode = MidiChannelRootRoutingMode.Fixed, FixedZeroBasedChannel = (byte)ch, ChannelMode = MidiChannelMode.Melodic };
            var segs = new List<MidiSegment>();
            for (int j = ch; j < tracks; j += channels)
            {
                var tr = new PureMidiTrack(p) { Name = "M" + j };
                ProjectGraphConstruction.AddPureMidiTrack(p, root, tr, addRoot: j == ch);
                if (j != ch && kind == "empty") continue;
                var seg = new MidiSegment(p) { LengthTicks = seconds * 2000L };
                tr.Segments.Add(seg);
                if (j == ch || kind == "active") segs.Add(seg);
            }
            for (int i = 0; i < count; i++)
            {
                var seg = segs[i % segs.Count];
                long t = i * 2000L * seconds / count;
                if (tail == "quiet" && t >= seconds * 2000 - 8000) continue;
                long gate = Math.Clamp(2000L * seconds / count - 1, 1, 92);
                seg.Notes.Add(new(p) { StartTick = t, LengthTicks = gate, Key = (byte)(58 + i % 19), NoteOnVelocity = 64, NoteOffVelocity = 50, NoteOnOrder = 2L * i, NoteOffOrder = 2L * i + 1 });
            }
        }
        return p;
    }
    public static ProjectCompilationSession Session(MidoraProject p, bool cache = true)
    {
        var s = new ProjectCompilationSession(p);
        if (!s.LastAttempt.IsConsumable) throw new InvalidOperationException(string.Join(", ", s.LastAttempt.Diagnostics.Take(3)));
        s.SetEffectiveSoundFontConfigurations(Fonts());
        if (cache) s.ConfigureAudioCache(Path.Combine(Cache, SessionId), 16L << 30);
        return s;
    }
    public static BassWasapiChildPlaybackBackend Backend()
    {
        InteractiveAudio.Require();
        return new(new(Path.Combine(Native, "Midora.Audio.Bass.Worker.exe"), Native, null, Ahead, Request,
          new BassMidiRendererSettings(500, InitialReleaseAudioRuntimePolicy.WorkFrameCount), AudioMasterSettings.LimiterV2, TimeSpan.FromSeconds(30)));
    }
    public static int Failures { get; private set; }
    // An underrun may recover successfully. Preserve the whole matrix but fail
    // the gate at the end. Integrity failures still abort immediately.
    public static void CheckHealth(bool healthy, string name, string reason)
    {
        if (healthy) return;
        Failures++;
        Log(new { test = "violation", name, reason });
    }
    public static void Require(bool value, string reason)
    {
        if (!value) throw new InvalidDataException(reason);
    }
    public static string Digest(byte[] data) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
    public static double Now => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
    public static double Ms(double t) => Math.Round(Now - t, 3);
    public static T Field<T>(object obj, string f) => (T)obj.GetType().GetField(f, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(obj)!;
    public static Process Worker(BassWasapiChildPlaybackBackend b) => Field<Process>(Field<object>(b, "_host"), "_process");
}
