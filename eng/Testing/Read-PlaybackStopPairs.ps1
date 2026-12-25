#requires -Version 7.2
# Reconcile paired full-length WPF runs without starting a Worker.
[CmdletBinding(DefaultParameterSetName='Archive')]
param(
    [Parameter(ParameterSetName='Archive')]
    [string]$Directory = "$PSScriptRoot/Baselines/Playback-VIa2",
    [Parameter(ParameterSetName='Reports', Mandatory)][string[]]$Before,
    [Parameter(ParameterSetName='Reports', Mandatory)][string[]]$After,
    [switch]$RequireTargets
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"

if($PSCmdlet.ParameterSetName -eq 'Archive') {
    $Before=@(0..2 | ForEach-Object { "$Directory/control-end-$_.json.gz" })
    $After=@(0..2 | ForEach-Object { "$Directory/end-$_.json.gz" })
}
if(!$Before.Count -or $Before.Count -ne $After.Count){throw 'One before and after report per pair required.'}
$seen=@{}
$fixed=@{}
$ok=$true
function Same([string]$name,$value){
    $actual=ConvertTo-Json -InputObject $value -Compress -Depth 20
    if($fixed.Contains($name) -and $fixed[$name] -cne $actual){throw "Unpaired condition: $name"}
    $fixed[$name]=$actual
}
for($i=0;$i -lt $Before.Count;$i++){
    $a=$Before[$i]
    $b=$After[$i]
    $summary=(& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Baseline $a -Candidate $b -SummaryOnly) | ConvertFrom-Json
    if($summary.Suite -cne 'windowend'){throw 'Requires windowend, not an abbreviated playback.'}
    foreach($arm in 'Before','After'){
        $path=if($arm -eq 'Before'){$a}else{$b}
        $r=Read-PlaybackReport $path
        if($r.Repeat -ne 1 -or $r.Subject.Contains('Experiment') -or !$r.Contains('ProbeReferenceSha256') -or
           !$r.Contains('WindowTransport') -or $r.WindowTransport -cne 'stop-handler-1'){
            throw 'Need a single non-instrumented window transport measurement with a common probe reference.'
        }
        $key="$arm/$($r.First)"
        if($seen.Contains($key)){throw "Duplicate round $key"}
        $seen[$key]=$true
        Same "Round $i" $r.First
        Same "Build $arm" $r.Subject
        Same 'Probe' @($r.ProbeReferenceSha256,$r.ProbeSha256,$r.CacheProbeSha256)
        Same 'Machine' @($r.Processor,$r.OS,$r.LogicalCores)
        $rows=$r.Runs[0].Rows.data
        $start=@($rows | Where-Object test -eq 'start')[0]
        $start.Remove('repeat')
        Same 'Synthesis' $start
        Same 'Device' @($rows | Where-Object test -eq 'device')[0]
        Same 'Host' @($rows | Where-Object test -eq 'host')[0]
        $view=@($rows | Where-Object test -eq 'started')[0]
        $uiRow=@($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'ui' })[0]
        $d=$uiRow.data
        $publishedMs=$uiRow.timestamp*1000.0/$start.frequency
        Same 'Viewport' @($view.Vm,$view.dpi,$view.ActualWidth,$view.ActualHeight)
        Same 'Stream' @($d.rate,$d.buffer)
        if($view.name -cne '600-16-160-normal-0-arrfollow' -or $view.name -cne $d.name -or
           $view.length -ne 600 -or $view.tracks -ne 16 -or $view.rate -ne 160 -or
           $view.Bound -ne 16 -or $view.Hits -ne 0 -or $view.Span -or $view.hot -or
           $d.manual -or $d.rate -ne 48000 -or $d.Total -ne 28800000 -or $d.MaxFrame -ne $d.Total -or
           $d.end.input.count -le 0 -or $d.Reply -lt $d.T0 -or $d.FirstInput -lt $d.Reply -or
           $d.Unlocked -lt $d.Stopped -or $d.Unlocked -lt $d.Reply -or $d.Unlocked -gt $publishedMs){
            throw "Invalid full-length cold stop measurement: $key"
        }
        $ackMs=$d.FirstInput-$d.Reply
        $accepted=$ackMs -le 250 -and $d.end.input.max -le 100
        $checks=if($arm -eq 'Before'){$summary.Baseline}else{$summary}
        # The two responsiveness targets concern the full cold run. Keep
        # missing counters (incl. near-end replays) visible and independent.
        $valid=$checks.Passed -and !$checks.Failures.Count
        if($arm -eq 'After' -and (!$accepted -or !$valid)){$ok=$false}
        [pscustomobject]@{
            Arm=$arm
            Round=$r.First
            AfterReplyMs=[Math]::Round($ackMs,3)
            MaxInputQueueMs=$d.end.input.max
            StopToInputMs=[Math]::Round($d.FirstInput-$d.Stopping,3)
            StopToReplyMs=[Math]::Round($d.Reply-$d.Stopping,3)
            # Unlocked is a poll timestamp. The input delegate checks the
            # lock directly and may run before the next polling iteration.
            ReplyToObservedUnlockMs=[Math]::Round($d.Unlocked-$d.Reply,3)
            DuringMaxInputQueueMs=$d.during.input.max
            InputSamples=$d.end.input.count
            UiCpuMsPerSecond=[Math]::Round(1000*$d.ui.cpu/$d.ui.ms,2)
            WorkerCpuMsPerSecond=[Math]::Round(1000*$d.worker.cpu/$d.worker.ms,2)
            UiCumulativeGiB=[Math]::Round($d.ui.alloc/1GB,2)
            Underruns=$d.UnderrunCount
            Buffers=$d.Buffers
            AudioAllocationBytes=$d.alloc1+$d.alloc2
            PlaybackPassed=$valid
            Missing=$checks.Missing -join ';'
            Failures=$checks.Failures -join ';'
            InTarget=$accepted
        }
    }
}
if($RequireTargets -and !$ok){throw 'Candidate missed a stop target or has an independent playback violation.'}
