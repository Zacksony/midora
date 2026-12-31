#requires -Version 7.2
# Replay M0 from six isolated, interleaved runs. No Worker, output device or window.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateCount(3,3)][string[]]$Baseline,
    [Parameter(Mandatory)][ValidateCount(3,3)][string[]]$Candidate,
    # VI-e uses VI-d on BOTH sides. The production CPU gate and the
    # separate C/H/X/Y/K read-coverage gate must be met independently.
    [string]$BlockReport,
    [switch]$MonitoringUpgrade,
    # Diagnostic subset only: never a substitute for a complete M0/M2 gate.
    [switch]$BlockReview,
    [switch]$FinalStopReview,
    [switch]$Counterbalance,
    [switch]$FailOnRegression
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
if ($BlockReview -and $FinalStopReview) { throw 'Choose a single review schedule.' }
$diagnostic=if ($FinalStopReview) { 'final-stop-review-1' } elseif ($BlockReview) { 'block-stop-review-1' }
if ($MonitoringUpgrade -and ($diagnostic -or $PSBoundParameters.ContainsKey('BlockReport'))) {
    throw 'Use the full v10/v11 matrix, separately from VI-d/e.'
}
$hotMode=$PSBoundParameters.ContainsKey('BlockReport') -or [bool]$diagnostic
if ($diagnostic -and ($FailOnRegression -or $PSBoundParameters.ContainsKey('BlockReport'))) {
    throw 'A focused block review cannot replace the full M0/M2 gate.'
}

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

function Pin-Run($doc,$run) {
    # The report validator checks each file and paired comparison separately.
    # Also require one endpoint, toolchain and fixture over the full sequence.
    Pin $common 'SDK' $doc.Subject.Sdk
    Pin $common 'endpoint' $run.Rows[2].data
    foreach ($key in 'runtime','os','architecture','frequency','sample','sfz','seed','volumeDb','voices','limiter') {
        Pin $common $key $run.Rows[0].data[$key]
    }
}

