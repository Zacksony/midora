#requires -Version 7.2
# Replay M0 from six isolated, interleaved runs. No Worker, output device or window.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateCount(3,3)][string[]]$Baseline,
    [Parameter(Mandatory)][ValidateCount(3,3)][string[]]$Candidate,
    [switch]$Counterbalance,
    [switch]$FailOnRegression
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"

function Require([bool]$ok,[string]$detail) {
    if (!$ok) { throw "Invalid M0 comparison: $detail" }
}

function Measure-Triplet([double[]]$values) {
    Require ($values.Count -eq 3) 'incomplete triplet'
    [double[]]$sorted=$values.Clone()
    [array]::Sort($sorted)
    [ordered]@{Median=$sorted[1];Max=$sorted[-1];Rounds=$values}
}

# Besides the ordinary playback ledger, pin the order and product of every
# process. Do not let an older schema (without Pack counters) count as zero.
$common=@{}
$subjects=@{}
$groups=@{}
$schedule=@()
$sequence=@('16-active','32-active','50-active','100-active','200-active','400-active','400-empty','400-segments')
function Pin($map,[string]$key,$value) {
    $asText=ConvertTo-Json -InputObject $value -Depth 16 -Compress
    if ($map.ContainsKey($key)) { Require ($map[$key] -ceq $asText) "different $key" }
    else { $map[$key]=$asText }
}

foreach ($i in 0..2) {
    $index=if ($Counterbalance) {3+$i} else {$i}
    $indices=switch($i){0 {0..7} 1 {7..0} 2 {3,7,1,5,2,6,0,4}}
    $keys=@(foreach ($rate in 1600,16000) {
        foreach ($layout in $sequence[$indices]) {
            foreach ($arm in 'C','H') {"$rate-$layout-full-$arm"}
        }
    })
    $comparison=(& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Baseline $Baseline[$i] -Candidate $Candidate[$i] -SummaryOnly) | ConvertFrom-Json
    foreach ($version in 'Baseline','Candidate') {
        $ref=if ($version -eq 'Baseline') {$Baseline[$i]} else {$Candidate[$i]}
        $side=if ($version -eq 'Baseline') {$comparison.Baseline} else {$comparison}
        $doc=Read-PlaybackReport $ref
        Require ($doc.Suite -ceq 'matrix' -and !$doc.Contains('MatrixReview') -and
            $doc.First -eq $index -and $doc.Repeat -eq 1 -and $side.Passed -and
            $side.Experiment -ceq 'production' -and $doc.Ahead -eq 100 -and $doc.Request -eq 50) "$version/$i ledger"
        $schedule += [pscustomobject]@{Arm=$version;Round=$index;Start=[datetimeoffset]$doc.Started;End=[datetimeoffset]$doc.Finished}
        Pin $subjects $version $doc.Subject
        foreach ($k in 'Processor','OS','LogicalCores','ProbeSha256','CacheProbeSha256','ProbeReferenceSha256') {
            Pin $common $k $doc[$k]
        }
        $run=$doc.Runs[0]
        $samples=@($run.Rows.data | Where-Object test -ceq 'play')
        Require ($samples.Count -eq $keys.Count -and !$run.ResidualFiles -and !$run.ResidualBytes) 'size or cleanup'

        foreach ($row in $run.Rows.data) {
            if ($row.test -ceq 'input') {
                Pin $common "$($row.rate)-$($row.tracks)-$($row.kind)" @($row.input,$row.Exact,$row.Musical)
            }
        }
        for ($n=0; $n -lt $keys.Count; $n++) {
            $k=$keys[$n]
            $d=$samples[$n]
            $isNew=$version -ceq 'Candidate'
            Require ($d.name -ceq "$index-$k" -and $d.eventProtocol -eq 5 -and $d.seconds -eq 18 -and
                $d.total -eq 864000 -and $d.Bound -eq 16 -and !$d.Span -and !$d.Under -and
                $d.packCount -gt 0 -and $isNew -eq ($null -ne $d.rolling)) "$i/$version/$k"
            Pin $common "execution/$k" @($d.hz,$d.buf,$d.mode,$d.ProducerAtStop.EmittedRecordCount,$d.packCount)
            $windows=$d.ProducerAtStop.QueriedWindowCount
            $suppressed=$d.ProducerAtStop.FullySuppressedWindowCount
            Require ($windows -gt 0 -and $suppressed -eq $(if ($d.hot){$windows}else{0})) "suppression $k"
            $pages=$d.packMisses+$d.packHits
            if ($isNew) {
                $c=$d.rolling
                foreach ($key in 'ColdPages','ColdBytes','ColdLanes') {
                    $value=$c[$key]
                    Require (($value -is [int] -or $value -is [long]) -and $value -ge 0 -and
                        (!$d.hot -or $value -eq 0)) "first slice $key $k"
                }
                Require (($c.ColdPages -eq 0 -and $c.ColdBytes -eq 0 -and $c.ColdLanes -eq 0) -or
                    ($c.ColdPages -ge 4 -and $c.ColdPages -le 1024 -and
                     $c.ColdPages -le $c.DecodedPageRequests -and $c.ColdLanes -in 2..4 -and
                     $c.ColdBytes -ge 2MB -and $c.ColdBytes -le 32MB)) "cold batch budget $k"
                # Only 16 sounding tracks at 16k/s have 18,000 notes per
                # Track > 16,384 per endpoint page. Hitting the split inside
                # (not on) a window uses the exact two-page merge.
                $split=$k -cmatch '^16000-(16-active|400-empty|400-segments)-full-C$'
                $tails=if ($d.hot) {0} else {16}
                $positions=if ($d.hot) {0} elseif ($k -cmatch '^\d+-(\d+)-active-') {2*[int]$Matches[1]} else {32}
                $total=$c.EndpointLookups+$c.ReusedSlices
                # One start and one release query per active Track. Even an empty
                # tick window must advance the prefix, without reading a page.
                Require ($c.PeakPositions -eq $positions -and
                    $total -ge $positions*($c.QueryWindows-$c.EmptyWindows) -and
                    $total -le $positions*$c.QueryWindows) "unaccounted endpoint calls $k"
                Require (($c.MultiPageFallbacks -eq 0 -or
                        ($split -and $c.MultiPageFallbacks -in 16,32)) -and $c.CapacityFallbacks -eq 0 -and
                    $c.DecodedPageRequests + 2*$c.MultiPageFallbacks + $tails -eq $pages -and
                    ($d.hot -or ($c.PeakPositions -gt 0 -and $c.DemandPages -gt 0 -and $c.ReusedSlices -gt 0))) "unaccounted reads $k"
            }

            Require ($d.lateSplit -is [bool] -and $d.wall -ge $d.stopMs -and
                $null -ne $d.reply -and $null -ne $d.postReply) "stop sample $k"
            # The independent observer and the control poll can see Completed
            # in either order. Retain signed lag, and compare from the same
            # observation instead of assuming Stop starts at that instant.
            foreach ($key in 'complete','poll','wall','returnMs','stopMs','reply','postReply') {
                $time=$d[$key]
                Require (($time -is [double] -or $time -is [long] -or $time -is [int]) -and
                    [double]::IsFinite($time)) "completion clock $key $k"
            }
            Require ($d.complete -gt 0 -and $d.complete -le $d.wall -and
                ($d.complete + $d.poll) -le $d.wall + 0.002) "completion origin $k"
            $ui=1000.0*$d.uiTotal.cpu/$d.uiTotal.ms
            $w=1000.0*$d.wTotal.cpu/$d.wTotal.ms
            if (!$groups.ContainsKey($k)) { $groups[$k]=@{Candidate=@();Baseline=@()} }
            $groups[$k][$version] += [ordered]@{
                MainMS=$ui; WorkerMS=$w; TotalMS=$ui+$w
                AllocMiB=$d.uiTotal.alloc/1MB; Gen2=$d.uiTotal.g2
                PackRequests=$pages; PackMisses=$d.packMisses; Windows=$windows; Suppressed=$suppressed
                StartMs=$d.startMs; StopMs=$d.stopMs; Buffers=$d.buffers
                BeforeStopMs=$d.wall-$d.stopMs; ReadyToStopMs=$d.wall
                ReplyMs=$d.reply; PostReplyMs=$d.postReply; ReturnMs=$d.returnMs
                ReadyToCompletionMs=$d.complete; PollMs=$d.poll
                CompletionToCallMs=$d.wall-$d.complete-$d.stopMs
                CompletionToReplyMs=$d.wall-$d.complete-$d.returnMs-$d.postReply
                CompletionToReturnMs=$d.wall-$d.complete
                LateSplit=[int]$d.lateSplit
                UIPeakMiB=$d.uiPeakCommit/1MB; WorkerPeakMiB=$d.wPeakCommit/1MB
            }
        }
        # Keep clock-specific failures above, then reject every other observation gap.
        Require (!$side.Missing.Count) "$version/$i ledger missing: $($side.Missing -join ', ')"
    }
}

