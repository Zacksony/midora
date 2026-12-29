#requires -Version 7.2
# Two runs, observed simultaneously on the same machine. Offline only.
[CmdletBinding(DefaultParameterSetName='Cancel')]
param(
    [Parameter(Mandatory)][string] $Main,
    [Parameter(Mandatory,ParameterSetName='Cancel')][string] $Cancel,
    [Parameter(Mandatory,ParameterSetName='Handoff')][string] $Handoff,
    [ValidateSet('D1','DX2')][string] $Device = 'D1'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/PlaybackReport.ps1"

function Require([bool]$ok, [string]$message) {
    if (!$ok) { throw "Concurrent startup: $message" }
}

function Trial($path, $scenario) {
    $null = & "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $path -AsData
    $report = Read-PlaybackReport $path
    Require ($report.Case -ceq $scenario -and $report.StartupDevice -ceq $Device -and
        !$report.Minimal -and $report.Runs.Count -eq 1) "expected one $Device $scenario run"
    $data = $report.Runs[0].Rows.data
    $opened = @($data | Where-Object test -eq adopted)
    Require ($opened.Count -eq 1) 'unexpected project count'
    @{
        header = $data[0]
        artifacts = $data[1]
        endpoint = @($data | Where-Object test -eq device)[0].token
        project = $opened[0]
        play = @($data | Where-Object test -eq startup)
        stop = @($data | Where-Object test -eq interruption)
        pitch = @($data | Where-Object test -eq pitch)
        audition = @($data | Where-Object test -eq audition)
    }
}

function Get-MarkTime($events, $code) {
    $hits = @()
    foreach ($entry in $events) {
        if ($entry[3] -eq $code) { $hits += $entry[1] }
    }
    Require ($hits.Count -eq 1) "expected one mark $code"
    $hits[0]
}

$a = Trial $Main 'main'
if ($Handoff) {
    Require ($Device -ceq 'DX2') 'handoff requires DX2'
    $b = Trial $Handoff 'handoff'
} else {
    $b = Trial $Cancel 'cancel'
}
foreach ($field in 'worker','desktop','probe','cacheProbe') {
    Require ($a.artifacts[$field] -ceq $b.artifacts[$field]) "different $field"
}
foreach ($field in 'frequency','protocol','runtime','os','architecture','sample','sfz','Ahead','Request') {
    Require ($a.header[$field] -ceq $b.header[$field]) "different $field"
}
$ids = @($a.project.pid, $a.project.worker, $b.project.pid, $b.project.worker)
Require (@($ids | Sort-Object -Unique).Count -eq 4 -and !($ids | Where-Object { $_ -le 0 })) 'processes not distinct'
Require ($a.endpoint -ceq $b.endpoint -and
    $a.play[0].hz -eq $b.play[0].hz -and $a.play[0].buffer -eq $b.play[0].buffer) 'different device'
if ($Device -ceq 'DX2') {
    Require ($a.play.Count -eq 4 -and !$a.stop.Count) 'missing main command'
    $null = Get-MarkTime $a.play[0].marks 46
    foreach ($play in $a.play[1..3]) { $null = Get-MarkTime $play.marks 57 }
}
if ($Handoff) {
    # The 4 s audition fixture differs from the 18 s main. Require B's
    # formal preview -> main -> pitch -> fresh main inside ONE span of A.
    Require ($a.project.spec.Seconds -eq 18 -and $b.project.spec.Seconds -eq 4 -and
        $a.project.spec.Density -eq $b.project.spec.Density -and $a.project.spec.Tracks -eq $b.project.spec.Tracks -and
        $b.play.Count -eq 4 -and !$b.stop.Count -and $b.pitch.Count -eq 1 -and
        $b.audition.Count -eq 10) 'wrong handoff fixtures'
    $preview = Get-MarkTime $b.audition[-1].marks 57
    $back = Get-MarkTime $b.play[2].marks 57
    $release = Get-MarkTime $b.pitch[0].marks 150
    $pitchStart = Get-MarkTime $b.pitch[0].marks 60
    $pitchEnd = Get-MarkTime $b.play[3].marks 64
    $reopen = Get-MarkTime $b.play[3].marks 46
    $endB = Get-MarkTime $b.play[3].marks 53
    Require ($preview -lt $back -and $back -lt $release -and $release -lt $pitchStart -and
        $pitchStart -lt $pitchEnd -and $pitchEnd -lt $reopen -and $reopen -lt $endB) 'bad B handoff'
    foreach ($span in $a.play[0..1]) {
        $first = Get-MarkTime $span.marks 40
        $end = Get-MarkTime $span.marks 53
        if ($first -ge $preview -or $end -le $endB) { continue }
        $terminal = @($span.marks | Where-Object { $_[3] -eq 53 })[0]
        Require (!$span.stop -and $terminal[4] -eq $span.total -and $terminal[5] -eq $span.total -and
            $terminal[6] -eq 5) 'main interrupted by handoff'
        $scale = $a.header.frequency / 1000.0
        [pscustomobject]@{
            Main=$span.name; FramesA=$span.total
            StartBMs=[Math]::Round(($preview-$first)/$scale,3)
            PitchBMs=[Math]::Round(($pitchStart-$first)/$scale,3)
            EndBMs=[Math]::Round(($endB-$first)/$scale,3)
            EndAMs=[Math]::Round(($end-$first)/$scale,3)
        }
        return
    }
    throw 'Concurrent startup: no uninterrupted main covered the B handoff.'
}
Require ($a.project.input -ceq $b.project.input) 'different input'

# Only count an uninterrupted natural span. Do not infer overlap from
# process lifetimes or treat a subsequent replay as part of the same span.
Require ($a.play.Count -eq 4 -and !$a.stop.Count -and $b.play.Count -eq 1 -and $b.stop.Count -eq 1) 'missing command'
$pending = $b.stop[0]
$retry = $b.play[0]
$start = Get-MarkTime $pending.cancellation 2
$ready = Get-MarkTime $pending.cancellation 55
$finish = Get-MarkTime $retry.marks 53
$submitted = Get-MarkTime $retry.marks 40
Require ($pending.editable -and $pending.name -ceq 'cancel' -and $retry.name -ceq 'after-stop' -and
    $start -lt $ready -and $ready -le $pending.trigger -and $pending.trigger -lt $retry.posted -and
    $retry.posted -lt $submitted -and $submitted -lt $finish -and $finish -le $retry.end) 'bad Cancel/retry sequence'
foreach ($row in $pending.cancellation) {
    Require ($row[3] -notin 34,37,40 -and $row[1] -lt $retry.posted) 'late or delivered canceled task'
}
foreach ($span in $a.play) {
    if ($span.name -notin 'cold','hot' -or $span.stop) { continue }
    $first = Get-MarkTime $span.marks 40
    $end = Get-MarkTime $span.marks 53
    if ($first -ge $start -or $end -le $retry.end) { continue }
    foreach ($entry in $span.marks) {
        if ($entry[3] -eq 53) { $terminal = $entry; break }
    }
    Require ($terminal[4] -eq $span.total -and $terminal[5] -eq $span.total -and
        $terminal[6] -eq 5) 'main was interrupted'
    $scale = $a.header.frequency / 1000.0
    [pscustomobject]@{
        Main = $span.name
        # Offsets from A's first submitted block, not from UI process creation.
        StartBMs = [Math]::Round(($start-$first)/$scale,3)
        StopBMs = [Math]::Round(($pending.trigger-$first)/$scale,3)
        RetryBMs = [Math]::Round(($submitted-$first)/$scale,3)
        SharedMs = [Math]::Round(($finish-$submitted)/$scale,3)
        EndAMs = [Math]::Round(($end-$first)/$scale,3)
        FramesA = $span.total
    }
    return
}
throw 'Concurrent startup: no uninterrupted playback covered the entire cancellation and successful retry.'
