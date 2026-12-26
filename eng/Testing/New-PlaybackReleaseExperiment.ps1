#requires -Version 7.2
# Extend only a private stop-timing build; preserve the original timings for replay.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
& "$PSScriptRoot/New-PlaybackStopExperiment.ps1" -Destination $Destination
$dir="$Destination/stop-timing"
$utf8=[Text.UTF8Encoding]::new($false)
function Replace-Anchor([string]$source,[string]$before,[string]$after){
    $before=$before.Replace([string][char]13,'')
    $after=$after.Replace([string][char]13,'')
    $pos=$source.IndexOf($before,[StringComparison]::Ordinal)
    if($pos -lt 0 -or $source.LastIndexOf($before,[StringComparison]::Ordinal) -ne $pos){
        throw "Review release instrumentation: $before"
    }
    return $source.Replace($before,$after)
}
function Source([string]$file){
    [IO.File]::ReadAllText((Resolve-Path -LiteralPath $file)).Replace([string][char]13,'')
}
$session="$dir/PersistentBassMidiAudioWorkerSession.cs"
$s=Source $session
$s=Replace-Anchor $s 'StopTiming.Save("main-stop.csv", _generation, false);' 'StopTiming.Values[15] = _generation;'
$s=Replace-Anchor $s 'failure = Release(_cacheStaging, failure);
        failure = Release(_playbackSpanCacheStaging, failure);
        failure = Release(_eventStreamProducer, failure);
        return Release(_ownedTemporaryDirectoryLease, failure);' 'StopTiming.Mark(0);
        failure = Release(_cacheStaging, failure);
        StopTiming.Mark(1);
        failure = Release(_playbackSpanCacheStaging, failure);
        StopTiming.Mark(2);
        StopTiming.Values[11] = _eventStreamProducer is null ? -1 : 1;
        failure = Release(_eventStreamProducer, failure);
        StopTiming.Mark(7);
        failure = Release(_ownedTemporaryDirectoryLease, failure);
        StopTiming.Mark(8);
        return failure;'
[IO.File]::WriteAllText($session,$s,$utf8)
$s=Source 'src/midora-audio/Midora.Audio/MidiRenderEventStreamProtocol.cs'
# Sample the producer at cancellation and at the handler, before the
# disposer joins it. Do not log or synchronize a file on the producer.
$s=Replace-Anchor $s 'private int _monitoringTimeoutFault;' 'private int _monitoringTimeoutFault;
    private int _stopPhase;'
$s=Replace-Anchor $s '_cancellation.Token.ThrowIfCancellationRequested();
                if (TryApplyPendingRewind(' 'Volatile.Write(ref _stopPhase, 1);
                _cancellation.Token.ThrowIfCancellationRequested();
                Volatile.Write(ref _stopPhase, 2);
                if (TryApplyPendingRewind('
$s=Replace-Anchor $s 'bool terminal = producedThrough == _totalFrameCount;' 'Volatile.Write(ref _stopPhase, 3);
                bool terminal = producedThrough == _totalFrameCount;'
$s=Replace-Anchor $s 'MidiRenderEventDemandSnapshot demand = _demand.Capture();' 'Volatile.Write(ref _stopPhase, 4);
                MidiRenderEventDemandSnapshot demand = _demand.Capture();'
$s=Replace-Anchor $s 'foreach (ScheduledPortMidiMessage value in values)' 'Volatile.Write(ref _stopPhase, 5);
                foreach (ScheduledPortMidiMessage value in values)'
$s=Replace-Anchor $s 'if (interruptedForRewind)' 'Volatile.Write(ref _stopPhase, 6);
                if (interruptedForRewind)'
$s=Replace-Anchor $s 'if (Volatile.Read(ref _monitoringTimeoutFault) != 0)' 'StopTiming.Mark(14);
            StopTiming.Values[13] = Volatile.Read(ref _stopPhase);
            if (Volatile.Read(ref _monitoringTimeoutFault) != 0)'
$s=Replace-Anchor $s '_rewindApplied.Set();
        }
    }

    private bool TryApplyPendingRewind(' '_rewindApplied.Set();
        }
        finally { StopTiming.Mark(16); }
    }

    private bool TryApplyPendingRewind('
$s=Replace-Anchor $s '_cancellation.Cancel();
        _rewindApplied.Set();
        try { _task.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }' 'StopTiming.Mark(3);
        StopTiming.Values[12] = Volatile.Read(ref _stopPhase);
        _cancellation.Cancel();
        _rewindApplied.Set();
        StopTiming.Mark(4);
        try { _task.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        StopTiming.Mark(5);'
$s=Replace-Anchor $s 'try { File.Delete(Descriptor.DataFilePath); }' 'StopTiming.Mark(6); try { File.Delete(Descriptor.DataFilePath); }'
[IO.File]::WriteAllText("$dir/MidiRenderEventStreamProtocol.cs",$s,$utf8)
$s=Source 'src/midora-core/Midora.Playback.BassWasapi/BassWasapiChildPlaybackBackend.cs'
$s=Replace-Anchor $s 'failure = CombineFailures(failure, CaptureAndRelease(session));' 'failure = CombineFailures(failure, CaptureAndRelease(session));
            StopTiming.Mark(9);'
$s=Replace-Anchor $s '_activeRecoveryMemoryFrameCapacity = 0;
        }
        if (failure is not null)' '_activeRecoveryMemoryFrameCapacity = 0;
            StopTiming.Mark(10);
        }
        if (failure is null)
            StopTiming.Save("main-stop.csv", StopTiming.Values[15], false);
        if (failure is not null)'
[IO.File]::WriteAllText("$dir/BassWasapiChildPlaybackBackend.cs",$s,$utf8)
$targets="$dir/Stop.targets"
$items=@'
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Audio'">
    <Compile Remove="MidiRenderEventStreamProtocol.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)MidiRenderEventStreamProtocol.cs" />
  </ItemGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Playback.BassWasapi'">
    <Compile Remove="BassWasapiChildPlaybackBackend.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)BassWasapiChildPlaybackBackend.cs" />
  </ItemGroup>
</Project>
'@
[IO.File]::WriteAllText($targets,(Replace-Anchor (Source $targets) '</Project>' $items),$utf8)
