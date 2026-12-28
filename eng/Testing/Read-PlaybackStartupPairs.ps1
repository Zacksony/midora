#requires -Version 7.2
# No hardware or subject required. Read independent process pairs, never merge
# multiple ranges or hot/cold commands into one statistic. Only compare
# successful time-to-submit measurements; rejected operations are not zeros.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$Before,
    [Parameter(Mandatory)][string[]]$After,
    [ValidateSet('Submit','InputMs','Returned','Stop','PresentedAfter','t42','Before',
        'DeviceMs','PreparationMs','FirstProducerMs','FirstCpuMs','FirstAllocMiB','OpenToSubmitMs',
        'CompileCallMs','BuildMapMs','GetPlanMs','PrepareToSubmitMs','RequestToStartMs',
        'PlanToStageMs','CacheStageMs','RendererMs','DesktopAllocMiB','TotalCpuMs','ToReadyMs',
        'QueryWindows','SuppressedWindows','EmittedRecords','DesktopKiBPerWindow',
        'FirstPublishMs','NextPublishMs','FirstVisibleMs','PrefixMs','PrefixToStartMs',
        'Publish2To6Ms','Publish6AfterCopyMs','PublishEndAfterCopyMs',
        'WorkerCpuRate','DesktopCpuRate','TotalCpuRate','WorkerReadMiB','WorkerWriteMiB',
        'FirstWorkerReadMiB','RemainingWorkerReadMiB',
        'WorkerCpuMs','FirstWorkerCpuMs','RemainingWorkerCpuMs','DesktopCpuMs',
        'PostUiCpu','PostDesktopCpu','PostWorkerCpu','PostJit','PostUiJit','PostMethods','PostPause','PostTasks',
        'UntilInputJit','UntilInputUiJit','UntilInputUiCpu','PreJit','PreUiJit','PreUiCpu','PreDesktopCpu','PrePause',
        'ToRetireMs','RetireMs','ToReleaseMs','ReleasePollMs','CopyToReleaseMs','CommandToReleaseMs',
        'CopyToTerminalMs','TerminalAndRetireToReleaseMs',
        'DispatchCount','DispatchBusyMs','DispatchRenderMs','DispatchNormalMs','DispatchRestMs','DispatchIdleMs',
        'PollMaxMs','FrameMaxMs','QueueMaxMs','WakeMaxMs','TimerMaxMs','DispatchMaxMs','PauseMs',
        'DesktopReadMiB','DesktopWriteMiB','PrivateMiB','WorkingSetMiB','InputToGateMs','InputToDeliveryMs',
        'InputToFreezeMs','FrozenToAppliedMs','AppliedToAckMs','AppliedToDeliveryMs')]
    [string[]]$Measure = @('Submit'),
    [switch]$IncludePitch,
    [switch]$AsData
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"

function DeltaMs($left,$right) {
    if ($null -ne $left -and $null -ne $right) { $left - $right }
}

function Property($row,$name) {
    if ($row.PSObject.Properties[$name]) { $row.$name }
}

