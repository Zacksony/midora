#requires -Version 7.2
# Offline companion to Read-PlaybackStopPairs. No execution of commands from reports.
[CmdletBinding()]
param(
    [string]$Directory = "$PSScriptRoot/Baselines/Playback-VIa2",
    [ValidatePattern('^diag-[a-z0-9-]{1,35}$')][string[]]$Pair
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"

function Rate($snapshot,[string]$field) {
    if ($null -eq $snapshot) { return $null }
    $v=$snapshot[$field]
    if($null -eq $v -or $v -is [bool] -or $v -is [string] -or ![double]::IsFinite($v) -or $v -lt 0 -or $snapshot.ms -le 0){
        throw "Bad $field sample"
    }
    return 1000.0*$snapshot.$field/$snapshot.ms
}

function Read-Sample($d,[string]$pairName) {
    $isUi=$d.test -ceq 'ui'
    $q=$null
    $f=$null
    $t=$null
    if ($isUi) {
        $main=$d.ui
        $worker=$d.worker
        $q=$main.queries.count
        $f=$main.queries.full
        $t=$main.queries.records
    } else {
        $main=$d.uiLive
        $worker=$d.wLive
        $q=$d.ProducerAtStop.QueriedWindowCount
        $f=$d.ProducerAtStop.FullySuppressedWindowCount
        $t=$d.ProducerAtStop.EmittedRecordCount
    }
    if ($null -eq $q -or $null -eq $f -or $null -eq $t -or $f -lt 0 -or $q -lt $f -or $t -lt 0 -or ($q -eq $f -and $t -ne 0)) {
        throw "Invalid query counters for $($d.name)"
    }
    # Buffer diagnostics can lack the live observation. Never synthesize an
    # interval from total wall time or divide its bytes by a live-only count.
    $row=[ordered]@{
        Case=$d.name; Region=if($isUi){'Window'}else{'Live'}
        Queries=$q; Suppressed=$f; Records=$t
        MainCpuMsSec=Rate $main 'cpu'; WorkerCpuMsSec=Rate $worker 'cpu'
        MainCyclesSec=Rate $main 'cycles'; WorkerCyclesSec=Rate $worker 'cycles'
        AllocMiB=if($null -ne $main){$main.alloc / 1MB}
        MiBPerQuery=if($isUi -and $q -gt $f){$main.alloc / 1MB / ($q-$f)}
        Gen2=if($null -ne $main){$main.g2}
        PauseMs=if($null -ne $main){$main.pause}
        JitMs=if($null -ne $main){$main.jit}
        Underrun=if($isUi){$d.MaxUnder}else{$d.Under}
        DuringMaxMs=if($isUi){$d.during.input.max}
        EndMaxMs=if($isUi){$d.end.input.max}
    }
    $wakes=$pairName -match '^diag-(wake|input)-'
    $trace=$pairName -match '^diag-input-'
    if ($d.Contains('wakeProbe') -ne $wakes -or $d.Contains('waitTrace') -ne $trace) {
        throw "Wrong diagnostic observations: $pairName"
    }
    if($d.Contains('wakeProbe')){
        $w=$d.wakeProbe
        if ($w.observations -ge 50000 -or $w.observations -le 1 -or $w.intervals.count -ne $w.observations-1 -or
            $w.fast -lt 0 -or $w.slow -lt 0 -or $w.fast+$w.slow -gt $w.intervals.count -or $w.last -le $w.first){
            throw "Truncated or invalid observer sample: $($d.name)"
        }
        $row.Wakes=$w.observations
        $row.WaitP50=$w.intervals.p50
        $row.Below8=$w.fast
        $row.Above12=$w.slow
    }
    if($d.Contains('waitTrace')){
        $v=$d.waitTrace
        if($v.overflow -or $v.sent -lt $v.arrivals -or $v.sent -gt $v.arrivals+1 -or $v.over30 -lt 0 -or $v.observed -ne $d.during.input.count -or
            $v.over30 -gt $v.over20 -or $v.over20 -gt $v.over8 -or $v.over8 -gt $v.observed -or
            $v.results.Count -ne [math]::Min(6,[int]$v.observed) -or !$v.results.Count -or [math]::Abs($v.results[0].waited-$d.during.input.max) -gt 0.001){
            throw "Unmatched or truncated input trace: $($d.name)"
        }
        $row.Nested=$v.nests
        $row.Over20=$v.over20
        $row.Over30=$v.over30
        $row.BusyAtMax=$v.results[0].busy
        $row.PauseAtMax=$v.results[0].pause
        $row.PostAtMax=$v.results[0].postedCost
    }
    return $row
}

$index=Read-PlaybackReport "$Directory/index.json"
if(!$Pair){$Pair=@($index.Reports.Keys | Where-Object {$_ -clike 'diag-*'} | Sort-Object)}
if(!$Pair.Count){throw 'No diagnostic pairs.'}
foreach($name in $Pair){
    if($name -cnotmatch '^diag-[a-z0-9-]{1,35}$'){throw 'Invalid diagnostic pair.'}
    $a="control-$name"
    foreach($label in $a,$name){
        if(!$index.Reports.Contains($label) -or
           (Get-FileHash -LiteralPath "$Directory/$label.json.gz").Hash -cne $index.Reports[$label].Sha256){
            throw "Missing or changed report: $label"
        }
    }
    # Require same probe, device, configuration and layout first. Preserve known
    # failures such as the 20 ms warm-start underrun; never treat them as a pass.
    $summary=(& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Baseline "$Directory/$a.json.gz" -Candidate "$Directory/$name.json.gz" -SummaryOnly) | ConvertFrom-Json
    foreach($label in $a,$name){
        $r=Read-PlaybackReport "$Directory/$label.json.gz"
        $arm=if($label -ceq $a){'Before'}else{'After'}
        foreach($run in $r.Runs){
            $seen=0
            foreach($e in $run.Rows){
                if ($e.data.test -cnotin 'ui','play'){ continue }
                $row=Read-Sample $e.data $name
                $row.Pair=$name
                $row.Arm=$arm
                $row.Round=$run.Index
                $row.ReportPassed=$r.Passed
                $row.Missing=if($arm -ceq 'Before'){$summary.Baseline.Missing.Count}else{$summary.Missing.Count}
                [pscustomobject]$row
                $seen++
            }
            if(!$seen){throw "No diagnostic rows: $label/$($run.Index)"}
        }
    }
}
