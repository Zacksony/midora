#requires -Version 7.2
# Offline review only. Eight pairs: balanced halves, independent processes,
# identical layout order inside a pair. Never resample or trim slow runs.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('rolling','query','firstslice')][string]$Suite,
    [Parameter(Mandatory)][ValidateCount(8,8)][string[]]$Baseline,
    [Parameter(Mandatory)][ValidateCount(8,8)][string[]]$Candidate,
    [switch]$RequireSameAccounting,
    [switch]$FailOnRegression
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"

function Require([bool]$ok,[string]$why) {
    if (!$ok) { throw "Invalid query comparison: $why" }
}
function Pin([string]$key,$value) {
    $s=ConvertTo-Json -InputObject $value -Depth 20 -Compress
    if ($pin.ContainsKey($key)) { Require ($s -ceq $pin[$key]) "changed $key" }
    else { $pin[$key]=$s }
}
function Mid([double[]]$values) {
    $v=$values.Clone()
    [array]::Sort($v)
    ($v[($v.Length / 2)-1]+$v[$v.Length / 2])/2
}
function Add([string]$key,[double]$value) {
    Require ([double]::IsFinite($value) -and $value -ge 0) "bad measurement $key"
    if (!$series.Contains($key)) { $series[$key]=@{a=@();b=@()} }
    Require ($series[$key][$arm].Count -eq $i) "missing or repeated $key"
    $series[$key][$arm]+=$value
}

$pin=@{}
$series=[ordered]@{}
$last=[datetimeoffset]::MinValue
for ($i=0; $i -lt 8; $i++){
    $order=if ($i % 4 -in 0,3) {'a','b'} else {'b','a'}
    foreach($arm in $order){
        $path=if($arm -eq 'a'){$Baseline[$i]}else{$Candidate[$i]}
        $doc=Read-PlaybackReport $path
        Require ($doc.Suite -ceq $Suite -and $doc.First -eq $i -and $doc.Repeat -eq 1 -and
            !$doc.Subject.Contains('Experiment') -and $doc.Ahead -eq 100 -and $doc.Request -eq 50 -and
            !$doc.Audio -and !$doc.Window) "suite or round $arm/$i"
        Require ($last -le [datetimeoffset]$doc.Started -and
            [datetimeoffset]$doc.Started -lt [datetimeoffset]$doc.Finished) "overlap or wrong order $arm/$i"
        $last=[datetimeoffset]$doc.Finished
        Require ($doc.Contains('ProbeReferenceSha256') -and $doc.ProbeReferenceSha256 -cmatch '^[A-F0-9]{64}$') "missing reference $arm/$i"
        Pin 'SDK' $doc.Subject.Sdk
        Pin 'Tier' $doc['QueryTier']
        Pin "subject/$arm" $doc.Subject
        foreach($key in 'OS','LogicalCores','Processor','ProbeSha256','CacheProbeSha256','ProbeReferenceSha256'){
            Pin $key $doc[$key]
        }
        $health=(& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Candidate $path -SummaryOnly) | ConvertFrom-Json
        Require ($health.Passed -and !$health.Failures.Count -and !$health.Missing.Count) "invalid results $arm/$i"
        $run=$doc.Runs[0]
        Require (!$run.ResidualFiles -and !$run.ResidualBytes) "leftover work $arm/$i"
        $header=$run.Rows[0].data
        Pin headerKeys @($header.Keys | Sort-Object)
        foreach ($key in $header.Keys) {
            if ($key -cne 'repeat') { Pin "header/$key" $header[$key] }
        }
        $rows=$run.Rows.data
        if($Suite -in 'rolling','query'){
            $samples=@($rows | Where-Object test -ceq 'query')
            $modes=if ($Suite -eq 'rolling') { 'direct','adaptive','fixed','seven' } else { 'direct' }
            Require ($samples.Count -eq (48 * @($modes).Count)) 'query matrix'
            foreach($d in $samples){
                $key="query/$($d.rate)/$($d.tracks)/$($d.kind)/$($d.step)/$($d.mode)"
                Pin $key @($d.c,$d.q,$d.Exact,$d.Musical)
                if ($RequireSameAccounting) {
                    Pin "counts/$key" @($d.packRequests,$d.packMisses,$d.rolling)
                }
                # Converting a null byte count to MiB would silently yield zero.
                Require (($d.alloc -is [long] -or $d.alloc -is [int]) -and $d.alloc -ge 0) "bad allocation $key"
                $cpu=$d.io.cpu
                Require (($cpu -is [long] -or $cpu -is [int] -or $cpu -is [double]) -and
                    [double]::IsFinite($cpu) -and $cpu -ge 0) "bad cpu $key"
                Add "$key/totalMs" $d.total
                Add "$key/allocMiB" ($d.alloc/1MB)
            }
            foreach ($mode in $modes){
                $part=@($samples | Where-Object mode -ceq $mode)
                Add "sum/$mode/totalMs" ($part.total | Measure-Object -Sum).Sum
                Add "sum/$mode/allocMiB" (($part.alloc | Measure-Object -Sum).Sum / 1MB)
                Add "sum/$mode/cpuMs" ($part.io.cpu | Measure-Object -Sum).Sum
            }
        } else {
            $samples=@($rows | Where-Object test -ceq 'firstslice')
            Require ($samples.Count -eq 8) 'first slice matrix'
            foreach($d in $samples){
                $key="firstslice/$($d.tracks)/$($d.rate)/$($d.warm)"
                Pin $key @($d.records,$d.Exact,$d.Musical)
                if ($RequireSameAccounting) {
                    Pin "counts/$key" @($d.requests,$d.misses,$d.stats)
                }
                Add "$key/ms" $d.durations[0]
                Add "$key/rest/ms" ($d.durations[1..7] | Measure-Object -Sum).Sum
                Add "$key/totalMs" ($d.durations | Measure-Object -Sum).Sum
            }
        }
    }
}

$stats=[ordered]@{}
$review=@()
foreach($key in $series.Keys){
    $s=$series[$key]
    Require ($s.a.Count -eq 8 -and $s.b.Count -eq 8) "incomplete $key"
    $a=Mid $s.a
    $b=Mid $s.b
    $aa=(Mid $s.a[4..7])-(Mid $s.a[0..3])
    $bb=(Mid $s.b[4..7])-(Mid $s.b[0..3])
    $delta=@(foreach ($j in 0..7) { $s.b[$j]-$s.a[$j] })
    $stats[$key]=[ordered]@{
        Baseline=$a; Candidate=$b; Delta=$b-$a; MedianOfDifferences=Mid $delta
        BaselineHalfDelta=$aa; CandidateHalfDelta=$bb
        BaselineRuns=$s.a; CandidateRuns=$s.b
    }
    if ($a -gt 0 -and $b -gt $a*1.10 -and $b-$a -gt 0.1) { $review+=$key }
}
[ordered]@{
    Suite=$Suite; Pairs=8; Probe=$doc.ProbeSha256; EqualAccounting=$RequireSameAccounting.IsPresent
    Investigate=$review; Metrics=$stats
} | ConvertTo-Json -Depth 8
if ($FailOnRegression -and $review.Count) { throw 'Review interleaved query timings.' }