# On the complete 18 s fixture only, visibility of the rolling data is
# recorded up to 400,000 frames plus one terminal mark. Never interpolate
# the unobserved portion. These are event publication times, not device audio.
function Cross-Watermarks($sample) {
    $item=$sample.data
    $rate=[long]$item.hz
    $density=[long]$item.spec.Density
    if ($rate -le 0 -or $item.total -ne $rate*18 -or $density -notin 1600,16000 -or
        $item.name -cnotin 'cold','hot' -or !$item.producer) { throw 'Wrong full cross layout' }
    $hot=$item.name -ceq 'hot'
    $records=if ($hot) {0} else {36*$density+32}
    $prev=0L
    $last=0L
    $count=0L
    $step=[long][math]::Floor($rate/4.0)
    $edge=@{}
    foreach ($mark in $item.marks) {
        if ($mark[3] -eq 53) { $edge.end=$mark[1]; continue }
        if ($mark[3] -eq 40) { $edge.copy=$mark[1]; continue }
        if ($mark[3] -ne 25) { continue }
        if ($edge.Contains('final') -or $mark[1] -lt $last -or $mark[5] -lt $count -or $mark[5] -gt $records) {
            throw 'Reversed cross publication'
        }
        if ($mark[6] -eq 1) {
            if ($mark[4] -ne $item.total -or $mark[5] -ne $records -or
                ($prev -lt $item.total -and $prev+$step -le 400000)) { throw 'Invalid terminal publication' }
            $edge.final=$mark[1]
        } else {
            if ($mark[6] -ne 0 -or $mark[4] -le $prev -or $mark[4] -gt $prev+$step -or
                $mark[4] -gt [math]::Min(400000L,[long]$item.total)) { throw 'Incomplete measured cross publication' }
            foreach ($s in 2,6) {
                if ($prev -lt $s*$rate -and $mark[4] -ge $s*$rate) {
                    if ($rate -eq 48000 -and $mark[4] -eq $s*$rate -and !$hot -and $mark[5] -ne (2*$s*$density+16)) {
                        throw 'Incorrect cross event prefix'
                    }
                    $edge[$s]=$mark[1]
                }
            }
        }
        $last=$mark[1]
        $prev=$mark[4]
        $count=$mark[5]
    }
    $producer=$item.producer
    if (!$edge.final -or !$edge.copy -or !$edge.end -or $edge.final -gt $edge.end -or
        $producer.EmittedRecordCount -ne $records -or $producer.ProducedThroughFrame -ne $item.total -or
        $producer.RequestedThroughFrame -ne $item.total -or !$producer.QueriedWindowCount -or
        $producer.FullySuppressedWindowCount -ne $(if ($hot) { $producer.QueriedWindowCount } else { 0 })) {
        throw 'Wrong terminal cross coverage'
    }
    foreach ($s in 2,6) {
        if ($s*$rate -le 400000 -and !$edge[$s]) { throw 'Missing measured cross watermark' }
    }
    $edge
}

function Preparation-Intervals($sample) {
    # The first four markers delimit separate synchronous calls. A change
    # before t14 cannot be charged to the subsequent cache/Worker stages.
    $at=@{}
    $previous=0
    # Direct event plans have no rolling producer, so there is no
    # request watermark. The remaining stages are still mandatory.
    $rolling=$null -ne $sample.data.producer
    $order=if ($rolling) {11,12,13,14,24,37,40} else {11,12,13,14,37,40}
    foreach ($mark in $sample.data.marks) {
        $stage=[int]$mark[3]
        if ($stage -eq 24 -and !$rolling) { throw 'Unexpected rolling request on a direct plan.' }
        if ($stage -notin $order) { continue }
        $owner=if ($stage -lt 37) { $sample.data.uiPid } else { $sample.data.workerPid }
        if ($at.Count -ge $order.Length -or $stage -ne $order[$at.Count] -or
            $mark[2] -ne $owner -or $mark[1] -lt $previous) {
            throw "Invalid playback preparation marker: $stage"
        }
        $previous=$mark[1]
        $at[$stage]=$previous
    }
    if ($at.Count -ne $order.Length) { throw 'Incomplete playback preparation markers' }
    $scale=1000.0/$sample.hz
    @{
        CompileCallMs=($at[12]-$at[11])*$scale
        BuildMapMs=($at[13]-$at[12])*$scale
        GetPlanMs=($at[14]-$at[13])*$scale
        PrepareToSubmitMs=($at[40]-$at[11])*$scale
        RequestToStartMs=if ($rolling) { ($at[37]-$at[24])*$scale }
    }
}

