#requires -Version 7.2
# Only rewrite the isolated startup experiment. All file modes, leases, and
# scheduling stay as in the product. Markers are for main playback, not P1-P4.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$dir=(Resolve-Path -LiteralPath "$Destination/startup").Path
function Insert([string]$file,[string]$at,[string]$statement,[switch]$After) {
    $path=Join-Path $dir $file
    $src=[IO.File]::ReadAllText($path).Replace("`r","")
    $p=$src.IndexOf($at,[StringComparison]::Ordinal)
    if ($p -lt 0 -or $p -ne $src.LastIndexOf($at,[StringComparison]::Ordinal)) {
        throw "Check preparation anchor in ${file}: $at"
    }
    $p=$src.LastIndexOf("`n",$p)+1
    $pos=$p
    if ($After) { $pos=$src.IndexOf("`n",$p)+1 }
    $pad=$src.IndexOf($at.TrimStart(),$p,[StringComparison]::Ordinal)-$p
    [IO.File]::WriteAllText($path,$src.Insert($pos,' '*$pad+$statement+"`n"),[Text.UTF8Encoding]::new($false))
}
$common='src/midora-common/Midora.Common'
$bass='src/midora-audio/Midora.Audio.Bass'
Copy-Item -LiteralPath "$common/Coordination/OwnedWorkDirectory.cs","$bass/AudioSegmentCacheStaging.cs" -Destination $dir
# DX2 also measures a round trip through formal auditions. Only a main
# timeline command emits t14. The other scenes can create the same work
# directories but do not have a main preparation timeline.
Insert 'PlaybackStartupTrace.cs' 'private static int mode;' 'private static long lastPlanRequest = -1;'
Insert 'PlaybackStartupTrace.cs' 'long now = Stopwatch.GetTimestamp();' @'
if (kind == 14) Volatile.Write(ref lastPlanRequest, Read(1));
        if (kind is >= 102 and <= 121 && Volatile.Read(ref lastPlanRequest) != Read(1)) return;
'@
$file='PlaybackController.Preparation.cs'
Insert $file 'empty = range.Plan is null;' 'StartupTrace.Write(102);'
Insert $file 'ConfigureNextBufferingRecovery(result, plan);' 'StartupTrace.Write(103);'
Insert $file 'SetNextPlaybackCacheMode(cache);' 'StartupTrace.Write(104);'
$file='PersistentBassMidiAudioWorkerSession.cs'
Insert $file '_ownedTemporaryDirectoryLease = MidoraOwnedTemporaryDirectoryLease.Create(' @'
StartupTrace.Write(105);
        Midora.Common.Coordination.PreparationClock.Record = static stage => StartupTrace.Write(stage);
        try
        {
'@
Insert $file '_ownedTemporaryDirectory = _ownedTemporaryDirectoryLease.DirectoryPath;' @'
}
        finally { Midora.Common.Coordination.PreparationClock.Record = null; }
'@
Insert $file '_cacheStaging = AudioSegmentCacheStaging.Create(' 'StartupTrace.Write(113);'
$file='OwnedWorkDirectory.cs'
Insert $file 'internal enum WorkArea' @'
public static class PreparationClock
{
    [ThreadStatic] public static Action<int>? Record;
}

'@
Insert $file 'string name = purpose + ' 'PreparationClock.Record?.Invoke(106);'
Insert $file 'StorageIdentity identity = WindowsStorageIdentity.CreateStagingDirectory(path);' 'PreparationClock.Record?.Invoke(107);'
Insert $file 'active = new(Path.Combine(path, Active(area))' 'PreparationClock.Record?.Invoke(108);'
Insert $file 'using (var manifest = new FileStream(' 'PreparationClock.Record?.Invoke(109);'
Insert $file 'manifest.Write(bytes);' 'PreparationClock.Record?.Invoke(110);'
Insert $file 'manifest.Flush(true);' 'PreparationClock.Record?.Invoke(111);'
Insert $file 'manifest.Flush(true);' 'PreparationClock.Record?.Invoke(112);' -After
$file='AudioSegmentCacheStaging.cs'
Insert $file 'cache.RegisterReusableAudioGenerations(generations);' 'StartupTrace.Write(114);'
Insert $file 'ReusableAudioReadLease? readLease = cache.AcquireReusableAudioReadLease(keys);' 'StartupTrace.Write(115);'
Insert $file 'ReusableAudioReadLease? readLease = cache.AcquireReusableAudioReadLease(keys);' 'StartupTrace.Write(116);' -After
Insert $file 'FileStream staging = (FileStream)spool.Stream;' 'StartupTrace.Write(117);'
Insert $file 'staging.Flush(flushToDisk: true);' 'StartupTrace.Write(118);'
Insert $file 'staging.Flush(flushToDisk: true);' 'StartupTrace.Write(119);' -After
Insert $file 'string? readManifestPath = null;' 'StartupTrace.Write(120);'
Insert $file 'string? journalDirectory = null;' 'StartupTrace.Write(121, directEntries.Count);'
Insert 'Startup.targets' '<Project>' -After @'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Common'">
  <Compile Remove="Coordination/OwnedWorkDirectory.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)OwnedWorkDirectory.cs" />
</ItemGroup>
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Audio.Bass'">
  <Compile Remove="AudioSegmentCacheStaging.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)AudioSegmentCacheStaging.cs" />
</ItemGroup>
'@
