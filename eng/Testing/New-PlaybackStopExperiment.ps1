#requires -Version 7.2
# Replace only compilation inputs in this isolated diagnostic build. Product
# binaries never contain the counter type, experiment switch or file names.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Patch-Once([string] $source, [string] $at, [string] $replace) {
    $at=$at.Replace([string][char]13,'')
    $replace=$replace.Replace([string][char]13,'')
    $idx=$source.IndexOf($at,[StringComparison]::Ordinal)
    if ($idx -lt 0 -or $source.LastIndexOf($at,[StringComparison]::Ordinal) -ne $idx) {
        throw "Journal timing anchor missing or ambiguous: $at"
    }
    $source.Replace($at,$replace)
}
$copy=(New-Item -Type Directory -Path "$Destination/stop-timing").FullName
$counter=@'
using System.Diagnostics;

public static class StopTiming
{
    // A persistent host may serve many requests. Only publish from its
    // control thread, after the worker's audio threads and device are closed.
    public static readonly long[] Values = new long[32];
    public static long Now => Stopwatch.GetTimestamp();
    public static void Mark(int n) => Values[n] = Now;
    public static void Flush(System.IO.FileStream file, int n)
    {
        long begin = Now;
        file.Flush(flushToDisk: true);
        long end = Now;
        Values[n] += end - begin;
        Values[n + 1]++;
        if (n == 12)
        {
            Values[28] = begin;
            Values[29] = end;
        }
    }
    public static void Save(string file, long generation, bool worker)
    {
        string path = AppContext.BaseDirectory;
        if (Environment.GetEnvironmentVariable("MIDORA_VI_STOP_TRACE") != "1"
            || !System.IO.File.Exists(System.IO.Path.Combine(path, worker ? ".." : ".", "probe-subject.json")))
            throw new InvalidOperationException("Expected the isolated Stop timing probe.");
        using var output = new System.IO.StreamWriter(System.IO.Path.Combine(path,file), true);
        output.WriteLine($"{generation},{Stopwatch.Frequency},{string.Join(',', Values)}");
    }
}
'@
[IO.File]::WriteAllText("$copy/StopTiming.cs",$counter,[Text.UTF8Encoding]::new($false))
$files=@(
    @('midora-audio','Midora.Audio','AudioCachePackJournal.cs'),
    @('midora-audio','Midora.Audio','AudioCacheJournalDirectory.cs'),
    @('midora-audio','Midora.Audio','AudioCachePackStore.cs'),
    @('midora-audio','Midora.Audio','AudioCachePackStore.Journals.cs'),
    @('midora-audio','Midora.Audio.Bass','UnitPcmCacheIoBridge.cs'),
    @('midora-audio','Midora.Audio.Bass','PersistentBassMidiAudioWorkerSession.cs'),
    @('midora-audio','Midora.Audio.Bass.Worker','Program.cs'),
    @('midora-audio-device','Midora.AudioDevice.BassWasapi','Internals/BassWasapiOutputDevice.cs')
)
$xml=@'
<Project>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.AudioDevice'">
    <Compile Include="$(MSBuildThisFileDirectory)StopTiming.cs" />
  </ItemGroup>
