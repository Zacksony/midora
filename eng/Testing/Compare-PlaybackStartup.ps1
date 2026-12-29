#requires -Version 7.2
# Version-specific strict reader. Legacy groups still use Compare-PlaybackBaseline.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Candidate, [string]$Baseline, [switch]$AsData)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
. "$PSScriptRoot/PlaybackOpeningTrace.ps1"
function Need($ok,[string]$reason) { if (!$ok) { throw "Startup report: $reason" } }

# Both snapshots are deltas from the same pre-command counter. Validate
# before subtracting the Playing/Buffering observation in the pair reader.
function Check-ProcessCounters($item) {
    foreach ($scope in 'worker','ui') {
        $early='pre'+$scope.Substring(0,1).ToUpperInvariant()+$scope.Substring(1)
        $counts='read','write','reads','writes'
        if ($scope -eq 'ui') { $counts+='alloc' }
        foreach ($key in $scope,$early) {
            Need ($item[$key] -is [System.Collections.IDictionary]) "missing $key snapshot"
            foreach ($metric in 'cpu','ms') {
                $v=$item[$key][$metric]
                Need (($v -is [long] -or $v -is [int] -or $v -is [double]) -and
                    [double]::IsFinite($v) -and $v -ge 0 -and ($metric -ne 'ms' -or $v -gt 0)) "invalid $key $metric"
            }
            foreach ($metric in $counts) {
                $v=$item[$key][$metric]
                Need (($v -is [long] -or $v -is [int]) -and $v -ge 0) "invalid $key $metric"
            }
        }
        foreach ($metric in $counts+'ms'+'cpu') {
            Need ($item[$early][$metric] -le $item[$scope][$metric]) "reversed $scope $metric"
        }
    }
}

# In addition to per-entry generation/ownership, require every action
# of the declared case. A run with a missing final row can still have
# valid sequence numbers and intact guard / process termination records.
function Check-Schedule([string]$scenario, $seen, [bool]$rotated, [int]$index) {
    $preview='P2-short P2 P2-again P2-sub P3 P3-sub P3-segment P4-auto P4-key P4-short'
    $expected=switch ($scenario) {
        quick { 'cold hot' }
        main { 'cold hot manual replay' }
        long { 'cold hot' }
        'long-clock' { 'cold hot' }
        slots { 'cold slot-cancel slot-resume hot' }
        cross { (@('cold hot')*4) -join ' ' }
        clock { (@('cold hot')*4) -join ' ' }
        barrier { 'barrier' }
        cancel { 'cancel after-stop' }
        fault { 'fault cold hot' }
        invalid { 'before invalid' }
        idle { 'first after-tail after-stop wait-30000 wait-120000 invalidated restored' }
        retention { 'first after-tail after-stop wait-200 wait-2000 wait-4600 wait-5000 wait-5300 invalidated restored' }
        lease { 'slow-cleanup after-cleanup cross-deadline replay race after-race' }
        bound-stop { 'before-cancel bound-cancel after-cancel' }
        output-owner { 'before-reset reset before-settings settings before-close close' }
        edit { 'immediate undo0 ready undo1' }
        change { 'fill cc-immediate cc-undo0 cc-ready cc-undo1 batch-immediate batch-undo0 batch-ready batch-undo1 short longer restored' }
        seek { 'middle again other tail' }
        landing { 'immediate brief stable moved rapid later' }
        pitch { 'prior pitch pitch pitch pitch return pitch return-again' }
        'ui-pitch' { 'Midi-key Midi-pitch Midi-create Logical-key Logical-pitch Logical-create Template-key Template-pitch Template-create after-ui' }
        preview { "$preview return" }
        auditions { 'P2 P2-again P2-sub P3 P3-sub P3-segment P4-auto P4-key return' }
        previews { 'P2-short P2-brief P2-closed P2-again P2-high P2-miss P2-sub P2-renew return' }
        delayed { 'initial main P2-short P3 P4-short back pitch from-pitch' }
        handoff { "initial main $preview back pitch from-pitch" }
        interleave { 'initial control pitch return-P1 P2-short return-P2-short P3 return-P3 P4-short return-P4-short end' }
        compete { 'P2-stable resume-P2-stable P2-racing resume-P2-racing P2-replaced resume-P2-replaced' }
        primed { 'P2-short P2-stable resume-P2-stable P2-racing resume-P2-racing P2-replaced resume-P2-replaced' }
        gestures { 'key-capture key-focus key-modal key-tab key-stop key-swap key-tail after-cancel auto-replace selector-stop selector-close return' }
        settings { 'prefs-cancel prefs-key return' }
        combined {
            $startOrder=if ($rotated) {
                @('before at after','after before at','at after before',
                  'after at before','before after at','at before after')[$index % 6]
            } else { 'before at after' }
            "initial again $startOrder monitor"
        }
        'auto-repeat' { 'initial again again2 again3 again4 again5 again6 again7 again8 through' }
        {$_ -in 'auto','lead','silent','logical'} { 'initial again' }
        fresh { 'opened replay' }
        quota { 'disabled disabled2 fill partial full undo' }
        default { throw "Startup report: unknown schedule $scenario" }
    }
    Need (($seen -join ' ') -ceq $expected) "wrong schedule for $scenario ($seen)"
}

function Check-Preparation($report, $run, $seen, $hz) {
    $case=$report.Case
    $rows=@($run.Rows.data | Where-Object { $_.test -ceq 'warm' })
    if ($case -notin 'landing','previews','compete','primed') {
        Need (!$rows.Count) 'unexpected warm experiment'
        return
    }
    $names=@($seen | Where-Object { $_ -cne 'return' -and !($case -ceq 'primed' -and $_ -ceq 'P2-short') })
    $mode=$report.Preparation
    $valid=switch ($case) {
        landing { $mode -cin 'A','Original','Landing','Both' }
        previews { $mode -cin 'PW0','PW1','PW2' }
        default { $mode -cin 'A','Landing','PW2','Both' }
    }
    Need ($valid -and $rows.Count -eq $names.Count) 'missing warm observations'
    for ($i=0; $i -lt $rows.Count; ++$i) {
        $value=$rows[$i]
        Need ($value.mode -ceq $mode -and $value.name -ceq $names[$i]) 'warm identity'
        $range=$case -ceq 'landing' -or $value.name.StartsWith('resume-')
        $enabled=if($range){$mode -cin 'Landing','Both'}else{$mode -cin 'PW1','PW2','Both'}
        if(!$enabled){
            Need ($null -eq $value.Outcome -and !$value.Used -and !$value.Begin -and !$value.MatchAt) 'unexpected producer'
            continue
        }
        Need ($value.Outcome -cin 'ready','replaced','canceled' -and !$value.error -and
            $value.Finish -gt $value.Update -and $value.FreezeBytes -gt 0 -and
            $value.coverage -ge 0 -and $value.coverage -le 128) 'warm result'
        if($value.Used){
            Need ($value.Outcome -ceq 'ready' -and $value.MatchAt -ge $value.Finish -and
                $value.name -notin 'moved','immediate','P2-closed','P2-short','P2-miss' -and
                !($range -and $mode -ceq 'Both' -and $case -ne 'landing')) 'stale warm hit'
        } else { Need (!$value.Exact -and !$value.MatchAt) 'not a warm hit' }
        Need (!$range -or (!$value.coverage -and $value.Exact -eq $value.Used)) 'not the requested range'
        if($value.Exact){Need ($range -or $value.coverage -gt 0) 'missing keys'}
        if($value.Canceled){
            Need (!$value.Used -and $value.Finish -ge $value.Canceled -and
                ($value.Finish-$value.Canceled) -le $hz*.1) 'late warm cancellation'
        }
        if($value.Outcome -ceq 'ready'){
            Need ($value.Begin -gt 0 -and !$value.Canceled -and $value.CpuTicks -le 1000000 -and
                $value.Alloc -le 32MB -and $value.Wall -le $hz*.25) 'warm over budget'
        }
    }
}

# Deliberately separate diagnostic probes from the ordinary startup records.
function Check-Work($row) {
    $w=$row.work
    Need ($w -is [System.Collections.IDictionary] -and $w.Count -eq 5) 'desktop work point count'
    foreach ($n in 'entering','queued','observedWork','stopping','finished') {
        Need ($w[$n] -is [System.Collections.IDictionary] -and $w[$n].Count -eq 9) 'desktop work point fields'
    }
    $last=$null
    $points=@('entering','queued','observedWork','finished')
    if ($row.stop) { $points+='stopping' }
    else { foreach ($value in $w.stopping.Values) { Need ($value -is [long] -and $value -eq 0) 'unexpected desktop stop sample' } }
    Need ($w.entering.Stamp -le $row.posted -and $row.input -gt 0 -and
        $w.queued.Stamp -ge $row.input -and $w.queued.Stamp -le $row.end -and
        $w.observedWork.Stamp -ge $row.observed -and
        $w.observedWork.Stamp -le $row.end -and
        $w.finished.Stamp -ge $row.end -and
        (!$row.stop -or ($w.stopping.Stamp -ge $row.stop -and $w.stopping.Stamp -le $row.end))) 'desktop stop or input sample'
    # Input and observing the play state are separate Dispatcher work items.
    foreach ($p in @($points | ForEach-Object { $w[$_] } | Sort-Object Stamp)) {
        foreach ($field in 'Stamp','UiCpu','AllCpu','UiJit','AllJit','Methods','Pause','UiBytes','PoolCompletions') {
            Need ($p[$field] -is [long] -and $p[$field] -ge 0 -and
                (!$last -or $p[$field] -ge $last[$field])) "desktop work $field"
        }
        Need ($p.Stamp -gt 0 -and $p.AllCpu -ge $p.UiCpu -and $p.AllJit -ge $p.UiJit -and $p.Methods -gt 0) 'desktop work totals'
        $last=$p
    }
}

