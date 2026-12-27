#requires -Version 7.2
# Negative controls: this directory never contains the manifest of an executable test subject.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$runner=Join-Path $PSScriptRoot 'Test-PlaybackBaseline.ps1'
$parent=[IO.Directory]::CreateDirectory("$PSScriptRoot/../../.tmp")
if($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)){throw 'Unsafe temporary root'}
$stub=(New-Item -ItemType Directory -Path "$($parent.FullName)/VI-deny-$([guid]::NewGuid().ToString('N'))").FullName

$denials=[System.Collections.Generic.List[string]]::new()
function Expect-Refusal([hashtable]$request,[string]$why) {
    try { $null=& $runner -Subject $stub @request }
    catch {
        if($_.Exception.Message -notlike "$why*"){throw}
        $denials.Add($why)
        return
    }
    throw "Missing rejection: $why"
}

# No permission switches: every live case must be denied before checking for binaries.
$windows='screen','window','windowend','windowcontrol','windowloop','tooltip','monitor','restore'
$devices='prefetch','block','solo','interrupt','buffers','restart','prototype','endpoint','smoke','calibrate','matrix','end','overhead'
foreach($name in ($devices+$windows)){
    Expect-Refusal @{Suite=$name} 'Missing -AllowRealtimeAudio'
}
Expect-Refusal @{Suite='projection';Ahead=101} 'Only buffers'
Expect-Refusal @{Suite='endpoint';Drain=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='endpoint';DrainExperiment=$true;Drain=$true;DrainFaults=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='monitor';DrainExperiment=$true;AllowRealtimeAudio=$true} 'Missing -AllowWindow'
Expect-Refusal @{Suite='projection';Drain=$true} 'Drain cases'
Expect-Refusal @{Suite='projection';DrainExperiment=$true} 'Trace only'
Expect-Refusal @{Suite='projection';DrainFaults=$true} 'Drain fault tests'
Expect-Refusal @{Suite='projection';TailRebuild=$true} 'Tail rebuild'
Expect-Refusal @{Suite='endpoint';Drain=$true;DrainFaults=$true;AllowRealtimeAudio=$true} 'Drain fault tests'
Expect-Refusal @{Suite='journal';First=2;Repeat=2} 'journal: indices'
Expect-Refusal @{Suite='loops';SoundFont='unused.sf2'} 'Extra SF2'
Expect-Refusal @{Suite='boundary';RangeExperiment=$true} 'Range instrumentation'
Expect-Refusal @{Suite='journal';StopExperiment=$true} 'Stop instrumentation'
Expect-Refusal @{Suite='windowend';StopExperiment=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='boundary';InterruptTimings=$true} 'Interrupt timings'
Expect-Refusal @{Suite='interrupt';InterruptTimings=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='interrupt';StopExperiment=$true;InterruptTimings=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='projection';MatrixReview=$true} 'Matrix review'
Expect-Refusal @{Suite='matrix';MatrixReview=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='projection';WindowTransport=$true} 'Window transport'
Expect-Refusal @{Suite='windowend';WindowTransport=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='windowend';WindowTransport=$true;AllowRealtimeAudio=$true} 'Missing -AllowWindow'
Expect-Refusal @{Suite='boundary';StopCommands=$true} 'Stop commands'
Expect-Refusal @{Suite='screen';StopCommands=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='screen';StopCommands=$true;AllowRealtimeAudio=$true} 'Missing -AllowWindow'
Expect-Refusal @{Suite='projection';StopBarriers=$true} 'Stop barriers require'
Expect-Refusal @{Suite='screen';StopCommands=$true;StopBarriers=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='screen';StopCommands=$true;StopBarriers=$true;AllowRealtimeAudio=$true} 'Missing -AllowWindow'
Expect-Refusal @{Suite='projection';PagedSeek=$true} 'Paged seek'
Expect-Refusal @{Suite='screen';PagedSeek=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='screen';PagedSeek=$true;AllowRealtimeAudio=$true} 'Missing -AllowWindow'
Expect-Refusal @{Suite='projection';FrameBoundary=$true} 'Frame boundary'
Expect-Refusal @{Suite='screen';FrameBoundary=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='screen';FrameBoundary=$true;AllowRealtimeAudio=$true} 'Missing -AllowWindow'
Expect-Refusal @{Suite='projection';TipLifecycle=$true} 'Tip lifecycle'
Expect-Refusal @{Suite='screen';TipLifecycle=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='screen';TipLifecycle=$true;AllowRealtimeAudio=$true} 'Missing -AllowWindow'
Expect-Refusal @{Suite='screen';TipLifecycle=$true;AllowWindow=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='screen';TipLifecycle=$true;StopCommands=$true;AllowWindow=$true;AllowRealtimeAudio=$true} 'Tip lifecycle'
Expect-Refusal @{Suite='screen';TipLifecycle=$true;FrameBoundary=$true;AllowWindow=$true;AllowRealtimeAudio=$true} 'Tip lifecycle'
Expect-Refusal @{Suite='startup';StartupCase='cross';StartupSupply=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='startup';StartupCase='cross';StartupSupply=$true;AllowRealtimeAudio=$true} 'Missing -AllowWindow'
Expect-Refusal @{Suite='startup';StartupCase='quick';StartupSupply=$true;AllowRealtimeAudio=$true;AllowWindow=$true} 'Supply tracing'
Expect-Refusal @{Suite='startup';StartupCase='change';StartupWork=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='startup';StartupCase='handoff';StartupWork=$true;AllowRealtimeAudio=$true} 'Missing -AllowWindow'
Expect-Refusal @{Suite='startup';StartupCase='auto-repeat'} 'auto-repeat requires'
Expect-Refusal @{Suite='startup';StartupCase='auto-repeat';StartupWork=$true;AllowWindow=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='startup';StartupCase='auto-repeat';StartupWork=$true;AllowRealtimeAudio=$true} 'Missing -AllowWindow'
Expect-Refusal @{Suite='startup';StartupCase='change';StartupWork=$true;StartupRelease=$true;AllowWindow=$true} 'Missing -AllowRealtimeAudio'
Expect-Refusal @{Suite='startup';StartupCase='main';StartupWork=$true;StartupRelease=$true;AllowRealtimeAudio=$true} 'Missing -AllowWindow'
Expect-Refusal @{Suite='startup';StartupCase='quota';StartupRelease=$true} 'StartupRelease requires'
Expect-Refusal @{Suite='startup';StartupCase='quick';StartupWork=$true;StartupRelease=$true} 'StartupRelease requires'
Expect-Refusal @{Suite='startup';StartupCase='main';StartupWork=$true;StartupSupply=$true} 'StartupWork requires'
Expect-Refusal @{Suite='startup';StartupCase='quick';StartupWork=$true;MinimalStartup=$true} 'StartupWork requires'
Expect-Refusal @{Suite='startup';StartupCase='main';StartupWork=$true;SoundFont='unused.sf2'} 'StartupWork requires'
Expect-Refusal @{Suite='startup';StartupCase='main';StartupWork=$true;StartupDevice='D2'} 'StartupWork requires'
Expect-Refusal @{Suite='startup';StartupCase='main';StartupWork=$true;Request=51} 'StartupWork requires'
Expect-Refusal @{Suite='startup';StartupCase='main';StartupWork=$true;Ahead=99} 'StartupWork requires'
Expect-Refusal @{Suite='startup';StartupCase='cross';StartupWork=$true} 'StartupWork requires'
Expect-Refusal @{Suite='startlevel';StartupWork=$true} 'StartupWork requires'
Expect-Refusal @{Suite='matrix';StartupSupply=$true} 'Supply tracing'
Write-Host "Rejected $($devices.Count+$windows.Count) live groups without permissions, and $($denials.Count-$devices.Count-$windows.Count) invalid requests; no executable invoked."
