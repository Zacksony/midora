using Midora.Audio;
using Midora.Common.Coordination;

namespace Midora.Application.Tests;

public sealed class SharedResourceTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(
        Path.Combine(AppContext.BaseDirectory, ".tmp", "resources-" + Guid.NewGuid().ToString("N"))).FullName;
    private string PathOf(string name) => Path.Combine(_root, name);

    [Fact]
    public void AutomaticMergesAreFieldLocalAndDoNotRefreshAStaleDraft()
    {
        var a = new ApplicationPreferencesStore(PathOf("prefs.json"));
        var b = new ApplicationPreferencesStore(a.FilePath);
        var draft = b.Load();
        var original = draft.Preferences;
        var audition = original.InstrumentAudition;
        var settings = original with
        {
            SoundFonts = [new(PathOf("test.sf2"), true)],
            InstrumentAudition = audition with { Key = 74 },
            DesktopUi = original.DesktopUi with { FollowPlayback = true }
        };
        Assert.True(a.Save(settings).Succeeded);
        Assert.True(b.SaveDesktop(original.DesktopUi, original.DesktopUi with { MainWindowWidth = 1536 }).Succeeded);
        Assert.True(b.SaveAudition(audition, audition with { Velocity = 64 }).Succeeded);
        Assert.Equal("PreferenceConflict", b.Save(original, draft).Notice?.Code);
        var merged = a.Load().Preferences;
        Assert.Equal(74, merged.InstrumentAudition.Key);
        Assert.Equal(64, merged.InstrumentAudition.Velocity);
        Assert.Equal(1536, merged.DesktopUi.MainWindowWidth);
        Assert.True(merged.DesktopUi.FollowPlayback);
        Assert.Equal(settings.SoundFonts[0].EntryId, Assert.Single(merged.SoundFonts).EntryId);
    }

    [Fact]
    public void RemovedAndCorruptSettingsAreNotRestoredFromTheDraft()
    {
        var a = new ApplicationPreferencesStore(PathOf("prefs.json"));
        Assert.True(a.Save(ApplicationPreferences.Default).Succeeded);
        var draft = a.Load();
        File.Delete(a.FilePath);
        Assert.Equal("PreferenceFileMissing", a.Save(draft.Preferences, draft).Notice?.Code);
        Assert.False(a.SaveRecentDirectory(RecentDirectoryPurpose.OpenProject, _root).Succeeded);
        Assert.False(File.Exists(a.FilePath));
        File.WriteAllText(a.FilePath, "{");
        Assert.False(a.Save(draft.Preferences, draft).Succeeded);
        Assert.Equal("{", File.ReadAllText(a.FilePath));
    }

    [Fact]
    public void ConcurrentCatalogAndReselectedSoundFontBothInvalidatePendingScan()
    {
        var a = new ApplicationPreferencesStore(PathOf("prefs.json"));
        ApplicationPreferences Next() => ApplicationPreferences.Default with { SoundFonts = [new(PathOf("test.sf2"), true)] };
        Assert.True(a.Save(Next()).Succeeded);
        var b = new InstrumentCatalogStore(PathOf("catalog.json"));
        var stale = b.Load();
        var settings = a.Load();
        Assert.True(new InstrumentCatalogStore(b.FilePath).Save(InstrumentCatalogState.Default).Succeeded);
        var changed = InstrumentCatalogState.Default with { GeneralMidiEnabled = false };
        Assert.Equal("InstrumentCatalogConflict", b.Save(changed, stale, a, settings).Notice?.Code);
        Assert.True(a.Save(Next(), settings).Succeeded);
        Assert.Equal("PreferenceConflict", b.Save(changed, b.Load(), a, settings).Notice?.Code);
        Assert.True(b.Load().Catalog.GeneralMidiEnabled);
    }

    [Fact]
    public void CacheLimitFromCommittedSettingsCoversOldSessionsAndDoesNotAcceptCorruption()
    {
        var a = new ApplicationPreferencesStore(PathOf("prefs.json"));
        var read = a.CreateCacheLimitReader();
        Assert.Equal(AudioCachePreferences.DefaultMaximumReusableBytes, read());
        var before = ApplicationPreferences.Default;
        Assert.True(a.Save(before with { AudioCache = before.AudioCache with { MaximumReusableBytes = 0 } }).Succeeded);
        Assert.Equal(0, read());
        File.Delete(a.FilePath);
        Assert.Throws<IOException>(() => read());
        File.WriteAllText(a.FilePath, "{}");
        Assert.Throws<IOException>(() => read());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task IndependentReaderAndUnknownFilesSurviveBothCollectors(int kind)
    {
        var area = (WorkArea)kind;
        var owner = OwnedWorkDirectory.Create(_root, area);
        string path = owner.DirectoryPath;
        using var reader = OwnedWorkDirectory.ProtectReader(path, area);
        Assert.NotNull(reader);
        owner.Dispose();
        Assert.True(Directory.Exists(path));
        Assert.Equal(0, OwnedWorkDirectory.Clear(_root, area));
        string extra = Path.Combine(path, area == WorkArea.Content ? "mt_other.mpk" : "foreign.pages");
        File.WriteAllText(extra, "keep");
        reader.Dispose();
        Assert.Equal(0, OwnedWorkDirectory.Clear(_root, area));
        Assert.Equal("keep", File.ReadAllText(extra));
        File.Delete(extra);
        var counts = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            Task.Run(() => OwnedWorkDirectory.Clear(_root, area))));
        Assert.Equal(1, counts.Sum());
        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public void FailedCheckpointDoesNotCreatePhantomHitOrCharge()
    {
        using var a = new AudioCacheSessionStore(_root, 1000);
        string key = AudioCacheSessionStore.ComputeKey([24]);
        using var deny = new FileStream(Path.Combine(a.SessionPath, "reusable", "pack-index.mcix.tmp"),
            FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Assert.False(a.PublishReusable(key, new byte[408]).Published);
        Assert.Equal(AudioCacheRetentionState.DisabledByWriteFailure, a.GetSnapshot().RetentionState);
        Assert.False(a.TryReadReusable(key, out _));
        Assert.Equal(new ReusableBudget(0, 0, 1000), a.ReadSharedBudget());
        Assert.Equal(600, a.GetSnapshot().DeadReusableBytes);
        deny.Dispose();
        var sample = a.MeasureRootUsage();
        Assert.True(sample.Complete);
        Assert.Equal(600, sample.DeadOrStagedBytes);
    }

    [Fact]
    public void OverflowCannotWrapIntoAnAdmissibleReservation()
    {
        using var a = new AudioCacheSessionStore(_root, 1000);
        using var empty = new MemoryStream();
        var result = a.PublishReusable(AudioCacheSessionStore.ComputeKey([8]), empty, long.MaxValue);
        Assert.False(result.Published);
        Assert.Equal(AudioCacheRetentionState.DisabledByQuota, result.RetentionState);
        Assert.Equal(new ReusableBudget(0, 0, 1000), a.ReadSharedBudget());
    }

    public void Dispose()
    {
        foreach (var name in new[] { "prefs.json", "catalog.json" }) File.Delete(PathOf(name));
        Directory.Delete(_root);
    }
}