# No concurrent load from the other arm. Balanced order deliberately
# changes the starting version on the second pass.
$order=@($schedule | Sort-Object Start)
if ($Counterbalance) {
    Require (($order.Round -join ',') -ceq '3,3,4,4,5,5' -and
        ($order.Arm -join ',') -ceq 'Candidate,Baseline,Baseline,Candidate,Candidate,Baseline') 'counterbalanced round order'
} else {
    Require (($order.Round -join ',') -ceq '0,0,1,1,2,2' -and
        ($order.Arm -join ',') -ceq 'Baseline,Candidate,Candidate,Baseline,Baseline,Candidate') 'round order'
}
for ($j=1;$j -lt $order.Count;$j++) {
    Require ($order[$j-1].End -le $order[$j].Start) 'overlapping A/B'
}
Require ($groups.Count -eq 32 -and $subjects.Baseline -cne $subjects.Candidate) 'matrix or subject'

$metrics=[ordered]@{}
$review=@()
foreach ($k in $groups.Keys | Sort-Object) {
    $group=$groups[$k]
    $metrics[$k]=[ordered]@{}
    foreach ($field in $group.Baseline[0].Keys) {
        $old=Measure-Triplet @($group.Baseline | ForEach-Object { $_[$field] })
        $new=Measure-Triplet @($group.Candidate | ForEach-Object { $_[$field] })
        $ratio=if ($old.Median -gt 0) {$new.Median/$old.Median}
        $metrics[$k][$field]=[ordered]@{Baseline=$old;Candidate=$new;Ratio=$ratio}
        if ($field -cin 'TotalMS','StartMs','StopMs','AllocMiB','PackRequests' -and
            $ratio -gt 1.1 -and $new.Median-$old.Median -gt 0.1) {
            $review += "$k/$field"
        }
    }
}
$key='16000-400-active-full-C'
$gate=$metrics[$key]
$met=$gate.TotalMS.Ratio -lt 1 -and $gate.PackRequests.Ratio -lt 1 -and $gate.AllocMiB.Ratio -le 0.25
[ordered]@{Target=$key;TargetMet=$met;Review=$review;Metrics=$metrics} | ConvertTo-Json -Depth 10
if ($FailOnRegression -and !$met) { throw 'VI-d cold allocation, Pack requests or two-process CPU missed the target.' }
