using System.Diagnostics;
using Midora.Audio;
using Midora.AudioDevice;
using static Midora.Audio.AudioCachePackStore;

internal static partial class Program
{
    private const int Rounds = 48;
    private const int Frames = 3;
    private static long Cost => ComputeRecordLength(AudioPcmCachePayload.HeaderByteCount + 8 * Frames);
    private static readonly string TestKey = new('a', 64);

    private static AudioCacheSessionStore.AudioRecoverySpool Stage(AudioCacheSessionStore session, byte marker)
    {
        var spool = session.CreateRecoverySpool(0);
        try
        {
            using var writer = new AudioCachePackJournalWriter(spool.CreateJournalDirectory());
            Span<byte> header = stackalloc byte[AudioPcmCachePayload.HeaderByteCount];
            AudioPcmCachePayload.WriteHeader(header, new(48000, 2, AudioSampleFormat.Float32), Frames);
            long size = header.Length + 8 * Frames;
            writer.WriteBlock(TestKey, 0, 2, size, header);
            writer.WriteBlock(TestKey, 1, 2, size, Enumerable.Repeat(marker, 8 * Frames).ToArray());
            writer.Complete();
            return spool;
        }
        catch { spool.Dispose(); throw; }
    }

    private static bool Take(AudioCacheSessionStore session, AudioCacheSessionStore.AudioRecoverySpool spool, byte marker)
    {
        string directory = AudioCachePackJournal.GetDirectoryPath(spool.Path);
        session.AdoptReusableAudioPackJournals(spool, directory, [TestKey]);
        Require(!Directory.Exists(directory) && !File.Exists(spool.Path));
        if (!session.TryReadReusable(TestKey, out var content))
        {
            Require(session.GetSnapshot().RetentionState == AudioCacheRetentionState.DisabledByQuota);
            return false;
        }
        Require(content.Length == AudioPcmCachePayload.HeaderByteCount + 8 * Frames
            && !content.AsSpan(AudioPcmCachePayload.HeaderByteCount).ContainsAnyExcept(marker));
        return true;
    }

    private static int Respond(string work)
    {
        Require(Directory.Exists(work));
        for (int round = 0; round < Rounds; round++)
        {
            Require(Console.ReadLine() == "prepare");
            using (var session = new AudioCacheSessionStore(work, Cost))
            using (var spool = Stage(session, 2))
            {
                Console.WriteLine("prepared");
                Require(Console.ReadLine() == "go");
                bool won = Take(session, spool, 2);
                Console.WriteLine(won ? "won" : "lost");
                Require(Console.ReadLine() == "close");
            }
            Console.WriteLine("closed");
        }

        // Intentional process termination leaves both a committed Pack with an open
        // read lease and a second sealed but unaccepted journal. No global process kill.
        Require(Console.ReadLine() == "crash");
        var abandoned = new AudioCacheSessionStore(work, Cost);
        Require(Take(abandoned, Stage(abandoned, 3), 3));
        var lease = abandoned.AcquireReusableReadLease([TestKey]);
        Require(lease is not null);
        var extra = Stage(abandoned, 4);
        Console.WriteLine("holding");
        Require(Console.ReadLine() == "exit");
        GC.KeepAlive(lease);
        GC.KeepAlive(extra);
        GC.KeepAlive(abandoned);
        Environment.Exit(73);
        return -1;
    }

    private static int VerifyCoordinatedAdoption(string work)
    {
        Directory.CreateDirectory(work);
        using var peer = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            ArgumentList = { typeof(Program).Assembly.Location, "peer" },
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        })!;
        void Send(string command) => peer.StandardInput.WriteLine(command);
        string Read() => peer.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15))
            .GetAwaiter().GetResult() ?? throw new EndOfStreamException();
        int local = 0;
        try
        {
            for (int round = 0; round < Rounds; round++)
            {
                Send("prepare");
                using (var session = new AudioCacheSessionStore(work, Cost))
                using (var spool = Stage(session, 1))
                {
                    Require(Read() == "prepared");
                    Require(session.ReadSharedBudget() == new ReusableBudget(0, 0, Cost));
                    Send("go");
                    if ((round & 1) != 0) Thread.Yield();
                    bool won = Take(session, spool, 1);
                    Require(Read() == (won ? "lost" : "won"));
                    Require(session.ReadSharedBudget() == new ReusableBudget(Cost, 0, Cost));
                    using var lease = session.AcquireReusableReadLease([TestKey]);
                    Require((lease is not null) == won);
                    if (won) local++;
                    Require(session.ClearInactiveSessions() == 0);
                    Send("close");
                    Require(Read() == "closed");
                    Require(session.ReadSharedBudget() == new ReusableBudget(won ? Cost : 0, 0, Cost));
                }
                Require(!Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories).Any());
            }

            using (var observer = new AudioCacheSessionStore(work, Cost))
            {
                Send("crash");
                Require(Read() == "holding");
                Require(observer.ClearInactiveSessions() == 0);
                Require(observer.ReadSharedBudget() == new ReusableBudget(Cost, 0, Cost));
                Require(observer.AcquireReusableReadLease([TestKey]) is null);
                Send("exit");
                Require(peer.WaitForExit(15000) && peer.ExitCode == 73);
                Require(Take(observer, Stage(observer, 5), 5));
                Require(observer.ReadSharedBudget() == new ReusableBudget(Cost, 0, Cost));
                Require(Directory.EnumerateDirectories(work, "session-*").Count() == 1);
            }
            Require(!Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories).Any());
            Log(new { test = "race", rounds = Rounds, local, remote = Rounds - local,
                cost = Cost, recovery = true, peerExit = peer.ExitCode, residual = 0 });
            return 0;
        }
        finally
        {
            if (!peer.HasExited)
            {
                peer.StandardInput.Close();
                if (!peer.WaitForExit(5000)) { peer.Kill(); peer.WaitForExit(); }
            }
        }
    }
}