'@
foreach($entry in $files) {
    $dir,$project,$rel=$entry
    $src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath "src/$dir/$project/$rel")).Replace([string][char]13,'')
    $leaf=[IO.Path]::GetFileName($rel)
    switch($leaf) {
        'AudioCachePackJournal.cs' {
            $src=Patch-Once $src 'stream.Flush(flushToDisk: true);' 'StopTiming.Flush(stream, 12);'
            $src=Patch-Once $src '_index.Complete();' '_index.Complete(); StopTiming.Mark(9);'
        }
        'AudioCacheJournalDirectory.cs' {
            $src=Patch-Once $src '_file.Flush(flushToDisk: true);' 'StopTiming.Flush(_file, 14);'
        }
        'AudioCachePackStore.cs' {
            $src=Patch-Once $src 'stream.Flush(flushToDisk: true);
            return stream;' 'StopTiming.Flush(stream, 16);
            return stream;'
            $src=Patch-Once $src 'stream.Flush(flushToDisk: true);' 'StopTiming.Flush(stream, 20);'
        }
        'AudioCachePackStore.Journals.cs' {
            $src=Patch-Once $src 'source.Flush(flushToDisk: true);' 'StopTiming.Flush(source, 18);'
            $src=Patch-Once $src 'WriteIndexCheckpoint();' 'StopTiming.Mark(24); WriteIndexCheckpoint(); StopTiming.Mark(25);'
        }
        'UnitPcmCacheIoBridge.cs' {
            $src=Patch-Once $src 'Volatile.Write(ref _completionRequested, 1);
        if (Volatile.Read(ref _threadFinished) == 0)
        {
            _thread.Join();
        }
    }

    public void Dispose()' 'StopTiming.Mark(4);
        Volatile.Write(ref _completionRequested, 1);
        if (Volatile.Read(ref _threadFinished) == 0)
        {
            _thread.Join();
        }
        StopTiming.Mark(6);
    }

    public void Dispose()'
            $src=Patch-Once $src 'if (!WriteFaulted)
            {
                if (_journalWriter' 'StopTiming.Mark(5);
            if (!WriteFaulted)
            {
                if (_journalWriter'
        }
        'Program.cs' {
            $src=Patch-Once $src 'control.PublishPersistentPlaybackAcceptance(generation);' 'Array.Clear(StopTiming.Values); control.PublishPersistentPlaybackAcceptance(generation);'
            $src=Patch-Once $src 'librariesLoaded: true, prepared: prepared.Pending ? prepared : null, owner: parent, exchange: generation);
                        prepared.Dispose();
                        PublishPersistentResponse(' 'librariesLoaded: true, prepared: prepared.Pending ? prepared : null, owner: parent, exchange: generation);
                        prepared.Dispose();
                        StopTiming.Mark(11);
                        StopTiming.Save("worker-stop.csv", generation, true);
                        PublishPersistentResponse('
            $src=Patch-Once $src 'output.Stop(flushOnStop);' 'StopTiming.Mark(0); output.Stop(flushOnStop); StopTiming.Mark(1);'
            $src=Patch-Once $src 'rollingSource?.StopPreparation();
        FinalizeAndMarkCacheCaptures(' 'rollingSource?.StopPreparation(); StopTiming.Mark(2);
        StopTiming.Values[30] = renderer.CacheReadWaitCountForDiagnostics;
        StopTiming.Values[31] = renderer.CacheWriteWaitCountForDiagnostics;
        FinalizeAndMarkCacheCaptures('
            $src=Patch-Once $src 'renderer.FinalizeCacheCapture();' 'StopTiming.Mark(3); renderer.FinalizeCacheCapture(); StopTiming.Mark(7);'
        }
        'BassWasapiOutputDevice.cs' {
            $src=Patch-Once $src 'bool deviceSelected = true;' 'StopTiming.Mark(8); bool deviceSelected = true;'
            $src=Patch-Once $src '_isDisposed = true;' '_isDisposed = true; StopTiming.Mark(10);'
        }
        'PersistentBassMidiAudioWorkerSession.cs' {
            $src=Patch-Once $src 'PublishCompletedCache(terminal.RenderPositionFrame);' 'Array.Clear(StopTiming.Values); StopTiming.Mark(22);
        PublishCompletedCache(terminal.RenderPositionFrame);
        StopTiming.Mark(23); StopTiming.Save("main-stop.csv", _generation, false);'
            $src=Patch-Once $src '_cacheStaging?.PublishCompleted(_audioCache, completedRenderFrame);' 'StopTiming.Mark(26); _cacheStaging?.PublishCompleted(_audioCache, completedRenderFrame); StopTiming.Mark(27);'
        }
    }
    [IO.File]::WriteAllText("$copy/$leaf",$src,[Text.UTF8Encoding]::new($false))
    $xml += @'
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'PROJECT'">
    <Compile Remove="REL" />
    <Compile Include="$(MSBuildThisFileDirectory)LEAF" />
  </ItemGroup>
'@ -creplace 'PROJECT',$project -creplace 'REL',$rel -creplace 'LEAF',$leaf
}
[IO.File]::WriteAllText("$copy/Stop.targets",$xml+'</Project>',[Text.UTF8Encoding]::new($false))
