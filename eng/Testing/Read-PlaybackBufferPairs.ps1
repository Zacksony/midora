#requires -Version 7.2
# VI-e: eight independent pairs for the short plays, monitoring, restarts and shutdown checks.
# Offline. The production ledger, pairing and allocation partition are all required.
[CmdletBinding()]
param(
    [string]$Archive="$PSScriptRoot/Baselines/Playback-VIe",
    [ValidateSet('max','sf','zsf','mon','zmid','zmax','wake','zmon','zintr','zrs','zrest')][string]$Group='max',
    [switch]$AsData
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"

function Require([bool]$ok,[string]$why) {
    if (!$ok) { throw "Bad buffer pair: $why" }
}
function Pin([string]$key,$value) {
    $s=ConvertTo-Json -InputObject $value -Depth 24 -Compress
    if ($pin.ContainsKey($key)) { Require ($s -ceq $pin[$key]) "changed $key" }
    else { $pin[$key]=$s }
}
function Median([double[]]$values) {
    $v=$values.Clone()
    [array]::Sort($v)
    if (!$v.Length) { throw 'No measurements' }
    ($v[($v.Length-1) -shr 1]+$v[$v.Length -shr 1])/2
}
function Add([string]$key,$value) {
    # The observer timestamps a generation independently of EnterStop and
    # LeaveStop. Both offsets are signed. Compare-PlaybackBaseline verifies
    # their sum against the nonnegative device stop interval.
    # The UI can likewise see the acknowledgement ahead of Stopping.
    $offset=$key -cmatch '^(?:[CH]/(?:reply|postReply|poll)|[^/]+/(?:toReply|fromReply|afterBoth))$'
    Require (($value -is [int] -or $value -is [long] -or $value -is [double]) -and
        [double]::IsFinite($value) -and ($offset -or $value -ge 0)) "invalid $key"
    if (!$series.Contains($key)) { $series[$key]=@{a=@();b=@()} }
    Require ($series[$key][$arm].Count -eq $i) "missing or repeated $key"
    $series[$key][$arm]+=$value
}

$pin=@{}
$series=[ordered]@{}
$end=[datetimeoffset]::MinValue
$sf=$Group -in 'sf','zsf'
$monitor=$Group -in 'mon','zmon','zrest'
$suite=if ($Group -eq 'zrs') {'restart'} elseif ($Group -eq 'zrest') {'restore'} elseif ($monitor) {'monitor'} elseif ($Group -eq 'zintr') {'interrupt'} else {'buffers'}
$ahead=if ($Group -in 'max','zmax') {2000} else {100}
$request=if ($Group -in 'max','zmax') {200} else {50}
foreach ($i in 0..7) {
    $order=if ($i%4 -in 0,3) { 'a','b' } else { 'b','a' }
    if ($Group -in 'zsf','zmid','zmax','zmon','zintr','zrs','zrest') { [array]::Reverse($order) }
    $a="$Archive/xo${Group}0$i.json.gz"
    $b="$Archive/xo${Group}3$i.json.gz"
    $check=(& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Baseline $a -Candidate $b -SummaryOnly) |
        ConvertFrom-Json -AsHashtable
    foreach ($side in $check,$check.Baseline) {
        Require ($side.Passed -and !$side.Failures.Count -and
            $side.Experiment -ceq 'production') "invalid ledger $i"
        if ($monitor) {
            # Timing.Window only has audio intervals while the cursor advances.
            # Match every gap to its actual row below; never synthesize zeros.
            Require (!@($side.Missing | Where-Object { $_ -cnotmatch '/end/audio$' }).Count) "missing monitor signal $i"
        } else { Require (!$side.Missing.Count) "missing buffer signal $i" }
    }
    Require ($check.Worker -cne $check.Baseline.Worker) "identical Worker $i"
    foreach ($arm in $order) {
        $path=if ($arm -eq 'a') {$a} else {$b}
        $doc=Read-PlaybackReport $path
        Require ($doc.Suite -ceq $suite -and $doc.First -eq $i -and $doc.Repeat -eq 1 -and
            $doc.Ahead -eq $ahead -and $doc.Request -eq $request -and $doc.Audio -and $doc.Window -eq $monitor -and
            $doc.ProbeReferenceSha256 -cmatch '^[A-F0-9]{64}$') "unexpected workload $arm/$i"
        Require ($end -le [datetimeoffset]$doc.Started -and
            [datetimeoffset]$doc.Started -lt [datetimeoffset]$doc.Finished) "overlap or wrong order $arm/$i"
        $end=[datetimeoffset]$doc.Finished
        Pin "subject/$arm" $doc.Subject
        Pin SDK $doc.Subject.Sdk
        foreach ($key in 'OS','LogicalCores','Processor','ProbeSha256','CacheProbeSha256','ProbeReferenceSha256') {
            Pin $key $doc[$key]
        }
        $run=$doc.Runs[0]
        Require (!$run.ResidualFiles -and !$run.ResidualBytes) "leftover work $arm/$i"
        $rows=$run.Rows.data
        $header=$rows[0]
        Require ([bool]$header.bank -eq $sf -and $header.volumeDb -eq -90) 'wrong bank or level'
        foreach ($key in $header.Keys) {
            if ($key -cne 'repeat') { Pin "header/$key" $header[$key] }
        }
        $devices=@($rows | Where-Object test -ceq device)
        Require ($devices.Count -eq 2) 'missing endpoint observation'
        Pin endpoint $devices
        if ($suite -ceq 'restart') {
            $items=@($rows | Where-Object test -ceq restart)
            $zero=@($rows | Where-Object test -ceq 'zero-actual')
            Require ($items.Count -eq 42 -and $zero.Count -eq 2) 'restart matrix'
            foreach ($v in $zero) {
                Require ($v.observed -ceq 'no exception' -and !$v.locked -and !$v.Starts -and !$v.Stops -and !$v.loop) "zero frame $($v.Tag)"
            }
            # A process exercises one chain per (length, poll period).
            # Preserve the process as the sampling unit: 5 (or 2) cycles
            # within a chain are not 5 (or 2) independent experiments.
            $groups=@($items | Group-Object Tag,period)
            Require ($groups.Count -eq 9) 'restart shapes'
            foreach ($g in $groups) {
                $first=$g.Group[0]
                $name="$($first.Tag)/$($first.period)"
                $count=if ($first.Tag -ceq 'long') {2} else {5}
                Require ($g.Count -eq $count) "restart length $name"
                Pin "restart/$name" @($first.hz,$first.total,$first.deviceBuffer)
                foreach ($k in 'update','stop','prepare','start','softwareGap') {
                    $values=[double[]]@($g.Group | ForEach-Object { $_[$k] })
                    Add "$name/$k" (Median $values)
                }
            }
            continue
        }
        if ($suite -ceq 'interrupt') {
            Require ($doc.InterruptTimings -ceq 'restart-2') 'interruption observation scope'
            $events=@($rows | Where-Object test -ceq interrupt)
            Require ($events.Count -eq 2) 'interruption matrix'
            foreach ($v in $events) {
                $name="interrupt/$($v.n)"
                Require ($v.n -in 16,64 -and $v.Starts -eq 8 -and $v.Stops -eq 8 -and
                    $v.aborts -eq 1 -and $v.exit -and $v.ExitCode -eq 0) "interruption $name"
                foreach ($counter in 'Underruns','buffering','Allocation') {
                    Require (($v[$counter] -is [long] -or $v[$counter] -is [int]) -and
                        $v[$counter] -eq 0) "interruption counter $name/$counter"
                }
                foreach ($field in 'beforeStop','inStop','afterStop','waitExit','releaseTime','shutdown','shutdownFrame') {
                    Add "$name/$field" $v[$field]
                }
            }
            continue
        }
        if ($monitor) {
            $isRestore=$suite -ceq 'restore'
            if (!$isRestore) {
                Require ($doc.MonitorTimings -ceq 'monitor-batch-1' -and $doc.MonitorTier -ceq 'normal') 'monitor scope'
            }
            Pin monitors ($rows | Where-Object test -ceq monitors)
            Pin viewports ($rows | Where-Object test -ceq viewports)
            $starts=@($rows | Where-Object test -ceq started)
            $ui=@($rows | Where-Object test -ceq ui)
            $length=if ($isRestore) {7} else {4}
            Require ($starts.Count -eq $length -and $ui.Count -eq $length) 'monitor matrix'
            $unavailable=0
            for ($j=0; $j -lt $length; $j++) {
                $start=$starts[$j]
                $v=$ui[$j]
                if ($isRestore) {
                    $name=if ($j) { "400-16000-normal-$j-listen" } else { '400-16000-normal-0-arr' }
                    $expectedHits=if ($j) {16} else {0}
                } else {
                    $name=@('400-1600-normal-0-arr','400-1600-normal-1-vbatch','1056-1600-normal-0-arr','1056-1600-normal-1-vfail')[$j]
                    $expectedHits=16*($j%2)
                }
                Require ($start.name -ceq "10-$name" -and $v.name -ceq $start.name -and
                    $start.Hits -eq $expectedHits -and !$start.Span -and $start.Bound -eq 16 -and
                    $v.Total -eq 480000 -and !$v.manual -and $v.LastValid -gt 0 -and $v.Terminal -gt 0 -and
                    $v.MaxFrame -eq $v.Total -and $v.MaxRender -eq $v.Total -and $v.editable -and $v.released) "monitor task $name"
                foreach ($counter in 'MaxUnder','UnderrunCount','Buffers','alloc1','alloc2') {
                    Require (($v[$counter] -is [long] -or $v[$counter] -is [int]) -and $v[$counter] -eq 0) "bad monitor $counter/$name"
                }
                if (!$v.end.audio.count) {
                    Require ($v.Last -lt $v.Stopping-30 -and $v.Last -eq $v.LastValid) "unexplained terminal gap $name"
                    $unavailable++
                }
                Pin "window/$name" @($start.Vm,$start.dpi,$start.ActualWidth,$start.ActualHeight,$v.rate,$v.buffer)
                Add "$name/mainCPU" ($v.ui.cpu*1000/$v.ui.ms)
                Add "$name/workerCPU" ($v.worker.cpu*1000/$v.worker.ms)
                Add "$name/bytes" $v.ui.alloc
                Add "$name/layout" $v.LayoutCount
                Add "$name/input" $v.during.input.max
                Add "$name/lastToInput" ($v.FirstInput-$v.LastValid)
                Add "$name/startMs" $start.start
                Add "$name/stopMs" ($v.Stopped-$v.Stopping)
                Add "$name/stopToInput" ($v.FirstInput-$v.Stopping)
                Require ($null -ne $v.Reply) "missing monitor reply $name"
                Add "$name/toReply" ($v.Reply-$v.Stopping)
                Add "$name/fromReply" ($v.FirstInput-$v.Reply)
                # Reply is sampled on the observer thread; Stopping is a UI
                # notification. Either can be seen first. Keep the original
                # offsets, as well as the interval after both have been seen.
                Add "$name/afterBoth" ($v.FirstInput-[Math]::Max([double]$v.Stopping,[double]$v.Reply))
                Add "$name/afterStopped" ($v.FirstInput-$v.Stopped)
            }
            $side=if ($arm -eq 'a') {$check.Baseline} else {$check}
            Require ($unavailable -eq $side.Missing.Count) 'monitor observation count'
            # Sum within the process before pairing. JIT is an overlapping
            # counter, not a phase to add to the elapsed time.
            if ($isRestore) {
                $actions=@($rows | Where-Object { $_.test -ceq 'switch' -and $_.i -in 1,2,4,5 })
                $resume=@($actions | Where-Object i -eq 5)
                Require ($actions.Count -eq 24 -and $resume.Count -eq 6) 'monitor command coverage'
                # LastValid, Terminal and Reply use the same observer. The UI
                # can enter Stopping before or after it sees completion.
                # Pair the processes, not individual plays within each process.
                $listens=$ui[1..6]
                foreach ($point in $listens) {
                    Require ($point.LastValid -le $point.Terminal -and
                        $point.Terminal -le $point.Reply) 'monitor observer order'
                }
                foreach ($slice in @(
                    'LastValid/Stopping','LastValid/Terminal','Terminal/Reply',
                    'Stopping/Stopped','Stopping/FirstInput','LastValid/FirstInput','Stopped/FirstInput'
                )) {
                    $from,$to=$slice.Split('/')
                    $samples=foreach ($point in $listens) { $point[$to]-$point[$from] }
                    Add "listen/median/$slice" (Median $samples)
                }
                # A spike can move between unmute and unsolo; keep all
                # four action totals and the JIT/GC of the actual longest call.
                $slow=$actions[0]
                foreach ($op in $actions) {
                    if ($op.ms -gt $slow.ms) { $slow=$op }
                }
                Add 'listen/peak/ms' $slow.ms
                Add 'listen/peak/jit' $slow.jit
                Add 'listen/peak/gc' $slow.gc
                foreach ($action in 'mute','unmute','solo') {
                    $which=@{mute=1;unmute=2;solo=4}[$action]
                    $calls=@($actions | Where-Object i -eq $which)
                    Require ($calls.Count -eq 6) "monitor command coverage $action"
                    foreach ($measure in 'ms','jit') {
                        Add "listen/$action/$measure" ($calls | ForEach-Object { $_[$measure] } | Measure-Object -Sum).Sum
                    }
                }
                foreach ($measure in 'ms','jit') {
                    Add "listen/commands/$measure" ($actions | ForEach-Object { $_[$measure] } | Measure-Object -Sum).Sum
                    Add "listen/unsolo/$measure" ($resume | ForEach-Object { $_[$measure] } | Measure-Object -Sum).Sum
                    Add "listen/unsolo4/$measure" $resume[3][$measure]
                }
            } else {
                $batch=@($rows | Where-Object test -ceq batch)
                Require ($batch.Count -eq 9) 'batch command coverage'
                foreach ($measure in 'took','jit') {
                    Add "batch/unmuteGroup/$measure" $batch[7][$measure]
                    Add "batch/reset/$measure" $batch[8][$measure]
                    Add "batch/unmuteAndReset/$measure" ($batch[7][$measure]+$batch[8][$measure])
                    Add "batch/all/$measure" ($batch | ForEach-Object { $_[$measure] } | Measure-Object -Sum).Sum
                }
            }
            continue
        }
        $source=$rows | Where-Object test -ceq input
        Pin fixture @($source.input,$source.Exact,$source.Musical)
        Add sessionMs $source.compile
        Add sessionBytes $source.sessionBytes
        Add sessionJit $source.sessionJit
        Add sessionGc $source.sessionGc
        $plays=@($rows | Where-Object test -ceq play)
        foreach ($j in 0,1) {
            $v=$plays[$j]
            $temp=if ($j) { 'H' } else { 'C' }
            Require ($v.name -ceq "$i-1600-16-active-full-$temp" -and $v.hot -eq [bool]$j -and
                $v.Hits -eq (16*$j) -and $v.Bound -eq 16 -and !$v.Span -and $v.total -eq 192000 -and
                $v.LastFrame -eq $v.total -and $v.Rendered -eq $v.total -and $v.released -and
                !$v.Under -and !$v.buffers -and !$v.Alloc1 -and !$v.Alloc2) "play $arm/$i/$temp"
            Pin "audio/$temp" @($v.hz,$v.buf,$v.mode,$v.ProducerAtStop.EmittedRecordCount)
            foreach ($phase in 'uiStart','uiLive','uiStop','uiTotal') {
                Add "$temp/$phase/bytes" $v[$phase].alloc
            }
            Require ($v.uiTotal.alloc -eq ($v.uiStart.alloc+$v.uiLive.alloc+$v.uiStop.alloc)) "allocation split $arm/$i/$temp"
            foreach ($field in 'startMs','stopMs','reply','postReply','returnMs') { Add "$temp/$field" $v[$field] }
            # Poll can precede the independent Completed observation. It must
            # still terminate before the last transport update has returned.
            Add "$temp/complete" $v.complete
            Add "$temp/poll" $v.poll
            Require ($v.complete -gt 0 -and $v.complete -le $v.wall -and
                ($v.complete+$v.poll) -le $v.wall+0.002) "completion origin $arm/$i/$temp"
            Add "$temp/afterComplete" ($v.wall-$v.complete)
            Add "$temp/readyToReturn" $v.wall
            Add "$temp/liveWorkerCPU" $v.wLive.cpu
            Add "$temp/liveWorkerRate" ($v.wLive.cpu*1000/$v.wLive.ms)
            Add "$temp/workerCPU" $v.wTotal.cpu
            Add "$temp/startRead" $v.wStart.read
            Add "$temp/totalRead" $v.wTotal.read
            Add "$temp/liveMainCPU" $v.uiLive.cpu
        }
    }
}
$results=foreach ($key in $series.Keys) {
    $pair=$series[$key]
    Require ($pair.a.Count -eq 8 -and $pair.b.Count -eq 8) "incomplete metric $key"
    $delta=@(foreach ($n in 0..7) { $pair.b[$n]-$pair.a[$n] })
    [pscustomobject]@{
        Group=$Group;Metric=$key;Baseline=Median $pair.a;Candidate=Median $pair.b
        MedianOfDifferences=Median $delta;BaselineRuns=$pair.a;CandidateRuns=$pair.b
    }
}
if ($AsData) { $results } else { $results | ConvertTo-Json -Depth 6 }
