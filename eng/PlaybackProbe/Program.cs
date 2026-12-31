using static Sample;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            bool guard = args.Length > 0 && args[0] == "guard";
            if (guard) args = args[1..];
            Require(args.Length == 5 && Path.GetFileName(Environment.ProcessPath) is "dotnet.exe", "Use Test-PlaybackBaseline.ps1.");
            string suite = args[0];
            int repeat = int.Parse(args[1]);
            bool audio = suite is "block" or "solo" or "prefetch" or "calibrate" or "matrix" or "smoke" or "end" or "buffers" or "overhead" or "restart" or "prototype" or "endpoint" or "screen" or "window" or "tooltip" or "windowend" or "windowcontrol" or "windowloop" or "monitor" or "restore" or "interrupt";
            bool window = suite is "screen" or "window" or "tooltip" or "windowend" or "windowcontrol" or "windowloop" or "monitor" or "restore";
            Require(args[4] == (window ? "both" : audio ? "audio" : "silent"), "Missing per-run authorization.");
            if (audio) InteractiveAudio.Require();
            if (window) InteractiveDesktop.Require();
            Require(Environment.Is64BitProcess && OperatingSystem.IsWindows(), "Windows x64 required");
            Require(Path.GetFileName(Path.TrimEndingDirectorySeparator(Root)) == "host"
                && File.Exists(Path.Combine(Root, "probe-subject.json"))
                && !Directory.Exists(Path.Combine(Root, "Data"))
                && !Directory.Exists(Path.Combine(Root, ".tmp")), "Expected an unused, isolated host");
            Ahead = int.Parse(args[2]); Request = int.Parse(args[3]);
            Require(Ahead is >= 20 and <= 2000 && Request is >= 5 and <= 200, "Buffer settings");
            if (guard)
                return MemoryGuard.Run([Directory.GetParent(Path.TrimEndingDirectorySeparator(Root))!.FullName,
                    "8192","2048",Environment.ProcessPath!,typeof(Program).Assembly.Location,..args]);
            SessionId = $"{suite}-{repeat}";
            var sound = Font();
            string? bank = Environment.GetEnvironmentVariable("MIDORA_VI_TEST_BANK");
            if (!string.IsNullOrWhiteSpace(bank))
            {
                Require(suite is "buffers" && Path.IsPathFullyQualified(bank) && File.Exists(bank)
                    && string.Equals(Path.GetExtension(bank), ".sf2", StringComparison.OrdinalIgnoreCase), "Invalid test bank");
                TestBank = bank;
            }
            var info = TestBank is null ? null : new FileInfo(TestBank);
            Log(new
            {
                test = "start",
                suite,
                repeat,
                frequency = Stopwatch.Frequency,
                // A const would be inlined from ProbeReference, hiding a mismatched pair.
                protocol = (int)typeof(SharedAudioWorkerControl)
                    .GetField(nameof(SharedAudioWorkerControl.ProtocolVersion))!.GetRawConstantValue()!,
                runtime = Environment.Version.ToString(),
                os = Environment.OSVersion.VersionString,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                audio,
                Ahead,
                Request,
                volumeDb = -90,
                voices = 500,
                limiter = true,
                seed = 571971,
                bank = info is null ? null : new
                {
                    info.Length,
                    modified = info.LastWriteTimeUtc.Ticks,
                    pathIdentity = Digest(System.Text.Encoding.UTF8.GetBytes(info.FullName.ToUpperInvariant()))
                },
                sfz = Digest(File.ReadAllBytes(sound)),
                sample = Digest(File.ReadAllBytes(Path.Combine(Root, "generated", "tone.wav")))
            });
            static string Identity(string path)
            {
                using var stream = File.OpenRead(Path.Combine(Root, path));
                return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
            }
            Log(new
            {
                test = "subject",
                worker = Identity("audio-worker/Midora.Audio.Bass.Worker.exe"),
                desktop = Identity("Midora.dll"),
                probe = Identity("Midora.Desktop.Tests.dll"),
                cacheProbe = Identity("Midora.Audio.Bass.Tests.dll")
            });
            string? token = null;
            if (audio)
            {
                Libraries.Load(true);
                token = Libraries.ObserveDefault();
            }
            switch (suite)
            {
                case "prefetch" or "slices": PrefetchCases.Run(repeat, audio); break;
                case "block" or "solo" or "matrix" or "calibrate" or "projection" or "smoke" or "buffers" or "overhead": Matrix.Run(suite, repeat); break;
                case "simulated": SimulatedEndpoint.Run(); break;
                case "range": Ranges.Run(repeat); break;
                case "query": QueryCost.Run(repeat); break;
                case "rolling": QueryCost.Run(repeat, compare: true); break;
                case "loops" or "endpoint" or "prototype" or "restart": Loops.Run(suite); break;
                case "boundary": BoundaryCases.Run(); break;
                case "screen" or "window" or "tooltip" or "windowend" or "windowcontrol" or "windowloop" or "monitor" or "restore": WindowLab.Run(suite, repeat); break;
                case "interrupt": Interruptions.Run(repeat); break;
                case "cache": Midora.PlaybackChecks.CacheBench.ReadSlices(Cache, repeat, Log); break;
                case "journal": Midora.PlaybackChecks.CacheBench.Journal(Cache, repeat, Log); break;
                case "index": Midora.PlaybackChecks.CacheBench.MeasureIndex(Root, Log); break;
                case "end": Matrix.LongSong(repeat); break;
                default: throw new ArgumentException("Unknown suite: " + suite);
            }
            if (audio) Require(token == Libraries.ObserveDefault(), "System default output changed.");
            Log(new { test = "complete", suite, repeat, failures = Failures });
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
