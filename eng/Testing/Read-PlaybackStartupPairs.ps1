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
        'CacheStageMs','RendererMs','DesktopAllocMiB','TotalCpuMs','ToReadyMs',
        'QueryWindows','SuppressedWindows','EmittedRecords','DesktopKiBPerWindow',
        'FirstPublishMs','NextPublishMs','FirstVisibleMs','PrefixMs','PrefixToStartMs',
        'WorkerCpuRate','DesktopCpuRate','TotalCpuRate','WorkerReadMiB','WorkerWriteMiB',
        'PostUiCpu','PostDesktopCpu','PostWorkerCpu','PostJit','PostUiJit','PostMethods','PostPause','PostTasks',
        'UntilInputJit','UntilInputUiJit','UntilInputUiCpu','PreJit','PreUiJit','PreUiCpu',
        'ToRetireMs','RetireMs','ToReleaseMs','ReleasePollMs',
        'DispatchCount','DispatchBusyMs','DispatchRenderMs','DispatchNormalMs','DispatchRestMs','DispatchIdleMs',
        'PollMaxMs','FrameMaxMs','QueueMaxMs','WakeMaxMs','TimerMaxMs','DispatchMaxMs','PauseMs',
        'DesktopReadMiB','DesktopWriteMiB','PrivateMiB','WorkingSetMiB','InputToGateMs','InputToDeliveryMs')]
    [string[]]$Measure = @('Submit'),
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

function Metric($row,$name,$sample) {
    switch ($name) {
        PollMaxMs { if ($sample.main) { $sample.data.gap } }
        { $sample.main -and $_ -in 'PostUiCpu','PostDesktopCpu','PostWorkerCpu','PostJit','PostUiJit','PostMethods','PostPause','PostTasks','UntilInputJit','UntilInputUiJit','UntilInputUiCpu','PreJit','PreUiJit','PreUiCpu' } {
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
                PostDesktopCpu { ($right.AllCpu-$left.AllCpu)/10000.0 }
                PostWorkerCpu { $sample.data.worker.cpu-$sample.data.preWorker.cpu }
                PostMethods { $right.Methods-$left.Methods }
                PostPause { ($right.Pause-$left.Pause)/10000.0 }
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
        CacheStageMs { DeltaMs $row.t22 $row.t21 }
        RendererMs { DeltaMs $row.t32 $row.t31 }
        FirstPublishMs { DeltaMs $row.t25 $row.t24 }
        NextPublishMs { DeltaMs $row.ReadyPrefix $row.t25 }
        FirstVisibleMs { DeltaMs $row.t27 $row.t24 }
        PrefixMs { DeltaMs $row.ReadyPrefix $row.t24 }
        PrefixToStartMs { DeltaMs $row.t37 $row.ReadyPrefix }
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
        { $sample.main -and $_ -in 'ToRetireMs','RetireMs','ToReleaseMs','ReleasePollMs' } {
            $item=$sample.data
            if (!$item.Contains('retiring')) { throw 'Measure requires -StartupRelease.' }
            $origin=if ($item.stop) { $item.stop } else { @($item.marks | Where-Object { $_[3] -eq 53 })[0][1] }
            $delta=switch ($name) {
                ToRetireMs { $item.retiring-$origin }
                RetireMs { $item.unlocked-$item.retiring }
                ToReleaseMs { $item.unlocked-$origin }
                ReleasePollMs { $item.end-$item.unlocked }
            }
            $delta*1000.0/$sample.hz
        }
        TotalCpuMs { if ($sample.main) { $sample.data.ui.cpu+$sample.data.worker.cpu } }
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
        WorkerWriteMiB { if ($sample.main) { $sample.data.worker.write/1MB } }
        DesktopReadMiB { if ($sample.main) { $sample.data.ui.read/1MB } }
        DesktopWriteMiB { if ($sample.main) { $sample.data.ui.write/1MB } }
        {$_ -in 'InputToGateMs','InputToDeliveryMs'} {
            if (!$sample.main -and $sample.data.released) {
                $release=($sample.data.released-$sample.data.pressed)*1000.0/$sample.hz
                if ($name -eq 'InputToGateMs') { DeltaMs $row.t47 $release }
                else { DeltaMs $row.t48 $release }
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
            $key="$display/$metric"
            if (!$groups.Contains($key)) {
                $groups[$key]=@{Test=$display;Profile=$profile;Metric=$metric;Ids=@();X=@();Y=@();D=@();NA=@()}
            }
            $g=$groups[$key]
            if ($g.Profile -cne $profile -or $y.Round -in $g.Ids) { throw "Unmatched command within $display" }
            $u=Metric $x $metric $a[$pos]
            $v=Metric $y $metric $b[$pos]
            if ($null -eq $u -or $null -eq $v) { $g.NA+=$y.Round; continue }
            $g.Ids+=$y.Round; $g.X+=$u; $g.Y+=$v; $g.D+=($v-$u)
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
