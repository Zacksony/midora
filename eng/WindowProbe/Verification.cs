using System.Diagnostics;
using System.IO;
using Midora.Application;
using Midora.Desktop;
using Midora.Domain;
using Midora.Persistence;

namespace Midora.WindowProbe;

internal static class Verification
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
            if (workerDirectory is not null)
            {
                await b.Send("play");
                await b.Send("progress");
                await b.Send("new-window");
                await b.Send("progress");
                Console.WriteLine("PASS File / New Window during playback (empty child)");
                await a.Send("audition");
                await b.Send("progress");
                await a.Send("release");
                await a.Send("change-settings");
            }
            else await b.Send("edit");
            await a.Close();
            if (workerDirectory is not null) await b.Send("progress");
            else await b.Send("state", "1:True:Normal");
            await CheckOccupied(q, null);
            using (var replacement = new Peer(root, p))
            {
                await replacement.Expect("OPEN");
                await replacement.Send("check-tabs");
                await b.Send("check-default");
                Console.WriteLine("PASS independent saved tabs, clean history on reopen");
                replacement.Terminate();
            }
            if (workerDirectory is not null)
            {
                await b.Send("progress");
                await b.Send("frozen");
                await b.Send("stop");
                await b.Send("reloaded");
                Console.WriteLine("PASS settings frozen during playback and reloaded after stop");
                Console.WriteLine("PASS playback across peer audition, normal close and peer death");
            }
            else await b.Send("undo");
            await b.Send("state", clean);
            await b.Close();
            foreach (string path in new[] { p, q })
                await using (await new ProjectOpenCoordinator(packages).OpenAsync(path)) { }
            Console.WriteLine("PASS restore, Undo isolation, normal close, peer death and reacquisition");
            using var primary = new Peer(root, single: true);
            await primary.Expect("EMPTY");
            using (var forward = new Peer(root, appHost: true, single: true))
                await forward.ExpectExit();
            await primary.Close();
            Console.WriteLine("PASS ordinary single-window launch forwards and exits");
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
        try { await ProjectOpenCoordinator.CheckAvailabilityAsync(path); }
        catch (ProjectInUseException ex)
        {
            if (expected is null ? ex.Located || ex.Message.Contains("foreground")
                : ex.Message.Contains(expected))
            {
                Console.WriteLine($"Owner reply: {ex.Message}");
                return;
            }
            throw;
        }
        throw new InvalidOperationException("Duplicate write claim allowed.");
    }

    private sealed class Peer : IDisposable
    {
        private readonly Process _process;

        public Peer(string directory, string? path = null, bool appHost = false, bool single = false)
        {
            string entry = "Midora.WindowProbe";
            string exe = appHost ? Path.Combine(directory, entry + ".exe") : Environment.ProcessPath!;
            if (!appHost && !Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                exe = Path.Combine(directory, entry + ".exe");
            var info = new DesktopWindowLaunch(exe, directory, entry).CreateStartInfo();
            info.RedirectStandardInput = info.RedirectStandardOutput = true;
            info.Environment[Role] = single ? "single" : "participant";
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