function Metric($row,$name,$sample) {
    switch ($name) {
        PollMaxMs { if ($sample.main) { $sample.data.gap } }
        { $sample.main -and $_ -in 'CompileCallMs','BuildMapMs','GetPlanMs','PrepareToSubmitMs','RequestToStartMs' } {
            if (!$sample.Contains('intervals')) { $sample.intervals=Preparation-Intervals $sample }
            $sample.intervals[$name]
        }
        { $sample.main -and $_ -in 'PostUiCpu','PostDesktopCpu','PostWorkerCpu','PostJit','PostUiJit','PostMethods','PostPause','PostTasks','UntilInputJit','UntilInputUiJit','UntilInputUiCpu','PreJit','PreUiJit','PreUiCpu','PreDesktopCpu','PrePause' } {
            if (!$sample.data.Contains('work')) { throw 'Measure requires -StartupWork.' }
            $work=$sample.data.work
            $left=$work.entering
            $right=$work.observedWork
            if ($name -like 'UntilInput*') { $right=$work.queued }
            if ($name -like 'Post*') { $left=$work.observedWork; $right=$work.finished }
            switch -Wildcard ($name) {
                '*UiJit' { ($right.UiJit-$left.UiJit)/10000.0; break }
                '*Jit'   { ($right.AllJit-$left.AllJit)/10000.0 }
                '*UiCpu' { ($right.UiCpu-$left.UiCpu)/10000.0 }
                '*DesktopCpu' { ($right.AllCpu-$left.AllCpu)/10000.0 }
                PostWorkerCpu { $sample.data.worker.cpu-$sample.data.preWorker.cpu }
                PostMethods { $right.Methods-$left.Methods }
                '*Pause' { ($right.Pause-$left.Pause)/10000.0 }
                PostTasks { $right.PoolCompletions-$left.PoolCompletions }
            }
        }
        FrameMaxMs { if ($sample.clock) { $sample.clock.renderingMax } }
        QueueMaxMs { if ($sample.clock) { $sample.clock.inputMax } }
        WakeMaxMs { if ($sample.clock) { $sample.clock.timerMax } }
        TimerMaxMs { if ($sample.clock) { $sample.clock.poolMax } }
        DispatchMaxMs { if ($sample.clock) { $sample.clock.postMax } }
        PauseMs { if ($sample.clock -and $sample.clock.Contains('pauseEnd')) {
            ($sample.clock.pauseEnd-$sample.clock.pauseOrigin)/10000.0
        } }
        DeviceMs { DeltaMs $row.t19 $row.t18 }
        # Includes the dispatcher round trip, scheduling StartBackend and
        # opening the per-task workspace. No PCM reads inside this interval.
        PlanToStageMs { if ($sample.main) { DeltaMs $row.t21 $row.t14 } }
        CacheStageMs { DeltaMs $row.t22 $row.t21 }
        RendererMs { DeltaMs $row.t32 $row.t31 }
        FirstPublishMs { DeltaMs $row.t25 $row.t24 }
        NextPublishMs { DeltaMs $row.ReadyPrefix $row.t25 }
        FirstVisibleMs { DeltaMs $row.t27 $row.t24 }
        PrefixMs { DeltaMs $row.ReadyPrefix $row.t24 }
        PrefixToStartMs { DeltaMs $row.t37 $row.ReadyPrefix }
        { $_ -in 'Publish2To6Ms','Publish6AfterCopyMs','PublishEndAfterCopyMs' } {
            if ($sample.main -and $row.Case -ceq 'cross') {
                if (!$sample.Contains('edges')) { $sample.edges=Cross-Watermarks $sample }
                $e=$sample.edges
                # A signed offset from callback t40 can be negative; the
                # producer may already have made the six-second prefix safe.
                $scale=1000.0/$sample.hz
                switch ($name) {
                    Publish2To6Ms { if ($e[6]) { ($e[6]-$e[2])*$scale } }
                    Publish6AfterCopyMs { if ($e[6]) { ($e[6]-$e.copy)*$scale } }
                    PublishEndAfterCopyMs { ($e.final-$e.copy)*$scale }
                }
            }
        }
        DesktopAllocMiB { if ($sample.main) { $sample.data.ui.alloc/1MB } }
        # Last producer observation before Stop/end. Fully suppressed
        # windows still advance the producer, not the event payload.
        QueryWindows { if ($sample.main -and $sample.data.producer) { $sample.data.producer.QueriedWindowCount } }
        SuppressedWindows { if ($sample.main -and $sample.data.producer) { $sample.data.producer.FullySuppressedWindowCount } }
        EmittedRecords { if ($sample.main -and $sample.data.producer) { $sample.data.producer.EmittedRecordCount } }
        DesktopKiBPerWindow {
            if ($sample.main -and $sample.data.producer -and $sample.data.producer.QueriedWindowCount -gt 0) {
                $sample.data.ui.alloc/1KB/$sample.data.producer.QueriedWindowCount
            }
        }
        { $sample.main -and $_ -in 'DispatchCount','DispatchBusyMs','DispatchRenderMs','DispatchNormalMs','DispatchRestMs','DispatchIdleMs' } {
            $item=$sample.data
            if (!$item.Contains('dispatch')) { throw 'Measure requires -StartupRelease.' }
            $busy=0L; $render=0L; $normal=0L
            foreach ($op in $item.dispatch) {
                $time=$op.End-$op.Start
                $busy+=$time
                if ($op.Priority -eq 7) { $render+=$time }
                if ($op.Priority -eq 9) { $normal+=$time }
            }
            if ($name -eq 'DispatchCount') { $item.dispatch.Count }
            else {
                $duration=switch ($name) {
                    DispatchBusyMs   { $busy }
                    DispatchRenderMs { $render }
                    DispatchNormalMs { $normal }
                    DispatchRestMs   { $busy-$render-$normal }
                    DispatchIdleMs   { $item.input-$item.returned-$busy }
                }
                $duration*1000.0/$sample.hz
            }
        }
        CopyToTerminalMs {
            if ($sample.main) {
                $copy=@($sample.data.marks | Where-Object { $_[3] -eq 40 })[0][1]
                $last=@($sample.data.marks | Where-Object { $_[3] -eq 53 })[0][1]
                ($last-$copy)*1000.0/$sample.hz
            }
        }
        { $sample.main -and $_ -in 'ToRetireMs','RetireMs','ToReleaseMs','ReleasePollMs',
            'CopyToReleaseMs','CommandToReleaseMs','TerminalAndRetireToReleaseMs' } {
            $item=$sample.data
            if (!$item.Contains('retiring')) { throw 'Measure requires -StartupRelease.' }
            $origin=if ($item.stop) { $item.stop } else { @($item.marks | Where-Object { $_[3] -eq 53 })[0][1] }
            $delta=switch ($name) {
                ToRetireMs { $item.retiring-$origin }
                RetireMs { $item.unlocked-$item.retiring }
                ToReleaseMs { $item.unlocked-$origin }
                ReleasePollMs { $item.end-$item.unlocked }
                # One clock difference per trial, not a sum of medians.
                CopyToReleaseMs { $item.unlocked-@($item.marks | Where-Object { $_[3] -eq 40 })[0][1] }
                CommandToReleaseMs { $item.unlocked-@($item.marks | Where-Object { $_[3] -eq 2 })[0][1] }
                TerminalAndRetireToReleaseMs {
                    $last=@($item.marks | Where-Object { $_[3] -eq 53 })[0][1]
                    $item.unlocked-[Math]::Max([long]$last,[long]$item.retiring)
                }
            }
            $delta*1000.0/$sample.hz
        }
        TotalCpuMs { if ($sample.main) { $sample.data.ui.cpu+$sample.data.worker.cpu } }
        # Snapshot at first observed Playing/Buffering, not the device's
        # first copy. Compute per command before aggregating the pairs.
        { $sample.main -and $_ -in 'WorkerCpuMs','FirstWorkerCpuMs','RemainingWorkerCpuMs','DesktopCpuMs' } {
            $w=$sample.data.worker
            $early=$sample.data.preWorker
            $ui=$sample.data.ui
            switch ($name) {
                WorkerCpuMs { $w.cpu }
                FirstWorkerCpuMs { $early.cpu }
                RemainingWorkerCpuMs { $w.cpu-$early.cpu }
                DesktopCpuMs { $ui.cpu }
            }
        }
        ToReadyMs {
            if ($sample.main -and !$sample.data.stop) {
                $qpc=@($sample.data.marks | Where-Object { $_[3] -eq 53 })
                if ($qpc.Count -ne 1 -or $sample.data.end -lt $qpc[0][1]) { throw 'Bad terminal timestamp' }
                ($sample.data.end-$qpc[0][1])*1000.0/$sample.hz
            }
        }
        PreparationMs { DeltaMs $row.t14 $row.t11 }
        FirstProducerMs { DeltaMs $row.t34 $row.t33 }
        OpenToSubmitMs { $row.Before+$row.Submit }
        PrivateMiB { $sample.guard.peakTreePrivateBytes/1MB }
        WorkingSetMiB { $sample.guard.peakTreeWorkingSetBytes/1MB }
        FirstCpuMs { if ($sample.main) { $sample.data.preUi.cpu+$sample.data.preWorker.cpu } }
        FirstAllocMiB { if ($sample.main) { $sample.data.preUi.alloc/1MB } }
        WorkerCpuRate { if ($sample.main) { 1000*$sample.data.worker.cpu/$sample.data.worker.ms } }
        DesktopCpuRate { if ($sample.main) { 1000*$sample.data.ui.cpu/$sample.data.ui.ms } }
        TotalCpuRate {
            if ($sample.main) {
                1000*($sample.data.ui.cpu/$sample.data.ui.ms + $sample.data.worker.cpu/$sample.data.worker.ms)
            }
        }
        WorkerReadMiB { if ($sample.main) { $sample.data.worker.read/1MB } }
        FirstWorkerReadMiB { if ($sample.main) { $sample.data.preWorker.read/1MB } }
        RemainingWorkerReadMiB { if ($sample.main) { ($sample.data.worker.read-$sample.data.preWorker.read)/1MB } }
        WorkerWriteMiB { if ($sample.main) { $sample.data.worker.write/1MB } }
        DesktopReadMiB { if ($sample.main) { $sample.data.ui.read/1MB } }
        DesktopWriteMiB { if ($sample.main) { $sample.data.ui.write/1MB } }
        {$_ -in 'InputToGateMs','InputToDeliveryMs','InputToFreezeMs','FrozenToAppliedMs','AppliedToAckMs','AppliedToDeliveryMs'} {
            if (!$sample.main -and $sample.data.released) {
                $release=($sample.data.released-$sample.data.pressed)*1000.0/$sample.hz
                switch ($name) {
                    InputToGateMs { DeltaMs $row.t47 $release }
                    InputToDeliveryMs { DeltaMs $row.t48 $release }
                    InputToFreezeMs { DeltaMs $row.t70 $release }
                    FrozenToAppliedMs { DeltaMs $row.t47 $row.t70 }
                    AppliedToAckMs { DeltaMs $row.t71 $row.t47 }
                    AppliedToDeliveryMs { DeltaMs $row.t48 $row.t47 }
                }
            }
        }
        default { Property $row $name }
    }
}

