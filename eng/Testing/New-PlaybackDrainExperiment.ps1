#requires -Version 7.2
# -DrainExperiment: replace compilation inputs on an isolated Native AOT build only.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Inject([string] $source, [string] $at, [string] $replace) {
    $at=$at.Replace("`r","")
    $idx=$source.IndexOf($at,[StringComparison]::Ordinal)
    if ($idx -lt 0 -or $source.LastIndexOf($at,[StringComparison]::Ordinal) -ne $idx) {
        throw "Verify the drain probe anchor: $at"
    }
    $source.Replace($at,$replace)
}
$dir=(New-Item -Type Directory -Path "$Destination/drain").FullName
Copy-Item -LiteralPath "$PSScriptRoot/PlaybackDrainTrace.cs" -Destination $dir
$files=@(
    @('midora-audio-device','Midora.AudioDevice.BassWasapi','Internals/OutputSubmissionTimeline.cs'),
    @('midora-audio-device','Midora.AudioDevice.BassWasapi','Internals/BassWasapiOutputDevice.cs'),
    @('midora-audio','Midora.Audio.Bass.Worker','Program.cs')
)
$xml=@'
<Project>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.AudioDevice.BassWasapi'">
    <Compile Include="$(MSBuildThisFileDirectory)PlaybackDrainTrace.cs" />
  </ItemGroup>
'@
foreach($entry in $files) {
    $group,$project,$rel=$entry
    $src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath "src/$group/$project/$rel")).Replace("`r","")
    $leaf=[IO.Path]::GetFileName($rel)
    switch($leaf) {
        'OutputSubmissionTimeline.cs' {
            $src=Inject $src 'Append(requested, pull.FrameCount);' 'Append(requested, pull.FrameCount);
        PlaybackDrainTrace.Block(source, requested, pull.FrameCount, _submitted, _content);'
        }
        'BassWasapiOutputDevice.cs' {
            $src=Inject $src 'public void Stop(bool flush)
    {' 'public void Stop(bool flush)
    {
        if (_isStarted && PlaybackDrainTrace.Fault == "cancelLost")
        {
            Interlocked.Exchange(ref _deviceLost, 1);
            throw new MidoraAudioDeviceException("Endpoint removed while stopping the drain probe");
        }'
            $src=Inject $src '_timeline.Enable();' 'PlaybackDrainTrace.Start(_audioRenderSource, ConsumedFrameCount);
        _timeline.Enable();'
            $src=Inject $src 'progress = _timeline.Snapshot(bufferedByteCount);' 'if (!reset && !string.IsNullOrEmpty(PlaybackDrainTrace.Fault))
            {
                switch (PlaybackDrainTrace.Fault)
                {
                    case "lost":
                        Interlocked.Exchange(ref _deviceLost, 1);
                        throw new MidoraAudioDeviceException("Endpoint removed during drain probe");
                    case "unaligned":
                        bufferedByteCount = 7;
                        break;
                    case "stalled":
                    case "cancel":
                    case "cancelLost":
                        bufferedByteCount = checked((uint)(_timeline.Snapshot(0).Submitted + 1) * 8u);
                        break;
                    default: throw new InvalidOperationException("Unexpected drain injection");
                }
            }
            progress = _timeline.Snapshot(bufferedByteCount);
            PlaybackDrainTrace.Queue(reset, progress);'
            $src=Inject $src '_timeline.Reset(origin);' '_timeline.Reset(origin);
                PlaybackDrainTrace.Mark(3, origin, ((AudioFrameRingBuffer)_audioRenderSource!).ReadPositionFrame);'
        }
        'Program.cs' {
            $src=Inject $src 'librariesLoaded: true, prepared: prepared.Pending ? prepared : null, owner: parent, exchange: generation);
                        prepared.Dispose();
                        PublishPersistentResponse(' 'librariesLoaded: true, prepared: prepared.Pending ? prepared : null, owner: parent, exchange: generation);
                        prepared.Dispose();
                        PlaybackDrainTrace.Save(generation);
                        PublishPersistentResponse('
            $src=Inject $src 'output.Start();
        control.PublishRuntimeStatus(' 'PlaybackDrainTrace.Begin(renderer.TotalFrameCount);
        output.Start();
        control.PublishRuntimeStatus('
            $src=Inject $src 'renderWorker.RestartGenerationAtPausedFrontier();' 'renderWorker.RestartGenerationAtPausedFrontier();
                                PlaybackDrainTrace.Mark(4, consumerFrontierFrame, ring.ReadPositionFrame,
                                    ring.WritePositionFrame, output.ConsumedFrameCount, pendingMonitoringCommandCount);'
            $src=Inject $src 'control.PublishRuntimeStatus(AudioWorkerState.Completed, submitted, rendered, ring.UnderrunCount,' 'PlaybackDrainTrace.Mark(6, submitted, rendered);
            control.PublishRuntimeStatus(AudioWorkerState.Completed, submitted, rendered, ring.UnderrunCount,'
            $src=Inject $src 'output.Stop(flushOnStop);' 'PlaybackDrainTrace.Mark(7, stopRequested ? 1 : 0, output.ConsumedFrameCount);
        output.Stop(flushOnStop);
        PlaybackDrainTrace.Mark(8, output.ConsumedFrameCount);'
            if ($src.Contains('using OutputUse use = new(OpenOutput());')) {
                $src=Inject $src '        long callbackBytes = stoppedMetrics?.CallbackAllocatedBytes ?? output.CallbackAllocatedBytes;' '        long callbackBytes = stoppedMetrics?.CallbackAllocatedBytes ?? output.CallbackAllocatedBytes;
        PlaybackDrainTrace.Mark(9, consumed, ring.ReadPositionFrame, ring.WritePositionFrame);'
            } else {
            $src=Inject $src 'output.Dispose();
        if (!output.DeviceLost' 'output.Dispose();
        PlaybackDrainTrace.Mark(9, output.ConsumedFrameCount, ring.ReadPositionFrame, ring.WritePositionFrame);
        if (!output.DeviceLost'
            }
        }
    }
    [IO.File]::WriteAllText("$dir/$leaf",$src,[Text.UTF8Encoding]::new($false))
    $xml += @'
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'PROJECT'">
    <Compile Remove="REL" />
    <Compile Include="$(MSBuildThisFileDirectory)LEAF" />
  </ItemGroup>
'@ -creplace 'PROJECT',$project -creplace 'REL',$rel -creplace 'LEAF',$leaf
}
[IO.File]::WriteAllText("$dir/Drain.targets",$xml+'</Project>',[Text.UTF8Encoding]::new($false))
