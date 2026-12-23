#requires -Version 7.2
# Reconcile historical input rows; timings are observed values, not an oracle.
[CmdletBinding()]
param(
    [string]$Directory="$PSScriptRoot/Baselines/Playback-VI0",
    [ValidateRange(0,10)][int]$Table=0,
    [switch]$RangeExperiment
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
if($RangeExperiment -and $Table -ne 6){throw 'Only table 6 supports -RangeExperiment.'}
$history=Get-Content -Raw -Encoding utf8 -LiteralPath "$PSScriptRoot/../../misc/Midora-Editing-and-Playback-2026-12-21/16-Batch-VI-Observations.md"
$blocks=[regex]::Matches($history,'(?ms)^`{3}csv\r?\n(.*?)\r?\n`{3}')
if($blocks.Count -ne 10){throw 'Expected ten historical tables.'}
$expected=4,25,105,156,96,48,42,12,48,68
$widths=1,5,3,6,5,3,4,5,4,7
$tables=@(foreach($block in $blocks){
    $lines=$block.Groups[1].Value -split '\r?\n'
    [pscustomobject]@{ Header=$lines[0].Split(','); Reference=$lines; Rows=[Collections.Generic.List[object]]::new() }
})
function Append([int]$t,[object[]]$values){
    $v=$tables[$t-1]
    if($v.Header.Count -ne $values.Count){throw "Bad column count for table $t"}
    $position=1+$v.Rows.Count
    $cols=$widths[$t-1]-1
    $match=($v.Reference[$position].Split(',')[0..$cols] -join ',')
    $actual=($values[0..$cols] -join ',')
    if($actual -cne $match){throw "Table $t row $position observed $actual, expected $match"}
    $record=[ordered]@{}
    for($j=0;$j -lt $values.Count;$j++){
        $x=$values[$j]
        if($null -eq $x){$x='NA'}
        $record[$v.Header[$j]]=$x
    }
    $v.Rows.Add([pscustomobject]$record)
}
function Relative($t,$start){if($null -ne $t){[math]::Round($t-$start,3)}}
function Field($obj,[string]$key){if($null -ne $obj){$obj[$key]}}
$cmd=@{1='mute';2='unmute';4='solo';5='unsolo'}
$index=Read-PlaybackReport "$Directory/index.json"
# Full freeze: all primary and supplementary measurements. Partial exports
# still support -Table N for development; they are not complete baselines.
if(!$Table){
    $required=[ordered]@{
        projection=3;boundary=1;loops=3;simulated=3;cache=3;index=1;query=3;range=3;slices=3
        calibrate=3;overhead=4;journal=3;smoke=1;block=1;prefetch=3;matrix=3;solo=1
        windowend=1;windowcontrol=1;tooltip=3;window=3;monitor=3;restore=2;windowloop=3;screen=1
        endpoint=3;prototype=3;restart=3;interrupt=3;end=6
        'buffers-ahead-min'=3;'buffers-request-min'=3
        'buffers-min'=3;'buffers-default'=3;'buffers-max'=3;'buffers-sf2'=3;'range-jit'=3;'restore-jit'=2
    }
    if($index.Schema -ne 1 -or $index.Reports.Count -ne $required.Count){throw 'Incomplete VI-0 inventory.'}
    $paired=@{}
    $eventFiles=@{}
    $sourceFiles=@{}
    $signature=$null
    $endpoint=$null
    $display=@{}
    foreach($name in $required.Keys){
        $item=$index.Reports[$name]
        $file="$Directory/$name.json.gz"
        if(!$item -or !(Test-Path -LiteralPath $file -PathType Leaf) -or $item.Sha256 -cne (Get-FileHash -LiteralPath $file).Hash){
            throw "Missing or damaged VI-0 measurement: $name"
        }
        $report=Read-PlaybackReport $file
        $suite=if($name -like 'buffers-*'){'buffers'}else{$name -replace '-jit$',''}
        $ahead=if($name -in 'buffers-min','buffers-ahead-min'){20}elseif($name -eq 'buffers-max'){2000}else{100}
        $request=if($name -in 'buffers-min','buffers-request-min'){5}elseif($name -eq 'buffers-max'){200}else{50}
        $experiment=if($name -eq 'block'){'readblocks-1'}elseif($name -like '*-jit'){'range-jit-1'}else{'main'}
        if(!$report.Complete -or $report.First -ne 0 -or $report.Suite -cne $suite -or
            $report.Repeat -ne $required[$name] -or $report.Runs.Count -ne $required[$name] -or
            $report.Ahead -ne $ahead -or $report.Request -ne $request -or $report.Subject.Source.Changes.Count -or
            $report.Subject.Contains('Experiment') -ne ($experiment -ne 'main') -or
            ($experiment -ne 'main' -and $report.Subject.Experiment -cne $experiment)){
            throw "Wrong VI-0 setup: $name"
        }
        $buildId=@(($report.Subject | ConvertTo-Json -Depth 12 -Compress),$report.ProbeSha256,$report.CacheProbeSha256) -join '/'
        if(!$paired.ContainsKey($experiment)){$paired[$experiment]=$buildId}
        if($paired[$experiment] -cne $buildId){throw "Different builds in $experiment at $name"}
        foreach($run in $report.Runs){
            $first=$run.Rows[0].data
            $runSignature=@($report.Subject.Source.Commit,$report.Subject.Sdk,$report.Processor,$report.LogicalCores,
                $report.OS,$first.runtime,$first.os,$first.architecture,$first.protocol,$first.frequency,$first.seed,
                $first.volumeDb,$first.voices,$first.limiter,$first.sfz,$first.sample,
                $report.Subject.Files['audio-worker/bass.dll'],$report.Subject.Files['audio-worker/bassmidi.dll'],
                $report.Subject.Files['audio-worker/basswasapi.dll']) -join '/'
            if(!$signature){$signature=$runSignature}
            if($signature -cne $runSignature -or ($null -ne $first.bank) -ne ($name -eq 'buffers-sf2')){
                throw "Wrong machine or sample: $name"
            }
            # Match the actual music and source order across different measurement
            # suites. "experiment" uses the active-track fixture and reports no SMF hash.
            foreach($eventRow in $run.Rows){
                $data=$eventRow.data
                if($data.test -cin 'host','monitors','viewports'){
                    $kind=$data.test
                    $environment=$data | ConvertTo-Json -Depth 6 -Compress
                    if(!$display.ContainsKey($kind)){$display[$kind]=$environment}
                    if($display[$kind] -cne $environment){throw "Different WPF environment: $name/$kind"}
                }
                if($data.test -cnotin 'input','experiment'){continue}
                $shape=if($data.test -ceq 'input'){$data.kind}else{'active'}
                $layout=@($data.seconds,$data.rate,$data.tracks,$shape) -join '/'
                $orderedEvents=@($data.notes,$data.Musical,$data.Exact) -join '/'
                if(!$eventFiles.ContainsKey($layout)){$eventFiles[$layout]=$orderedEvents}
                if($eventFiles[$layout] -cne $orderedEvents){throw "Inconsistent ordered events: $name/$layout"}
                if($data.test -ceq 'input'){
                    $sourceEvents=@($data.input,$data.sources,$data.unit,$data.frames,$data.segments) -join '/'
                    if(!$sourceFiles.ContainsKey($layout)){$sourceFiles[$layout]=$sourceEvents}
                    if($sourceFiles[$layout] -cne $sourceEvents){throw "Inconsistent SMF inputs: $name/$layout"}
                }
            }
            $devices=@($run.Rows | Where-Object { $_.data.test -ceq 'device' })
            if($devices.Count -ne 2*[int]$report.Audio){throw "Wrong endpoint evidence count: $name"}
            foreach($reading in $devices){
                $readingId=$reading.data | ConvertTo-Json -Depth 4 -Compress
                if(!$endpoint){$endpoint=$readingId}
                if($endpoint -cne $readingId){throw "Different audio endpoint: $name"}
            }
        }
    }
    if($display.Count -ne 3){throw 'Missing WPF environment.'}
    if($sourceFiles.Count -ne 18 -or $eventFiles.Count -ne 18){throw 'Missing controller layout.'}
}
$source=$null
$device=$null
$build=$null
$sample=$null
$groups=@('','windowend','end','tooltip','matrix solo prefetch block','window','restore','restart','prototype','window','journal')
foreach($label in 'windowend','end','tooltip','matrix','solo','prefetch','block','window','restore','restart','prototype','journal'){
    if($Table -and $label -notin $groups[$Table].Split(' ')){continue}
    if($RangeExperiment -and $label -eq 'restore'){$label='restore-jit'}
    $path="$Directory/$label.json.gz"
    if(!$index.Reports.Contains($label) -or (Get-FileHash -LiteralPath $path).Hash -cne $index.Reports[$label].Sha256){
        throw "Missing or damaged group: $label"
    }
    $r=Read-PlaybackReport $path
    $files=$r.Subject.Files
    $key=@($r.Subject.Source.Commit,$r.Subject.Sdk,$r.Processor,$r.OS,$r.LogicalCores,$r.Ahead,$r.Request,
        $files['audio-worker/bass.dll'],$files['audio-worker/bassmidi.dll'],$files['audio-worker/basswasapi.dll']) -join '/'
    # The deliberately instrumented builds have distinct binaries and hashes.
    if($label -eq 'restore-jit'){
        if($r.Subject.Experiment -cne 'range-jit-1' -or $r.Subject.ExperimentScript -cnotmatch '^[A-F0-9]{64}$'){
            throw 'Unidentified range experiment.'
        }
        $label='restore'
    }elseif($label -eq 'block'){
        if($r.Subject.Experiment -cne 'readblocks-1' -or $r.Subject.ExperimentScript -cnotmatch '^[A-F0-9]{64}$' -or
           $files['audio-worker/Midora.Audio.Bass.Worker.exe'] -ceq $worker){ throw 'Unidentified block experiment.' }
    }else{
        $identity=@($r.ProbeSha256,$r.CacheProbeSha256,$files['Midora.dll'],$files['audio-worker/Midora.Audio.Bass.Worker.exe']) -join '/'
        if(!$build){$build=$identity; $worker=$files['audio-worker/Midora.Audio.Bass.Worker.exe']}
        if($r.Subject.Contains('Experiment') -or $build -cne $identity){throw "Unexpected main build: $label"}
    }
    if($r.Subject.Source.Changes.Count -ne 0){throw "Not a clean revision: $label"}
    if(!$source){$source=$key}
    if(!$r.Complete -or $r.First -ne 0 -or $r.Suite -cne $label -or $source -cne $key){throw "Not one paired design: $label"}
    foreach($part in $r.Runs){
        $start=$part.Rows[0].data
        $design=@($start.protocol,$start.runtime,$start.architecture,$start.os,$start.frequency,
            $start.Ahead,$start.Request,$start.voices,$start.limiter,$start.seed,$start.volumeDb,$start.sfz,$start.sample) -join '/'
        if(!$sample){$sample=$design}
        if($start.test -cne 'start' -or $design -cne $sample -or $null -ne $start.bank -or
            $start.Ahead -ne 100 -or $start.Request -ne 50 -or $start.voices -ne 500 -or !$start.limiter -or
            $start.seed -ne 571971 -or $start.volumeDb -ne -90 -or $start.audio -ne ($label -ne 'journal')){
            throw "Not the reference sample: $label/$($part.Index)"
        }
        $round=1+$part.Index
        $sessions=@{}
        foreach($row in $part.Rows){
            $d=$row.data
            $s=$row.session
            switch($d.test){
                'device' {
                    if(!$device){$device=$d.token}
                    if($d.token -cne $device -or $d.SampleRate -ne 48000 -or $d.ChannelCount -ne 2 -or $d.SampleFormat -ne 3){throw "Different device: $label"}
                }
                {$_ -in 'input','long','experiment','started'} { $sessions[$s]=$d }
                'play' {
                    $p=$sessions[$s]
                    if($label -eq 'end'){
                        Append 2 @($p.seconds,$p.count,$d.from,$d.manualMs,[int]$d.stay,$d.LastFrame,
                            $d.reply,$d.postReply,$d.stopMs,(Field $d.uiStop 'read'),$d.Under,$d.buffers)
                    }else{
                        $set=if($label -eq 'matrix'){'baseline'}elseif($label -eq 'prefetch'){'pre'}else{$label}
                        $arm=if($set -eq 'pre'){"pre$($p.span)"}else{[string]$d.name[-1]}
                        $shape=if($set -eq 'pre'){'active'}else{$p.kind}
                        $compile=if($set -ne 'pre'){$p.compile}
                        Append 4 @($set,$round,$p.rate,$p.tracks,$shape,$arm,$compile,$d.startMs,
                            (Field $d.uiLive 'ms'),(Field $d.uiLive 'cpu'),(Field $d.wLive 'ms'),(Field $d.wLive 'cpu'),
                            (Field $d.uiLive 'alloc'),(Field $d.uiLive 'g2'),(Field $d.wLive 'read'),
                            $d.ProducerAtStop.QueriedWindowCount,$d.ProducerAtStop.EmittedRecordCount,$d.stopMs,$d.maxStall)
                    }
                }
                'tip' {
                    Append 3 @($round,($d.index+1),$d.k,$d.ms,$d.closeMs,
                        $d.around.cursor.max,$d.around.input.max,$d.around.audio.max,$d.bytes)
                }
                'ui' {
                    $p=$sessions[$s]
                    if($label -eq 'windowend'){
                        $name=@{arrfollow='full-cold';endstay='tail-cold';endhot='tail-hot';endmanual='tail-stop'}[$p.mode]
                        Append 1 @($name,$d.MaxFrame,(Relative $d.Reply $d.Stopping),(Relative $d.Stopped $d.Stopping),
                            (Relative $d.Unlocked $d.Stopping),(Relative $d.FirstFrame $d.Stopping),(Relative $d.FirstInput $d.Stopping),
                            $d.CurrentTick,$d.ui.read,$d.worker.write)
                    }
                    if($label -eq 'window'){
                        $mode=if($p.mode -eq 'hot'){'arr'}else{$p.mode}
                        Append 5 @($round,$p.index,$p.rate,$p.tracks,$mode,$d.ui.ms,$d.ui.cpu,$d.worker.ms,$d.worker.cpu,
                            $d.ui.alloc,$d.ui.g2,$d.during.frame.p95,$d.during.cursor.p95,$d.during.cursor.max,
                            $d.during.input.max,$d.during.audio.max)
                    }
                }
                'switch' {
                    $p=$sessions[$s]
                    if($p.mode -eq 'listen' -and $cmd.Contains([int]$d.i)){
                        $action=$cmd[[int]$d.i]
                        if($label -eq 'restore'){
                            $elapsed=$jit=$methods=$null
                            if($RangeExperiment){
                                $hz=$part.Rows[0].data.frequency
                                $calls=@($part.Compiles | Where-Object {
                                    $_.Start*1000.0/$hz -ge $d.at -and $_.End -le $row.timestamp
                                })
                                if($calls.Count -gt 1){throw 'Unexpected multiple compiles for one command.'}
                                if($calls.Count){
                                    if($calls[0].End*1000.0/$hz -gt $d.at+$d.ms+0.001){throw 'Incremental compile outside command.'}
                                    $elapsed=1000.0*($calls[0].End-$calls[0].Start)/$hz
                                    $jit=$calls[0].JitTicks/10000.0
                                    $methods=$calls[0].Methods
                                }
                            }
                            Append 6 @($round,($p.index-1),$action,$d.CurrentTick,$d.ms,$d.jit,$d.gc,$elapsed,$jit,$methods)
                        }elseif($label -eq 'window'){
                            Append 9 @($round,$p.rate,$p.tracks,$action,$d.CurrentTick,$d.ms)
                        }
                    }
                }
                'restart' {
                    if($round -eq 1){
                        Append 7 @($d.Tag,$d.period,$d.i,$d.frames,$d.poll,$d.stop,$d.prepare,$d.start,$d.update,$d.softwareGap,$d.roundMs)
                    }
                }
                'continuous' {
                    if($round -eq 1){
                        Append 8 @($d.Tag,$d.kind,[int]$d.induced,$d.period,$d.rounds,$d.expected,$d.Total,$d.Calls,$d.AtLastBoundary,
                            $d.first,$d.maxFill,$d.maxUs,$d.Tail,$d.Silent,$d.UnderrunCount,$d.Short,$d.Corrupt,$d.CallbackAllocatedBytes)
                    }
                }
                'read' {
                    if($d.sec -ne 1){
                        $series=@('matrix','first-B','first-A')[$d.index]
                        $position=if($d.index){1+$d.position}else{1+$d.iter}
                        Append 10 @($series,$d.n,$d.sec,$position,$d.buffer,$d.opt,$d.blocks,$d.io.read,$d.ms)
                    }
                }
            }
        }
    }
}
for($i=0;$i -lt 10;$i++){
    if($Table -and $Table -ne $i+1){continue}
    $v=$tables[$i]
    if($v.Rows.Count -ne $expected[$i] -or $v.Reference.Count -ne $expected[$i]+1){
        throw "Wrong row count for table $($i+1): collected $($v.Rows.Count), expected $($expected[$i])."
    }
}
if($Table){
    $tables[$Table-1].Rows
}else{
    for($i=0;$i -lt 10;$i++){
        [pscustomobject]@{Table=$i+1;Cases=$expected[$i];Order='Matched'}
    }
}
