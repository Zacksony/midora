#requires -Version 7.2
# Corrupt one fact at a time in a private copy; no product or device is invoked.
[CmdletBinding()]
param(
    [string]$Archive="$PSScriptRoot/Baselines/Playback-VId",
    [string]$FirstSlice,
    [string]$PairArchive
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
$parent=[IO.Directory]::CreateDirectory("$PSScriptRoot/../../.tmp")
if ($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe test directory' }
$base=@(0..2 | ForEach-Object { "$Archive/dm0$_.json.gz" })
$after=@(0..2 | ForEach-Object { "$Archive/dm3$_.json.gz" })
$supply="$Archive/sx30.json.gz"
$compare="$PSScriptRoot/Compare-PlaybackRolling.ps1"
$read="$PSScriptRoot/Read-PlaybackSupply.ps1"
$summary=(& $compare -Baseline $base -Candidate $after -FailOnRegression) | ConvertFrom-Json -AsHashtable
if (!$summary.TargetMet -or $summary.Metrics.Count -ne 32) { throw 'Incomplete control' }
if (@(& $read -Report $supply).Count -ne 64) { throw 'Incomplete supply control' }
$queryFile="$Archive/dr3.json.gz"
$queryCheck="$PSScriptRoot/Compare-PlaybackBaseline.ps1"
$healthy=(& $queryCheck -Candidate $queryFile -SummaryOnly) | ConvertFrom-Json
if (!$healthy.Passed -or $healthy.Suite -cne 'rolling') { throw 'Incomplete rolling control' }
$monitorFile="$Archive/jm3.json.gz"
$monitor=(& $queryCheck -Candidate $monitorFile) | ConvertFrom-Json -AsHashtable
if (!$monitor.Passed -or $monitor.Suite -cne 'monitor' -or !$monitor.Metrics.Contains('batch/8/jit')) { throw 'Incomplete monitor control' }
if ($FirstSlice) {
    $first=(& $queryCheck -Candidate $FirstSlice -SummaryOnly) | ConvertFrom-Json
    if (!$first.Passed -or $first.Suite -cne 'firstslice') { throw 'Incomplete first slice control' }
}
$work=(New-Item -ItemType Directory -Path "$($parent.FullName)/VI-rolling-$([guid]::NewGuid().ToString('N'))").FullName
$file="$work/invalid.json"
$denials=[System.Collections.Generic.List[string]]::new()
function Reject([string]$name,[string]$reason,[scriptblock]$change,[switch]$Trace,[switch]$Query,[switch]$Monitor,[switch]$FirstWindow) {
    if ($FirstWindow) {
        $r=Read-PlaybackReport $FirstSlice
        $sample=($r.Runs[0].Rows.data | Where-Object { $_.test -ceq 'firstslice' -and $_.rate -eq 16000 -and !$_.warm } | Select-Object -First 1)
    } elseif ($Monitor) {
        $r=Read-PlaybackReport $monitorFile
        $sample=($r.Runs[0].Rows.data | Where-Object test -ceq batch | Select-Object -Last 1)
    } elseif ($Query) {
        $r=Read-PlaybackReport $queryFile
        $sample=($r.Runs[0].Rows.data | Where-Object test -ceq query | Select-Object -First 1)
    } elseif ($Trace) {
        $r=Read-PlaybackReport $supply
        $cold=($r.Runs[0].Rows.data | Where-Object test -eq startup | Select-Object -First 1)
    } else {
        $r=Read-PlaybackReport $after[0]
        $audio=@($r.Runs[0].Rows.data | Where-Object test -ceq 'play')
        $cold=$audio[0]; $hot=$audio[1]
    }
    & $change
    $r | ConvertTo-Json -Depth 32 -Compress | Set-Content -LiteralPath $file -Encoding utf8NoBOM
    try {
        if ($FirstWindow -or $Query -or $Monitor) { $null=& $queryCheck -Candidate $file -SummaryOnly }
        elseif ($Trace) { $null=& $read -Report $file }
        else { $null=& $compare -Baseline $base -Candidate @($file,$after[1],$after[2]) }
    } catch {
        if (!$_.Exception.Message.Contains($reason)) { throw }
        $denials.Add($name)
        return
    }
    throw "Accepted invalid $name"
}
function RejectPair([string]$reason,[scriptblock]$mutate,[switch]$Rolling) {
    $prefix=if ($Rolling) { 'e' } else { 'h' }
    $suite=if ($Rolling) { 'rolling' } else { 'firstslice' }
    $left=@(0..7 | ForEach-Object { "$PairArchive/$prefix$($_)a.json.gz" })
    $right=@(0..7 | ForEach-Object { "$PairArchive/$prefix$($_)b.json.gz" })
    $r=Read-PlaybackReport $right[0]
    $control=Read-PlaybackReport $left[0]
    & $mutate
    $r | ConvertTo-Json -Depth 32 -Compress | Set-Content -LiteralPath $file -Encoding utf8NoBOM
    $right[0]=$file
    try {
        $null=& "$PSScriptRoot/Compare-PlaybackQueryPairs.ps1" -Suite $suite -Baseline $left -Candidate $right -RequireSameAccounting
    } catch {
        if (!$_.Exception.Message.Contains("Invalid query comparison: $reason")) { throw }
        $denials.Add($reason)
        return
    }
    throw "Accepted invalid pair: $reason"
}
try {
    Reject 'wrong step' 'query matrix' { $sample.step=256 } -Query
    Reject 'wrong rate' 'query matrix' { $sample.rate=400 } -Query
    Reject 'wrong order' 'query matrix' { $sample.mode='seven' } -Query
    Reject 'inflated sort' 'query scratch' { $sample.sortScratch.capacity=262144 } -Query
    Reject 'negative merge pool' 'query scratch' { $sample.mergeScratch.retained=-1 } -Query
    Reject 'no sort leases' 'query scratch' { $sample.sortScratch.leases=0 } -Query
    Reject 'missing pool counters' 'query scratch' { $sample.sortScratch=$null } -Query
    Reject 'invalid stop split' 'stop sample' { $cold.lateSplit='no' }
    Reject 'missing observer' 'completion clock complete' { $cold.complete=$null }
    Reject 'unobserved poll' 'completion clock poll' { $hot.poll=$null }
    Reject 'missing observed lag' 'ledger missing' { $cold.maxLag=$null }
    Reject 'completion after stop' 'completion origin' { $hot.complete=$hot.wall+100 }
    Reject 'fractional page count' 'source access' { $cold.packHits+=0.5 }
    Reject 'extra page access' 'unaccounted reads' { $cold.packHits++ }
    Reject 'cursor accounting' 'unaccounted endpoint calls' { $cold.rolling.ReusedSlices++ }
    Reject 'negative lookups' 'rolling EndpointLookups' { $cold.rolling.EndpointLookups=-1 }
    Reject 'missing counter' 'rolling DemandPages' { $cold.rolling.Remove('DemandPages') }
    Reject 'position cap' 'rolling access' { $cold.rolling.PeakPositions=8193 }
    Reject 'wrong unsuppressed query count' 'rolling access' { $cold.rolling.QueryWindows++ }
    Reject 'suppressed input' 'rolling ReusedSlices' { $hot.rolling.ReusedSlices=1 }
    Reject 'helper count' 'cold batch budget' { $cold.rolling.ColdLanes=5 }
    Reject 'cold working set' 'cold batch budget' { $cold.rolling.ColdBytes=32MB+1 }
    Reject 'cold in hot' 'first slice ColdPages' { $hot.rolling.ColdPages=1 }
    Reject 'parallel on second slice' 'parallel page totals' {
        $second=($cold.marks | Where-Object { $_[3] -eq 88 })[1]
        $second[4]=4
        $second[6]=10
    } -Trace
    Reject 'parallel misses' 'parallel page totals' { ($cold.marks | Where-Object { $_[3] -eq 88 })[0][5]=1025 } -Trace
    Reject 'malformed producer' 'unexpected supply trace' { ($cold.marks | Where-Object { $_[3] -eq 84 })[0][2]=$cold.workerPid } -Trace
    Reject 'wrong rolling prefix' 'wrong window' { ($cold.marks | Where-Object { $_[3] -eq 87 })[0][5]++ } -Trace
    Reject 'unpaired markers' 'supply stage' { ($cold.marks | Where-Object { $_[3] -eq 84 })[0][3]=86 } -Trace
    Reject 'negative page time' 'page totals' { ($cold.marks | Where-Object { $_[3] -eq 86 })[0][4]=-1 } -Trace
    Reject 'undeclared monitor tier' 'monitor timing scope' { $r.MonitorTier='both' } -Monitor
    Reject 'missing current thread time' 'monitor timing field jit' { $sample.Remove('jit') } -Monitor
    Reject 'negative GC' 'batch/8/gc' { $sample.gc=-1 } -Monitor
    Reject 'fractional allocation' 'monitor counts' { $sample.alloc=30.1 } -Monitor
    if ($FirstSlice) {
        Reject 'duration count' 'first slice length' { $sample.durations=@(1,2,3,4,5,6,7) } -FirstWindow
        Reject 'negative first clock' 'first slice clock' { $sample.durations[0]=-1 } -FirstWindow
        Reject 'broken last clock' 'first slice clock' { $sample.durations[7]=0 } -FirstWindow
        Reject 'wrong note count' 'first slice fixture' { $sample.records++ } -FirstWindow
        Reject 'processor override' 'first slice processor count' { $sample.cores++ } -FirstWindow
        Reject 'cold marked warm' 'first slice fixture' { $sample.warm=$true } -FirstWindow
        Reject 'fractional lane count' 'first slice counter' { $sample.stats.ColdLanes=0.5 } -FirstWindow
        Reject 'extra misses' 'first slice reads' { $sample.misses++ } -FirstWindow
        Reject 'extra requests' 'first slice reads' { $sample.requests++ } -FirstWindow
        Reject 'lost demand window' 'first slice reads' { $sample.stats.DemandPages-- } -FirstWindow
        Reject 'cold pages not accounted' 'first slice scheduling' { $sample.stats.ColdPages++ } -FirstWindow
    }
    if ($PairArchive) {
        RejectPair 'suite or round b/0' { $r.First=1 }
        RejectPair 'overlap or wrong order b/0' { $r.Started=$control.Started }
        # A valid but wrong build in round 1: b runs first, so this
        # must fail identity before a repeated time interval is reached.
        RejectPair 'changed subject/b' { $right[1]=$left[1] }
        RejectPair 'missing reference b/0' { $r.Remove('ProbeReferenceSha256') }
        RejectPair 'changed ProbeSha256' { $r.ProbeSha256='F'*64 }
        RejectPair 'changed LogicalCores' { $r.LogicalCores++ }
        RejectPair 'changed Tier' { $r.QueryTier='off' } -Rolling
        RejectPair 'changed counts/firstslice/' {
            $high=$r.Runs[0].Rows.data | Where-Object { $_.test -ceq 'firstslice' -and $_.rate -eq 16000 -and !$_.warm } | Select-Object -First 1
            $high.stats.ColdBytes++
        }
        RejectPair 'bad allocation query/' {
            $firstQuery=$r.Runs[0].Rows.data | Where-Object test -ceq query | Select-Object -First 1
            $firstQuery.alloc=$null
        } -Rolling
        RejectPair 'bad cpu query/' {
            $firstQuery=$r.Runs[0].Rows.data | Where-Object test -ceq query | Select-Object -First 1
            $firstQuery.io.cpu=-1
        } -Rolling
    }
    Write-Host "Validated M0, M1 startup supply and monitoring diagnostics, rejected $($denials.Count) invalid witnesses."
} finally {
    if ([IO.File]::Exists($file)) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($work)
}
