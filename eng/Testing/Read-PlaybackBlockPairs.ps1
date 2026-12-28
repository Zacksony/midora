#requires -Version 7.2
# Data only. Keep the predeclared group and the reverse-order check separate.
[CmdletBinding()]
param(
    [string]$Archive="$PSScriptRoot/Baselines/Playback-VIe",
    [switch]$IncludeStopReview,
    [switch]$Cumulative,
    [switch]$AsData
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"

$prefix=if ($Cumulative) {'z'} else {'e'}
$groups=@(foreach($start in 0,3){
    $a=@($start..($start+2) | ForEach-Object { "$Archive/${prefix}m0$_.json.gz" })
    $b=@($start..($start+2) | ForEach-Object { "$Archive/${prefix}m3$_.json.gz" })
    & "$PSScriptRoot/Compare-PlaybackRolling.ps1" -Baseline $a -Candidate $b `
        -Counterbalance:($start -gt 0) -BlockReport "$Archive/${prefix}b.json.gz" -FailOnRegression |
        ConvertFrom-Json -AsHashtable
})
# Both triplets pass their own gates. Compare the same binaries and control
# conditions between triplets too, not just six independent green checkmarks.
foreach($v in 0,3){
    $ref=$null
    foreach($round in 0,3){
        $doc=Read-PlaybackReport "$Archive/${prefix}m$v$round.json.gz"
        $run=$doc.Runs[0]
        $system=$run.Rows[0].data
        $inputs=@($run.Rows.data | Where-Object test -ceq input |
            ForEach-Object { "$($_.rate):$($_.tracks):$($_.kind):$($_.input):$($_.Exact):$($_.Musical)" } |
            Sort-Object -CaseSensitive)
        $identity=ConvertTo-Json -InputObject @($doc.Subject,$doc.ProbeSha256,$doc.CacheProbeSha256,
            $doc.ProbeReferenceSha256,$doc.OS,$doc.Processor,$doc.LogicalCores,$system.runtime,
            $system.architecture,$system.frequency,$system.sample,$system.sfz,$system.seed,
            $system.volumeDb,$system.voices,$system.limiter,$run.Rows[2].data,$inputs) -Compress -Depth 16
        if ($ref -and $identity -cne $ref) { throw "Incompatible primary and reverse controls for arm $v." }
        $ref=$identity
    }
}
$primaryLast=Read-PlaybackReport "$Archive/${prefix}m32.json.gz"
$reverseFirst=Read-PlaybackReport "$Archive/${prefix}m33.json.gz"
if ([datetimeoffset]$primaryLast.Finished -gt [datetimeoffset]$reverseFirst.Started) {
    throw 'The reverse run did not follow the primary run.'
}
foreach ($arm in $groups) {
    if (!$arm.TargetMet -or $arm.Metrics.Count -ne 32 -or $arm.Blocks.Count -ne 4) {
        throw 'Incomplete M0/M2 check.'
    }
}
function Measure-Change($values) {
    $a=$values.Baseline.Median
    $b=$values.Candidate.Median
    [ordered]@{Before=$a;After=$b;Change=$b-$a;Ratio=$values.Ratio
        Flag=($values.Ratio -gt 1.10 -and $b-$a -gt 0.1)}
}
# Pair identical layout positions: 0 vs 3, 1 vs 4, 2 vs 5. Do not
# merge both triplets for the performance gate. This partition is only
# for diagnosing the sign and magnitude of non-target differences.
function Median-Six([double[]] $series) {
    if ($series.Count -ne 6 -or @($series | Where-Object { ![double]::IsFinite($_) }).Count) {
        throw 'Incomplete ordered observations.'
    }
    [double[]] $sorted=$series.Clone()
    [array]::Sort($sorted)
    return ($sorted[2]+$sorted[3])/2
}
function Measure-Pairs($first,$second) {
    [double[]]$a=$first.Baseline.Rounds+$second.Baseline.Rounds
    [double[]]$b=$first.Candidate.Rounds+$second.Candidate.Rounds
    [double[]]$diff=foreach ($i in 0..5) { $b[$i]-$a[$i] }
    [double[]]$same=foreach ($i in 0..2) {
        [Math]::Abs($a[$i]-$a[$i+3])
        [Math]::Abs($b[$i]-$b[$i+3])
    }
    [ordered]@{
        Delta=Median-Six $diff; SamePositionAbs=Median-Six $same
        ReferenceFirst=($diff[0,2,4] | Sort-Object)[1]
        CandidateFirst=($diff[1,3,5] | Sort-Object)[1]
        Increased=@($diff | Where-Object { $_ -gt 0 }).Count
    }
}
$measurements=foreach($key in $groups[0].Metrics.Keys){
    foreach($metric in 'TotalMS','StartMs','StopMs','AllocMiB','PackRequests','WorkerMS',
            'CompletionToReturnMs','ReadyToStopMs','WorkerReadBytes','WorkerPeakMiB'){
        $first=Measure-Change $groups[0].Metrics[$key][$metric]
        $second=Measure-Change $groups[1].Metrics[$key][$metric]
        if ($first.Flag -or $second.Flag) {
            [ordered]@{
                Case=$key; Metric=$metric; Primary=$first; Reverse=$second
                Both=$first.Flag -and $second.Flag
                Pairs=Measure-Pairs $groups[0].Metrics[$key][$metric] $groups[1].Metrics[$key][$metric]
                # Difference between medians of identical product arms in
                # the two orders. An observation, not a statistical allowance.
                BeforeSpread=[Math]::Abs($first.Before-$second.Before)
                AfterSpread=[Math]::Abs($first.After-$second.After)
            }
        }
    }
}
$checks=@($measurements)
$result=[ordered]@{
    Passes=@(foreach($item in $groups){
        [ordered]@{Target=$item.Target;WorkerRatio=$item.Metrics[$item.Target].WorkerMS.Ratio
            BlockRatio=$item.BlockRatio;Review=$item.Review}
    })
    Repeated=@($checks | Where-Object { $_.Both } | ForEach-Object { "$($_.Case)/$($_.Metric)" })
    Checks=$checks
}
if ($IncludeStopReview) {
    # The smaller diagnostic deliberately changes the Desktop probe loop, but
    # not the product, workload or cache probe. Don't pool it with full runs.
    $focus=@(foreach ($start in 0,3) {
        $a=@($start..($start+2) | ForEach-Object { "$Archive/${prefix}br0$_.json.gz" })
        $b=@($start..($start+2) | ForEach-Object { "$Archive/${prefix}br3$_.json.gz" })
        & "$PSScriptRoot/Compare-PlaybackRolling.ps1" -Baseline $a -Candidate $b `
            -Counterbalance:($start -gt 0) -BlockReview:(!$Cumulative) -FinalStopReview:$Cumulative | ConvertFrom-Json -AsHashtable
    })
    foreach ($edge in @("${prefix}m05,${prefix}br00","${prefix}br32,${prefix}br33")) {
        $earlier,$later=$edge.Split(',')
        $last=Read-PlaybackReport "$Archive/$earlier.json.gz"
        $first=Read-PlaybackReport "$Archive/$later.json.gz"
        if ([datetimeoffset]$last.Finished -gt [datetimeoffset]$first.Started) {
            throw 'The stop-review sequence does not follow the full runs.'
        }
    }
    foreach ($v in 0,3) {
        $ref=Read-PlaybackReport "$Archive/${prefix}m${v}0.json.gz"
        $probe=$null
        foreach ($round in 0,3) {
            $doc=Read-PlaybackReport "$Archive/${prefix}br$v$round.json.gz"
            if ($probe -and $probe -cne $doc.ProbeSha256) { throw 'Different stop-review probes.' }
            $probe=$doc.ProbeSha256
            foreach ($key in 'Subject','CacheProbeSha256','ProbeReferenceSha256','OS','Processor','LogicalCores') {
                if ((ConvertTo-Json -InputObject $ref[$key] -Depth 16 -Compress) -cne
                    (ConvertTo-Json -InputObject $doc[$key] -Depth 16 -Compress)) {
                    throw "Different stop-review $key."
                }
            }
            $id=$doc.Runs[0].Rows
            $prior=$ref.Runs[0].Rows
            foreach ($key in 'runtime','architecture','frequency','sample','sfz','seed','volumeDb','voices','limiter') {
                if ($id[0].data[$key] -cne $prior[0].data[$key]) { throw "Different stop-review $key." }
            }
            if (($id[2].data | ConvertTo-Json -Compress) -cne ($prior[2].data | ConvertTo-Json -Compress)) {
                throw 'Different stop-review device.'
            }
            foreach ($item in $id.data | Where-Object test -ceq input) {
                $match=@($prior.data | Where-Object { $_.test -ceq 'input' -and $_.rate -eq $item.rate -and
                    $_.tracks -eq $item.tracks -and $_.kind -ceq $item.kind })
                if ($match.Count -ne 1 -or $match[0].input -cne $item.input -or
                    $match[0].Exact -cne $item.Exact -or $match[0].Musical -cne $item.Musical) {
                    throw 'Different stop-review fixture.'
                }
            }
        }
    }
    $result.StopReview=$focus
}
if ($AsData) { $result } else { ConvertTo-Json -InputObject $result -Depth 10 }
