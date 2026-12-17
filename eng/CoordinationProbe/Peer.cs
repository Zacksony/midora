using System.Diagnostics;
using System.Reflection;

namespace Midora.CoordinationProbe;

internal sealed class Peer : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Task<string> _error;
    private readonly int _role;
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private bool _aborted;
    private string _last = "start";

    internal string Instance { get; private set; } = "";
    internal string Root { get; private set; } = "";
    internal int ProcessId => _process.Id;
    internal Process Child => _process;

    internal Peer(Fixtures files, int role)
    {
        _role = role;
        string exe = Environment.ProcessPath!;
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = files.Installation(role)
        };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--participant");
        start.ArgumentList.Add(files.Id.ToString("N"));
        start.ArgumentList.Add(role.ToString());
        _process = Process.Start(start)!;
        _error = _process.StandardError.ReadToEndAsync();
    }

    internal async Task ReadyAsync()
    {
        var parts = (await ReadAsync()).Split(' ');
        if (parts.Length != 3 || parts[0] != "READY" || !Guid.TryParseExact(parts[1], "N", out _))
            throw new InvalidDataException("Invalid child handshake.");
        Instance = parts[1];
        Root = parts[2];
    }

    internal async Task<string> SendAsync(string command)
    {
        _last = command;
        await _process.StandardInput.WriteLineAsync(command).WaitAsync(TimeSpan.FromSeconds(5));
        return await ReadAsync();
    }

    internal async Task ExpectAsync(string command, string expected)
    {
        string actual = await SendAsync(command);
        if (actual != expected)
            throw new InvalidOperationException($"role={_role} command={command} expected={expected} actual={actual}");
    }

    internal (long Private, long Working) Memory()
    {
        _process.Refresh();
        return _process.HasExited ? default : (_process.PrivateMemorySize64, _process.WorkingSet64);
    }

    internal async Task<string> ReadAsync(int seconds = 12)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try
        {
            return await _process.StandardOutput.ReadLineAsync(timeout.Token)
                ?? throw new IOException($"Child {_role}/{_last} closed: {await _error.WaitAsync(timeout.Token)}");
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"Child {_role}/{_last} did not respond.");
        }
    }

    internal long Sample()
    {
        _process.Refresh();
        return _process.HasExited ? 0 : _process.PeakWorkingSet64;
    }

    internal void Terminate()
    {
        if (!_process.HasExited)
        {
            _process.Kill();
            _aborted = true;
        }
    }

    internal async Task AbortAsync()
    {
        Terminate();
        await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_aborted && !_process.HasExited)
            {
                _process.StandardInput.Close();
                await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
            }
            if (!_aborted && _process.ExitCode != 0)
                throw new IOException($"Child {_role} exited with {_process.ExitCode}: {await _error}");
            if (!string.IsNullOrEmpty(await _error))
                Console.Error.WriteLine(await _error);
        }
        finally
        {
            if (!_process.HasExited)
                await AbortAsync();
            Console.WriteLine($"child={_role} elapsedMs={_elapsed.ElapsedMilliseconds} exit={_process.ExitCode}");
            _process.Dispose();
        }
    }
}