function Read-Startup($path) {
    $r=Read-PlaybackReport $path
    Need ($r.Schema -eq 1 -and $r.Suite -ceq 'startup' -and $r.Startup -ceq 'startup-1' -and $r.Subject.Experiment -ceq 'startup-qpc-1') 'incompatible version'
    Need ($r.Complete -and $r.Runs.Count -eq $r.Repeat -and $r.Repeat -gt 0 -and $r.Window -and $r.Audio) 'incomplete run'
    Need (!$r['EvidenceRejected'] -and $r.Passed -and $r.Violations -eq 0 -and !$r.LegacyPitch -and (!$r.Minimal -or $r.Case -eq 'quick')) 'run had violations'
    $supply=$r.Subject.Contains('SupplyScript')
    $handoff=$r.Subject.Contains('HeldHandoff')
    $stages=$r.Subject.Contains('HeldStages')
    $handover=$r.Subject.Contains('PreparationStages')
    $spanDetail=$r.Subject.Contains('SpanStages')
    $keyWork=$r.Subject.Contains('SpanWork')
    $opening=$r.Subject.Contains('OpeningStages')
    if ($opening) {
        Need (!$Baseline -and !$supply -and !$handoff -and !$stages -and !$handover -and !$r.Minimal -and
            $r.Subject.OpeningStages -cmatch '^[0-9A-F]{64}$' -and !$r.Contains('ProbeReferenceSha256') -and
            $r.Case -ceq 'quick' -and $r.StartupDevice -ceq 'D1' -and $r.Preparation -ceq 'A' -and
            $r.Ahead -eq 20 -and $r.Request -eq 5 -and !$r.Contains('WorkPoints')) 'opening isolation'
    }
    if ($keyWork) {
        Need ($spanDetail -and $r.Subject.SpanWork -cmatch '^[0-9A-F]{64}$') 'missing key diagnostic'
    }
    $rotated=$r.Contains('StartRotation')
    $watch=$r.Contains('GestureWatch')
    if ($watch) {
        Need (!$Baseline -and $r.GestureWatch -ceq 'short-key-1' -and $r.Case -ceq 'handoff' -and
            !$handover -and !$stages -and !$handoff -and !$supply -and !$r.Minimal -and
            !$r.Contains('WorkPoints') -and !$r.Contains('ProbeReferenceSha256') -and $r.Preparation -ceq 'A' -and
            $r.StartupDevice -ceq 'D1' -and $r.Ahead -eq 100 -and $r.Request -eq 50) 'gesture witness only'
    }
    if ($rotated) { Need ($spanDetail -and $r.StartRotation -ceq 'ticks-1') 'unexpected start rotation' }
    $uiDetail=$r.Subject.Contains('UiStages')
    if ($uiDetail) {
        Need ($handover -and !$spanDetail -and $r.Subject.UiStages -cmatch '^[0-9A-F]{64}$') 'missing UI diagnostic'
    }
    if ($spanDetail) {
        Need ($handover -and $r.Case -ceq 'combined' -and $r.Subject.SpanStages -cmatch '^[0-9A-F]{64}$') 'missing span diagnostic'
    }
    if ($handover) {
        $pitchStages = !$uiDetail -and !$spanDetail -and $r.Case -cin 'handoff','interleave' -and $r.StartupDevice -cin 'D1','DX2'
        $retentionUi = $uiDetail -and !$spanDetail -and $r.Case -ceq 'retention' -and $r.StartupDevice -cin 'D1','DX2'
        Need (!$Baseline -and !$stages -and !$handoff -and !$supply -and !$r.Minimal -and !$r.Contains('WorkPoints') -and
            $r.Subject.PreparationStages -cmatch '^[0-9A-F]{64}$' -and $r.Preparation -ceq 'A' -and
            ($pitchStages -or $retentionUi -or ($r.Case -cin 'seek','combined','quota','cross' -and $r.StartupDevice -ceq 'D1')) -and
            $r.Ahead -eq 100 -and $r.Request -eq 50) 'isolated preparation stages required'
    }
    if ($stages) {
        Need (!$Baseline -and !$handoff -and !$supply -and !$r.Minimal -and !$r.Contains('WorkPoints') -and
            $r.Subject.HeldStages -cmatch '^[0-9A-F]{64}$' -and $r.Case -ceq 'preview' -and
            $r.StartupDevice -ceq 'D1' -and $r.Preparation -ceq 'A' -and
            $r.Ahead -eq 100 -and $r.Request -eq 50) 'held stages require isolated diagnostics'
    }
    if ($handoff) {
        Need (!$Baseline -and $r.Subject.HeldHandoff -cmatch '^[0-9A-F]{64}$' -and
            $r.Case -ceq 'preview' -and !$supply -and !$r.Minimal -and !$r.Contains('WorkPoints') -and
            $r.StartupDevice -ceq 'D1' -and $r.Preparation -ceq 'A' -and $r.Ahead -eq 100 -and
            $r.Request -eq 50) 'held handoff is a dedicated correctness run'
    }
    $releaseCross=$false
    $releaseMax=$r['WorkPoints'] -ceq 'desktop-release-max-1'
    if ($r.Contains('WorkPoints')) {
        $releaseCross=$r.WorkPoints -ceq 'desktop-release-1' -and $r.Case -ceq 'cross'
        $configuration=if ($releaseMax) {
            $r.Case -ceq 'quick' -and $r.Ahead -eq 2000 -and $r.Request -eq 200
        } else {
            ($r.WorkPoints -ceq 'desktop-jit-1' -or ($r.WorkPoints -ceq 'desktop-release-1' -and $r.Case -cin 'change','main','edit','quota') -or $releaseCross) -and
                $r.Ahead -eq 100 -and $r.Request -eq 50
        }
        Need ($configuration -and $r['WorkTier'] -cin 'normal','off' -and
            !$supply -and !$r.Minimal -and $r.StartupDevice -ceq 'D1' -and $r.Preparation -ceq 'A' -and
            ($releaseCross -or $r.Case -cin 'auto','auto-repeat','logical','combined','handoff','main','change','edit','quota','ui-pitch','quick','clock','long-clock')) 'desktop diagnostic configuration'
    } else { Need (!$r.Contains('WorkTier')) 'unexpected diagnostic mode' }
    if ($r.Case -ceq 'auto-repeat') { Need ($r['WorkPoints'] -ceq 'desktop-jit-1') 'replay measurement missing' }
    if ($supply) {
        Need ($r.Subject.SupplyScript -cmatch '^[0-9A-F]{64}$' -and $r.Case -ceq 'cross' -and
            $r.StartupDevice -ceq 'D1' -and $r.Preparation -ceq 'A' -and !$r.Minimal -and
            $r.Ahead -eq 100 -and $r.Request -eq 50) 'supply experiment configuration'
    }
    Need ($r.Subject.Contains('SlotScript') -eq ($r.Case -eq 'slots')) 'slot barrier subject mismatch'
    if($r.Case -eq 'slots'){
        Need ($r.Subject.SlotScript -cmatch '^[0-9A-F]{64}$' -and $r.StartupDevice -eq 'D1' -and !$r.Minimal -and
            $r.Preparation -eq 'A') 'slot experiment configuration'
    }
    $round=$r.First
    foreach ($run in $r.Runs) {
        Need ($run.Index -eq $round++ -and $run.Guard.exitCode -eq 0 -and !$run.Guard.stopReason -and $run.Guard.kind -ceq 'guard-complete' -and
            $run.Guard.samples -gt 0 -and $run.Guard.peakTreePrivateBytes -gt 0 -and
            ($run.Guard.limitBytes -gt 0 -and $run.Guard.peakTreePrivateBytes -le $run.Guard.limitBytes) -and $run.Rows[-1].data.test -ceq 'complete' -and
            $run.Rows[-1].data.failures -eq 0) 'guard or terminal'
        $top=$run.Rows[0].data
        $hz=$top.frequency
        $artifacts=$run.Rows[1].data
        Need ($artifacts.test -ceq 'subject' -and $artifacts.probe -ceq $r.ProbeSha256 -and
            $artifacts.cacheProbe -ceq $r.CacheProbeSha256 -and
            $artifacts.desktop -ceq $r.Subject.Files['Midora.dll'] -and
            $artifacts.worker -ceq $r.Subject.Files['audio-worker/Midora.Audio.Bass.Worker.exe'] -and
            $run.Rows[-1].data.repeat -eq $run.Index -and $run.Rows[-1].data.suite -ceq 'startup' -and
            $run.ResidualFiles -eq 0 -and $run.ResidualBytes -eq 0) 'release pair or cleanup mismatch'
        Need ($top.test -eq 'start' -and $hz -gt 0 -and $top.repeat -eq $run.Index -and $top.audio -and
            $top.limiter -and $top.volumeDb -eq -90 -and $top.voices -eq 500 -and
            $top.Ahead -eq $r.Ahead -and $top.Request -eq $r.Request) 'header or output protection'
        $devices=@($run.Rows | Where-Object { $_.data.test -eq 'device' } | ForEach-Object data)
        Need ($devices.Count -eq 2 -and $devices[0].token -and $devices[0].token -ceq $devices[1].token -and
            $devices[0].SampleRate -eq $devices[1].SampleRate) 'device changed'
        $hzMs=$hz/1000.0
        $id=0; $seq=0; $case=$null; $latestGeneration=0; $sessions=0; $layoutCount=0
        $seen=[System.Collections.Generic.List[string]]::new()
        foreach($row in $run.Rows) {
            Need ($row.seq -eq (++$seq)) 'row missing or reordered'
            $item=$row.data
            if($item.test -eq 'adopted') {
                Need ($item.pid -gt 0 -and $item.worker -gt 0 -and $item.pid -ne $item.worker -and $item.input) 'unidentified input'
                $layoutCount++
                $clocks=@($item.initialization | Where-Object { $_[2] -in $item.pid,$item.worker })
                Need ($clocks.Count -eq 2 -and $clocks[0][2] -ne $clocks[1][2] -and
                    $clocks[0][3] -eq 1 -and $clocks[1][3] -eq 1 -and
                    $clocks[0][4] -eq $hz -and $clocks[1][4] -eq $hz) 'QPC clock pair'
                $case=$item
                $latestGeneration=0
            }
            if ($item.test -ceq 'retired') {
                Need ($r.Case -ceq 'output-owner' -and $r.StartupDevice -ceq 'DX2' -and
                    $item.prior -eq $case.worker -and $item.serial -eq $id -and $item.closed) 'output owner still active'
                $seen.Add($item.transition)
                $retire=@($item.marks | Where-Object { $_[3] -eq 58 })
                $free=@($item.marks | Where-Object { $_[3] -eq 150 })
                $open=@($item.marks | Where-Object { $_[3] -eq 1 })
                Need ($retire.Count -eq 1 -and $free.Count -eq 1 -and $retire[0][4] -eq 5 -and
                    $retire[0][5] -lt 5000 -and $free[0][5] -eq 0 -and $retire[0][2] -eq $case.worker -and
                    $free[0][2] -eq $case.worker -and $free[0][1] -ge $retire[0][1]) 'missing old owner release'
                if ($item.transition -ceq 'close') {
                    Need (!$item.next -and !$open.Count) 'close started another worker'
                } else {
                    Need ($open.Count -eq 1 -and $open[0][4] -eq $hz -and $open[0][2] -eq $item.next -and
                        $item.next -gt 0 -and $item.next -notin $item.prior,$case.pid -and
                        $open[0][1] -gt $free[0][1]) 'incorrect replacement order'
                }
                $case.worker=$item.next
                $latestGeneration=0
                continue
            }
            if($item.test -notin 'startup','audition','gesture','pitch','interruption'){continue}
            if ($item.test -eq 'gesture') { $seen.Add($item.action) }
            elseif ($item.test -eq 'pitch') {
                if ($r.Case -eq 'ui-pitch') { $seen.Add("$($item.area)-$($item.action)") }
                else { $seen.Add('pitch') }
            } else { $seen.Add($item.name) }
            $id++
            Need ($null -ne $case -and $item.serial -eq $id) 'entry serial'
            if ($r.Case -ceq 'combined') {
                $ticks=@{ initial=0; again=0; before=2249; at=2250; after=2251; monitor=2250 }
                Need ($item.test -ceq 'startup' -and $ticks.ContainsKey($item.name) -and
                    $item.from -eq $ticks[$item.name]) 'wrong combined start tick'
            }
            if ($r.Case -eq 'settings' -and $item.test -eq 'gesture') {
                $replacement=@($item.marks | Where-Object { $_[3] -eq 1 })
                Need ($replacement.Count -eq 1 -and $replacement[0][4] -eq $hz -and
                    $replacement[0][2] -eq $item.workerPid -and $item.workerPid -ne $case.pid -and
                    $item.workerPid -ne $case.worker -and $item.replaced -eq $case.worker -and $item.closed -and
                    $item.pressed -ge $item.saved -and $item.saved -ge $item.change -and
                    $item.released -ge $item.accepted -and $item.released -lt $replacement[0][1] -and
                    $item.success -eq ($item.action -eq 'prefs-key') -and
                    (!$item.success -or $item.gate.FinalGateLengthTicks -eq 100)) 'settings handoff'
                $case.worker=$item.workerPid
                $latestGeneration=0
            }
            if($item.test -ne 'interruption') {
                Need ($item.uiPid -eq $case.pid -and $item.workerPid -eq $case.worker) 'request identity'
            }
            $marks=@{}; $prev=0; $starts=0; $submits=0; $terminal=0
            if($item.test -eq 'interruption'){ $events=$item.cancellation } else { $events=$item.marks }
            foreach($e in $events) {
                Need ($e.Count -eq 8 -and $e[0] -gt $prev -and $e[1] -gt 0 -and $e[7] -eq $id -and
                    $e[2] -in $case.pid,$case.worker) 'cross-owner trace'
                $prev=$e[0]
                $code=[int]$e[3]
                if ($code -ge 141 -and $code -le 147) {
                    Need ($opening -and $item.test -ceq 'startup' -and $e[2] -eq $case.worker) 'unexpected opening trace'
                }
                if ($code -in 131,132,133) {
                    Need ($uiDetail -and $item.test -ceq 'startup' -and $e[2] -eq $case.pid -and
                        ($code -eq 131 -or !$marks.Contains($code))) 'unexpected UI step'
                }
                if ($code -ge 122 -and $code -le 130) {
                    Need ($spanDetail -and $item.test -ceq 'startup' -and $e[2] -eq $case.pid -and !$marks.Contains($code)) 'unexpected span step'
                }
                if ($code -ge 102 -and $code -le 121) {
                    Need ($handover -and $item.test -ceq 'startup' -and $e[2] -eq $case.pid -and !$marks.Contains($code)) 'unexpected preparation step'
                }
                if ($code -in 91,92) {
                    Need ($handoff -and $id -in 1,2,4 -and $e[2] -eq $case.pid -and !$marks.Contains($code)) 'unexpected gate stop'
                }
                if ($code -ge 93 -and $code -le 101) {
                    Need ($stages -and $item.test -ceq 'audition' -and $item.released -and !$marks.Contains($code) -and
                        $e[2] -eq $(if ($code -le 99) { $case.pid } else { $case.worker })) 'unexpected gate stage'
                }
                if ($code -in 83..88) { Need ($supply -and $e[2] -eq $case.pid) 'unexpected supply trace' }
                if($code -in 2,20,24,25,65,66,67,72,73,74,75){ Need ($e[2] -eq $case.pid) 'UI pid' }
                if($code -in 27,29,30,33,34,37,40,42,52,53,56,57,61,62,63,64,77,78,79,80,81,82){ Need ($e[2] -eq $case.worker) 'worker pid' }
                if($code -eq 29) {
                    Need ($e[4] -gt $latestGeneration) 'late or duplicate generation'
                    $latestGeneration=$e[4]
                    $starts++
                }
                if($code -eq 40){$submits++}
                if($code -eq 52){Need ($e[4] -eq 0 -and $e[5] -eq 0 -and $e[6] -eq 0) 'allocations or underrun'}
                if($code -eq 64){Need ($e[4] -eq 0 -and $e[5] -eq 0 -and $e[6] -gt 0) 'pitch callback or starvation'}
                if($code -eq 53){
                    $terminal++
                    Need ($e[4] -le $e[5] -and $e[6] -in 5,7) 'abnormal terminal state'
                }
                if($marks.Contains($code)){
                    if ($releaseCross -or $releaseMax -or $handover -or $r.Case -eq 'seek') {
                        Need ($code -notin 14,21,22) 'duplicate plan handoff'
                    }
                    Need ($item.test -eq 'gesture' -or $code -notin 2,20,24,29,30,33,34,35,36,37,40,42,52,53,61,62,77,78,79,80,81,82) "duplicate $code"
                } else { $marks[$code]=$e }
            }
            if ($opening) { $null=Read-OpeningTrace $item $hz }
            if ($r.Case -ceq 'output-owner') {
                Need ($marks.Contains(46) -and $marks.Contains(56) -and !$marks.Contains(57) -and
                    $marks[56][6] -gt 0) 'output not freshly opened and parked'
            }
            if ($r.Case -ceq 'bound-stop') {
                Need ($r.StartupDevice -ceq 'DX2') 'wrong bound-output policy'
                if ($item.name -ceq 'bound-cancel') {
                    Need ($item.test -ceq 'interruption' -and $marks.Contains(57) -and
                        !$marks.Contains(56) -and !$marks.Contains(46) -and $marks.Contains(36) -and
                        $marks.Contains(153) -and $marks.Contains(154) -and
                        $marks[36][1] -le $marks[153][1] -and $marks[153][1] -le $item.trigger -and
                        $item.trigger -le $marks[154][1]) 'missing bound cancellation or released to idle'
                    foreach ($step in 153,154) {
                        Need ($marks[$step][2] -eq $case.worker -and !$marks[$step][4] -and
                            !$marks[$step][5] -and !$marks[$step][6] -and
                            @($events | Where-Object { $_[3] -eq $step }).Count -eq 1) 'bound output ran or failed to close'
                    }
                } else {
                    Need ($marks.Contains(46) -and $marks.Contains(56) -and !$marks.Contains(57)) 'canceled output was reused'
                }
            }
            if ($r.Case -ceq 'lease') {
                Need ($r.StartupDevice -ceq 'DX2' -and $item.test -ceq 'startup' -and
                    $marks.Contains(52) -and $marks.Contains(29) -and $marks.Contains(56) -and
                    $marks[56][6] -gt 0 -and $marks[56][1] -le $marks[52][1] -and
                    ($marks.Contains(57) -xor $marks.Contains(46))) 'missing output transfer'
                foreach ($step in 46,56,57,58,150,151,152) {
                    $entries=@($events | Where-Object { $_[3] -eq $step })
                    Need ($entries.Count -le 1 -and (!$entries.Count -or $entries[0][2] -eq $case.worker)) 'duplicate or unrelated lease record'
                }
                if ($marks.Contains(57)) {
                    Need ($marks[57][4] -eq 1 -and $marks[57][5] -eq 1 -and $marks[57][6] -ge 0 -and
                        $marks[57][6] -lt 5000 -and $marks[57][1] -lt $marks[29][1] -and !$marks.Contains(58) -and
                        !$marks.Contains(150)) 'expired or released connection checked out'
                }
                if ($item.name -ceq 'slow-cleanup') {
                    Need ($marks.Contains(46) -and $marks.Contains(151) -and $marks.Contains(152) -and
                        $marks.Contains(58) -and $marks.Contains(150) -and $marks[56][1] -le $marks[151][1] -and
                        $marks[151][1] -lt $marks[58][1] -and $marks[58][4] -eq 1 -and $marks[58][5] -ge 5000 -and
                        $marks[58][1] -le $marks[150][1] -and $marks[150][5] -eq 0 -and
                        $marks[150][1] -lt $marks[152][1] -and $marks[152][1] -le $marks[52][1]) 'late or failed asynchronous Free'
                }
                elseif ($item.name -ceq 'after-cleanup') { Need ($marks.Contains(46)) 'expired output not reopened' }
                elseif ($item.name -cne 'race') { Need ($marks.Contains(57)) 'missing required lease reuse' }
                else {
                    # Expiry and Free can straddle the idle/request trace boundary.
                    # An open alone is not proof the previous connection was released.
                    $raceWait=@($run.Rows.data | Where-Object { $_.test -ceq 'idle' -and $_.serial -eq $id })
                    $previous=@($run.Rows.data | Where-Object { $_.test -ceq 'startup' -and $_.serial -eq ($id-1) })
                    Need ($raceWait.Count -eq 1 -and $raceWait[0].wait -eq 4960 -and $item.wait -eq 4960 -and
                        $previous.Count -eq 1 -and $previous[0].name -ceq 'replay') 'missing deadline race interval'
                    $parked=@($previous[0].marks | Where-Object { $_[3] -eq 56 })
                    $lastSlot=$previous[0].marks[-1][0]
                    foreach ($idleMark in $raceWait[0].marks) {
                        Need ($idleMark.Count -eq 8 -and $idleMark[2] -eq $case.worker -and $idleMark[7] -eq ($id-1) -and
                            $idleMark[0] -eq (++$lastSlot) -and $idleMark[3] -in 58,150) 'unrelated or missing idle expiry'
                    }
                    Need ($events[0][0] -eq $lastSlot + 1) 'gap between idle and racing command'
                    $transfer=@(($raceWait[0].marks + $events) | Where-Object { $_[3] -in 58,150,46,57 })
                    if ($marks.Contains(57)) {
                        Need ($transfer.Count -eq 1) 'idle expiry raced successful checkout'
                    } else {
                        Need ($transfer.Count -eq 3 -and $transfer[0][3] -eq 58 -and $transfer[1][3] -eq 150 -and
                            $transfer[2][3] -eq 46 -and $parked.Count -eq 1 -and $transfer[0][4] -eq 1 -and
                            $transfer[0][5] -ge 5000 -and $transfer[0][6] -eq $parked[0][6] -and
                            $transfer[1][4] -ge $transfer[0][5] -and $transfer[1][5] -eq 0 -and
                            $parked[0][1] -le $transfer[0][1] -and $transfer[0][1] -le $transfer[1][1] -and
                            $transfer[1][1] -le $transfer[2][1]) 'missing, late or failed Free at racing open'
                    }
                }
                if ($item.name -ceq 'cross-deadline') {
                    Need ($marks[57][6] + ($item.stop-$marks[57][1])/$hzMs -gt 5000) 'did not cross the old deadline'
                }
            }
            if ($supply) {
                $lastMark = if ($r.Subject.SupplyScript -ceq '2C39F90831886D5B7338AFE0ABA7FCC0AF47663FBB2779AE61EE851368F074E9') {87} else {88}
                if ($lastMark -eq 87) { Need (!$marks.Contains(88)) 'unexpected batch counters' }
                foreach ($step in 83..$lastMark) {
                    Need (@($events | Where-Object { $_[3] -eq $step }).Count -eq 8) "supply stage $step"
                }
            }
            if($r.Case -eq 'slots'){
                Need ($case.spec.Tracks -eq 16 -and $case.spec.Density -eq 16000 -and $case.spec.Seconds -eq 18 -and
                    $starts -eq 1 -and $marks.Contains(33)) 'slot test identity'
                if ($item.name -in 'slot-cancel','slot-resume') {
                    Need ($marks.Contains(77) -and !$marks[77][4] -and $marks[77][5] -gt 0) 'never blocked the initial slot'
                    $holdAt=[Math]::Max([long]$marks[77][1],[long]$marks[33][1])
                } else { Need (!$marks.Contains(77)) 'unexpected slot hold' }
                if ($item.name -eq 'slot-cancel') {
                    Need ($item.test -eq 'interruption' -and $item.locked -and !$marks.Contains(34) -and
                        (@($events | Where-Object { $_[3] -eq 25 -and $_[4] -ge 2*$marks[30][4] -and $_[1] -le $item.trigger }).Count -gt 0) -and
                        $marks.Contains(80) -and $marks.Contains(81) -and $marks.Contains(82) -and
                        !$marks.Contains(78) -and !$marks.Contains(79) -and ($item.trigger-$holdAt) -ge 100*$hzMs -and
                        $marks[80][1] -ge $item.trigger -and !$marks[80][4] -and $marks[81][1] -ge $marks[80][1] -and
                        $marks[81][4] -eq $marks[29][4] -and $marks[82][4] -eq $marks[29][4] -and
                        ($item.release-$marks[81][1]) -ge 100*$hzMs -and $marks[82][1] -ge $item.release -and
                        $item.endStop -ge $marks[82][1]) 'cancel or late response failure'
                } else {
                    Need ($item.test -eq 'startup' -and !$marks.Contains(80) -and !$marks.Contains(81) -and
                        !$marks.Contains(82)) 'unexpected interruption'
                    if ($item.name -eq 'cold') {
                        Need (!$marks.Contains(78) -and !$marks.Contains(79) -and !$item.limitMs) 'unexpected initial hit'
                    } else {
                        Need ($item.limitMs -eq 2000 -and $item.Hits -eq 16 -and $item.Bound -eq 16 -and !$item.Span -and
                            $marks.Contains(78) -and $marks.Contains(79) -and
                            $marks[78][4] -eq 0 -and $marks[79][5] -gt 0 -and $marks[78][1] -le $marks[79][1] -and
                            $marks[79][1] -le $marks[34][1]) 'did not prime from the first hot slot'
                        if ($item.name -eq 'slot-resume') {
                            Need (($marks[78][1]-$holdAt) -ge 100*$hzMs) 'hot reader not held'
                        }
                    }
                }
            }
            if($item.test -eq 'interruption') {
                Need ($item.editable -and $events.Count -gt 0 -and !$marks.Contains(37) -and !$submits) 'interruption delivered or left locked'
                if($item.name -in 'cancel','fault'){
                    Need ($marks.Contains(55) -and $marks.Contains(25) -and $marks[25][4] -eq 12000 -and
                        !$marks.Contains(34) -and $marks[55][1] -le $item.trigger) 'missing actual stalled prefix'
                }
                continue
            }
            if($item.test -eq 'gesture') {
                $required=if(!$item.success){0}elseif($item.action -in 'key-swap','key-tail'){2}else{1}
                Need ($submits -eq $required -and $terminal -eq $required -and
                    @($events | Where-Object {$_[3] -eq 52}).Count -eq $required) 'cancellation or gesture mismatch'
                $releases=if (!$required){0}elseif ($item.action -eq 'key-tail'){2}else{1}
                Need (@($events | Where-Object {$_[3] -eq 47}).Count -eq $releases) 'physical gate count'
                continue
            }
            if($item.test -eq 'pitch') {
                $requestedPitch=if ($item.Contains('pitch')) { $item.pitch } else { 60 }
                # The one short press in the key sequence can be released
                # before takeover. All other cases wait for a real copy.
                $short=$r.Case -eq 'pitch' -and $item.serial -eq 4
                $expectedKey=if ($r.Case -eq 'pitch') {
                    switch ($item.serial) { 4 {64} 5 {66} 7 {68} default {60} }
                } else { 60 }
                Need ($item.Contains('quick') -and $item.Contains('release') -and $item.Contains('down') -and
                    $item.Contains('returned') -and $item.quick -is [bool] -and $item.quick -eq $short -and
                    $requestedPitch -eq $expectedKey -and $item.down -gt 0 -and
                    $item.returned -ge $item.down -and $item.release -ge $item.returned) 'pitch action or input order'
                Need ($marks.Contains(61) -and $marks[61][4] -eq $requestedPitch -and $marks[61][5] -eq 80 -and
                    $marks[61][6] -gt 0 -and $marks[61][1] -ge $item.down -and
                    $marks.Contains(63) -and $marks[63][1] -ge $marks[61][1] -and $marks[63][1] -ge $item.release -and
                    ($short -or $marks.Contains(62)) -and
                    (!$marks.Contains(60) -or ($marks[60][4] -eq $top.voices -and $marks[60][5] -eq $top.volumeDb)) -and
                    (!$marks.Contains(62) -or ($marks[62][1] -ge $marks[61][1] -and
                        ($short -or $marks[62][1] -le $item.release) -and
                        $marks[62][4] -gt 0 -and $marks[62][4] -le $marks[62][5]))) 'pitch lifetime'
                continue
            }
            # In the uncorrected series an accepted short key could disappear.
            # Keep the row as a non-delivery, never enter zero in the timing sample.
            if ($stages -and $id -in 1,2,3,4,9,10) {
                $cursor=$item.released
                foreach ($step in @(70)+(93..101)+@(47,71)) {
                    Need ($marks.Contains($step) -and $marks[$step][1] -ge $cursor -and
                        $marks[$step][1] -le $item.end) "missing or out-of-order replacement stage $step"
                    $cursor=$marks[$step][1]
                }
                Need ($marks[95][4] -gt 0 -and $marks[99][4] -gt 0 -and $marks[99][4] -eq $marks[100][4] -and
                    $marks[101][4] -eq $marks[47][4] -and $marks[70][5] -eq $marks[47][4] -and
                    $marks[70][6] -eq $item.gate.FinalGateLengthTicks) 'wrong replacement file or frontier'
            }
            if ($handoff -and $id -in 1..4) {
                # This fixture has a single Gate End per held key, no renewal.
                # The Worker can consume ApplyPlan on either side of t91/92;
                # t71, unlike t47, must wait for both the reentry and its ACK.
                Need ($item.test -ceq 'audition' -and $starts -eq 1 -and $item.released -gt 0 -and
                    $null -ne $item.gate -and $item.gate.FinalGateLengthTicks -eq @(100,1000,1000,1000)[$id-1]) 'missing dedicated gate'
                foreach ($step in 65,66,67,70,71,47,52,53) {
                    Need (@($events | Where-Object { $_[3] -eq $step }).Count -eq 1) "dedicated handoff count $step"
                }
                Need ($marks[70][2] -eq $case.pid -and $marks[71][2] -eq $case.pid -and $marks[47][2] -eq $case.worker -and
                    $marks[70][4] -eq $item.gate.ConsumedFrameAtGateEnd -and $marks[47][4] -eq $item.gate.ProducerFrontierFrame -and
                    $item.gate.QueuedLatencyFrameCount -eq $marks[47][4]-$marks[70][4] -and
                    $item.released -le $marks[70][1] -and $marks[70][1] -le $marks[47][1] -and
                    $marks[47][1] -le $marks[71][1] -and $marks[71][1] -le $marks[52][1] -and
                    $marks[52][1] -le $marks[53][1]) 'invalid held replacement or cleanup'
            }
            if($item.test -eq 'audition' -and $starts -eq 0) {
                Need (!$submits -and $item.name.EndsWith('-short') -and !$marks.Contains(73) -and !$marks.Contains(65)) 'lost audition'
                continue
            }
            Need ($starts -eq 1 -and $submits -eq 1 -and $terminal -eq 1 -and $marks.Contains(52)) 'missing lifetime'
            if(!$r.Minimal) {
                foreach($n in 20,30,33,34,35,36,37){ Need ($marks.Contains($n)) "missing $n" }
                Need ($marks[20][4] -eq $marks[29][4] -and $marks[29][1] -le $marks[37][1] -and
                    $marks[37][1] -le $marks[40][1]) 'clock or generation mismatch'
            }
            $isMain=$item.test -eq 'startup'
            if($isMain) {
                Check-ProcessCounters $item
                Need ($item.Contains('work') -eq $r.Contains('WorkPoints')) 'desktop diagnostic witness'
                if ($item.Contains('work')) { Check-Work $item }
                $releasePoints=$releaseMax -or $r['WorkPoints'] -ceq 'desktop-release-1'
                foreach ($witness in 'retiring','unlocked','inputStart','dispatch') {
                    Need ($item.Contains($witness) -eq $releasePoints) 'release witness'
                }
                if ($releasePoints) {
                    if ($releaseMax) {
                        Need ($null -eq $top.bank -and $case.spec.Tracks -eq 16 -and $case.spec.Density -eq 1600 -and
                            $case.spec.Seconds -eq 4 -and !$item.stop -and !$item.Span -and !$item.wait -and
                            $item.Bound -eq 16 -and $item.Hits -eq 16*$sessions) 'wrong max-buffer release fixture'
                    }
                    if ($r.Case -ceq 'cross') {
                        $layout=[int][Math]::Floor($sessions/2)
                        if ($run.Index % 2) { $layout=3-$layout }
                        Need ($sessions -lt 8 -and $layoutCount -eq 1+[Math]::Floor($sessions/2) -and
                            $case.spec.Tracks -eq @(16,400,400,16)[$layout] -and
                            $case.spec.Density -eq @(1600,16000,1600,16000)[$layout] -and
                            $case.spec.Seconds -eq 18 -and !$item.stop -and !$item.Span -and
                            $item.Bound -eq 16 -and $item.Hits -eq 16*($sessions%2)) 'wrong release comparison layout'
                    }
                    # The first Completed snapshot precedes device teardown. Stopping can
                    # race the final t53 receipt; only unlock must wait for that receipt.
                    Need ($item.retiring -is [long] -and $item.unlocked -is [long] -and
                        $item.retiring -ge $item.observed -and $item.retiring -ge $marks[40][1] -and
                        (!$item.stop -or $item.retiring -ge $item.stop) -and
                        $item.unlocked -ge $marks[53][1] -and
                        $item.retiring -le $item.unlocked -and $item.unlocked -le $item.end) 'release order'
                    Need ($item.inputStart -is [long] -and $item.inputStart -ge $item.returned -and
                        $item.inputStart -le $item.input -and $item.dispatch -is [array] -and
                        $item.dispatch.Count -le 512) 'input marker order'
                    $lastDispatch=$item.returned
                    foreach ($op in $item.dispatch) {
                        Need ($op -is [System.Collections.IDictionary] -and $op.Count -eq 3 -and
                            $op['Priority'] -is [long] -and $op.Priority -ge 1 -and $op.Priority -le 10 -and
                            $op['Start'] -is [long] -and $op['End'] -is [long] -and
                            $op.Start -ge $lastDispatch -and $op.End -ge $op.Start -and $op.End -le $item.inputStart) 'unpaired Dispatcher interval'
                        $lastDispatch=$op.End
                    }
                }
                Need ($marks.Contains(2) -and $item.spec.Tracks -eq $case.spec.Tracks -and $item.spec.Density -eq $case.spec.Density -and $item.spec.Seconds -eq $case.spec.Seconds) 'no Play or wrong layout'
                $t=$marks[2][1]
                if(!$r.Minimal) {
                    if ($r.Case -eq 'seek' -or $releaseCross -or $releaseMax -or $handover) {
                        $last=$t
                        foreach ($step in 14,21,22,20) {
                            Need ($marks.Contains($step) -and $marks[$step][2] -eq $case.pid -and
                                $marks[$step][1] -ge $last -and $marks[$step][1] -le $item.end) 'missing or invalid plan handoff'
                            $last=$marks[$step][1]
                        }
                    }
                    if ($handover) {
                        if ($uiDetail) {
                            Need ($marks.Contains(3) -and $marks.Contains(102) -and $marks.Contains(132) -and $marks.Contains(133) -and
                                $marks[133][1] -ge $marks[132][1] -and $marks[132][1] -ge $marks[102][1] -and
                                $marks[133][1] -le $marks[103][1] -and $marks[133][6] -gt 0 -and
                                $marks[3][4] -eq $marks[102][5] -and $marks[102][5] -eq $marks[133][6] -and
                                $marks[14][5] -gt 0 -and $marks[14][4] -ge 0 -and $marks[102][4] -ge $marks[14][4]) 'invalid UI handoff'
                            $uiStart=$marks[3][1]
                            $completed=0
                            foreach ($op in $events) {
                                if ($op[3] -notin 131,132) { continue }
                                if ($op[3] -eq 132 -and $marks[133][5] -eq 0) {
                                    Need ($op[4] -eq 0 -and $op[5] -eq 0 -and $op[6] -eq 0) 'invalid inline UI handoff'
                                    continue
                                }
                                Need ($op[4] -ge $uiStart -and ($op[5] -eq 0 -or ($op[5] -ge $marks[3][1] -and
                                    $op[5] -le $op[4])) -and $op[4] -le $op[1] -and $op[6] -in 1..10 -and
                                    $op[4] -le $marks[102][1]) 'invalid UI operation'
                                if ($op[3] -eq 131) {
                                    Need ($op[1] -le $marks[102][1]) 'invalid completed UI operation'
                                    $uiStart=$op[1]
                                    ++$completed
                                }
                            }
                            Need ($marks[133][4] -eq $completed -and $completed -le 1024 -and
                                $marks[133][5] -in 0..16) 'invalid UI count'
                        }
                        $last=$marks[14][1]
                        $steps=@(102..112)+@(21)
                        if ($spanDetail) { $steps+=@(122..130) }
                        $steps+=113
                        if ($r.Case -ceq 'quota' -and $id -le 2) {
                            foreach ($step in 114..121) { Need (!$marks.Contains($step)) 'unexpected disabled staging' }
                        } else {
                            $steps+=@(114..121)
                        }
                        foreach ($step in $steps+@(22,23,20)) {
                            Need ($marks.Contains($step) -and $marks[$step][2] -eq $case.pid -and
                                $marks[$step][1] -ge $last) "missing or out-of-order preparation step $step"
                            $last=$marks[$step][1]
                        }
                        if ($marks.Contains(121)) {
                            Need ($marks[121][4] -eq $item.Hits) 'wrong direct read count'
                        }
                        if ($spanDetail) {
                            Need ($marks[130][4] -eq [int]$item.Span) 'wrong span hit'
                            foreach ($column in 4..6) {
                                if ($keyWork) {
                                    Need ($marks[123][$column] -ge 0 -and $marks[124][$column] -ge $marks[123][$column]) 'key work decreased'
                                } else {
                                    Need ($marks[123][$column] -eq 0 -and $marks[124][$column] -eq 0) 'unexpected key work'
                                }
                            }
                        }
                    }
                    Need ($marks[30][4] -eq $item.hz -and $marks[30][5] -eq $item.total -and $marks[36][4] -eq $item.buffer) 'wrong negotiated format'
                }
                if(!$item.limitMs){Need ($marks[53][4] -eq $item.total -and $marks[53][6] -eq 5) 'wrong final frame count'}
                Need ($item.Bound -ge 0 -and $item.Hits -ge 0 -and $item.Hits -le $item.Bound) 'cache count'
                switch ($r.Case) {
                    'auto-repeat' {
                        $whole=$id -in 1,10
                        $expectedHits=if ($id -eq 1) {0} else {16}
                        Need ($item.spec.Seconds -eq 4 -and $item.spec.Tracks -eq 16 -and $item.spec.Density -eq 400 -and
                            $case.input -clike 'in-memory-v1-*' -and $item.from -eq 0 -and $item.revision -eq 0 -and
                            $item.total -eq 4*$item.hz -and $item.wait -eq 0 -and $marks[53][5] -eq $item.total -and
                            $item.Hits -eq $expectedHits -and $item.Bound -eq 16 -and $item.Span -eq ($id -gt 1) -and
                            $null -eq $item.producer) 'wrong Auto replay coverage'
                        if ($whole) {
                            Need (!$item.limitMs -and $marks[53][6] -eq 5 -and $marks[53][4] -eq $item.total) 'truncated Auto replay'
                        } else {
                            Need ($item.limitMs -eq 400 -and $marks[53][6] -eq 7 -and
                                $marks[53][4] -ge $item.position -and $marks[53][4] -lt $item.total) 'wrong Auto replay stop'
                        }
                    }
                    {$_ -in 'long','long-clock'} {
                        Need (!$item.Span -and $item.Bound -eq 16 -and $marks[53][5] -eq $item.total) 'wrong long coverage'
                        if ($id -eq 1) {
                            Need (!$item.limitMs -and $item.producer.EmittedRecordCount -eq 192032) 'incomplete long cold'
                        } else {
                            Need ($item.limitMs -eq 2000 -and $item.Hits -eq 16 -and $item.producer.EmittedRecordCount -eq 0 -and
                                $marks[53][6] -eq 7 -and $marks[53][4] -ge $item.position -and
                                $marks[53][4] -lt $item.total) 'incomplete long replay'
                        }
                    }
                    'edit' {
                        Need ($item.revision -eq $id -and $item.from -eq 0) 'wrong edit revision'
                    }
                    'seek' {
                        Need ($item.from -eq @(18000,18000,28000,35200)[$id-1] -and
                            $item.revision -eq 0) 'wrong seek'
                    }
                    'quota' {
                        Need ($item.revision -eq @(0,0,0,1,1,2)[$id-1] -and
                            $item.Hits -eq @(0,0,0,15,16,16)[$id-1] -and
                            $item.Bound -eq @(0,0,16,16,16,16)[$id-1] -and
                            $null -ne $item.producer -and
                            $item.producer.EmittedRecordCount -eq @(3232,3232,3232,204,0,0)[$id-1]) 'wrong cache coverage'
                    }
                    'change' {
                        Need ($item.revision -eq ($id-1)) 'wrong change revision'
                        $expectedHits=if($id -in 1,10,11){0}elseif($id -in 2,4,6,8){15}else{16}
                        Need ($item.Hits -eq $expectedHits -and $item.Bound -eq 16 -and !$item.Span) 'wrong affected track count'
                        if ($expectedHits -eq 16) {
                            Need ($item.producer.EmittedRecordCount -eq 0) 'unexpected post-undo transfer'
                        }
                        if ($id -ge 10) {
                            $length = if ($id -eq 11) { 2 } else { 1 }
                            Need ($item.from -eq 18000 -and $item.total -eq $length*$item.hz -and
                                !$item.limitMs) 'wrong project end'
                        } else {
                            Need ($item.from -eq 0 -and $item.total -eq 18*$item.hz) 'wrong change length'
                        }
                    }
                }
                $hot=($item.Span -or ($item.Hits -gt 0 -and $item.Hits -eq $item.Bound))
                Need ($item.revision -ge 0 -and $item.from -ge 0 -and $item.total -gt 0 -and
                    $item.wait -ge 0 -and $item.limitMs -ge 0) 'invalid range'
                if ($item.limitMs) {
                    Need ($item.stop -gt $t -and $item.end -ge $item.stop -and
                        $item.position -ge [math]::Floor($item.limitMs*$item.hz/1000.0)) 'invalid manual stop'
                } else { Need (!$item.stop) 'unexpected manual stop' }
                if ($r.Case -in 'slots','quick','cross','long','long-clock','clock','main') {
                    Need ($item.from -eq 0 -and !$item.revision -and
                        $item.total -eq $case.spec.Seconds*$item.hz) 'wrong timeline'
                    if ($item.name -eq 'cold') { Need (!$hot -and !$item.Hits) 'not cold' }
                    else { Need $hot 'incomplete hot replay' }
                }
                if ($hot -and $null -ne $item.producer) { Need (!$item.producer.EmittedRecordCount) 'hot transferred events' }
                $from=$item.from; $rate=$item.hz; $buffer=$item.buffer
            } else {
                Need (!$r.Minimal -and !$item.failure) 'no audition trace'
                if ($handoff -and $id -in 1,2,4) {
                    Need ($marks.Contains(91) -and $marks.Contains(92) -and $marks.Contains(70) -and $marks.Contains(71) -and
                        $marks.Contains(65) -and $marks[91][4] -eq $marks[70][6] -and $marks[92][4] -eq 4 -and !$marks[92][5] -and
                        $marks[70][1] -le $marks[91][1] -and $marks[91][1] -le $marks[92][1] -and
                        $marks[92][1] -le $marks[71][1] -and $marks[71][1] -le $marks[52][1] -and
                        $marks[53][6] -eq 7 -and $marks[53][4] -lt $marks[53][5]) 'missing interrupted replacement handoff'
                } elseif ($handoff -and $id -eq 3) {
                    Need ($marks.Contains(65) -and $marks.Contains(71) -and $marks[53][6] -eq 5 -and
                        $marks[53][4] -eq $marks[53][5]) 'held handoff successor did not complete'
                }
                if($r.Case -eq 'auditions' -or $item.Contains('keyboardSub')) {
                    Need ($item.keyboardSub -eq ($item.name -eq 'P2-sub')) 'wrong keyboard target'
                }
                $t=$item.pressed; $from=$null; $rate=$marks[30][4]; $buffer=$marks[36][4]; $hot=$false
                # Renewal publishes its own boundary before the user's release.
                # Only the actual Gate End frontier is eligible as t47/t48.
                if ($item.released) {
                    $frontier=$item.gate.ProducerFrontierFrame
                    $null=$marks.Remove(47)
                    $null=$marks.Remove(48)
                    foreach ($p in $events) {
                        if ($p[1] -lt $item.released) { continue }
                        if ($p[3] -eq 47 -and $p[4] -eq $frontier) {
                            Need (!$marks.Contains(47) -and $p[2] -eq $case.worker) 'invalid release publication'
                            $marks[47]=$p
                        }
                        if ($p[3] -eq 48 -and $p[6] -eq $frontier) {
                            Need (!$marks.Contains(48) -and $p[2] -eq $case.worker) 'invalid release callback'
                            $marks[48]=$p
                        }
                    }
                    Need ($marks.Contains(47) -and $frontier -ge $item.gate.ConsumedFrameAtGateEnd) 'missing release frontier'
                    Need ($item.gate.ConsumedFrameAtGateEnd -ge 0 -and
                        $item.gate.QueuedLatencyFrameCount -eq $frontier-$item.gate.ConsumedFrameAtGateEnd) 'invalid release queue'
                    # Optional in historical labs. If supplied, t70/t71 attest
                    # this physical release, never a preceding renewal.
                    if ($marks.Contains(70) -or $marks.Contains(71)) {
                        Need ($marks.Contains(70) -and $marks.Contains(71) -and
                            $marks[70][2] -eq $case.pid -and $marks[71][2] -eq $case.pid -and
                            $item.released -le $marks[70][1] -and $marks[70][1] -le $marks[47][1] -and
                            $marks[47][1] -le $marks[71][1] -and $marks[71][1] -le $item.end -and
                            $marks[70][4] -eq $item.gate.ConsumedFrameAtGateEnd -and
                            $marks[70][5] -eq $frontier -and $marks[71][5] -eq $frontier -and
                            $marks[70][6] -eq $item.gate.FinalGateLengthTicks -and
                            $marks[71][6] -eq $item.gate.FinalGateLengthTicks) 'invalid release stage order or identity'
                    }
                    Need ($marks.Contains(48) -eq ($marks[53][4] -gt $frontier)) 'missing release delivery'
                    if ($marks.Contains(48)) {
                        Need ($marks[48][1] -ge $marks[47][1] -and $marks[48][5] -gt 0 -and
                            $marks[48][4]+$marks[48][5] -gt $frontier) 'premature release delivery'
                        # First callback after replacement must contain the frontier, not just
                        # report an arbitrary later position. This is content, not device padding.
                        Need ($marks[48][4] -ge 0 -and $marks[48][4] -le $frontier -and
                            $marks[48][4]+$marks[48][5] -le $marks[53][4] -and
                            $marks[48][1] -le $marks[52][1]) 'release callback missed boundary'
                    }
                }
                if ($marks.Contains(65) -and $item.name.StartsWith("P2")) {
                    Need ($marks.Contains(67) -and $marks.Contains(66) -and $marks.Contains(70) -and $marks.Contains(71) -and
                        $marks[65][4] -eq $marks[66][4] -and $marks[66][4] -eq $marks[67][4] -and
                        $marks[65][5] -eq $marks[66][5] -and $marks[66][5] -eq $marks[67][5] -and
                        $marks[70][6] -eq $marks[71][6] -and $marks[70][6] -eq $item.gate.FinalGateLengthTicks -and
                        $marks[70][5] -eq $marks[71][5] -and $marks[70][5] -eq $item.gate.ProducerFrontierFrame) 'gesture identity or frontier'
                    # This fixture, unlike the product, always uses TPQN 1000 and BPM 120.
                    $length=[math]::Max([long]1,[long][math]::Round(($marks[66][6]-$marks[67][6])/5000.0,0,[MidpointRounding]::AwayFromZero))
                    Need ($length -eq $marks[70][6]) 'duration includes device or queue'
                }
                if ($marks.Contains(73)) {
                    Need ($marks.Contains(75) -and $marks[73][4] -eq $marks[75][4]) 'selector request mismatch'
                    if ($item.name -ne 'P4-auto') {
                        Need ($marks.Contains(74) -and $marks[74][4] -eq $marks[75][4]) 'selector missing release'
                    }
                }
            }
            $fs=$marks[40]
            Need ($rate -eq $devices[0].SampleRate -and $fs[4] -ge $fs[5] -and
                $fs[5] -gt 0 -and $fs[6] -ge 0 -and $fs[1] -ge $t -and $fs[1] -le $item.end -and
                $marks[29][1] -ge $t -and $fs[1] -le $marks[53][1]) 'invalid first submission'
            if ($marks.Contains(42)) {
                Need ($marks[42][1] -ge $fs[1] -and $marks[42][4] -le $marks[42][1] -and
                    $marks[42][5] -gt $fs[6] -and $marks[42][6] -ge $marks[42][5]) 'invalid endpoint observation'
            }
            # Crossing with a callback is not proof of sufficient PCM or MIDI.
            # Publication is traced just after the seqlock commit. Never demand
            # that the reader has decoded the entire window at the same time.
            $prefix=$null; $meets=$null
            if(!$r.Minimal) {
                $ring=$marks[33]; $pcm=$marks[34]; $total=$marks[30][5]
                Need ($ring[4] -gt 0 -and $ring[5] -ge 1 -and $ring[5] -le $ring[4] -and
                    $pcm[4] -ge [math]::Min([long]$ring[5],[long]$total) -and $pcm[4] -le $ring[4] -and
                    $ring[1] -le $pcm[1] -and $pcm[1] -le $marks[37][1]) 'insufficient prefill'
                if($isMain){
                    Need ($marks.Contains(24) -eq ($null -ne $item.producer)) 'missing rolling producer'
                    if($marks.Contains(24)){
                        # Snapshot fields are read separately. Reject missing or
                        # invalid counts but don't compare counters as if atomic.
                        foreach ($name in 'QueriedWindowCount','FullySuppressedWindowCount','EmittedRecordCount') {
                            $snapshot=$item.producer
                            Need ($snapshot.Contains($name) -and ($snapshot[$name] -is [long] -or $snapshot[$name] -is [int]) -and
                                $snapshot[$name] -ge 0) "invalid producer counter $name"
                        }
                        $demand=$marks[24]
                        $goal=[math]::Min([long]$rate*2,[long]$total)
                        Need ($demand[4] -eq $goal -and $demand[5] -eq $total -and !$item.producer.IsFaulted) 'startup watermarks'
                        # The producer is single-writer. Verify the measured part of its
                        # continuous prefix, not just one matching high watermark at the end.
                        Need ($demand[1] -ge $t -and $demand[1] -le $marks[37][1]) 'invalid first demand time'
                        $slice=[long][math]::Max(1.0,[math]::Floor($rate/4.0))
                        $previousTime=$demand[1]; $previousFrame=0L; $records=0L
                        foreach($commit in $events) {
                            if($commit[3] -ne 25) { continue }
                            Need ($commit[1] -ge $previousTime -and $commit[1] -le $item.end -and
                                $commit[4] -eq [math]::Min([long]$total,[long]($previousFrame+$slice)) -and
                                $commit[5] -ge $records -and (!$hot -or !$commit[5]) -and
                                $commit[6] -eq [long]($previousFrame -eq $total)) 'invalid startup publication sequence'
                            $previousTime=$commit[1]; $previousFrame=$commit[4]; $records=$commit[5]
                            if($previousFrame -ge $goal -and ($goal -lt $total -or $commit[6])){
                                $prefix=$commit[1]; break
                            }
                        }
                        if ($marks.Contains(27)) {
                            Need ($marks[27][1] -ge $demand[1] -and $marks[27][1] -le $item.end -and
                                $marks[27][4] -gt 0 -and $marks[27][4] -le $total) 'invalid initial visibility'
                        }
                        Need ($null -ne $prefix) 'no published prefix'
                        $meets=$prefix -le $marks[37][1]
                        # Only the intentional old (protocol 9) repro permits
                        # premature startup. Report it explicitly, never as D1.
                        Need ($meets -or ($top.protocol -eq 9 -and $r.Case -eq 'barrier')) 'started before prefix'
                        if($r.Case -eq 'barrier' -and $meets){
                            Need ($marks.Contains(55) -and $marks[55][1] -lt $prefix -and
                                $commit[4] -eq $goal -and
                                !($events | Where-Object { $_[3] -eq 25 -and $_[4] -gt $goal -and $_[1] -lt $fs[1] })) 'unproven startup barrier'
                        }
                    }
                }
            }
            $sessions++
            $out=[ordered]@{Case=$r.Case; Round=$run.Index; Serial=$item.serial; Name=$item.name; Tracks=$case.spec.Tracks; Density=$case.spec.Density; From=$from
                SupplyScript=$r.Subject['SupplyScript']; Input=$case.input; Hz=$rate; Buffer=$buffer; Hot=$hot; Device=$devices[0].token; Ahead=$r.Ahead; Request=$r.Request
                WorkPoints=$r['WorkPoints']; WorkTier=$r['WorkTier']
                PlaybackShape=if ($isMain) {
                    @($item.revision,$item.total,$item.limitMs,$item.wait,$item.Span,$item.Hits,$item.Bound) -join ':'
                }
                ReadyPrefix=if ($prefix) { [math]::Round(($prefix-$t)/$hzMs,3) }; CorrectPrefix=$meets
                Before=[math]::Round(($t-$case.opened)/$hzMs,3)
                InputMs=if ($item.input) { [math]::Round(($item.input-$t)/$hzMs,3) }
                Returned=[math]::Round(($item.returned-$t)/$hzMs,3)
                Stop=if ($isMain -and $item.stop) { [math]::Round(($item.end-$item.stop)/$hzMs,3) }
                FirstOffset=$fs[6]; FirstContent=$fs[5]; FirstPadding=$fs[4]-$fs[5]
                PresentedAfter=if ($marks.Contains(42) -and $marks[42][4] -gt 0) { [math]::Round(([math]::Max([long]$fs[1],[long]$marks[42][4])-$t)/$hzMs,3) }
                Bank=($top.bank | ConvertTo-Json -Compress); Synth=$top.sample; Map=$top.sfz; Seconds=$case.spec.Seconds; Submit=[math]::Round(($fs[1]-$t)/$hzMs,3); Underruns=$marks[52][6]; CallbackBytes=$marks[52][4]; RenderBytes=$marks[52][5]}
            foreach($stage in 3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,42,43,44,45,46,47,48,49,50,54,55,56,57,58,59,65,66,67,68,69,70,71,73,74,75,76){
                $out["t$stage"]=if ($marks.Contains($stage)) { [math]::Round(($marks[$stage][1]-$t)/$hzMs,3) }
            }
            [pscustomobject]$out
        }
        Check-Schedule $r.Case $seen $rotated $run.Index
        $inputs=@($run.Rows.data | Where-Object test -ceq shortInput)
        if ($watch) {
            Need ($inputs.Count -eq 4 -and ($inputs.step -join ',') -ceq 'before,down,up,delivered') 'short gesture steps'
            $key=($run.Rows.data | Where-Object { $_.test -ceq 'audition' -and $_.name -ceq 'P2-short' })
            $t=$key.pressed
            $lost=0
            foreach ($sample in $inputs) {
                Need ($sample.serial -eq 3 -and $sample.name -ceq 'P2-short' -and $sample.at -ge $t -and $sample.at -le $key.end -and
                    $sample.losses -ge $lost -and $sample.lastLoss -le $sample.at -and
                    ($sample.lastLoss -gt 0) -eq ($sample.losses -gt 0) -and !$sample.fault -and $sample.workspace) 'short gesture lifetime'
                $t=$sample.at
                $lost=$sample.losses
            }
            Need (!$inputs[0].owned -and !$inputs[0].keyboard -and $inputs[0].canStart -and $inputs[1].owned -and
                $inputs[1].at -le $key.returned -and $inputs[2].at -ge $key.released -and $inputs[3].stages -contains 40 -and
                ($key.marks | Where-Object { $_[3] -eq 40 })[1] -le $inputs[3].at -and
                $key.gate.FinalGateLengthTicks -eq 100) 'short gesture delivery'
        } else { Need (!$inputs.Count) 'unexpected short gesture witness' }
        if ($r.Case -eq 'auto-repeat') { Need ($layoutCount -eq 1 -and $sessions -eq 10) 'incomplete Auto replay' }
        if ($r.Case -eq 'slots'){Need ($layoutCount -eq 1 -and $sessions -eq 3) 'incomplete slot run'}
        Check-Preparation $r $run $seen $hz
        Need ($id -gt 0 -and $sessions -gt 0) 'missing sample'
        if($r.Case -in 'cross','clock'){Need ($layoutCount -eq 4 -and $sessions -eq 8) 'incomplete cross'}
        if($r.Case -in 'long','long-clock'){
            Need ($case.spec.Seconds -eq 600 -and $case.spec.Tracks -eq 16 -and $case.spec.Density -eq 160 -and
                $layoutCount -eq 1 -and $sessions -eq 2) 'incomplete long input'
        }
        if($r.Case -in 'clock','long-clock'){
            $clocks=@($run.Rows.data | Where-Object { $_.test -eq 'clock' })
            $needed=if($r.Case -eq 'clock'){8}else{2}
            Need ($clocks.Count -eq $needed) 'missing clock samples'
            for($i=0;$i -lt $clocks.Count;$i++){
                $c=$clocks[$i]
                Need ($c.Contains('peaks') -eq $r.Contains('WorkPoints')) 'clock peak probe mismatch'
                if ($c.Contains('peaks')) {
                    $maxima=@($c.renderingMax,$c.inputMax,$c.timerMax,$c.poolMax,$c.postMax)
                    Need ($c.peaks.Count -eq 5) 'clock peak count'
                    for ($ch=0; $ch -lt 5; $ch++) {
                        $peak=$c.peaks[$ch]
                        foreach ($value in $peak) { Need ($value -is [long]) 'invalid peak record' }
                        $fields=if ($ch -eq 1) { 7 } else { 6 }
                        Need ($peak.Count -eq $fields -and $peak[0] -eq $ch+1 -and $peak[1] -ge $c.begin -and
                            $peak[2] -ge $peak[1] -and $peak[2] -le $c.end -and
                            $peak[3] -ge $c.pauseOrigin -and $peak[3] -le $c.pauseEnd -and
                            $peak[4] -ge 0 -and $peak[5] -ge 0 -and
                            ($ch -ne 1 -or ($peak[6] -ge $c.pauseOrigin -and $peak[6] -le $peak[3])) -and
                            [Math]::Abs(($peak[2]-$peak[1])/$hzMs-$maxima[$ch]) -lt 0.001) 'clock peak mismatch'
                    }
                }
                # Older short-clock reports without per-channel peak witnesses
                # do not have the complete interval counters.
                if ($r.Case -eq 'long-clock' -or $c.Contains('peaks')) {
                    $main=@($run.Rows.data | Where-Object { $_.test -eq 'startup' })[$i]
                    Need ($c.begin -ge $main.observed -and $c.begin -lt $main.end -and $c.end -ge $main.end -and
                        ($i+1 -ge $clocks.Count -or $c.end -lt $clocks[$i+1].begin)) 'wrong clock observation window'
                    $capturedCounts = @(0,0,0,0,0)
                    $peaks = @($c.renderingMax,$c.inputMax,$c.timerMax,$c.poolMax,$c.postMax)
                    Need ($c.longCounts.Count -eq 5 -and $c.pauseEnd -ge $c.pauseOrigin -and $c.pauseOrigin -ge 0 -and
                        $c.slow.Count -eq [Math]::Min(256.0, [double]($c.longCounts | Measure-Object -Sum).Sum)) 'missing long clock counts'
                    foreach ($outlier in $c.slow) {
                        Need ($outlier.Count -eq 6 -and $outlier[0] -in 1,2,3,4,5) 'unknown clock channel'
                        $ch=[int]$outlier[0]-1
                        $capturedCounts[$ch]++
                        Need ($outlier[3] -ge $c.pauseOrigin -and $outlier[3] -le $c.pauseEnd -and
                            ($outlier[2]-$outlier[1])/$hzMs -le $peaks[$ch]+0.001) 'inconsistent long clock sample'
                    }
                    for ($ch=0; $ch -lt 5; $ch++) {
                        Need ($c.longCounts[$ch] -is [long] -and $capturedCounts[$ch] -le $c.longCounts[$ch] -and
                            (($c.longCounts[$ch] -gt 0) -eq ($peaks[$ch] -gt 50))) 'inconsistent long clock counts'
                    }
                }
                Need ($c.serial -eq $i+1 -and $c.end -gt $c.begin -and $c.samples -gt 0 -and
                    $c.inputCount -gt 0 -and $c.count -ge $c.inputCount -and $c.slow.Count -le 256 -and
                    $c.timerMax -gt 0 -and $c.inputMax -ge 0 -and $c.postMax -ge 0 -and
                    $c.renderingMax -ge 0 -and $c.poolMax -gt 0) 'invalid clock witness'
                foreach ($s in $c.slow) {
                    Need ($s.Count -eq 6 -and $s[0] -in 1,2,3,4,5 -and $s[1] -ge $c.begin -and
                        $s[2] -le $c.end -and ($s[2]-$s[1]) -gt 50*$hzMs -and
                        $s[3] -ge 0 -and $s[4] -ge 0 -and $s[5] -ge 0) 'broken clock outlier'
                }
            }
        }
        if($r.Case -eq 'quick'){Need ($layoutCount -eq 1 -and $sessions -eq 2) 'incomplete quick'}
    }
}
$c=@(Read-Startup $Candidate)
if($Baseline) {
    $b=@(Read-Startup $Baseline)
    Need ($c.Count -eq $b.Count) 'different sample count'
    for($i=0;$i -lt $c.Count;$i++){
        foreach ($k in 'Case','Round','Serial','Name','Input','Hz','Buffer','From','PlaybackShape','Hot','Device','Bank','Ahead','Request','Density','Tracks','Seconds','Map','Synth','SupplyScript','WorkPoints','WorkTier') { Need ($b[$i].$k -ceq $c[$i].$k) "unpaired $k" }
        $c[$i] | Add-Member NoteProperty Delta ([math]::Round($c[$i].Submit-$b[$i].Submit,3))
    }
}
if ($AsData){$c} else { $c | Format-Table Round,Name,Tracks,Density,Hot,Submit,Delta,CorrectPrefix,t42,Underruns,CallbackBytes,RenderBytes }
