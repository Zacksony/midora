using System.Diagnostics;
using System.IO;
using Midora.Application;
using Midora.Desktop;
using Midora.Domain;
using Midora.Persistence;

namespace Midora.WindowProbe;

internal static partial class Verification
{
    internal const string Role = "MIDORA_WINDOW_PROBE_ROLE";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(25);

    public static async Task<int> RunAsync(string? workerDirectory)
    {
        string parent = Path.Combine(AppContext.BaseDirectory, ".tmp");
        Directory.CreateDirectory(parent);
        string root = Directory.CreateDirectory(Path.Combine(parent, $"窗口 test {Guid.NewGuid():N}")).FullName;
        string p = Path.Combine(root, "A 项目.midora"), q = Path.Combine(root, "B project.midora");
        try
        {
            DeployTestRoot(root, workerDirectory);
            var packages = new MidoraProjectPackageV1("1.0.0");
            using (var project = new MidoraProject(192))
            {
                await packages.SaveCopyAsync(project, p);
                if (workerDirectory is not null)
                {
                    ProjectDomainEditCommands.CreatePureMidiTrackWithNewRoot().Prepare(project).Apply(project);
                    var track = project.PureMidiTracks.Single();
                    ProjectDomainEditCommands.CreateMidiSegment(track.Id, 0, 38400).Prepare(project).Apply(project);
                    ProjectDomainEditCommands.CreateDirectMidiNote(track.Segments.Single().Id, 0, 38000, 60, 1)
                        .Prepare(project).Apply(project);
                }
                await packages.SaveCopyAsync(project, q);
            }

            using var a = new Peer(root, p);
            using var b = new Peer(root, q, appHost: true);
            await Task.WhenAll(a.Expect("OPEN"), b.Expect("OPEN"));
            string clean = workerDirectory is null ? "0:False:Normal" : "1:False:Normal";
            using (var duplicate = new Peer(root, p))
                await duplicate.ExpectExit();
            await a.Send("edit");
            await a.Send("cancel-close");
            await CheckOccupied(p, null);
            await a.Send("recent-count", "2");
            string independent = Directory.CreateDirectory(Path.Combine(root, "second install")).FullName;
            DeployTestRoot(independent, null);
            using (var alternate = new Peer(independent, Path.ChangeExtension(p, ".MIDORA"), appHost: true))
                await alternate.ExpectExit();
            using (var other = new Peer(independent))
            {
                await other.Expect("EMPTY");
                await other.Send("recent-count", "0");
                await other.Close();
            }
            await b.Send("recent-count", "2");
            Console.WriteLine("PASS cancelled close retained project, cross-root duplicate exited without adding Recent");
            await a.Send("new-window");
            Console.WriteLine("PASS File / New Window from modified project (empty child)");
            using (var blank = new Peer(root))
            {
                await blank.Expect("EMPTY");
                await blank.Close();
            }
            await a.Send("state", "1:True:Normal");
            await b.Send("state", clean);
            Console.WriteLine("PASS independent startup, empty window, dirty and clean projects");

            await a.Send("minimize");
            await a.Send("busy");
            await CheckOccupied(p, "busy");
            await a.Send("idle");
            await a.Send("modal");
            await CheckOccupied(p, "busy");
            await a.Send("dismiss");
            await a.Send("hold", "HELD");
            await CheckOccupied(p, "busy");
            await a.Send("resume");
            await a.Send("state", "1:True:Minimized");
            Console.WriteLine("PASS busy and expired dispatch do not restore or edit");
            await CheckOccupied(p, null);
            await a.Send("state", "1:True:Normal");
            await a.Send("undo");
            await a.Send("state", "0:False:Normal");
            await a.Send("save-tabs");
            await b.Send("check-default");
            await a.Send("preset-write");
            await b.Send("preset-load");
            await a.Send("preset-replace");
            await b.Send("preset-stale");
            Console.WriteLine("PASS same-name preset recreated, stale deletion refused across windows");
            bool audio = workerDirectory is not null;
            using var firstA = audio ? await a.Worker("observe-worker") : null;
            using var firstB = audio ? await b.Worker("observe-worker") : null;
            if (audio && firstA!.Id == firstB!.Id) throw new IOException("Shared a Worker.");
            await Task.WhenAll(a.Send("watch"), b.Send("watch"));
            await a.Send("appearance");
            await Task.WhenAll(a.Send("appearance-applied"), b.Send("appearance-applied"));
            if (audio) (await b.Worker("same-worker")).Dispose();
            Console.WriteLine("PASS appearance refreshed once without changing audio configuration");
            await Task.WhenAll(a.Send("watch"), b.Send("watch"));
            if (audio) await b.Send("render-mix", "RENDERING");
            else await b.Send("render-busy");
            await a.Send("render-settings");
            if (audio)
            {
                await b.Send("continue-render");
                Console.WriteLine("PASS file render with concurrent settings, 480000 frames and unchanged realtime Worker");
            }
            await a.Send("reloaded-render");
            await b.Send("frozen-render");
            if (audio) (await b.Worker("same-worker")).Dispose();
            await b.Send("idle");
            await b.Send("reloaded-render");
            using var nextA = audio ? await a.Worker("next-worker") : null;
            using var nextB = audio ? await b.Worker("next-worker") : null;
            if (audio)
            {
                await Exited(firstA!);
                await Exited(firstB!);
            }
            Console.WriteLine("PASS render task gate: three commits, one application after idle");
            if (workerDirectory is not null)
            {
                await b.Send("fail-preparation");
                (await b.Worker("same-worker")).Dispose();
                Console.WriteLine("PASS settings deferred through failed playback preparation and released on idle");
                await b.Send("play");
                await b.Send("progress");
                await b.Send("new-window");
                await b.Send("progress");
                Console.WriteLine("PASS File / New Window during playback (empty child)");
                await a.Send("audition");
                await b.Send("progress");
                await b.Send("watch");
                await a.Send("watch");
                // A third, idle window publishes while A auditions and B plays.
                using (var publisher = new Peer(root))
                {
                    await publisher.Expect("EMPTY");
                    await publisher.Send("change-settings");
                    await publisher.Close();
                }
                await a.Send("frozen-preview");
                await b.Send("frozen");
                (await a.Worker("same-worker")).Dispose();
                (await b.Worker("same-worker")).Dispose();
                await a.Send("release");
                await a.Send("reloaded");
                await Exited(nextA!);
            }
            else await b.Send("edit");
            await b.Send("recent-clear");
            using var lastA = audio ? await a.Worker("next-worker") : null;
            await a.Close();
            if (audio) await Exited(lastA!);
            await b.Send("recent-count", "0");
            Console.WriteLine("PASS closing the stale window did not resurrect cleared Recent");
            if (workerDirectory is not null) await b.Send("progress");
            else await b.Send("state", "1:True:Normal");
            await CheckOccupied(q, null);
            using (var replacement = new Peer(root, p))
            {
                await replacement.Expect("OPEN");
                await replacement.Send("check-tabs");
                await b.Send("check-default");
                Console.WriteLine("PASS independent saved tabs, clean history on reopen");
                using var orphan = audio ? await replacement.Worker("observe-worker") : null;
                replacement.Terminate();
                if (audio) await Exited(orphan!);
            }
            if (workerDirectory is not null)
            {
                await b.Send("progress");
                await b.Send("frozen");
                (await b.Worker("same-worker")).Dispose();
                await b.Send("stop");
                await b.Send("reloaded");
                await Exited(nextB!);
                Console.WriteLine("PASS two frozen Workers through audition/playback, one replacement per idle handoff");
                Console.WriteLine("PASS playback across peer audition, normal close and peer death");
            }
            else await b.Send("undo");
            await b.Send("state", clean);
            using var lastB = audio ? await b.Worker("next-worker") : null;
            await b.Close();
            if (audio) await Exited(lastB!);
            foreach (string path in new[] { p, q })
                await using (await new ProjectOpenCoordinator(packages).OpenAsync(path)) { }
            Console.WriteLine("PASS restore, Undo isolation, normal close, peer death and reacquisition");
            using var first = new Peer(root);
            await first.Expect("EMPTY");
            using var second = new Peer(root, appHost: true);
            await second.Expect("EMPTY");
            await first.Close();
            await second.Send("state", "::Normal");
            await second.Close();
            Console.WriteLine("PASS two independent empty launches and closing one keeps the other responsive");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            if (Path.GetDirectoryName(root) == Path.TrimEndingDirectorySeparator(parent)
                && (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0)
                Directory.Delete(root, recursive: true);
        }
    }

    private static async Task Exited(Process worker)
    {
        await worker.WaitForExitAsync().WaitAsync(Limit);
        Console.WriteLine($"PASS Worker {worker.Id} exited");
    }

    private static void DeployTestRoot(string root, string? workerDirectory)
    {
        // Fresh executable root: no user preferences, recent projects or clipboard.
        foreach (string path in Directory.EnumerateFiles(AppContext.BaseDirectory))
            if (Path.GetExtension(path) == ".dll" || Path.GetFileName(path) is
                "Midora.WindowProbe.exe" or "Midora.WindowProbe.deps.json" or "Midora.WindowProbe.runtimeconfig.json")
                File.Copy(path, Path.Combine(root, Path.GetFileName(path)));
        if (workerDirectory is null) return;

        string target = Directory.CreateDirectory(Path.Combine(root, "audio-worker")).FullName;
        foreach (string file in new[] { "Midora.Audio.Bass.Worker.exe", "native-manifest.json",
            "bass.dll", "bassmidi.dll", "basswasapi.dll" })
            File.Copy(Path.Combine(workerDirectory, file), Path.Combine(target, file));
        string sfz = Path.Combine(root, "silent.sfz");
        File.WriteAllText(sfz, "<region> sample=silent.wav key=60 volume=-144");
        using (var writer = new BinaryWriter(File.Create(Path.Combine(root, "silent.wav"))))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + 9600);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(48000);
            writer.Write(96000);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(9600);
            writer.Write(new byte[9600]);
        }
        var paths = Midora.Common.MidoraProgramData.Resolve(root);
        Midora.Common.MidoraProgramData.EnsureReadyAndProbe(paths);
        var store = new ApplicationPreferencesStore(paths.PreferencesFilePath);
        var draft = store.Load();
        var result = store.Save(draft.Preferences with { SoundFonts = [new(sfz, true, new(0, 0, 0))] }, draft);
        if (!result.Succeeded) throw new IOException(result.Notice?.Message);
    }

    private static async Task CheckOccupied(string path, string? expected)
    {
        try { await ProjectWindowActivation.CheckAvailabilityAsync(path, default); }
        catch (ProjectInUseException ex)
        {
            if (expected is null ? ex.Located || ex.Message.Contains("foreground") && ex.Message.Contains("taskbar")
                : ex.Message.Contains(expected))
            {
                Console.WriteLine($"Owner reply: {(ex.Located ? "FOREGROUND" : expected ?? "DENIED")} {ex.Message}");
                return;
            }
            throw;
        }
        throw new InvalidOperationException("Duplicate write claim allowed.");
    }

    private sealed class Peer : IDisposable
    {
        private readonly Process _process;

        public Peer(string directory, string? path = null, bool appHost = false)
        {
            string entry = "Midora.WindowProbe";
            string exe = appHost ? Path.Combine(directory, entry + ".exe") : Environment.ProcessPath!;
            if (!appHost && !Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                exe = Path.Combine(directory, entry + ".exe");
            var info = new DesktopWindowLaunch(exe, directory, entry).CreateStartInfo();
            info.RedirectStandardInput = info.RedirectStandardOutput = true;
            info.Environment[Role] = "participant";
            if (path is not null)
            {
                // A relative file argument is resolved against the caller's directory,
                // whereas File / New Window must use the executable directory.
                info.WorkingDirectory = Directory.CreateDirectory(Path.Combine(directory, "工作目录")).FullName;
                info.ArgumentList.Add(Path.GetRelativePath(info.WorkingDirectory, path));
            }
            _process = Process.Start(info) ?? throw new InvalidOperationException("Cannot launch participant.");
        }

        public async Task Expect(string expected)
        {
            string? line = await _process.StandardOutput.ReadLineAsync().WaitAsync(Limit);
            if (line != expected)
                throw new InvalidOperationException($"Expected '{expected}', received '{line ?? "EOF"}'.");
        }

        public async Task<Process> Worker(string command)
        {
            await _process.StandardInput.WriteLineAsync(command);
            string result = await _process.StandardOutput.ReadLineAsync().WaitAsync(Limit)
                ?? throw new IOException($"No worker observation: {command}");
            var fields = result.Split(':');
            var worker = Process.GetProcessById(int.Parse(fields[1]));
            // Retain the original process handle through termination, even if Windows reuses its PID.
            _ = worker.SafeHandle;
            if (worker.StartTime.ToUniversalTime().Ticks != long.Parse(fields[2]))
            {
                worker.Dispose();
                throw new IOException("Worker identity changed.");
            }
            Console.WriteLine($"Window {_process.Id} {command}: Worker {worker.Id}, cumulative starts={fields[0]}");
            return worker;
        }

        public async Task Send(string command, string expected = "OK")
        {
            await _process.StandardInput.WriteLineAsync(command);
            await Expect(expected);
        }

        public async Task Close()
        {
            await _process.StandardInput.WriteLineAsync("close");
            await ExpectExit();
        }

        public async Task ExpectExit()
        {
            await _process.WaitForExitAsync().WaitAsync(Limit);
            if (_process.ExitCode != 0) throw new InvalidOperationException($"Exit code {_process.ExitCode}.");
        }

        public void Terminate()
        {
            if (_process.HasExited) return;
            _process.Kill();
            if (!_process.WaitForExit(5000)) throw new TimeoutException("Participant did not exit.");
        }

        public void Dispose()
        {
            try { Terminate(); }
            finally { _process.Dispose(); }
        }
    }
}