function Samples($report) {
    $map=@{}
    foreach ($trial in $report.Runs) {
        $clocks=@{}
        foreach ($clock in $trial.Rows.data) {
            if ($clock.test -eq 'clock') { $clocks[$clock.serial]=$clock }
        }
        foreach ($item in $trial.Rows.data) {
            if ($item.test -notin 'startup','audition') { continue }
            $key="$($trial.Index):$($item.serial)"
            $map[$key]=@{data=$item;clock=$clocks[$item.serial];guard=$trial.Guard;main=($item.test -eq 'startup');hz=$trial.Rows[0].data.frequency}
        }
    }
    $map
}

function Summary([double[]]$series) {
    $sorted=[double[]]$series.Clone()
    [array]::Sort($sorted)
    $n=$sorted.Length
    $j=$n -shr 1
    $med=if($n%2){$sorted[$j]}else{($sorted[$j-1]+$sorted[$j])/2}
    [pscustomobject]@{Median=[math]::Round($med,3);Worst=[math]::Round($sorted[-1],3)
        P95=if ($n -ge 20) { [math]::Round($sorted[[int][math]::Ceiling(.95*$n)-1],3) }
        P99=if ($n -ge 100) { [math]::Round($sorted[[int][math]::Ceiling(.99*$n)-1],3) }
        Raw=[double[]]@($series | ForEach-Object {[math]::Round($_,3)})}
}