foreach ($i in 0..2) {
    $index=if ($Counterbalance) {3+$i} else {$i}
    $indices=switch($i){0 {0..7} 1 {7..0} 2 {3,7,1,5,2,6,0,4}}
    $keys=if ($FinalStopReview) {
        foreach ($layout in '1600-32-active','1600-50-active','16000-400-active') {
            foreach ($arm in 'C','H') { "$layout-full-$arm" }
        }
    } else {
        @(foreach ($rate in 1600,16000) {
            foreach ($layout in $sequence[$indices]) {
                if ($BlockReview -and "$rate-$layout" -cnotin '1600-400-empty','16000-100-active') { continue }
                foreach ($arm in 'C','H') {"$rate-$layout-full-$arm"}
            }
        })
    }
    $comparison=(& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Baseline $Baseline[$i] -Candidate $Candidate[$i] -SummaryOnly -MonitoringUpgrade:$MonitoringUpgrade) | ConvertFrom-Json
    foreach ($version in 'Baseline','Candidate') {
        $ref=if ($version -eq 'Baseline') {$Baseline[$i]} else {$Candidate[$i]}
        $side=if ($version -eq 'Baseline') {$comparison.Baseline} else {$comparison}
        $doc=Read-PlaybackReport $ref
        $scope=if ($diagnostic) { $doc.Contains('MatrixReview') -and $doc.MatrixReview -ceq $diagnostic }
            else { !$doc.Contains('MatrixReview') }
        Require ($doc.Suite -ceq 'matrix' -and $scope -and
            $doc.First -eq $index -and $doc.Repeat -eq 1 -and $side.Passed -and
            $side.Experiment -ceq 'production' -and $doc.Ahead -eq 100 -and $doc.Request -eq 50) "$version/$i ledger"
        $schedule += [pscustomobject]@{Arm=$version;Round=$index;Start=[datetimeoffset]$doc.Started;End=[datetimeoffset]$doc.Finished}
        Pin $subjects $version $doc.Subject
        foreach ($k in 'Processor','OS','LogicalCores','ProbeSha256','CacheProbeSha256','ProbeReferenceSha256') {
            Pin $common $k $doc[$k]
        }
        $run=$doc.Runs[0]
        Pin-Run $doc $run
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
            $isNew=$hotMode -or $version -ceq 'Candidate' -or $MonitoringUpgrade
            $protocol=if ($side.Protocol -eq 11) {6} else {5}
            Require ($d.name -ceq "$index-$k" -and $d.eventProtocol -eq $protocol -and $d.seconds -eq 18 -and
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
                BackendStartMs=$d.deviceMs; OtherStartMs=$d.startMs-$d.deviceMs
                BeforeStopMs=$d.wall-$d.stopMs; ReadyToStopMs=$d.wall
                ReplyMs=$d.reply; PostReplyMs=$d.postReply; ReturnMs=$d.returnMs
                ReadyToCompletionMs=$d.complete; PollMs=$d.poll
                CompletionToCallMs=$d.wall-$d.complete-$d.stopMs
                CompletionToReplyMs=$d.wall-$d.complete-$d.returnMs-$d.postReply
                CompletionToReturnMs=$d.wall-$d.complete
                LateSplit=[int]$d.lateSplit
                UIPeakMiB=$d.uiPeakCommit/1MB; WorkerPeakMiB=$d.wPeakCommit/1MB
                WorkerReadBytes=$d.wTotal.read; WorkerReads=$d.wTotal.reads
                WorkerStartBytes=$d.wStart.read; WorkerStartCpu=$d.wStart.cpu
                WorkerStopBytes=$d.wStop.read; WorkerLiveBytes=$d.wLive.read
                WorkerLiveCpu=$d.wLive.cpu; WorkerStopCpu=$d.wStop.cpu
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
Require ($groups.Count -eq $(if ($BlockReview) { 4 } elseif ($FinalStopReview) { 6 } else { 32 }) -and $subjects.Baseline -cne $subjects.Candidate) 'matrix or subject'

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
if ($MonitoringUpgrade) {
    # Both arms already implement rolling and block reuse. Compare every
    # cold/hot layout, rather than requiring a second VI-d allocation win.
    [ordered]@{Protocols='10/5 -> 11/6';Review=$review;Metrics=$metrics} | ConvertTo-Json -Depth 10
    if ($FailOnRegression -and $review.Count) { throw 'Review all v10/v11 timing or resource signals.' }
    return
}
if ($diagnostic) {
    [ordered]@{Diagnostic=$diagnostic;Review=$review;Metrics=$metrics} |
        ConvertTo-Json -Depth 10
    return
}
if ($hotMode) {
    $trace=Read-PlaybackReport $BlockReport
    $summary=(& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Candidate $BlockReport) | ConvertFrom-Json -AsHashtable
    Require ($trace.Suite -ceq 'block' -and $summary.Experiment -ceq 'readblocks-2' -and
        $summary.Passed -and !$summary.Missing.Count -and $trace.Ahead -eq 100 -and $trace.Request -eq 50 -and
        $trace.First -eq 0 -and $trace.Repeat -eq 3) 'read experiment'
    $candidateSubject=(Read-PlaybackReport $Candidate[0]).Subject
    # Test-only additions do not participate in the product build.
    function Product($s) {
        @($s.Source.Commit,$s.Sdk) + @($s.Source.Changes | Where-Object Path -cnotmatch '\.Tests(/|\.)')
    }
    Pin $common 'product inputs' (Product $candidateSubject)
    Pin $common 'product inputs' (Product $trace.Subject)
    foreach ($k in 'Processor','OS','LogicalCores') { Pin $common $k $trace[$k] }
    foreach ($dll in 'audio-worker/bass.dll','audio-worker/bassmidi.dll','audio-worker/basswasapi.dll') {
        Require ($candidateSubject.Files[$dll] -ceq $trace.Subject.Files[$dll]) "native library $dll"
    }
    Require ($summary.Worker -cne $candidateSubject.Files['audio-worker/Midora.Audio.Bass.Worker.exe']) 'experiment is not production'
    foreach ($run in $trace.Runs) {
        Pin-Run $trace $run
        Require (!$run.ResidualBytes -and !$run.ResidualFiles) 'experiment cleanup'
        foreach ($row in $run.Rows.data) {
            if ($row.test -ceq 'input') {
                Pin $common "$($row.rate)-$($row.tracks)-$($row.kind)" @($row.input,$row.Exact,$row.Musical)
            }
        }
    }
    $coverage=[ordered]@{}
    foreach ($rate in 1600,16000) {
        foreach ($tracks in 16,400) {
            $prefix="$rate/$tracks"
            $coverage[$prefix]=[ordered]@{}
            foreach ($arm in 'H','X','Y','K') {
                $item=[ordered]@{}
                foreach ($field in 'blocks','requests','bytes','frontBlocks','frontBytes','liveBytes','fileBytes','frontIoMs',
                        'allIoMs','acceptedToStart','readWaits','writeWaits','nativeFrames','peakHeld','direct','reused') {
                    $count=$summary.Metrics["block/$prefix/$arm/$field"].Candidate
                    Require ($count.N -eq 3) "missing $prefix/$arm/$field"
                    $item[$field]=$count.Median
                }
                $coverage[$prefix][$arm]=$item
            }
        }
    }
    $main=$coverage['16000/400']
    $blockRatio=($main.X.blocks+$main.Y.blocks)/($main.H.blocks+$main.K.blocks)
    $key='16000-400-active-full-H'
    $gate=$metrics[$key]
    $met=$gate.WorkerMS.Ratio -le 0.30 -and $blockRatio -le 0.10
    [ordered]@{Target=$key;TargetMet=$met;Review=$review;BlockRatio=$blockRatio;Blocks=$coverage;Metrics=$metrics} |
        ConvertTo-Json -Depth 10
    if ($FailOnRegression -and !$met) { throw 'VI-e Worker CPU or verified block count missed the target.' }
    return
}
$key='16000-400-active-full-C'
$gate=$metrics[$key]
$met=$gate.TotalMS.Ratio -lt 1 -and $gate.PackRequests.Ratio -lt 1 -and $gate.AllocMiB.Ratio -le 0.25
[ordered]@{Target=$key;TargetMet=$met;Review=$review;Metrics=$metrics} | ConvertTo-Json -Depth 10
if ($FailOnRegression -and !$met) { throw 'VI-d cold allocation, Pack requests or two-process CPU missed the target.' }
