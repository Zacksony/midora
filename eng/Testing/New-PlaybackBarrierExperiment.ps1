#requires -Version 7.2
# VI-a2: insert deterministic control-thread barriers into copies ONLY.
# Never instrument a device callback, alter the public IPC layout or ship a test hook.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$dir=(New-Item -Type Directory -Path "$Destination/stop-timing").FullName
function Replace-Once([string]$source,[string]$before,[string]$after) {
    $before=$before.Replace([string][char]13,'')
    $after=$after.Replace([string][char]13,'')
    $at=$source.IndexOf($before,[StringComparison]::Ordinal)
    if ($at -lt 0 -or $source.LastIndexOf($before,[StringComparison]::Ordinal) -ne $at) {
        throw "Review Stop barrier: $before"
    }
    return $source.Replace($before,$after)
}

$barrier=@'
public static class PlaybackBarrier
{
    private static string Marker(string stage)
    {
        string root = System.IO.Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (System.IO.Path.GetFileName(root) == "audio-worker")
            root = System.IO.Path.GetDirectoryName(root)!;
        if (System.Environment.GetEnvironmentVariable("MIDORA_VI_BARRIERS") != "1" ||
            System.IO.Path.GetFileName(root) != "host" ||
            !System.IO.File.Exists(System.IO.Path.Combine(root, "probe-subject.json")))
            throw new System.InvalidOperationException("Expected isolated Stop barrier probe.");
        return System.IO.Path.Combine(root, "barrier-" + stage);
    }

    public static bool Inject(string stage) => System.IO.File.Exists(Marker(stage));

    public static void Hold(string stage)
    {
        string marker = Marker(stage);
        if (!System.IO.File.Exists(marker)) return;
        string owner = System.IO.File.ReadAllText(marker);
        if (owner.Length != 0 && owner != System.Environment.ProcessId.ToString()) return;
        System.IO.File.WriteAllText(marker + ".entered", string.Empty);
        var until = System.Environment.TickCount64 + 10000;
        while (System.IO.File.Exists(marker))
        {
            if (System.Environment.TickCount64 >= until)
                throw new System.TimeoutException("Owner did not release " + stage);
            System.Threading.Thread.Sleep(5);
        }
    }
}
'@
[IO.File]::WriteAllText("$dir/PlaybackBarrier.cs",$barrier,[Text.UTF8Encoding]::new($false))
$xml=@'
<Project>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.AudioDevice'">
    <Compile Include="$(MSBuildThisFileDirectory)PlaybackBarrier.cs" />
  </ItemGroup>
'@
foreach($entry in @(
    @('midora-audio','Midora.Audio','AudioCachePackJournal.cs'),
    @('midora-audio','Midora.Audio.Bass.Worker','Program.cs'),
    @('midora-audio','Midora.Audio.Bass','PersistentBassMidiAudioWorkerSession.cs'),
    @('midora-audio-device','Midora.AudioDevice.BassWasapi','Internals/BassWasapiOutputDevice.cs'),
    @('midora-core','Midora.Playback','ProjectCompilationSession.cs')
)){
    $folder,$project,$file=$entry
    $source=[IO.File]::ReadAllText((Resolve-Path -LiteralPath "src/$folder/$project/$file")).Replace([string][char]13,'')
    $name=[IO.Path]::GetFileName($file)
    switch($name) {
        'AudioCachePackJournal.cs' {
            $source=Replace-Once $source 'stream.Flush(flushToDisk: true);' 'PlaybackBarrier.Hold("flush"); stream.Flush(flushToDisk: true);'
        }
        'PersistentBassMidiAudioWorkerSession.cs' {
            $source=Replace-Once $source '_generation = host.StartPlayback(arguments);' '_generation = host.StartPlayback(arguments); PlaybackBarrier.Hold("before-start-poll");'
        }
        'Program.cs' {
            # Freeze the injected flag once during preparation. No I/O or
            # wait in the callback or in the active playback control loop.
            $source=Replace-Once $source 'Func<bool> stopCommandPending = StopPending;' 'bool simulateLoss = PlaybackBarrier.Inject("before-start-poll");
        Func<bool> stopCommandPending = StopPending;'
            # Simulate loss in the playback loop only, not in late Stop cleanup.
            $source=Replace-Once $source 'if (output.DeviceLost)
            {' 'if (simulateLoss || output.DeviceLost)
            {'
            $source=Replace-Once $source 'control.PublishPersistentPlaybackAcceptance(generation);' 'control.PublishPersistentPlaybackAcceptance(generation); PlaybackBarrier.Hold("accepted");'
            $source=Replace-Once $source 'librariesLoaded: true, prepared: prepared.Pending ? prepared : null, owner: parent, exchange: generation);
                        prepared.Dispose();
                        PublishPersistentResponse(' 'librariesLoaded: true, prepared: prepared.Pending ? prepared : null, owner: parent, exchange: generation);
                        prepared.Dispose();
                        PlaybackBarrier.Hold("reply");
                        if (PlaybackBarrier.Inject("exit"))
                            System.Environment.Exit(71);
                        if (PlaybackBarrier.Inject("missing") || PlaybackBarrier.Inject("future"))
                        {
                            control.PublishPersistentResponse(generation + (PlaybackBarrier.Inject("future") ? 1 : 0));
                            break;
                        }
                        PublishPersistentResponse('
        }
        'BassWasapiOutputDevice.cs' {
            $source=Replace-Once $source 'bool deviceSelected = true;' 'PlaybackBarrier.Hold("device"); bool deviceSelected = true;'
        }
        'ProjectCompilationSession.cs' {
            $source=Replace-Once $source 'owner.AdoptOwnedJournal(spool, AudioCachePackJournal.GetDirectoryPath(spool.Path),' 'PlaybackBarrier.Hold("receive");
        owner.AdoptOwnedJournal(spool, AudioCachePackJournal.GetDirectoryPath(spool.Path),'
        }
    }
    [IO.File]::WriteAllText("$dir/$name",$source,[Text.UTF8Encoding]::new($false))
    $xml += @'
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'PROJECT'">
    <Compile Remove="REL" />
    <Compile Include="$(MSBuildThisFileDirectory)LEAF" />
  </ItemGroup>
'@ -creplace 'PROJECT',$project -creplace 'REL',$file -creplace 'LEAF',$name
}
[IO.File]::WriteAllText("$dir/Stop.targets",$xml+'</Project>',[Text.UTF8Encoding]::new($false))