function Add-Observation($display,$metric,$profile,$round,$u,$v) {
    $key="$display/$metric"
    if (!$groups.Contains($key)) {
        $groups[$key]=@{Test=$display;Profile=$profile;Metric=$metric;Ids=@();X=@();Y=@();D=@();NA=@()}
    }
    $g=$groups[$key]
    if ($g.Profile -cne $profile -or $round -in $g.Ids -or $round -in $g.NA) {
        throw "Unmatched command within $display"
    }
    if ($null -eq $u -or $null -eq $v) { $g.NA+=$round; return }
    $g.Ids+=$round; $g.X+=$u; $g.Y+=$v; $g.D+=($v-$u)
}

# Pitch feedback does not have a main-task first frame (t40). Compare
# the actual takeover/copy/end marks, keeping repeated keys distinct.
function Pitch-Samples($report) {
    $map=@{}
    foreach ($trial in $report.Runs) {
        $scale=1000.0/$trial.Rows[0].data.frequency
        foreach ($item in $trial.Rows.data) {
            if ($item.test -ne 'pitch') { continue }
            $marks=@{}
            foreach ($mark in $item.marks) { $marks[[int]$mark[3]]=$mark[1] }
            $label=if ($report.Case -eq 'ui-pitch') { "$($item.area)/$($item.action)" } else { "$($item.pitch)" }
            if ($item.quick) { $label+='-short' }
            $map["$($trial.Index):$($item.serial)"]=@{
                Test="$($report.Case)/P1/$($item.serial)/$label"
                ReadyMs=($marks[61]-$item.down)*$scale
                Delivered=[int]($marks.Contains(62))
                CopyMs=if ($marks.Contains(62)) { ($marks[62]-$item.down)*$scale }
                EndMs=($marks[63]-$item.release)*$scale
            }
        }
    }
    $map
}

