using Midora.Application;
using Midora.Audio;
using Midora.Common;
using Midora.Common.Coordination;

namespace Midora.CoordinationProbe;

internal sealed class ResourceParticipant(string root, int role, EventWaitHandle barrier) : IDisposable
{
    private readonly ApplicationPreferencesStore _settings = new(Path.Combine(root, "settings.json"));
    private readonly RecentProjectsService _recent = new(new(Path.Combine(root, "recent.json")));
    private readonly InstrumentCatalogStore _catalog = new(Path.Combine(root, "catalog.json"));
    private ApplicationPreferencesLoadResult? _draft;
    private InstrumentCatalogLoadResult? _scan;
    private AudioCacheSessionStore? _cache;
    private OwnedWorkDirectory? _temp;
    private OwnedWorkDirectory? _content;
    private OwnedWorkDirectory? _exchange;
    private AudioCacheSessionStore Cache => _cache!;
    private string Child(string name) => Path.Combine(root, name);
    private void Synchronize()
    {
        Console.WriteLine("ARMED");
        if (!barrier.WaitOne(TimeSpan.FromSeconds(10))) throw new TimeoutException("Resource barrier timeout.");
    }

    internal string Execute(string command)
    {
        if (command.StartsWith("race-", StringComparison.Ordinal))
        {
            Synchronize();
            command = command[5..];
        }
        switch (command)
        {
            case "draft":
                _draft = _settings.Load();
                _scan = _catalog.Load();
                return _draft.Notice?.Code ?? "OK";
            case "save":
                var next = _draft!.Preferences with
                {
                    RealtimeAudio = _draft.Preferences.RealtimeAudio with { RenderAheadMilliseconds = 200 + role },
                    SoundFonts = [new(Child("piano.sf2"), true)]
                };
                var result = _settings.Save(next, _draft);
                return result.Notice?.Error is { } failure
                    ? result.Notice.Code + ":" + failure.Message : result.Notice?.Code ?? "OK";
            case "drop-font":
                var before = _settings.Load();
                return _settings.Save(before.Preferences with { SoundFonts = [] }, before).Notice?.Code ?? "OK";
            case "limit-500":
            case "limit-zero":
                var baseline = _settings.Load();
                var limit = baseline.Preferences.AudioCache with
                    { MaximumReusableBytes = command == "limit-zero" ? 0 : 500 };
                return _settings.Save(baseline.Preferences with { AudioCache = limit }, baseline).Notice?.Code ?? "OK";
            case "scan":
                return _catalog.Save(InstrumentCatalogState.Default, _scan!, _settings, _draft!).Notice?.Code ?? "OK";
            case "auto":
                return _settings.SaveRecentDirectory(role == 0 ? RecentDirectoryPurpose.OpenProject :
                    RecentDirectoryPurpose.AudioRender, Child("picker" + role)).Notice?.Code ?? "OK";
            case "mru":
                return _recent.RecordSuccessfulProjectActivation(Child(role + ".midora")).Status.ToString();
            case "clear":
                return _recent.Clear().Status.ToString();
            case "count": return _recent.Current.Count.ToString();
            case "creating":
                using (var creating = OwnedWorkDirectory.Create(Child("runs"), WorkArea.Temporary, "compiler-run",
                    afterManifest: _ => Synchronize()))
                    return Directory.Exists(creating.DirectoryPath) ? "OK" : "LOST";
            case "hold":
                _temp = OwnedWorkDirectory.Create(Child("runs"), WorkArea.Temporary, "compiler-run");
                _content = OwnedWorkDirectory.Create(Child("content"), WorkArea.Content);
                _exchange = OwnedWorkDirectory.Create(Child("exchange"), WorkArea.Temporary, "midora-audio-host");
                File.WriteAllText(Path.Combine(_temp.DirectoryPath, "records.pages"), "undo");
                File.WriteAllText(Path.Combine(_content.DirectoryPath, "mt_1.mpk"), "midi");
                File.WriteAllText(Path.Combine(_exchange.DirectoryPath, "soundfonts.masf"), "exchange");
                return "OK";
            case "retire":
                Dispose();
                _temp = _content = _exchange = null;
                _cache = null;
                return "OK";
            case "verify":
                return File.ReadAllText(Path.Combine(_temp!.DirectoryPath, "records.pages"))
                    + File.ReadAllText(Path.Combine(_content!.DirectoryPath, "mt_1.mpk"))
                    + File.ReadAllText(Path.Combine(_exchange!.DirectoryPath, "soundfonts.masf"));
            case "clean":
                return (OwnedWorkDirectory.Clear(Child("content"), WorkArea.Content)
                    + OwnedWorkDirectory.Clear(Child("runs"), WorkArea.Temporary)
                    + OwnedWorkDirectory.Clear(Child("exchange"), WorkArea.Temporary)
                    + AudioCacheSessionStore.ClearInactiveSessions(Child("cache"))).ToString();
            case "open":
                if (_cache is not null) throw new InvalidOperationException("Session is already open.");
                _cache = new(Child("cache"), 1000, _settings.CreateCacheLimitReader());
                return "OK";
            case "close":
                _cache?.Dispose();
                _cache = null;
                return "OK";
            case "budget":
                var q = Cache.ReadSharedBudget();
                return $"{q.Live}/{q.Reserved}";
            case "measure":
                var sample = Cache.MeasureRootUsage();
                var total = sample.Budget;
                if (!sample.Complete) throw new InvalidDataException("Incomplete quota sample.");
                return $"{total.Live}/{total.Reserved}/{total.Limit}/{total.Available}/{sample.PackRecordBytes}/{sample.OverLimitBytes}";
            case "read-seed":
                return Cache.TryReadReusable(AudioCacheSessionStore.ComputeKey([100]), out var data)
                    ? data.Length.ToString() : "Absent";
            case "cancel":
                try
                {
                    using var source = new BarrierStream(() =>
                    {
                        Synchronize();
                        throw new OperationCanceledException();
                    });
                    Cache.PublishReusable(AudioCacheSessionStore.ComputeKey([88]), source, 108);
                    return "Unexpected completion";
                }
                catch (OperationCanceledException)
                {
                    return Cache.TryReadReusable(AudioCacheSessionStore.ComputeKey([88]), out _)
                        ? "Phantom" : "Cancelled";
                }
            case "allocation":
                using (var spool = Cache.CreateRecoverySpool(16384))
                {
                    var usage = Cache.MeasureRootUsage();
                    if (!usage.Complete || usage.PackRecordBytes != 900 || usage.Budget.Live != 900 ||
                        usage.OverLimitBytes != 0 || usage.DeadOrStagedBytes != 0)
                        return "FAIL unexpected disk accounting: " + usage;
                    return $"records={usage.PackRecordBytes} allocated={usage.ReusableAllocation} temporary={usage.TransientAllocation}";
                }
            case "seed":
                return Cache.PublishReusable(AudioCacheSessionStore.ComputeKey([100]), new byte[408]).Published.ToString();
            case "publish":
                var published = Cache.PublishReusable(AudioCacheSessionStore.ComputeKey([(byte)role]), new byte[108]);
                if (!published.Published && published.RetentionState != AudioCacheRetentionState.DisabledByQuota)
                    return "FAIL " + published.Warning.Message;
                return published.Published.ToString();
            case "blocked":
                using (var stream = new BarrierStream(Synchronize))
                    return Cache.PublishReusable(AudioCacheSessionStore.ComputeKey([55]), stream, 108).Published.ToString();
            default: throw new ArgumentException(command);
        }
    }

    private sealed class BarrierStream(Action wait) : MemoryStream(new byte[108])
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            wait();
            return base.Read(buffer, offset, count);
        }
    }

    public void Dispose()
    {
        _cache?.Dispose();
        _exchange?.Dispose();
        _temp?.Dispose();
        _content?.Dispose();
    }
}