if ($Before.Count -ne $After.Count -or !$Before.Count) { throw 'Pair the same number of reports.' }
$groups=[ordered]@{}
$trialNumbers=@{}
$seen=@{}
$processes=@{}
$identity=@{}
for($file=0;$file -lt $Before.Count;$file++) {
    $records=@{}
    foreach($arm in 'Before','After') {
        $path=if ($arm -eq 'Before') { $Before[$file] } else { $After[$file] }
        $hash=(Get-FileHash -LiteralPath $path).Hash
        if ($seen.Contains($hash)) { throw "Duplicate evidence: $path" }
        $seen[$hash]=$true
        $r=Read-PlaybackReport $path
        if ($r.Subject.Contains('HeldHandoff')) { throw 'Forced handoffs are not timing samples' }
        if ($r.Contains('GestureWatch')) { throw 'Gesture watches are not timing samples' }
        if ($r.Subject.Contains('HeldStages')) { throw 'Stage diagnostics are not timing pairs' }
        if ($r.Subject.Contains('OpeningStages')) { throw 'Opening diagnostics are not timing pairs' }
        if ($r.Subject.Contains('PreparationStages')) { throw 'Preparation stages are not timing pairs' }
        # A raw file and its gzip copy (or a reindexed run) can have
        # different file hashes. PID alone also repeats on Windows.
        foreach ($trial in $r.Runs) {
            $owner=($trial.Rows.data | Where-Object test -eq 'adopted' | Select-Object -First 1)
            $clock=@($owner.initialization | Where-Object { $_[2] -eq $owner.pid -and $_[3] -eq 1 })
            if ($clock.Count -ne 1 -or $clock[0][1] -le 0) { throw 'Missing process witness' }
            $stamp="$($owner.pid):$($clock[0][1])"
            if ($processes.Contains($stamp)) { throw "Repeated process witness: $stamp" }
            $processes[$stamp]=$true
        }
        $records[$arm]=$r
        $fingerprint=@($r.Case,$r.Subject.Sdk,$r.Subject.Files['Midora.dll'],
            $r.Subject.Files['audio-worker/Midora.Audio.Bass.Worker.exe'],$r.ProbeSha256,$r.CacheProbeSha256,
            $r.Subject['SupplyScript'],$r['WorkPoints'],$r['WorkTier'],$r.StartupDevice,$r['Preparation'],$r.Minimal,$r.Ahead,$r.Request) -join '|'
        if ($identity.Contains($arm) -and $fingerprint -cne $identity[$arm]) {
            throw "Changed build, probe or strategy in $arm"
        }
        $identity[$arm]=$fingerprint
    }
    if ($records.Before.Subject.Sdk -cne $records.After.Subject.Sdk) { throw 'SDK mismatch' }
    $a=Samples $records.Before
    $b=Samples $records.After
    $pairs=@(& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $After[$file] -Baseline $Before[$file] -AsData)
    $old=@(& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $Before[$file] -AsData)
    if ($pairs.Count -ne $a.Count -or $pairs.Count -ne $b.Count) { throw 'Undelivered command(s); report them separately.' }
    foreach ($trial in $records.After.Runs) {
        if ($trialNumbers.Contains($trial.Index)) { throw "Round reused: $($trial.Index)" }
        $trialNumbers[$trial.Index]=$true
    }
    for ($i=0;$i -lt $pairs.Count;$i++) {
        $y=$pairs[$i]; $x=$old[$i]
        if ($x.CorrectPrefix -eq $false -or $y.CorrectPrefix -eq $false) {
            throw 'A deliberately incorrect prefix is not a healthy baseline.'
        }
        $pos="$($y.Round):$($y.Serial)"
        $display="$($y.Case)/$($y.Tracks)/$($y.Density)/$($y.Name)"
        $profile=@($y.Input,$y.From,$y.PlaybackShape,$y.Hot,$y.Device,$y.Hz,$y.Buffer,$y.Seconds,$y.Bank,$y.Map,$y.Synth) -join '|'
        foreach($metric in $Measure) {
            Add-Observation $display $metric $profile $y.Round (Metric $x $metric $a[$pos]) (Metric $y $metric $b[$pos])
        }
    }
    if ($IncludePitch) {
        $oldPitch=Pitch-Samples $records.Before
        $newPitch=Pitch-Samples $records.After
        if (!$newPitch.Count -or $newPitch.Count -ne $oldPitch.Count) { throw 'Missing pitch observations' }
        foreach ($pos in ($newPitch.Keys | Sort-Object { [int]($_.Split(':')[0]) },{ [int]($_.Split(':')[1]) })) {
            $u=$oldPitch[$pos]
            $v=$newPitch[$pos]
            if (!$u -or $u.Test -cne $v.Test) { throw "Unmatched pitch input $pos" }
            $index=[int]($pos.Split(':')[0])
            foreach ($measureName in 'ReadyMs','Delivered','CopyMs','EndMs') {
                Add-Observation $v.Test $measureName $v.Test $index $u[$measureName] $v[$measureName]
            }
        }
    }
}
if ($trialNumbers.Count -lt 3) { throw 'At least three independent matched process rounds are required.' }
$result=foreach($group in $groups.Values) {
    if ($group.Ids.Count+$group.NA.Count -ne $trialNumbers.Count) { throw "Incomplete $($group.Test)" }
    $n=$group.Ids.Count
    [pscustomobject]@{Test=$group.Test;Metric=$group.Metric;N=$n;Rounds=$group.Ids;Unavailable=$group.NA
        Before=if($n){ Summary $group.X }
        After=if($n){ Summary $group.Y }
        Delta=if($n){ Summary $group.D }}
}
if ($AsData) { $result } else { ConvertTo-Json -InputObject @($result) -Depth 6 }
