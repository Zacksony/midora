#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Candidate,
    [string] $Baseline,
    [switch] $FailOnRegression,
    [switch] $SummaryOnly,
    [switch] $MonitoringUpgrade
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if($FailOnRegression -and !$Baseline){throw '-FailOnRegression requires a baseline.'}
if($MonitoringUpgrade -and !$Baseline){throw '-MonitoringUpgrade requires a paired v10/v11 comparison.'}
. "$PSScriptRoot/PlaybackReport.ps1"

# First validate the fixture, row ledger and product invariants. A complete
# measurement may document a failure. It must not silently become a green run.
function Assert-True([bool] $ok,[string] $why) {
    if(!$ok){throw "Invalid playback evidence: $why"}
}
function Stat([double[]] $values) {
    [array]::Sort($values)
    $n=$values.Count
    if(!$n){return $null}
    $mid=[int][Math]::Floor($n/2)
    $median=if($n%2){$values[$mid]}else{($values[$mid-1]+$values[$mid])/2}
    [ordered]@{
        N=$n; Median=$median; Max=$values[-1]
        P95=if($n -ge 20){$values[[Math]::Ceiling(.95*$n)-1]}else{$null}
        P99=if($n -ge 100){$values[[Math]::Ceiling(.99*$n)-1]}else{$null}
    }
}
# Every window in Timing.Window is populated from a single sequence. An
# empty measurement is NA, never a zero-length gap.
function Assert-WindowSample($part,[string]$description) {
    foreach($kind in 'input','frame','tick','cursor','audio'){
        $v=$part[$kind]
        $n=$v['count']
        Assert-True ($n -is [int] -or $n -is [long]) "window count $description/$kind"
        $valid=$n -ge 0
        $last=0
        foreach($key in 'p50','p95','p99','max'){
            $x=$v[$key]
            $valid=$valid -and $v.Contains($key) -and $(if($n){
                $null -ne $x -and $x -isnot [bool] -and $x -isnot [string] -and
                    [double]::IsFinite($x) -and $x -ge $last
            }else{$null -eq $x})
            $last=$x
        }
        Assert-True $valid "window distribution $description/$kind"
    }
}
# Literal musical input of BoundaryCases.Windows, independent of either
# canonical execution path. Sort on Tick first, never on rounded samples.
function Get-WindowReference([int]$ppqn){
    $ticks=829,830,831,40958,40959,40960
    $notes=@(
        [pscustomobject]@{tick=0;msg=0x03403C90}
        [pscustomobject]@{tick=25;msg=0x03323C80}
        for($i=0;$i -lt $ticks.Count;$i++){
            [pscustomobject]@{tick=$ticks[$i];msg=0x03280BB0+65536*$i}
            [pscustomobject]@{tick=$ticks[$i];msg=0x03404690+256*$i}
            [pscustomobject]@{tick=$ticks[$i]+25;msg=0x03324680+256*$i}
        }
    )
    $factor=if($ppqn -eq 32767){9600L}else{24000L}
    foreach($event in $notes | Sort-Object tick -Stable){
        $frame=[Math]::Floor(($event.tick*$factor+[Math]::Floor($ppqn/2))/$ppqn)
        '{0}:0:0:{1:X}' -f $frame,$event.msg
    }
}
# Snapshots for another process cannot supply managed allocation/collection
# totals. Keep those fields null. In particular, do not report a worker-wide
# zero based on the separate counters on the audio threads.
function Assert-ProcessSample($sample,[bool]$other,[string]$label){
    foreach($key in 'ms','cpu','read','write','reads','writes','ws','mem','alloc','g0','g1','g2'){
        Assert-True ($sample.Contains($key)) "missing process counter $label/$key"
        $x=$sample[$key]
        if($other -and $key -in 'alloc','g0','g1','g2'){
            Assert-True ($null -eq $x) "unobserved remote counter $label/$key"
        }else{
            Assert-True ($null -ne $x -and $x -isnot [bool] -and $x -isnot [string] -and
                [double]::IsFinite($x) -and $x -ge 0) "bad process counter $label/$key"
        }
    }
}
function Assert-PlaybackTotals($play,[string]$label){
    $split=$null -ne $play.uiLive
    foreach($prefix in 'ui','w'){
        $other=$prefix -eq 'w'
        $total=$play[$prefix+'Total']
        $start=$play[$prefix+'Start']
        $live=$play[$prefix+'Live']
        $stop=$play[$prefix+'Stop']
        Assert-ProcessSample $total $other "$label/$prefix/total"
        Assert-ProcessSample $start $other "$label/$prefix/start"
        Assert-True ($split -eq ($null -ne $live) -and $split -eq ($null -ne $stop)) "partial counters $label/$prefix"
        if(!$split){continue}
        Assert-ProcessSample $live $other "$label/$prefix/live"
        Assert-ProcessSample $stop $other "$label/$prefix/stop"
        foreach($key in 'read','write','reads','writes','ms','cpu','alloc','g0','g1','g2'){
            if($null -eq $total[$key]){continue}
            $sum=$start[$key]+$live[$key]+$stop[$key]
            # Three intervals and the total each rounded to 0.01 ms.
            if($key -in 'ms','cpu'){
                Assert-True ([math]::Abs($total[$key]-$sum) -le 0.020001) "process clock $label/$prefix/$key"
            }else{
                Assert-True ($total[$key] -eq $sum) "process total $label/$prefix/$key"
            }
        }
        Assert-True ($total.ws -eq $stop.ws -and $total.mem -eq $stop.mem) "process snapshot $label/$prefix"
    }
}
# Cycle.Offline repeats 13 different request sizes. Use their cumulative
# endpoints, independent of the pull loop, to count boundaries *inside*
# a call. Checking just the final frame count can hide an untested seam.
function Assert-OfflineSeams($sample,[string]$name){
    $ends=1,3,6,13,50,163,420,900,1411,1890,2914,4962,7999
    $period=$ends[-1]
    $boundaries=[Collections.Generic.HashSet[int]]::new()
    foreach($end in $ends){$null=$boundaries.Add($end%$period)}
    $short=@{one=10001;tiny=10001;sub=10001;odd=3001;silent=3001;limit=3001}
    $ahead=@{one=12;tiny=12;sub=12;odd=25;silent=12;limit=12;tempo=6;long=3}
    $loops=if($sample.kind -ceq 'short'){$short[$sample.Tag]}else{$ahead[$sample.Tag]}
    Assert-True ($loops -gt 0 -and $sample.rounds -eq $loops -and
        $sample.Setups -eq $(if($sample.kind -ceq 'short'){0}else{$loops})) "offline cycles $name"
    $groups=[math]::Floor(($sample.output-1)/$period)
    $remainder=$sample.output-$period*$groups
    $calls=$groups*$ends.Count
    foreach($end in $ends){$calls++;if($end -ge $remainder){break}}
    $split=$loops-1
    for($i=1;$i -lt $loops;$i++){
        if($boundaries.Contains(($i*$sample.Length)%$period)){$split--}
    }
    Assert-True ($sample.requests -eq $calls -and $sample.split -eq $split) "offline seam coverage $name"
}
# Cross-check the extra Worker counters, not just the totals printed by
# the test host. v1 records remain readable; v2 requires this complete trace.
function Assert-BlockRun($run, $first, $num) {
    $plays=@($run.Rows.data | Where-Object test -ceq play)
    $samples=@($run.Rows.data | Where-Object test -ceq block)
    Assert-True ($run.BlockTrace.Count -eq 20 -and $plays.Count -eq 20 -and $samples.Count -eq 20) 'incomplete block trace'
    for ($i=0; $i -lt 20; $i++) {
        $v=$run.BlockTrace[$i]
        $d=$samples[$i]
        $p=$plays[$i]
        $j=$i%5
        $hold=$j -in 2,3
        $rate=if ($i -lt 10) {1600} else {16000}
        $tracks=if ($i%10 -lt 5) {16} else {400}
        $arm='CHXYK'[$j]
        $key="$num-$rate-$tracks-active-full-$arm"
        Assert-True ($v.Count -eq 23 -and $v[0] -eq ($j+1) -and $v[1] -eq [int]$hold -and
            $p.name -ceq $key -and $d.j -eq $j -and $d.rate -eq $rate -and $d.tracks -eq $tracks -and
            $p.eventProtocol -in 5,6 -and !$p.Span -and $p.Bound -eq 16 -and $p.total -eq 864000 -and
            $p.hot -eq ($j -ne 0) -and $p.hz -eq 48000) "block/host pairing $key"
        foreach ($n in $v) {
            Assert-True (($n -is [long] -or $n -is [int]) -and $n -ge 0) "bad block counters $key"
        }
        Assert-True ($v[2] -eq $first.frequency -and $v[3] -gt 0 -and $v[5] -gt $v[3] -and
            $p.start -le 1000.0*$v[3]/$v[2] -and 1000.0*$v[5]/$v[2] -le $p.ready -and
            1000.0*$v[6]/$v[2] -lt $p.stop -and
            $v[13] -eq 0 -and $d.requests -eq $d.blocks+$v[15]) "block lifetime $key"
        $pref="block/$rate/$tracks/$arm"
        Metric "$pref/acceptedToStart" (1000.0*($v[5]-$v[3])/$v[2])
        Metric "$pref/readWaits" $v[20]
        Metric "$pref/writeWaits" $v[21]
        Metric "$pref/nativeFrames" $v[19]
        if (!$j) {
            Assert-True ($v[19] -eq $p.total*$p.Bound -and !$d.blocks -and !$d.bytes -and !$d.requests -and
                !($v[4]+$v[6]+$v[7]+$v[8]+$v[9]+$v[10]+$v[11]+$v[12]+$v[14]+$v[16]+$v[17]+$v[18]+$v[22])) "cold cache read $key"
            continue
        }
        # All source windows must be suppressed before the page provider
        # can query or sort. This is independent of the final emitted count.
        Assert-True ($p.Hits -eq 16 -and $p.ProducerAtStop.QueriedWindowCount -gt 0 -and
            $p.ProducerAtStop.FullySuppressedWindowCount -eq $p.ProducerAtStop.QueriedWindowCount -and
            $p.packHits -eq 0 -and $p.packMisses -eq 0 -and $p.rolling.QueryWindows -eq 0 -and
            $p.rolling.EndpointLookups -eq 0 -and $p.rolling.DecodedPageRequests -eq 0 -and
            $v[19] -eq 0 -and $v[21] -eq 0 -and $v[22] -eq 1) "unexpected synthesis, write, or event work $key"
        foreach ($field in 'DemandPages','ReusedSlices','MultiPageFallbacks','CapacityFallbacks',
                'EmptyWindows','PeakPositions','Invalidations','ColdPages','ColdBytes','ColdLanes') {
            Assert-True ($p.rolling[$field] -eq 0) "unexpected event work $key/$field"
        }
        Assert-True ($v[3] -le $v[4] -and $v[4] -lt $v[5] -and $v[5] -lt $v[6] -and
            $v[7] -ge 32 -and $v[7] -lt $d.blocks -and $v[8] -eq 512+($v[7]-16)*131072 -and
            $v[9] -gt 0 -and $v[9] -le $v[5]-$v[4] -and $v[9] -lt $v[10] -and $v[10] -le $v[6]-$v[4] -and
            $v[17] -eq 16 -and $v[18] -eq 16 -and $p.wTotal.read -ge $d.bytes+96*$d.blocks) "block coverage/bytes $key"
        if ($hold) {
            Assert-True ($v[11] -eq 16 -and $v[12] -in (1..16) -and $v[14] -ge 32 -and $v[14] -lt $d.blocks -and
                $v[15] -gt 0 -and $v[16] -eq 0) "slot counts $key"
        } else {
            Assert-True ($v[11] -eq 1 -and $v[12] -eq 0 -and $v[14] -eq 0 -and $v[15] -eq 0 -and
                $v[16] -eq $d.blocks -and $d.bytes -ge 110592512 -and $d.bytes -le 512+($d.blocks-16)*131072) "reference counts $key"
        }
        Metric "$pref/frontBlocks" $v[7]
        Metric "$pref/frontBytes" $v[8]
        Metric "$pref/liveBytes" ($d.bytes-$v[8])
        Metric "$pref/fileBytes" ($d.bytes+96*$d.blocks)
        Metric "$pref/frontIoMs" (1000.0*$v[9]/$v[2])
        Metric "$pref/allIoMs" (1000.0*$v[10]/$v[2])
        Metric "$pref/peakHeld" $v[12]
        Metric "$pref/direct" $v[14]
        Metric "$pref/reused" $v[15]
    }
}
function Read-Playback([string] $path) {
    $r=Read-PlaybackReport $path
    Assert-True ($r.Schema -eq 1 -and $r.Complete -is [bool] -and $r.Complete -and
        $r.Repeat -ge 1 -and $r.Runs.Count -eq $r.Repeat -and $r.Subject.Worker -ceq 'NativeAOT/win-x64' -and
        $r.Subject.Configuration -ceq 'Release' -and $r.Subject.Source.Commit -cmatch '^[a-f0-9]{40}$' -and
        $r.ProbeSha256 -cmatch '^[0-9A-F]{64}$') 'incomplete or unpaired build'
    Assert-True ($r.Subject.Schema -eq 1 -and $r.Subject.Source.Contains('Changes') -and $r.Subject.Source.Changes -is [array] -and
        $r.Runs -is [array] -and $r.LogicalCores -gt 0 -and $r.Processor.Length -gt 0 -and
        $r.Started -and $r.Finished -and [datetimeoffset]$r.Finished -ge [datetimeoffset]$r.Started) 'missing provenance or reversed run times'
    foreach($change in $r.Subject.Source.Changes){
        Assert-True ($change.Path.Length -gt 0 -and $change.Sha256 -cmatch '^(removed|[A-F0-9]{64})$') 'invalid product change'
    }
    $metrics=[ordered]@{}
    $fixture=[ordered]@{}
    $bad=[Collections.Generic.List[string]]::new()
    $gaps=[Collections.Generic.List[string]]::new()
    $worker='audio-worker/Midora.Audio.Bass.Worker.exe'
    function Metric([string] $key,$v,[switch]$Signed) {
        Assert-True ($null -ne $v -and $v -isnot [string] -and $v -isnot [bool] -and [double]::IsFinite($v) -and ($Signed -or $v -ge 0)) $key
        if(!$metrics.Contains($key)){$metrics[$key]=[Collections.Generic.List[double]]::new()}
        $metrics[$key].Add($v)
    }
    function Check([string] $key,$v) {
        $actual=ConvertTo-Json -InputObject $v -Depth 14 -Compress
        Assert-True ($null -ne $v -and (!$fixture.Contains($key) -or $fixture[$key] -ceq $actual)) "changed fixture $key"
        $fixture[$key]=$actual
    }
    function Rate($v) {
        Assert-True ($v.ms -gt 0 -and $v.cpu -ge 0 -and $null -ne $v.cpu) 'CPU interval'
        1000.0*$v.cpu/$v.ms
    }
    foreach($dll in 'Midora.dll','Midora.Application.dll','Midora.Playback.dll',$worker,'audio-worker/bass.dll','audio-worker/bassmidi.dll','audio-worker/basswasapi.dll'){
        $hash=$r.Subject.Files[$dll]
        Assert-True ($hash -cmatch '^[0-9A-F]{64}$') "missing $dll"
        if ($dll -like 'audio-worker/bass*.dll'){Check $dll $hash}
    }
    # Compare native bytes and the actual paired build identity even if a file
    # name and its protocol version are unchanged. New builds may deliberately
    # change the product binaries; they may not silently change the probe.
    Assert-True ($r.CacheProbeSha256 -cmatch '^[0-9A-F]{64}$') 'no cache probe fingerprint'
    Check 'CacheProbe' $r.CacheProbeSha256
    $suite=$r.Suite
    $matrixReview=$r.Contains('MatrixReview')
    $planTimings=$r.Contains('ProjectionTimings')
    $monitorTimings=$r.Contains('MonitorTimings')
    $workerCost=$r.Contains('WorkerCost')
    if ($workerCost) {
        Assert-True ($suite -ceq 'buffers' -and $r.WorkerCost -ceq 'process-threads-1' -and
            $r.First -in 0..7 -and $r.Repeat -eq 1 -and $r.Ahead -eq 100 -and $r.Request -eq 50 -and
            $r.ProbeReferenceSha256 -cmatch '^[0-9A-F]{64}$') 'Worker cost scope'
        Check 'WorkerCost' $r.WorkerCost
    }
    if ($r.Contains('QueryTier')) {
        Assert-True ($suite -cin 'query','rolling' -and $r.QueryTier -cin 'normal','off' -and
            $r.First -in 0..7 -and $r.Repeat -eq 1 -and $r.ProbeReferenceSha256 -cmatch '^[0-9A-F]{64}$') 'query timing scope'
        Check 'QueryTier' $r.QueryTier
    }
    if ($monitorTimings) {
        Assert-True ($suite -ceq 'monitor' -and $r.MonitorTimings -ceq 'monitor-batch-1' -and
            $r.MonitorTier -cin 'normal','off') 'monitor timing scope'
        Check 'MonitorTimings' $r.MonitorTimings
        Check 'MonitorTier' $r.MonitorTier
    } else { Assert-True (!$r.Contains('MonitorTier')) 'unmarked monitor instrumentation' }
    if ($planTimings) {
        Assert-True ($suite -ceq 'projection' -and $r.ProjectionTimings -ceq 'project-view-1') 'projection timing scope'
        Check 'ProjectionTimings' $r.ProjectionTimings
    }
    $stopCommands=$r.Contains('StopCommands')
    $pagedSeek=$r.Contains('PagedSeek')
    $frameBoundary=$r.Contains('FrameBoundary')
    $tipMeasurement=$r.Contains('TipMeasurement')
    $tipLifecycle=$r.Contains('TipLifecycle')
    $carrier=$null
    if($tipMeasurement){
        Assert-True ($suite -cin 'tooltip','screen' -and $r.TipMeasurement -ceq 'window-tips-1' -and
            !$stopCommands -and !$pagedSeek -and !$frameBoundary -and !$tipLifecycle) 'invalid tip observation'
        Check 'TipMeasurement' $r.TipMeasurement
    }
    if($tipLifecycle) {
        Assert-True ($suite -ceq 'screen' -and $r.TipLifecycle -ceq 'tip-lifecycle-1' -and
            !$stopCommands -and !$pagedSeek -and !$frameBoundary -and !$r.Contains('WindowTransport')) 'invalid tip lifecycle'
        Check 'TipLifecycle' $r.TipLifecycle
        $tipChecks=@('quick','edge-wrap','escape','wheel','click','capture','drag','inner-tab','scroll-clip','blocked-reentry','pending','pending-leave',
            'disabled-raw','disabled','duration','unload','tabs','move','complex','offset','overflow','menu','deactivate','dialog','keyboard')
    }
    if($frameBoundary){
        Assert-True ($suite -ceq 'screen' -and $r.FrameBoundary -ceq 'frame-boundary-1' -and
            !$stopCommands -and !$pagedSeek -and !$r.Contains('WindowTransport') -and
            !$r.Contains('ProbeReferenceSha256')) 'invalid frame boundary adapter'
        Check 'FrameBoundary' $r.FrameBoundary
    }
    if ($pagedSeek) {
        Assert-True ($suite -ceq 'screen' -and $r.PagedSeek -ceq 'paged-ruler-1' -and
            !$stopCommands -and !$r.Contains('WindowTransport')) 'invalid paged seek adapter'
        Check 'PagedSeek' $r.PagedSeek
    }
    if ($stopCommands) {
        Assert-True ($suite -ceq 'screen' -and $r.StopCommands -ceq 'stop-commands-1' -and
            !$r.Contains('WindowTransport') -and !$r.Contains('ProbeReferenceSha256')) 'invalid command adapter'
        Check 'StopCommands' $r.StopCommands
    }
    if ($r.Contains('WindowTransport')) {
        Assert-True ($suite -cin 'screen','windowend','windowcontrol','windowloop' -and $r.WindowTransport -ceq 'stop-handler-1') 'unexpected window transport adapter'
        Check 'WindowTransport' $r.WindowTransport
    }
    if ($matrixReview) {
        Assert-True ($suite -ceq 'matrix' -and $r.MatrixReview -cin 'stop-review-1','block-stop-review-1','supply-review-1','final-stop-review-1') 'matrix review scope'
        if ($r.MatrixReview -ceq 'final-stop-review-1') {
            Assert-True ($r.First -in (0..5) -and $r.Repeat -eq 1 -and $r.Ahead -eq 100 -and $r.Request -eq 50 -and
                $r.ProbeReferenceSha256 -cmatch '^[A-F0-9]{64}$') 'final stop review setup'
            Check 'final stop reference' $r.ProbeReferenceSha256
        }
        if ($r.MatrixReview -ceq 'supply-review-1') {
            Assert-True ($r.First -eq 0 -and $r.Repeat -eq 3 -and $r.Ahead -eq 100 -and $r.Request -eq 50 -and
                $r.ProbeReferenceSha256 -cmatch '^[A-F0-9]{64}$') 'supply review setup'
            Check 'supply reference' $r.ProbeReferenceSha256
        }
        Check 'MatrixReview' $r.MatrixReview
    }
    $shutdownTimes=$r.Contains('InterruptTimings')
    if ($shutdownTimes) {
        Assert-True ($suite -ceq 'interrupt' -and $r.InterruptTimings -cin 'shutdown-1','restart-2') 'interruption timing version'
        Check 'InterruptTimings' $r.InterruptTimings
    }
    $drain=$r.Contains('Drain')
    $inject=$r.Contains('DrainFaults')
    if($inject){
        Assert-True ($drain -and $r.DrainFaults -ceq 'drain-faults-2' -and !$r.Contains('TailRebuild') -and
            $r.Request -eq 50 -and $r.Ahead -eq 100 -and $r.Subject.Experiment -ceq 'endpoint-drain-1') 'invalid fault injection'
        Check 'DrainFaults' $r.DrainFaults
    }
    $tailRebuild=$r.Contains('TailRebuild')
    if($tailRebuild){
        Assert-True ($drain -and $r.TailRebuild -ceq 'monitor-tail-2' -and $r.Request -eq 50 -and $r.Ahead -eq 100) 'invalid tail monitor'
        Check 'TailRebuild' $r.TailRebuild
    }
    if($drain){
        Assert-True ($suite -ceq 'endpoint' -and $r.Drain -ceq 'worker-endpoint-1') 'invalid endpoint adapter'
        Check 'Drain' $r.Drain
    }
    $silent=$suite -cin 'projection','range','slices','query','rolling','firstslice','simulated','boundary','journal','cache','loops','index'
    $window=$suite -cin 'screen','window','tooltip','windowend','windowcontrol','windowloop','monitor','restore'
    Assert-True ($r.Audio -is [bool] -and $r.Window -is [bool] -and $r.Audio -eq !$silent -and
        $r.Window -eq $window -and $r.First -ge 0 -and $r.First -le 99 -and $r.Repeat -le 100 -and
        $r.Ahead -ge 20 -and $r.Ahead -le 2000 -and $r.Request -ge 5 -and $r.Request -le 200 -and
        ($suite -eq 'buffers' -or $drain -or ($r.Ahead -eq 100 -and $r.Request -eq 50)) -and
        ($suite -ne 'end' -or $r.First+$r.Repeat -le 6) -and
        ($suite -ne 'journal' -or $r.First+$r.Repeat -le 3)) 'test group or configuration'
    Check 'SDK' $r.Subject.Sdk
    $traced=$r.Subject.Contains('Experiment') -and $r.Subject.Experiment -ceq 'range-jit-1'
    $releaseTrace=$r.Subject.Contains('Experiment') -and $r.Subject.Experiment -ceq 'journal-release-1'
    $stopTrace=$releaseTrace -or ($r.Subject.Contains('Experiment') -and $r.Subject.Experiment -ceq 'journal-timing-1')
    $dispatchTrace=$r.Contains('StopDispatch')
    if($dispatchTrace){
        Assert-True ($stopTrace -and $r.Contains('WindowTransport') -and $r.StopDispatch -cin 'stopping-ui-1','stopping-ui-2') 'invalid dispatch observer'
        Check 'StopDispatch' $r.StopDispatch
    }
    $barriers=$r.Contains('StopBarriers')
    if($barriers){
        Assert-True ($stopCommands -and $r.StopBarriers -cin 'stop-barriers-1','stop-barriers-2' -and
            $r.Subject.Experiment -ceq 'stop-barriers-1' -and
            $r.Subject.ExperimentScript -cmatch '^[0-9A-F]{64}$') 'invalid barrier suite'
        Check 'StopBarriers' @($r.StopBarriers,$r.Subject.ExperimentScript)
    }
    $drainTrace=$r.Subject.Contains('Experiment') -and $r.Subject.Experiment -ceq 'endpoint-drain-1'
    if($drainTrace) {
        Assert-True (($drain -or $suite -ceq 'monitor') -and $r.Subject.ExperimentScript -cmatch '^[0-9A-F]{64}$' -and
            $r.Subject.DrainSource -cmatch '^[0-9A-F]{64}$') 'invalid endpoint trace'
        Check 'DrainTrace' @($r.Subject.Experiment,$r.Subject.ExperimentScript,$r.Subject.DrainSource)
    }
    Assert-True ($r.Subject.Contains('Experiment') -eq ($suite -eq 'block' -or $traced -or $stopTrace -or $barriers -or $drainTrace)) 'experiment/production mix'
    if($stopTrace){
        $interruptTrace=$suite -ceq 'interrupt' -and $shutdownTimes -and $r.InterruptTimings -ceq 'restart-2'
        if($releaseTrace){
            Assert-True ($interruptTrace -and $r.Subject.ReleaseScript -cmatch '^[0-9A-F]{64}$') 'release experiment scope'
            Check ReleaseScript $r.Subject.ReleaseScript
        }
        Assert-True (($suite -cin 'windowend','windowcontrol' -or $interruptTrace) -and
            $r.Subject.ExperimentScript -cmatch '^[0-9A-F]{64}$') 'invalid stop experiment'
        Check Experiment @($r.Subject.Experiment,$r.Subject.ExperimentScript)
    }
    if($traced){
        Assert-True ($suite -cin 'range','restore' -and $r.Subject.ExperimentScript -cmatch '^[0-9A-F]{64}$') 'invalid range experiment'
        Check Experiment @($r.Subject.Experiment,$r.Subject.ExperimentScript)
    }
    if($suite -eq 'block'){
        Assert-True ($r.Subject.Experiment -cin 'readblocks-1','readblocks-2' -and $r.Subject.ExperimentScript -cmatch '^[0-9A-F]{64}$') 'invalid block experiment'
        Check Experiment @($r.Subject.Experiment,$r.Subject.ExperimentScript)
    }
    foreach($key in 'Suite','First','Repeat','Ahead','Request','Audio','Window','Processor','LogicalCores','OS'){Check $key $r[$key]}
    $num=$r.First
    foreach($run in $r.Runs){
        $g=$run.Guard
        Assert-True ($run.Contains('workerStops') -eq $stopTrace -and $run.Contains('mainStops') -eq $stopTrace) 'stop trace/production mix'
        if($stopTrace){
            $expected=if($interruptTrace){16}elseif($suite -eq 'windowend'){4}else{6}
            $uiStops=@($run.Rows.data | Where-Object { $_.test -ceq 'ui' })
            $starts=@($run.Rows.data | Where-Object { $_.test -ceq 'started' })
            Assert-True ($run.workerStops.Count -eq $expected -and $run.mainStops.Count -eq $expected) 'missing stop timings'
            if ($interruptTrace) {
                $seeks=@($run.Rows.data | Where-Object { $_.test -ceq 'interrupt' })
                Assert-True ($seeks.Count -eq 2 -and $seeks[0].n -eq 64 -and $seeks[1].n -eq 16) 'missing interruption timings'
            } else {
                Assert-True ($uiStops.Count -eq $expected -and $starts.Count -eq $expected) 'missing stop timings'
            }
            for($i=0; $i -lt $expected; $i++){
                $w=$run.workerStops[$i]
                $m=$run.mainStops[$i]
                $v=$w.Values
                $h=$m.Values
                Assert-True ($w.Generation -eq $m.Generation -and $w.Generation -gt 0 -and
                    $w.Frequency -eq $m.Frequency -and $w.Frequency -gt 0 -and $v.Count -eq 32 -and $h.Count -eq 32 -and
                    $v[0] -gt 0 -and $v[1] -ge $v[0] -and $v[2] -ge $v[1] -and
                    $v[10] -ge $v[8] -and $v[8] -ge $v[2] -and $v[11] -ge $v[10] -and
                    $h[22] -ge $v[11] -and $h[23] -ge $h[22]) "invalid stop order $num/$i"
                # Generation numbers restart with a fresh host. Bind each pair to the
                # actual command and its monotonic time interval, not its ordinal alone.
                if ($interruptTrace) {
                    $scale=1000.0/$w.Frequency
                    Assert-True ($w.Frequency -eq $run.Rows[0].data.frequency -and
                        ($i -eq 0 -or $v[0] -gt $run.mainStops[$i-1].Values[23]) -and
                        $v[3] -ge $v[2] -and $v[7] -ge $v[3] -and $v[8] -ge $v[7]) "restart trace order $num/$i"
                    if ($releaseTrace) {
                        Assert-True ($h[15] -eq $w.Generation -and $h[0] -ge $h[23] -and
                            ($i -eq 0 -or $v[0] -gt $run.mainStops[$i-1].Values[10])) "release command $num/$i"
                        # 64 imported tracks use a rolling event producer. The
                        # 16-track non-paged project has none on any command.
                        $hasProducer=$seeks[$i -shr 3].n -eq 64
                        Assert-True ($h[11] -eq ($hasProducer ? 1 : -1)) "producer presence $num/$i"
                        if ($hasProducer) {
                            Assert-True ($h[12] -in (1..6) -and $h[13] -in (1..6) -and
                                $h[14] -ge $h[3] -and $h[16] -ge $h[14] -and $h[16] -le $h[5]) "producer exit $num/$i"
                        } else {
                            foreach($empty in 3,4,5,6,12,13,14,16) {
                                Assert-True ($h[$empty] -eq 0) "unexpected producer measurement $num/$i/$empty"
                            }
                        }
                        $lastStep=0
                        for ($index=1;$index -le 10;$index++) {
                            if (!$hasProducer -and $index -ge 3 -and $index -le 6){continue}
                            Assert-True ($h[$index] -ge $h[$lastStep]) "release order $num/$i/$index"
                            $lastStep=$index
                        }
                    }
                    if ($i % 8 -eq 0) {
                        $s=$seeks[[int]($i/8)]
                        $lead=$v[0]*$scale-$s.seekStop
                        $tail=$s.seekStop+$s.restarts[1]-$h[23]*$scale
                        Assert-True ($s.seekGeneration -eq $w.Generation -and $s.seekStop -gt 0 -and
                            $lead -ge 0 -and $tail -ge 0) "seek stop interval $num/$i"
                        $label="interrupt/$($s.n)/seek"
                        Metric "$label/untilDevice" $lead
                        Metric "$label/deviceStop" (($v[1]-$v[0])*$scale)
                        Metric "$label/producer" (($v[2]-$v[1])*$scale)
                        Metric "$label/capture" (($v[7]-$v[2])*$scale)
                        Metric "$label/teardown" (($v[11]-$v[7])*$scale)
                        Metric "$label/response" (($h[22]-$v[11])*$scale)
                        Metric "$label/publish" (($h[23]-$h[22])*$scale)
                        Metric "$label/return" $tail
                        if ($releaseTrace) {
                            $remaining=$s.seekStop+$s.restarts[1]-$h[10]*$scale
                            Assert-True ($remaining -ge 0) "release interval $num/$i"
                            Metric "$label/untilDispose" (($h[0]-$h[23])*$scale)
                            Metric "$label/releaseCache" (($h[2]-$h[0])*$scale)
                            if ($hasProducer) {
                                Metric "$label/releaseProducer" (($h[7]-$h[2])*$scale)
                                Metric "$label/joinProducer" (($h[5]-$h[4])*$scale)
                                Metric "$label/observeCancellation" (($h[14]-$h[3])*$scale)
                            }
                            Metric "$label/exchange" (($h[8]-$h[7])*$scale)
                            Metric "$label/recovery" (($h[10]-$h[9])*$scale)
                            Metric "$label/returnWithTrace" $remaining
                        }
                    }
                    continue
                }
                $uiStop=$uiStops[$i]
                Assert-True ($w.Generation -eq $uiStop.command -and
                    ($v[0]*1000.0/$w.Frequency) -ge $uiStop.T0 -and
                    ($h[23]*1000.0/$m.Frequency) -le $uiStop.Stopped -and
                    $v[3] -ge $v[2] -and $v[7] -ge $v[3] -and $v[8] -ge $v[7] -and
                    $h[26] -ge $h[22] -and $h[27] -ge $h[26] -and $h[23] -ge $h[27] -and
                    $v[30] -ge 0 -and $v[31] -ge 0) "stop command or timing $num/$i"
                Assert-True (($v[4] -eq 0 -and $v[5] -eq 0 -and $v[6] -eq 0) -or
                    ($v[4] -ge $v[3] -and $v[5] -ge $v[4] -and $v[6] -ge $v[5] -and $v[7] -ge $v[6])) "writer drain $num/$i"
                Assert-True (($h[24] -eq 0 -and $h[25] -eq 0) -or
                    ($h[24] -ge $h[26] -and $h[25] -ge $h[24] -and $h[27] -ge $h[25])) "index checkpoint $num/$i"
                Assert-True (($v[9] -eq 0 -and $v[15] -eq 0) -or
                    ($v[15] -eq 1 -and $v[9] -ge $v[5] -and $v[9] -le $v[6])) "directory seal $num/$i"
                Assert-True (($v[13] -eq 0 -and $v[28] -eq 0 -and $v[29] -eq 0) -or
                    ($v[13] -gt 0 -and $v[28] -gt 0 -and $v[29] -ge $v[28] -and
                    $v[12] -ge ($v[29]-$v[28]) -and $v[29] -le $v[6])) "volume flush $num/$i"
                # These fixtures have 16 equal-length owners. The only two-volume
                # operation is the full 600 s cold take. An entirely absent trace
                # of a flush is not the same as a hit with no work to publish.
                $start=$starts[$i]
                $cold=[int](!$start.hot)
                $volumes=if($suite -eq 'windowend' -and !$i){2}else{$cold}
                Assert-True ($start.name -ceq $uiStop.name -and $start.Bound -eq 16 -and
                    !$start.Span -and $start.Hits -eq 16*(1-$cold) -and
                    $v[13] -eq $volumes -and $v[17] -eq $volumes -and $v[15] -eq $cold -and
                    $h[19] -eq $volumes -and $h[21] -eq $cold -and
                    ($h[24] -gt 0) -eq [bool]$cold) "stop flush counts $num/$i"
                foreach($n in 12,14,16){
                    Assert-True (($v[$n] -gt 0) -eq [bool]$cold -and $v[$n] -ge 0) "worker flush duration $num/$i"
                }
                foreach($n in 18,20){
                    Assert-True (($h[$n] -gt 0) -eq [bool]$cold -and $h[$n] -ge 0) "main flush duration $num/$i"
                }
                Metric "stop.$i.deviceStopMs" (($v[1]-$v[0])*1000.0/$w.Frequency)
                Metric "stop.$i.deviceDisposeMs" (($v[10]-$v[8])*1000.0/$w.Frequency)
                Metric "stop.$i.publishMs" (($h[23]-$h[22])*1000.0/$w.Frequency)
            }
        }
        Assert-True ($run.Index -eq $num -and $g.kind -ceq 'guard-complete' -and $g.exitCode -eq 0 -and !$g.stopReason -and $g.samples -gt 0 -and
            $g.peakTreePrivateBytes -gt 0 -and $g.peakTreeWorkingSetBytes -gt 0 -and $g.peakTreeWorkingSetBytes -lt $g.limitBytes -and $g.peakTreePrivateBytes -lt $g.limitBytes -and $g.limitBytes -eq 8GB -and $g.reserveBytes -eq 2GB) "memory guard or order $num"
        Assert-True ($run.Contains('ResidualFiles') -and $run.Contains('ResidualBytes')) "missing cleanup $num"
        if($run.Contains('ResidualFiles')){
            Assert-True ($null -ne $run.ResidualFiles -and $null -ne $run.ResidualBytes -and $run.ResidualFiles -ge 0 -and
                $run.ResidualBytes -ge 0 -and ($run.ResidualFiles -gt 0 -or $run.ResidualBytes -eq 0)) "cleanup $num"
            if($run.ResidualFiles){$gaps.Add("Remaining .tmp files $num/$($run.ResidualFiles) ($($run.ResidualBytes) bytes)")}
        }
        Metric guard.privateMiB ($g.peakTreePrivateBytes/1MB)
        Metric guard.workingMiB ($g.peakTreeWorkingSetBytes/1MB)
        $first=$run.Rows[0].data
        $last=$run.Rows[-1].data
        $blockTrace=$suite -ceq 'block' -and $r.Subject.Experiment -ceq 'readblocks-2'
        Assert-True ($run.Contains('BlockTrace') -eq $blockTrace) 'missing or unexpected block trace'
        if ($blockTrace) { Assert-BlockRun $run $first $num }
        Assert-True ($first.test -ceq 'start' -and $last.test -ceq 'complete' -and $first.suite -ceq $suite -and $first.repeat -eq $num -and
            $last.suite -ceq $suite -and $last.repeat -eq $num -and $first.audio -eq $r.Audio -and $first.Ahead -eq $r.Ahead -and $first.Request -eq $r.Request) "envelope $num"
        Assert-True ($run.Rows[0].session -ceq "$suite-$num" -and $run.Rows[1].data.test -ceq 'subject' -and
            $run.Rows[1].session -ceq "$suite-$num" -and $run.Rows[0].timestamp -gt 0) "session origin $num"
        if($r.Audio){
            Assert-True ($run.Rows[2].data.test -ceq 'device' -and $run.Rows[2].session -ceq "$suite-$num" -and
                $run.Rows[-2].data.test -ceq 'device') "device observations do not bracket playback $num"
        }
        foreach($field in 'runtime','architecture','os','sfz','sample','seed','frequency','volumeDb','limiter','voices'){Check $field $first[$field]}
        Assert-True ($first.architecture -ceq 'X64' -and $first.frequency -gt 0 -and $first.audio -is [bool] -and $first.volumeDb -eq -90 -and
            $first.limiter -is [bool] -and $first.limiter -and $first.voices -eq 500 -and $first.seed -eq 571971 -and
            $first.sfz -cmatch '^[A-F0-9]{64}$' -and $first.sample -cmatch '^[A-F0-9]{64}$') 'probe defaults'
        if($first.bank){
            Assert-True ($suite -eq 'buffers' -and $first.bank.Length -gt 0 -and $first.bank.modified -gt 0 -and
                $first.bank.pathIdentity -cmatch '^[A-F0-9]{64}$') 'invalid bank'
            Check Bank $first.bank
        }else{Check Bank 'synth'}
        Assert-True ($first.protocol -gt 0 -and $first.protocol -eq $r.Runs[0].Rows[0].data.protocol) 'protocol changed between runs'
        Check 'WorkerProtocol' $first.protocol
        Assert-True ($run.Contains('Compiles') -eq $traced) 'unexpected or missing range instrumentation'
        if($traced){
            $frequency=$first.frequency
            $counterIndex=0
            $prev=0L
            foreach($call in $run.Compiles){
                Assert-True ($call.Start -ge $prev -and $call.Start -ge $run.Rows[0].timestamp -and
                    $call.End -ge $call.Start -and $call.End -le $run.Rows[-1].timestamp -and $call.Tick -ge 0 -and
                    $call.JitTicks -ge 0 -and $call.Methods -ge 0) 'invalid incremental timing'
                $prev=$call.End
            }
            if($suite -eq 'range'){Assert-True ($run.Compiles.Count -eq 18*43) 'wrong number of new start ticks'}
            else{Assert-True ($run.Compiles.Count -gt 0) 'no monitoring restores'}
        }
        $counts=@{}
        $inWindow=$false
        $tipPosition=0
        $tipFrames=@{}
        $frequency=$first.frequency
        $inputs=@{}
        $seen=@{}
        $previousPlayback=@{}
        # An old query report predating VI-d has no 'mode'. New rolling
        # ledgers must cover the exact matrix in probe execution order.
        $queryOrder=$null
        if ($suite -ceq 'rolling' -or ($suite -ceq 'query' -and
            @($run.Rows.data | Where-Object { $_.test -ceq 'query' -and $_.Contains('mode') }).Count)) {
            $steps=512,2400,12000
            $modes=if ($suite -ceq 'rolling') { 'direct','adaptive','fixed','seven' } else { 'direct' }
            if ($num%2) { [array]::Reverse($steps); if ($modes -is [array]) { [array]::Reverse($modes) } }
            $queryOrder=@(foreach ($rate in 1600,16000) {
                foreach ($layout in '16-active','32-active','50-active','100-active','200-active',
                    '400-active','400-empty','400-segments') {
                    foreach ($size in $steps) { foreach ($variant in $modes) {
                        "query-$num-$rate-$layout/$size/$variant"
                    }}
                }
            })
            $leaseCounts=@{sortScratch=0; mergeScratch=0}
        }
        # The request order matters (fresh process vs warmed process). Match
        # musical cases as scheduled. Exclude outcome-dependent diagnostics
        # and recovery calls: a fix can legitimately make those disappear.
        $schedule=[Collections.Generic.List[string]]::new()
        $stamp=0
        $seq=0
        $err0=$bad.Count
        $requiredFailures=0
        # One session can contain multiple plays, projections or failures.
        # The emitting probe writes each failed health check immediately after
        # its observation. Neither a later hot run nor a dialog can cover it.
        $unreported=[Collections.Generic.Queue[object]]::new()
        $previousRestart=@{}
        $nextCommand=@{}
        # Each controller owns a session; command numbers restart for a new Worker.
        $lastStop=@{}
        $barrierGeneration=0
        $needsRecovery=@{}
        $cycleFrames=@{tiny=24;one=1;sub=216;odd=7925;silent=21432;tempo=98800;limit=7224;long=724152}
        # Establish the focused workload before interpreting row clocks or
        # individual cold/hot receipts. Both checks are required independently.
        if ($matrixReview) {
            $wanted=@(if ($r.MatrixReview -ceq 'final-stop-review-1') {
                '1600-32-active','1600-50-active','16000-400-active'
            } elseif ($r.MatrixReview -ceq 'supply-review-1') {
                '1600-50-active','16000-400-segments'
            } elseif ($r.MatrixReview -ceq 'block-stop-review-1') {
                '1600-400-empty','16000-100-active'
            } else { switch ($num%3) {
                0 { '1600-16-active','1600-400-empty','1600-400-segments','16000-32-active','16000-400-segments' }
                1 { '1600-400-segments','1600-400-empty','1600-16-active','16000-400-segments','16000-32-active' }
                2 { '1600-400-segments','1600-400-empty','1600-16-active','16000-400-segments','16000-32-active' }
            } })
            $pairs=@($wanted | ForEach-Object { "$num-$_-full-C"; "$num-$_-full-H" })
            $reviewPlays=@($run.Rows.data | Where-Object test -CEQ 'play')
            Assert-True (($reviewPlays.name -join ',') -ceq ($pairs -join ',') -and
                !@($reviewPlays | Where-Object seconds -ne 18).Count) 'matrix review schedule'
        }
        foreach($row in $run.Rows){
            $seq++
            Assert-True ($row.seq -eq $seq -and $row.timestamp -ge $stamp -and $row.session.Length -gt 0) "broken sequence $num/$seq"
            $stamp=$row.timestamp
            $d=$row.data
            $test=$d.test
            $id=$row.session
            if($unreported.Count) {
                $expect=$unreported.Dequeue()
                Assert-True ($test -ceq 'violation' -and $id -ceq $expect.session -and
                    $d.name -ceq $expect.name -and $d.reason -ceq $expect.reason) "missing failure evidence $num/$id/$($expect.name)"
            }
            $faultName=$null
            $reason=$null
            switch -CaseSensitive ($test) {
                'tail' {
                    if($d.UnderrunCount){$faultName=$id; $reason='Unexpected underrun while checking the endpoint'}
                }
                'play' {
                    if($d.Under -gt 0 -or $d.buffers -gt 0){$faultName=$d.name; $reason='Unexpected underrun or buffering'}
                }
                'boundary' {
                    if(!$d.matches){$faultName=$id; $reason='VI-b2: collapsed segment / state'}
                }
                'window' {
                    if(!$d.matches){$faultName=$id+$d.path; $reason='VI-b2: note, event or order mismatch'}
                }
                'zero-actual' {
                    if($d.observed -ne 'no exception'){$faultName=$id; $reason="positive tick zero-frame loop: $($d.observed)"}
                }
                'frames' {
                    if ($d.alloc -or $d.under) { $faultName=$d.name; $reason='Allocation or starvation in frame probe' }
                }
                'pagedseek' {
                    if ($d.alloc -or $d.faults) { $faultName=$d.name; $reason='Unexpected starvation or audio allocation in paged seek' }
                }
                'ui' {
                    if($(if($d.manual){$d.MaxFrame -le 0 -or $d.MaxFrame -ge $d.Total}else{$d.MaxFrame -ne $d.Total -or $d.MaxRender -ne $d.Total})){
                        $unreported.Enqueue(@{session=$id;name=$d.name;reason='Frame delivery not fully observed'})
                    }
                    if($d.MaxUnder -or $d.Buffers -or $d.alloc1 -or $d.alloc2){$faultName=$d.name; $reason='Unexpected underrun or audio allocation'}
                }
                'uiloop' {
                    if($d.MaxUnder -or $d.Buffers -or $d.alloc1 -or $d.alloc2){$faultName=$d.name; $reason='Unexpected loop underrun or allocation'}
                }
                'interrupt' {
                    if($d.Underruns -or $d.buffering){$faultName=$d.name; $reason='Unexpected starvation in interruption case'}
                }
                'continuous' {
                    if(!$d.induced -and ($d.UnderrunCount -or $d.Silent)){$faultName=$d.Tag; $reason='Unexpected underrun on prototype'}
                }
            }
            if($reason){$unreported.Enqueue(@{session=$id;name=$faultName;reason=$reason})}
            if($test -ne 'violation'){$requiredFailures+=$unreported.Count}
            $counts[$test]++
            $identity=$null
            switch -CaseSensitive ($test) {
                'subject' {
                    Assert-True ($d.worker -ceq $r.Subject.Files[$worker] -and $d.desktop -ceq $r.Subject.Files['Midora.dll'] -and
                        $d.probe -ceq $r.ProbeSha256 -and $d.cacheProbe -ceq $r.CacheProbeSha256) "deployed binary mismatch $num"
                }
                'violation' {
                    Assert-True ($d.name.Length -gt 0 -and $d.reason.Length -gt 0) "empty failure $id"
                    $bad.Add("$num/$($d.name): $($d.reason)")
                }
                'skip-monitor' {$gaps.Add("Missing monitor $($d.n)")}
                'host' {Check 'WPF' $d}
                'tip-start' {
                    Assert-True ($tipLifecycle -and $d.initial -eq 250 -and $d.delay -ge ($d.initial-18) -and $d.accessible -and
                        $d.label -ceq 'Project Settings' -and $d.window -is [bool]) 'tip delay / accessibility'
                    $inWindow=$d.window
                    Check 'tip-start' @($d.initial,$d.label)
                    Metric 'tip/initial' $d.delay
                }
                'tip-cycle' {
                    $phase=@('stopped','preview','playing')[[int][Math]::Floor($tipPosition / 6)]
                    $identity="$phase/$($d.index)"
                    $label=@('Project Settings','Undo','Project Settings','Project Settings','Undo','Close')[$tipPosition%6]
                    Assert-True ($tipLifecycle -and $counts['tip-start'] -eq 1 -and $d.state -ceq $phase -and
                        $id -ceq "tip-$num-$phase" -and $d.label -ceq $label -and $d.index -eq ($tipPosition%6) -and
                        $d.owns -and $d.advances -and $d.UnderrunCount -eq 0 -and $d.CallbackAllocatedBytes -eq 0 -and
                        $d.RenderingAllocatedBytes -eq 0 -and ($phase -eq 'stopped' -or $d.frame -gt $tipFrames[$phase])) "tip transport $identity"
                    $tipFrames[$phase]=$d.frame
                    Check "tip/$identity" $label
                    Metric "tip/$phase/open" $d.ms
                    Metric "tip/$phase/close" $d.close
                    Metric "tip/$phase/bytes" $d.bytes
                    $tipPosition++
                }
                'tip-check' {
                    # Candidate-only assertions follow the common playback cycles. Their
                    # names and order are mandatory below; they are not transport requests.
                    $case=$d.name
                    Assert-True ($tipLifecycle -and $inWindow -and $tipPosition -eq 18 -and $d.unique -and
                        $case -ceq $tipChecks[$counts['tip-check']-1]) "tip interaction $case"
                }
                'tip-end' {
                    Assert-True ($tipLifecycle -and $tipPosition -eq 18 -and $d.stopped -and $d.cursor -eq 175 -and $d.window -eq $inWindow -and
                        $(if($inWindow){$d.Fallback -eq 5 -and $d.InWindow -ge 37 -and $counts['tip-check'] -eq $tipChecks.Count}
                        else{$d.Fallback -eq 37 -and !$d.InWindow})) 'tip lifecycle terminal state'
                }
                'frames' {
                    $identity=$d.name
                    Assert-True ($frameBoundary -and $identity -cin 'zero','zero-loop','preview','one','head','normal','warm' -and
                        $d.unlocked -and $d.stopped -and $d.selected -and $d.hz -eq 48000 -and
                        $d.loop -eq ($identity -in 'preview','head') -and $d.under -ge 0 -and $d.alloc -ge 0) "frame entry state $identity"
                    $target=switch($identity) {'preview'{73} 'zero'{830} 'one'{830} 'head'{830} default{0}}
                    Assert-True ($d.cursor -eq $target) "wrong frame stop anchor $identity"
                    if ($identity -in 'zero','zero-loop','preview'){
                        Assert-True ($d.notices -eq 1 -and $d.generation -eq $d.accepted -and !$d.played -and
                            $d.actualStart -eq -1 -and !$d.total -and !$d.peak -and !$d.rendered) "zero frames started a stream $identity"
                    }else{
                        $origin=switch($identity) {'one'{830} 'head'{800} default{0}}
                        $duration=switch($identity) {'one'{2} 'head'{31} default{60000}}
                        $length=[math]::Floor(9600.0*$duration/32767+0.5)
                        Assert-True (!$d.notices -and $d.generation -gt $d.accepted -and
                            $d.played -ge $(if($identity -eq 'head'){2}else{1}) -and
                            $d.actualStart -eq $origin -and $d.total -eq $length -and
                            $d.peak -eq $length -and $d.rendered -eq $length) "wrong frame delivery $identity"
                    }
                }
                'pagedseek' {
                    $identity=$d.name
                    Assert-True ($pagedSeek -and $d.name -ceq 'ruler' -and $d.first -gt 0 -and
                        $d.generation -eq ($d.first+2) -and $d.locked -and $d.plays -eq 1 -and $d.prepares -eq 1 -and
                        $d.stopCount -eq 1 -and $d.anchor -eq 400 -and $d.StartTick -eq 1250 -and $d.EndTick -eq 2400 -and
                        $d.TotalFrameCount -eq 27600 -and $d.frameNow -gt 0 -and $d.frameNow -lt 27600 -and
                        $d.faults -ge 0 -and $d.alloc -ge 0) 'wrong paged seek'
                    Assert-True ($d.start -gt 0 -and $d.stopAt -ge $d.start -and $d.prepareAt -gt $d.stopAt -and
                        $d.playingAt -gt $d.prepareAt -and $d.delivered -ge ($d.playingAt-$d.start) -and
                        $d.inputCount -gt 0 -and $d.during -ge 0 -and $d.during -le $d.inputCount -and
                        $d.returned -gt 0 -and $d.firstInput -ge $d.returned -and $d.maxQueue -gt 0) 'invalid paged seek measurement'
                    foreach($field in 'returned','firstInput','maxQueue','delivered') { Metric "seek/$field" $d[$field] }
                    Metric 'seek/stop' ($d.prepareAt-$d.stopAt)
                    Metric 'seek/prepare' ($d.playingAt-$d.prepareAt)
                }
                'barrier' {
                    $identity=$d.stage
                    Assert-True ($barriers -and $identity -cin 'accepted','reply','device','flush','receive' -and
                        $d.generation -gt $barrierGeneration -and $d.wait -ge 320 -and $d.inputs -ge 3 -and
                        $d.inputs -eq $d.renders -and !$d.UnderrunCount -and !$d.CallbackAllocatedBytes -and
                        !$d.RenderingAllocatedBytes) "incomplete stop handshake: $identity"
                    $barrierGeneration=$d.generation
                    $frames=$d.PositionFrame
                    Assert-True $(switch($identity) {
                        'accepted' { $frames -eq 0 }
                        'flush' { $frames -eq 192000 }
                        'receive' { $frames -eq 240000 }
                        default { $frames -gt 0 -and $frames -lt 96000 }
                    }) "invalid barrier position: $identity"
                }
            'cancelLoss' {
                $identity='device'
                Assert-True ($barriers -and $r.StopBarriers -ceq 'stop-barriers-2' -and
                    $d.generation -gt $barrierGeneration -and $d.cursor -eq 311 -and
                    $d.rejected -eq $true -and $d.reselected -eq $true) 'lost device ignored during cancellation'
            }
            'untrusted' {
                $identity=$d.stage
                Assert-True ($barriers -and $identity -cin 'exit','missing','future' -and
                    $d.position -gt 120 -and $d.stopped -and $d.replacementReady) "bad failure recovery: $identity"
            }
        'auditions' {
            $identity='ownership'
            Assert-True (!$d.Contains('gateMeasured') -or $d.gateMeasured -is [bool]) 'Invalid keyboard measurement flag'
            $withHandoff=$d.Contains('gateMeasured') -and $d.gateMeasured
            Check 'KeyboardHandoff' $withHandoff
            if ($withHandoff) {
                Assert-True ($d.Contains('releaseTicks') -and $d.Contains('deferred') -and $d.Contains('interruptedOpen') -and
                    ($d.releaseTicks -is [long] -or $d.releaseTicks -is [int]) -and
                    $d.releaseTicks -eq $(if($num%2){100}else{1}) -and $d.deferred -is [bool] -and $d.interruptedOpen -is [bool]) 'Keyboard handoff not measured'
            }
            Assert-True ($stopCommands -and $d.keyboard -eq $(if($withHandoff){4}else{3}) -and $d.preset -eq 2 -and
                $d.main -and $d.cursor -eq 175 -and $d.clean) 'Preview owner leaked'
        }
        'isolation' {
            $identity='peer'
            Assert-True ($barriers -and $d.separate -and $d.clean -and $d.restarts -eq 1 -and $d.stops -eq 3) 'window isolation'
        }
                'command' {
                    $identity=$d.action
                    Assert-True ($stopCommands -and $identity -cin 'prepare','save','reset','open' -and
                        $d.stops -eq 1 -and $d.lockHeld -and $d.oneThread -and $d.editable) 'window stop command'
                }
                'retired' {
                    $identity=$d.action
                    Assert-True ($stopCommands -and $identity -cin 'close','exit' -and $d.clean) 'window retirement'
                }
                'viewports' {Check 'WPF/workspace' $d}
                'monitors' {
                    Assert-True ($d.count -gt 0 -and $d.sizes.Count -eq $d.count -and $d.scale -gt 0) 'monitor list'
                    Check 'WPF/monitors' $d
                }
                'screen' {
                    $identity=[string]$d.n
                    Assert-True ($d.dpi -gt 0 -and $d.d -gt 0 -and $d.w -gt 0 -and $d.h -gt 0) 'screen dimensions'
                    Check "WPF/screen/$identity" $d
                }
                'long' {
                    $inputs[$id]=$d
                    Assert-True ($d.tracks -eq 1 -and $d.channels -eq 1 -and $d.seed -eq 571971 -and
                        $d.seconds -eq @(60,600,1800,1800,600,60)[$num] -and
                        $d.count -eq @(960,9600,28800,3600,3600,3600)[$num] -and $d.stay -eq ($num -gt 2)) 'long sample source'
                    Check "long/$num" $d
                }
                'experiment' {
                    $identity=$id
                    $inputs[$id]=$d
                    $pref="pre/$($d.rate)/$($d.tracks)"
                    Check $pref @($d.Exact,$d.Musical,$d.count)
                    Assert-True ($d.count -eq 2*$d.notes+16 -and $d.span -in 0,12000 -and $d.seconds -eq 18) $identity
                }
                'pre' {
                    $identity=$id
                    $pref="pre/$($d.rate)/$($d.n)/$($d.span)"
                    Assert-True ($d.span -eq $inputs[$id].span -and $d.n -eq $inputs[$id].tracks -and $d.Max -le 8192 -and
                        $d.Requested -gt 0 -and $d.Pages -gt 0 -and $(if($r.Audio){$d.agree -and $d.Returned -eq $d.count}else{$d.checkedSlices -eq 60})) $identity
                    Metric "$pref/pages" $d.Pages
                    Metric "$pref/requested" $d.Requested
                }
                'input' {
                    $identity=$id
                    $inputs[$id]=$d
                    $base="$($d.rate)/$($d.tracks)/$($d.kind)"
                    Check $base @($d.seconds,$d.Musical,$d.Exact,$d.input,$d.sources,$d.unit,$d.frames,$d.segments,$d.notes)
                    Check "music/$($d.rate)" $d.Musical
                    Assert-True ($d.Exact -cmatch '^[A-F0-9]{64}$' -and $d.Musical -cmatch '^[A-F0-9]{64}$' -and
                        $d.input -cmatch '^[A-F0-9]{64}$' -and $d.notes -eq $d.rate*$d.seconds -and $d.frames -eq 48000*$d.seconds -and $d.unit -eq 16 -and $d.segments -eq 16) "source $id"
                    Assert-True ($planTimings -eq $d.Contains('viewMs')) 'projection timing family'
                    if ($planTimings) {
                        foreach ($part in 'viewMs','viewGc','viewJit','viewBytes','makeMs','makeGc','makeJit','makeBytes') {
                            $n=$d[$part]
                            Assert-True (($n -is [int] -or $n -is [long] -or $n -is [double]) -and
                                [double]::IsFinite($n) -and $n -ge 0) "invalid preparation cost $part"
                            Metric "$base/$part" $n
                        }
                        Assert-True ($d.prepare -ge $d.viewMs -and
                            $d.prepare+0.05 -ge $d.viewMs+$d.makeMs) 'invalid preparation stages'
                    }
                    Metric "$base/sessionMs" $d.compile
                    if ($d.Contains('prepare')) {
                        Metric "$base/planMs" $d.prepare
                        Metric "$base/sessionGc" $d.sessionGc
                        Metric "$base/sessionJit" $d.sessionJit
                        Metric "$base/sessionMiB" ($d.sessionBytes/1MB)
                    }
                }
                'play' {
                    $identity=$d.name
                    $supplyReview=$matrixReview -and $r.MatrixReview -ceq 'supply-review-1'
                    Assert-True ($d.Contains('supply') -eq $supplyReview) 'supply observer marker'
                    if ($supplyReview) {
                        $obs=$d.supply
                        Assert-True ($obs.samples -ge 2 -and $obs.first.At -ge $d.ready -and
                            $obs.last.At -gt $obs.first.At -and $obs.last.At -le $row.timestamp*1000.0/$frequency -and
                            $obs.first.Under -ge 0 -and $obs.first.Under -le $obs.last.Under -and
                            $obs.last.Under -le $d.Under -and ($null -ne $obs.firstUnder) -eq ($obs.last.Under -gt 0)) 'supply clock'
                        foreach ($edge in $obs.first,$obs.last) {
                            Assert-True ($edge.State -in 3,4,5 -and $edge.Position -ge 0 -and $edge.Position -le $d.total -and
                                $edge.Rendered -ge 0 -and $edge.Rendered -le $d.total) 'supply endpoint'
                        }
                        foreach ($key in 'observer','play','render','firstUnder') {
                            $gap=$obs[$key]
                            if ($key -ceq 'firstUnder' -and !$gap) { continue }
                            Assert-True ($gap.Before.At -ge $obs.first.At -and $gap.After.At -le $obs.last.At -and
                                $gap.Before.At -le $gap.After.At) "supply interval $key"
                            foreach ($edge in $gap.Before,$gap.After) {
                                Assert-True ($edge.State -in 3,4,5 -and $edge.Position -ge 0 -and $edge.Position -le $d.total -and
                                    $edge.Rendered -ge 0 -and $edge.Rendered -le $d.total -and
                                    $edge.Under -ge 0 -and $edge.Under -le $d.Under) "supply position $key"
                            }
                            if ($key -ceq 'play') { Assert-True ($gap.Before.Position -ne $gap.After.Position) 'static play interval' }
                            if ($key -ceq 'render') { Assert-True ($gap.Before.Rendered -ne $gap.After.Rendered) 'static render interval' }
                            if ($key -ceq 'firstUnder') { Assert-True ($gap.After.Under -gt 0) 'empty supply underrun' }
                        }
                    }
                    Assert-True ($d.Contains('workerCost') -eq $workerCost) 'Worker cost marker'
                    if ($workerCost) {
                        $wc=$d.workerCost
                        Assert-True ($wc.begin -ge 300 -and $wc.begin -lt 500 -and $wc.end -ge 3500 -and
                            $wc.end -lt 3700 -and $wc.end + $wc.lastMs -lt $d.wall -and
                            $wc.firstMs -gt 0 -and $wc.lastMs -gt 0) 'Worker cost window'
                        foreach ($k in 'read','write','entered','exited') {
                            Assert-True (($wc[$k] -is [long] -or $wc[$k] -is [int]) -and $wc[$k] -ge 0) "Worker cost $k"
                        }
                        $seen=@{}
                        foreach ($role in $wc.roles) {
                            Assert-True ($role.group -cin 'cache','render','decode','other' -and
                                !$seen.Contains($role.group) -and ($role.count -is [long] -or $role.count -is [int]) -and $role.count -gt 0) 'Worker role'
                            $seen[$role.group]=$true
                        }
                        Assert-True ($seen.Count -gt 0 -and $wc.total.Cycles -gt 0) 'Worker cost empty'
                        foreach ($counter in @($wc.total)+@($wc.roles.sums)) {
                            foreach ($k in 'Kernel','User','Cycles') {
                                Assert-True (($counter[$k] -is [long] -or $counter[$k] -is [int]) -and
                                    $counter[$k] -ge 0) "Worker counter $k"
                            }
                        }
                    }
                    if($suite -ne 'end'){
                        $sample=$inputs[$id]
                        # Old archives predate the protocol 5 event-only suffix.
                        $tailCount=0
                        if ($first.protocol -eq 11 -or $d.Contains('eventProtocol') -or $d.Contains('cleanupMask')) {
                            Assert-True ($d.Contains('eventProtocol') -and $d.Contains('cleanupMask') -and
                                (($d.eventProtocol -eq 4 -and $d.cleanupMask -eq 0) -or
                                 ($d.eventProtocol -in 5,6 -and $d.cleanupMask -eq 65535))) "wrong terminal cleanup $id"
                            if ($d.eventProtocol -in 5,6) { $tailCount=16 }
                            if ($first.protocol -eq 11 -or $d.eventProtocol -eq 6) {
                                Assert-True ($first.protocol -eq 11 -and $d.eventProtocol -eq 6) "mismatched event/Worker ABI $id"
                            }
                        }
                        Assert-True ($null -ne $sample -and $d.seconds -eq $sample.seconds -and $d.observe -eq $sample.observe -and
                            $d.ProducerAtStop.EmittedRecordCount -eq $(if($d.hot){0}else{2*$sample.notes+16+$tailCount}) -and !$d.ProducerAtStop.IsFaulted) "wrong producer $id"
                        $atStop=$d.ProducerAtStop
                        Assert-True ($atStop.ProducedThroughFrame -eq $d.total -and $atStop.RequestedThroughFrame -ge $d.total -and
                            $atStop.FullySuppressedWindowCount -le $atStop.QueriedWindowCount -and
                            $atStop.FullySuppressedWindowCount -ge 0) "producer progress $identity"
                        # Only these full-length active fixtures cover every queried
                        # window cold and suppress all of them on warm playback.
                        if ($d.Contains('eventProtocol') -and $d.eventProtocol -in 5,6 -and
                            $suite -cin 'buffers','solo' -and !$d.Span -and
                            $d.name -cmatch '^\d+-(1600|16000)-(16|400)-active-full-[CH]$') {
                            $expectedSuppressed=if ($d.hot) { $atStop.QueriedWindowCount } else { 0 }
                            Assert-True ($atStop.QueriedWindowCount -gt 0 -and
                                $atStop.FullySuppressedWindowCount -eq $expectedSuppressed) "wrong full-window suppression $identity"
                        }
                        if ($d.Contains('packCount') -and $suite -cin 'matrix','buffers','smoke') {
                            Assert-True (($d.packCount -is [int] -or $d.packCount -is [long]) -and $d.packCount -gt 0 -and
                                ($d.packHits -is [int] -or $d.packHits -is [long]) -and
                                ($d.packMisses -is [int] -or $d.packMisses -is [long]) -and $d.packHits -ge 0 -and $d.packMisses -ge 0 -and
                                $(if ($d.hot) {$d.packHits+$d.packMisses -eq 0} else {$d.packHits+$d.packMisses -gt 0})) "source access $identity"
                            if ($null -ne $d.rolling) {
                                $rd=$d.rolling
                                foreach ($counter in 'QueryWindows','DemandPages','EndpointLookups','DecodedPageRequests',
                                    'ReusedSlices','MultiPageFallbacks','CapacityFallbacks','EmptyWindows','PeakPositions','Invalidations') {
                                    $n=$rd[$counter]
                                    Assert-True (($n -is [int] -or $n -is [long]) -and $n -ge 0 -and
                                        (!$d.hot -or $n -eq 0)) "rolling $counter $identity"
                                }
                                Assert-True ($rd.PeakPositions -le 8192 -and
                                    $rd.QueryWindows -eq $atStop.QueriedWindowCount-$atStop.FullySuppressedWindowCount -and
                                    $rd.DecodedPageRequests -le $d.packHits+$d.packMisses -and
                                    $rd.DecodedPageRequests+$rd.MultiPageFallbacks -le $rd.EndpointLookups -and
                                    $rd.EmptyWindows -le $rd.QueryWindows -and $rd.Invalidations -le $rd.DemandPages -and
                                    $rd.DemandPages -le $rd.QueryWindows) "rolling access $identity"
                            }
                        }
                        foreach($stage in $d.initialProducer,$atStop) {
                            Assert-True (!$stage.IsFaulted -and $stage.ProducedThroughFrame -ge 0 -and
                                $stage.ProducedThroughFrame -le $d.total -and $stage.RequestedThroughFrame -ge 0 -and
                                $stage.ProducerLagFrames -eq [Math]::Max(0L,[long]$stage.RequestedThroughFrame-$stage.ProducedThroughFrame)) "producer lag $identity"
                        }
                        $prefix=$id.Substring($id.IndexOf('-')+1)
                        $arm=$identity.Substring($identity.Length-1)
                        Assert-True ($identity -ceq "$id-$arm" -and $(if(!$d.hot){$arm -ceq 'C'}elseif($suite -eq 'block'){$arm -cin 'H','X','Y','K'}else{$arm -ceq 'H'})) "wrong temperature $id"
                        $pref="$prefix/$arm"
                    }else{
                        $sample=$inputs[$id]
                        $full=$identity -in 'full-cold','full-hot'
                        $stay=switch ($identity) {
                            'full-hot' {$true}
                            'tail-cold' {if(!$num){$sample.stay}else{!$sample.stay}}
                            'tail-hot' {if(!$num){!$sample.stay}else{$sample.stay}}
                            default {$sample.stay}
                        }
                        Assert-True (($full -or $identity -in 'tail-cold','tail-hot','tail-stop') -and
                            (!$num -or $identity -ne 'full-hot') -and $d.seconds -eq $sample.seconds -and $d.observe -and
                            $d.stay -eq $stay -and $d.hot -eq ($identity -in 'full-hot','tail-hot','tail-stop') -and
                            $d.from -eq $(if($full){0}else{$sample.seconds-10}) -and
                            $d.manualMs -eq $(if($identity -eq 'tail-stop'){350}else{0})) "wrong long playback $identity"
                        $pref="$id/$identity"
                    }
                    Check "play/$pref" @($d.seconds,$d.from,$d.stay,$d.manualMs,$d.hz,$d.buf,$d.mode,$d.total,$d.Bound,$d.Span,$d.Hits,$d.hot)
                    Assert-True ($d.released -and $d.total -eq ($d.seconds-$d.from)*$d.hz -and $d.hz -eq 48000 -and $d.buf -gt 0 -and
                        $d.Alloc1 -eq 0 -and $d.Alloc2 -eq 0 -and
                        $(if($d.manualMs){$d.LastFrame -lt $d.total -and $d.LastFrame -gt 0}else{$d.LastFrame -eq $d.total -and $d.Rendered -eq $d.total}) -and
                        $(if($d.hot){$d.Span -or ($d.Bound -gt 0 -and $d.Hits -eq $d.Bound)}else{!$d.Span -and $d.Hits -eq 0 -and $d.Bound -gt 0})) "incorrect execution $id"
                    Assert-True ($(if(!$d.stay){$d.CurrentTick -eq $d.from*2000L}
                        elseif(!$d.manualMs){$d.CurrentTick -eq $d.seconds*2000L}
                        else{$d.CurrentTick -ge $d.from*2000L -and $d.CurrentTick -lt $d.seconds*2000L})) "stop cursor $pref"
                    Assert-True ($d.deviceMs -gt 0 -and $d.deviceMs -le $d.startMs+0.001) "backend startup timing $pref"
                    Assert-True ($d.start -gt 0 -and $d.ready -ge $d.start -and $d.stop -ge $d.ready -and
                        $d.stop -le ($row.timestamp*1000.0/$frequency)+0.001 -and $d.stopMs+0.001 -ge $d.deviceStop -and
                        [Math]::Abs(($d.ready-$d.start)-$d.startMs) -lt 0.001 -and
                        [Math]::Abs(($d.stop-$d.ready)-$d.wall) -lt 0.001) "transport timing $pref"
                    # Watch sets the observed generation and timestamp in the same branch.
                    # Missing both is a sampling gap. A zero/different generation, or one
                    # half of an acknowledgement without the other, is not valid evidence.
                    Assert-True (($null -eq $d.ack -or ($d.observe -and $d.ack -gt 0)) -and
                        ($null -eq $d.ack) -eq ($null -eq $d.reply) -and
                        ($null -eq $d.ack) -eq ($null -eq $d.postReply)) "inconsistent acknowledgement $pref"
                    if($null -ne $d.reply -or $null -ne $d.postReply){
                        Assert-True ($null -ne $d.reply -and $null -ne $d.postReply -and
                            [Math]::Abs($d.deviceStop-$d.reply-$d.postReply) -lt 0.002) "stop timing $pref"
                    }
                    if($d.warning -ne 'None' -or $d.retention -ne 'Enabled' -or $d.cachePending -or $d.cacheTransient){
                        $gaps.Add("$pref/cache: $($d.warning) $($d.retention) $($d.cachePending) $($d.cacheTransient)")
                    }
                    foreach($metric in 'startMs','deviceMs','wall','stopMs','deviceStop','returnMs','uiPeakCommit','wPeakCommit',
                        'uiPeakWs','wPeakWs','peak','cachePhysical','before','after','Under'){
                        Metric "$pref/$metric" $d[$metric]
                    }
                    Metric "$pref/startAllocMiB" ($d.uiStart.alloc/1MB)
                    Assert-PlaybackTotals $d $pref
                    Metric "$pref/totalAllocMiB" ($d.uiTotal.alloc/1MB)
                    if ($d.Contains('packCount') -and $d.packCount -gt 0) {
                        Metric "$pref/packRequests" ($d.packHits+$d.packMisses)
                        Metric "$pref/packMisses" $d.packMisses
                    }
                    Metric "$pref/startWorkerReadMiB" ($d.wStart.read/1MB)
                    Metric "$pref/totalWorkerReadMiB" ($d.wTotal.read/1MB)
                    Metric "$pref/wallCPU" ((Rate $d.uiTotal)+(Rate $d.wTotal))
                    if($null -ne $d.initialProducer){Metric "$pref/prefilled" $d.initialProducer.EmittedRecordCount}
                    if($d.observe) {
                        Assert-True ($d.command -gt 0 -and (!$d.ack -or $d.command -eq $d.ack)) "wrong acknowledgement $id"
                        Assert-True ($d.command -gt [long]$lastStop[$id]) "reused stop generation $id"
                        $lastStop[$id]=$d.command
                        if(!$d.ack){$gaps.Add("$pref/ack")}
                        # First observed nonzero positions are upper bounds, not acoustic latency.
                        # A deliberate early stop need not reach either end marker.
                        $points='first','firstRender','reply','postReply','maxStall','maxLag','buffers','bufferMs'
                        if(!$d.manualMs){$points+='finalRender','endPlay','complete','poll'}
                        foreach($metric in $points){
                            if($null -eq $d[$metric]){$gaps.Add("$pref/$metric")}else{Metric "$pref/$metric" $d[$metric] -Signed}
                        }
                        if($null -ne $d.endPlay -and $null -ne $d.finalRender){
                            Metric "$pref/renderToSubmit" ($d.endPlay-$d.finalRender) -Signed
                        }
                    }
                    if($null -ne $d.uiLive -and $null -ne $d.wLive){
                        $main=Rate $d.uiLive
                        $child=Rate $d.wLive
                        Metric "$pref/mainCPU" $main
                        Metric "$pref/workerCPU" $child
                        Metric "$pref/totalCPU" ($main+$child)
                        Metric "$pref/allocMiB" ($d.uiLive.alloc/1MB)
                        Metric "$pref/workerReadMiB" ($d.wLive.read/1MB)
                        Metric "$pref/stopReadMiB" ($d.uiStop.read/1MB)
                        Metric "$pref/stopReads" $d.uiStop.reads
                        Metric "$pref/stopAllocMiB" ($d.uiStop.alloc/1MB)
                        Metric "$pref/stopWorkerWriteMiB" ($d.wStop.write/1MB)
                        Metric "$pref/gen2" $d.uiLive.g2
                    }else{$gaps.Add("$pref/steady")}
                    if($null -ne $d.ProducerAtStop){
                        Metric "$pref/queries" $d.ProducerAtStop.QueriedWindowCount
                        # The raw high-water request can extend past a very short song.
                        # Keep it, but only a missing in-range prefix is outstanding work.
                        Metric "$pref/rawLagAtStop" $d.ProducerAtStop.ProducerLagFrames
                        Metric "$pref/inRangeLagAtStop" ([Math]::Max(0L,
                            [Math]::Min([long]$d.total,[long]$d.ProducerAtStop.RequestedThroughFrame)-$d.ProducerAtStop.ProducedThroughFrame))
                    }
                }
                'block' {
                    $identity="$id/$($d.arm)"
                    $pref="block/$($d.rate)/$($d.tracks)/$($d.arm)"
                    Assert-True ($d.j -in 0,1,2,3,4 -and $d.arm -ceq 'CHXYK'[$d.j] -and $d.hold -eq ($d.j -in 2,3) -and
                        $(if(!$d.j){!$d.blocks}elseif($d.hold){$d.blocks -eq 864 -and $d.bytes -eq 110592512}else{$d.blocks -ge 864 -and $d.blocks -eq $d.requests})) $identity
                    foreach($k in 'blocks','requests','bytes'){Metric "$pref/$k" $d[$k]}
                }
                'device' {
                    Assert-True ($d.token -cmatch '^[A-F0-9]{64}$' -and $d.ChannelCount -eq 2 -and $d.SampleRate -eq 48000 -and $d.SampleFormat -eq 3) 'default device'
                    Check 'default/endpoint' $d
                }
                'range' {
                    $identity="$($d.pass)/$($d.n)/$($d.win)"
                    $pref="range/$($d.n)/$($d.win)"
                    Assert-True ($d.records.Count -eq 43 -and $d.n -in 16,400 -and $d.win -in 0,512,12000 -and
                        $d.pass -in 0,1,2 -and $d.count % 320016 -eq 0 -and $(if($d.win){$d.pages -ge 2}else{!$d.pages})) "reader $identity"
                    $k=-3
                    foreach($entry in $d.records) {
                        $tick=$(if($k%2){4213}else{2177})+3*$k
                        Assert-True ($entry.k -eq $k -and $entry.tick -eq $tick) "origin $identity/$k"
                        if($traced){
                            $call=$run.Compiles[$counterIndex++]
                            $elapsed=1000.0*($call.End-$call.Start)/$frequency
                            Assert-True ($call.Tick -eq $tick -and $elapsed -le $entry.ms+0.002 -and
                                $call.End -le $row.timestamp) "incremental timing $identity/$k"
                            if($k -ge 0){
                                Metric "$pref/incremental" $elapsed
                                Metric "$pref/incrementalJitMs" ($call.JitTicks/10000.0)
                            }
                        }
                        if($k -ge 0){
                            foreach($key in 'ms','hit','jit','gc','bytes'){Metric "$pref/$key" $entry[$key]}
                            if($d.pass){Metric "$pref/warm" $entry.ms}
                        }
                        $k++
                    }
                }
                'sim' {
                    $pref="$($d.hz)/$($d.tag)"
                    $identity="$pref/$($d.size)/$($d.stall)"
                    # Recompute the shape of the last regular pull. The two empty
                    # recovery polls aren't part of this sequence. Even zero frames
                    # has a terminal pull, containing a full block of padding.
                    $hz=$d.hz
                    $frames=switch -CaseSensitive ($d.tag){
                        'marker-0' {0}
                        'marker-1' {1}
                        'marker-24' {24}
                        'marker-8195' {8195}
                        'odd' {[math]::Floor(317*$hz/1920+0.5)}
                        'silent' {[math]::Floor(893*$hz/2000+0.5)}
                        'tempo' {[math]::Floor((531/120+1023/157.68+1613/73.25)*$hz/16+0.5)}
                        default {throw "Unknown simulated source $pref"}
                    }
                    Assert-True ($hz -in 8000,44100,48000,48001,96000,192000 -and
                        $id -ceq "simulated-$($d.tag)-$hz" -and $d.frames -eq $frames -and
                        $d.size -in 1,257,480,960,2400,4096 -and $d.stall -is [bool] -and
                        $d.callbacks -eq [math]::Max(1.0,[math]::Ceiling($frames/$d.size)) -and
                        $d.first -eq ($d.callbacks-1)*$d.size -and
                        $d.pad -eq ($d.size-($frames-$d.first))) "last pull $identity"
                    Check $pref @($d.reference,$d.frames)
                    Assert-True ($d.reference -cmatch '^[A-F0-9]{64}$' -and $d.alloc -eq 0 -and $d.delivered -eq $d.frames -and
                        $d.submitted -eq $d.callbacks*$d.size -and $d.submitted -eq $d.delivered+$d.pad -and
                        $d.pad -ge 0 -and $d.pad -le $d.size -and $d.UnderrunCount -eq [int]$d.stall) "callback $identity"
                }
                'size' {
                    if ($null -ne $queryOrder) {
                        Assert-True ($d.pageSize -eq 80 -and $d.sortSize -eq 128 -and
                            $d.minPageCount -eq 16384 -and $d.legacyFloor -eq 3145728) "query ABI $num"
                    }
                }
                'firstslice' {
                    $pos=$counts[$test]-1
                    $group=[int][math]::Floor($pos/2)
                    if ($num%2) { $group=3-$group }
                    $tracks=@(16,400,400,16)[$group]
                    $rate=@(1600,16000,1600,16000)[$group]
                    $warm=$pos%2 -eq 1
                    $identity="$tracks/$rate/$warm"
                    Assert-True ($suite -ceq 'firstslice' -and $pos -lt 8 -and $d.warm -is [bool] -and $warm -eq $d.warm -and
                        $d.tracks -eq $tracks -and $d.rate -eq $rate -and $d.seconds -eq $(if ($rate -eq 1600) {6} else {18}) -and
                        $id -ceq "firstslice-$num-$tracks-$rate" -and
                        $d.records -eq 4*$rate+16 -and $d.Musical -cmatch '^[A-F0-9]{64}$' -and
                        $d.Exact -cmatch '^[A-F0-9]{64}$') "first slice fixture $num/$pos"
                    Check "firstslice/$rate" $d.Musical
                    Check "firstslice/$tracks/$rate" @($d.Exact,$d.records)
                    Assert-True (($d.cores -is [int] -or $d.cores -is [long]) -and $d.cores -eq $r.LogicalCores) "first slice processor count $identity"
                    $c=$d.stats
                    foreach($v in $d.tracks,$d.rate,$d.seconds,$d.records,$d.misses,$d.requests,$c.QueryWindows,$c.DemandPages,
                        $c.EndpointLookups,$c.DecodedPageRequests,$c.ReusedSlices,$c.MultiPageFallbacks,$c.CapacityFallbacks,
                        $c.EmptyWindows,$c.PeakPositions,$c.Invalidations,$c.ColdPages,$c.ColdBytes,$c.ColdLanes) {
                        Assert-True (($v -is [int] -or $v -is [long]) -and $v -ge 0) "first slice counter $identity"
                    }
                    $pages=$tracks*2
                    $active=$rate -eq 16000 -and !$warm -and $r.LogicalCores -ge 4
                    Assert-True ($d.misses -eq $(if($warm){0}else{$pages}) -and $d.requests -eq 8*$pages -and
                        $c.QueryWindows -eq 8 -and $c.DemandPages -eq 8 -and $c.EndpointLookups -eq $d.requests -and
                        $c.DecodedPageRequests -eq $d.requests -and $c.PeakPositions -eq $pages -and
                        $c.ReusedSlices+$c.MultiPageFallbacks+$c.CapacityFallbacks+$c.EmptyWindows+$c.Invalidations -eq 0
                    ) "first slice reads $identity"
                    Assert-True ($(if ($active) {
                        $c.ColdPages -eq $pages -and $c.ColdLanes -eq [Math]::Min(4,[int]$r.LogicalCores-2) -and
                        $c.ColdBytes -ge 2MB -and $c.ColdBytes -le 32MB
                    } else { $c.ColdPages+$c.ColdLanes+$c.ColdBytes -eq 0 })) "first slice scheduling $identity"
                    Assert-True ($d.durations -is [array] -and $d.durations.Count -eq 8) "first slice length $identity"
                    foreach($v in $d.durations) {
                        Assert-True (($v -is [int] -or $v -is [long] -or $v -is [double]) -and
                            [double]::IsFinite($v) -and $v -gt 0) "first slice clock $identity"
                    }
                    Metric "firstslice/$identity/ms" $d.durations[0]
                    Metric "firstslice/$identity/rest/ms" ($d.durations[1..7] | Measure-Object -Sum).Sum
                    Metric "firstslice/$identity/totalMs" ($d.durations | Measure-Object -Sum).Sum
                }
                'query' {
                    $pref="query/$($d.rate)/$($d.tracks)/$($d.kind)/$($d.step)"
                    if ($null -ne $queryOrder) {
                        $n=$counts['query']-1
                        Assert-True ($d.round -eq $num -and $id -ceq "query-$num-$($d.rate)-$($d.tracks)-$($d.kind)" -and
                            $n -lt $queryOrder.Count -and "$id/$($d.step)/$($d.mode)" -ceq $queryOrder[$n] -and
                            $d.Musical -cmatch '^[A-F0-9]{64}$' -and $d.Exact -cmatch '^[A-F0-9]{64}$') "query matrix $num/$n"
                        Check "queryMusic/$($d.rate)" $d.Musical
                        foreach ($key in 'packRequests','packMisses') {
                            $v=$d[$key]
                            Assert-True (($v -is [int] -or $v -is [long]) -and $v -ge 0) "query access $pref"
                        }
                        Assert-True ($d.packRequests -gt 0 -and $d.packMisses -le $d.packRequests) "query access $pref"
                        # The pre-d1 binary exposes neither pool. Later
                        # versions expose both (including an unused pool).
                        $pooled=$null -ne $d.sortScratch
                        Assert-True ($pooled -eq ($null -ne $d.mergeScratch) -and
                            ($pooled -or $suite -ceq 'query')) "query scratch $pref"
                        if ($n -eq 0) { $poolExpected=$pooled }
                        Assert-True ($poolExpected -eq $pooled) "query scratch missing $pref"
                        if ($pooled) {
                            foreach ($key in 'sortScratch','mergeScratch') {
                                $pool=$d[$key]
                                foreach ($field in 'leases','capacity','retained') {
                                    $v=$pool[$field]
                                    Assert-True (($v -is [int] -or $v -is [long]) -and $v -ge 0) "query scratch $pref/$key"
                                }
                                $max=if ($key -ceq 'sortScratch') {131072} else {16384}
                                Assert-True ($pool.leases -ge $leaseCounts[$key] -and $d.sortScratch.leases -gt 0 -and
                                    $pool.capacity -le $max -and $pool.retained -le 8192 -and $pool.retained -le $pool.capacity) "query scratch $pref/$key"
                                $leaseCounts[$key]=$pool.leases
                            }
                        }
                    }
                    if ($suite -eq 'rolling') {
                        Assert-True ($d.mode -cin 'direct','adaptive','fixed','seven') 'rolling comparison mode'
                        $pref += "/$($d.mode)"
                        Assert-True ($d.packRequests -ge $d.packMisses -and $d.packMisses -ge 0 -and
                            $d.sortScratch.retained -le 8192 -and $d.mergeScratch.retained -le 8192) "reader budget $pref"
                        if ($d.mode -eq 'direct') {
                            Assert-True ($null -eq $d.rolling) "unexpected reader $pref"
                        } else {
                            $cap=if ($d.mode -eq 'seven') {7} else {8192}
                            Assert-True ($d.rolling.QueryWindows -eq $d.q -and
                                $d.rolling.PeakPositions -le $cap -and $d.rolling.DemandPages -gt 0 -and
                                $d.rolling.DecodedPageRequests -le $d.packRequests -and
                                ($d.mode -ne 'seven' -or $d.rolling.CapacityFallbacks -gt 0)) "rolling reader $pref"
                            $active=if ($d.kind -ceq 'active') {$d.tracks} else {16}
                            $lifetimeFrames=if ($d.mode -ceq 'adaptive') {[Math]::Min(12000,[int](4*$d.step))} else {12000}
                            $span=[math]::Floor($lifetimeFrames/$d.step)
                            $rdr=$d.rolling
                            Assert-True ($rdr.DemandPages -eq [math]::Ceiling($d.q/$span) -and
                                $rdr.PeakPositions -eq [math]::Min([long]$cap,[long](2*$active)) -and
                                $rdr.MultiPageFallbacks -eq 0 -and $rdr.CapacityFallbacks -eq (2*$active-$rdr.PeakPositions)*$d.q -and
                                $rdr.ReusedSlices+$rdr.EndpointLookups+$rdr.CapacityFallbacks -eq 2L*$active*$d.q -and
                                $rdr.DecodedPageRequests -le $rdr.EndpointLookups -and
                                ($d.mode -eq 'seven' -or $rdr.DecodedPageRequests -eq $d.packRequests)) "rolling calls $pref"
                        }
                        Metric "$pref/packRequests" $d.packRequests
                    }
                    $identity=$pref
                    Check "query/$($d.rate)/$($d.tracks)/$($d.kind)" @($d.c,$d.Exact,$d.Musical)
                    Assert-True ($d.c -eq 6*$d.rate+16 -and $d.q -eq [math]::Ceiling(144000/$d.step)) $pref
                    Metric "$pref/totalMs" $d.total
                    Metric "$pref/allocMiB" ($d.alloc/1MB)
                    Metric "$pref/peakMs" $d.peak
                    if ($d.Contains('median')) {
                        Assert-True ($d.median -le $d.p95 -and $d.p95 -le $d.peak -and
                            $d.overPeriod -ge 0 -and $d.overPeriod -le $d.q) "window timing $identity"
                        foreach ($k in 'median','p95','overPeriod','gc','jit') { Metric "$pref/$k" $d[$k] }
                    }
                }
                'boundary' {
                    $identity="$id/$($d.file)"
                    $half=$d.kind -ceq 'half'
                    $ticksPerMinute=if($half){4000*240}else{32767*300}
                    $frame=[Math]::Floor((($d.end-$d.start)*60L*$d.hz+[Math]::Floor($ticksPerMinute/2))/$ticksPerMinute)
                    Assert-True ($id -ceq "$($d.kind)-$($d.start)-$($d.end)-$($d.hz)" -and
                        $d.file -is [bool] -and $d.end -gt $d.start -and $d.expected -eq $frame) "boundary frame model $identity"
                    Check $identity @($d.kind,$d.start,$d.end,$d.hz,$d.expected)
                    $equal=$null -ne $d.actual -and $d.actual -eq $d.expected -and $null -eq $d.observed
                    if($d.kind -eq 'controller' -and $equal){
                        $equal=(($d.cc | ForEach-Object {"$($_.SampleFrame):$($_.value)"}) -join ';') -ceq '0:127;243:40;2930:127'
                    }
                    Assert-True ($d.matches -eq $equal) "wrong frame result $identity"
                    if($d.matches){
                        $ranges=(($d.spans | ForEach-Object {
                            Assert-True ($_.StartFrame -ge 0 -and $_.EndFrame -gt $_.StartFrame -and $_.EndFrame -le $d.actual) "invalid span $identity"
                            "$($_.StartFrame):$($_.EndFrame)"
                        }) -join ';')
                        $required=switch ($d.kind) {
                            'abut' {'243:361'}
                            'gap' {'0:243;243:2930'}
                            'apart' {'244:361'}
                            {$_ -in 'empty','logic','trim','later'} {''}
                            'one-positive' {'243:244'}
                            'short' {if($d.start -eq 829){'0:1'}else{''}}
                            'other' {'0:2930'}
                            'covered' {if($d.expected){"0:$($d.expected)"}else{''}}
                            {$_ -in 'half','controller','tiny-note','overlap'} {"0:$($d.expected)"}
                            default {$null}
                        }
                        if($null -ne $required){Assert-True ($ranges -ceq $required) "wrong span $identity"}
                    }
                }
                'window' {
                    $identity="$($d.ppqn)/$($d.path)"
                    $cuts=if($d.ppqn -eq 32767){243,12000}else{20750,1023975}
                    $paths='resident','wide',"split-$($cuts[0])","demand-$($cuts[0])","split-$($cuts[1])","demand-$($cuts[1])"
                    Assert-True ($d.ppqn -in 960,32767 -and $id -ceq "windows-$($d.ppqn)" -and
                        $d.path -cin $paths -and $d.paged -eq ($d.path -cne 'resident') -and
                        $d.tempo -eq $(if($d.ppqn -eq 32767){300}else{120}) -and
                        $d.end -eq $(if($d.ppqn -eq 32767){17579}else{1500000}) -and
                        ($d.expected -join ';') -ceq ((Get-WindowReference $d.ppqn) -join ';')) "window reference $identity"
                    Check $identity $d.expected
                    Assert-True ($d.expected.Count -eq 20 -and $d.matches -eq (($d.expected -join ';') -ceq ($d.actual -join ';'))) $identity
                }
                'started' {
                    $identity=$id
                    $inputs[$id]=$d
                    $pref=$d.name
                    $nextCommand[$id]=0
                    Check $pref @($d.rate,$d.tracks,$d.dpi,$d.ActualWidth,$d.ActualHeight,$d.hot,$d.Bound,$d.Hits,$d.Span,$d.Vm,$d.length,$d.mode,$d.index,$d.tail)
                    Assert-True ($d.dpi -gt 0 -and $d.ActualWidth -gt 0 -and $d.ActualHeight -gt 0 -and $d.t0 -gt 0) "window size $pref"
                    Assert-True ($d.Bound -eq 16 -and $(if($d.hot){$d.Span -or $d.Hits -eq 16}else{!$d.Span -and $d.Hits -eq 0})) "WPF temperature $pref"
                    Metric "$pref/startMs" $d.start
                }
                'ui' {
                    $identity=$id
                    Assert-True ($d.name -ceq $inputs[$id].name -and $d.editable -and $d.released -and $d.Stopped -ge $d.Stopping -and
                        $d.Stopping -gt 0 -and $d.FirstInput -gt 0 -and $d.rate -eq 48000 -and $d.buffer -gt 0) "UI stop $id"
                    $pref=if($suite -eq 'window'){"window/$($inputs[$id].rate)/$($inputs[$id].tracks)/$($inputs[$id].mode)"}else{$d.name}
                Assert-True ($d.Contains('dispatch') -eq $dispatchTrace) "dispatch trace missing or unexpected $id"
                if($dispatchTrace){
                    $obs=$d.dispatch
                    Assert-True ($obs.Time -gt 0 -and $obs.Time -le $d.Stopping -and
                        $obs.calls -ge 0 -and $obs.calls -le 4096) "invalid dispatch origin $id"
                    if($obs.overlap -or $obs.overflow){$gaps.Add("Dispatcher overlap/overflow $id")}
                if ($r.StopDispatch -ceq 'stopping-ui-2') {
                    $sample=$obs.supply
                    Assert-True (($sample.At -gt 0) -eq ($d.MaxUnder -gt 0) -and $sample.Gap -ge 0 -and
                        ($sample.At -eq 0 -or $sample.At -ge $d.T0) -and $sample.Consumed -ge 0 -and
                        $sample.Rendered -ge 0 -and $sample.Consumed -le $d.Total) "bad supply time $id"
                }
                    foreach($stage in 'untilStopped','afterStopped'){
                        $slice=$obs[$stage]
                        Assert-True ($slice.wall -ge 0 -and $slice.jit -ge 0 -and $slice.pauses -ge 0 -and
                            $slice.uiBytes -ge 0 -and $slice.occupied -ge $slice.max -and $slice.max -ge 0 -and
                            ($obs.overlap -or $slice.wall -ge $slice.occupied-0.001)) "invalid dispatch interval $id"
                        foreach($field in 'wall','uiBytes','pauses','jit','occupied','max'){
                            Metric "$pref/$stage/$field" $slice[$field]
                        }
                    }
                }
                    $inputCase=$inputs[$id]
                    $mode=$inputCase.mode
                    $expectedCommands=switch ($mode) {
                        'tipquick' {5}
                        { $_ -in 'tipscreen0','tipscreen1' } {35}
                        { $_ -in 'scroll','listen' } {8}
                        'vbatch' {9}
                        'vfail' {3}
                        default {0}
                    }
                    Assert-True ($d.MaxFrame -ge 0 -and $d.MaxFrame -le $d.Total -and
                        $d.MaxRender -ge 0 -and $d.MaxRender -le $d.Total) (
                        "UI position out of range $id (consumed=$($d.MaxFrame), rendered=$($d.MaxRender), total=$($d.Total))")
                    Assert-True ($nextCommand[$id] -eq $expectedCommands -and $d.State -eq 0 -and
                        $d.manual -eq ($mode -in 'early','manual','endmanual') -and
                        $d.FirstInput -le $row.timestamp*1000.0/$frequency) "UI command sequence or terminal state $id"
                    if($null -ne $d.Reply){
                        Assert-True ($null -ne $d.afterReply -and [math]::Abs(($d.FirstInput-$d.Reply)-$d.afterReply) -lt 0.001) "post-reply timing $id"
                    }else{Assert-True ($null -eq $d.afterReply) "post-reply timing without acknowledgement $id"}
                    $tail=$mode.StartsWith("end")
                    $wantLength=if($tail){10}else{$inputCase.length}
                    $expectedTick=if($inputCase.mode.Contains("stay")){2000L*$inputCase.length}elseif($tail){2000L*($inputCase.length-10)}else{0}
                    Assert-True ($d.CurrentTick -eq $expectedTick -and $d.Total -eq $wantLength*48000L -and
                        $d.command -gt 0 -and $d.T0 -ge $inputCase.t0 -and $d.Stopping -ge $d.T0 -and $d.FirstInput -ge $d.Stopped) "UI cursor or clock $id"
                    Check "$pref/format" @($d.Total,$d.rate,$d.buffer,$d.manual)
                    foreach($point in 'FirstFrame','Unlocked','Terminal','LastValid','LastRendered'){
                        if($null -ne $d[$point]){Metric "$pref/$point" ($d[$point]-$d.Stopping) -Signed}
                        elseif(!$d.manual -or $point -in 'FirstFrame','Unlocked'){$gaps.Add("$id/$point")}
                    }
                    Metric "$pref/stopMs" ($d.Stopped-$d.Stopping)
                    Metric "$pref/input" ($d.FirstInput-$d.Stopping)
                    if($null -ne $d.Reply){
                        Metric "$pref/ack" ($d.Reply-$d.Stopping) -Signed
                        Metric "$pref/postAck" ($d.FirstInput-$d.Reply) -Signed
                    }else{$gaps.Add("$id/ack")}
                    Metric "$pref/mainCPU" (Rate $d.ui)
                    Metric "$pref/workerCPU" (Rate $d.worker)
                    Metric "$pref/totalCPU" ((Rate $d.ui)+(Rate $d.worker))
                    Assert-ProcessSample $d.ui $false "$id/main"
                    Assert-ProcessSample $d.worker $true "$id/worker"
                    Metric "$pref/mainReadMiB" ($d.ui.read/1MB)
                    Metric "$pref/workerWriteMiB" ($d.worker.write/1MB)
                    Metric "$pref/workerReadMiB" ($d.worker.read/1MB)
                    Metric "$pref/allocMiB" ($d.ui.alloc/1MB)
                    foreach($part in 'during','end'){
                        Assert-WindowSample $d[$part] "$id/$part"
                        foreach($m in 'input','frame','cursor','audio'){
                            if($null -ne $d[$part][$m].max){Metric "$pref/$part/$m" $d[$part][$m].max}
                            else{$gaps.Add("$id/$part/$m")}
                        }
                    }
                }
                'tip' {
                    $identity="$id/$($d.index)"
                    Assert-True ($d.name -ceq $inputs[$id].name -and $d.index -eq $nextCommand[$id] -and
                        $d.openAt -ge $inputs[$id].t0 -and $d.closeAt -ge $d.openAt -and
                        $d.closeAt -le $row.timestamp*1000.0/$frequency) "tooltip sequence $identity"
                    $nextCommand[$id]++
                    $pref="tooltip/$($d.k)"
                    Assert-True (($d.k -in 'auto','warm','inside','exact','none') -and
                        $(if($d.k -eq 'none'){!$d.open -and !$d.real}else{$d.open -and $d.real})) $identity
                    Assert-True ($tipMeasurement -eq $d.Contains('presenter')) "tip evidence/label mismatch $identity"
                    if($tipMeasurement -and $d.k -ceq 'auto') {
                        $p=$d.presenter
                        if(!$carrier){$carrier=$p.carrier}
                        Assert-True ($carrier -cin 'native','window' -and $p.carrier -ceq $carrier -and
                            $true.Equals($p.ready) -and $true.Equals($p.layout) -and $true.Equals($p.hit) -and
                            $true.Equals($p.complete) -and $true.Equals($p.closed) -and
                            $p.validBefore -is [bool] -and $d.label -ceq 'Project Settings' -and
                            $(if($carrier -ceq 'window'){ $d.pos -gt 0 -and $d.dx -eq $d.dpi }else{ $null -eq $d.pos })) "tip display, hit or dismissal $identity"
                        Metric "$pref/enter" $p.enterMs
                        Metric "$pref/enter-alloc" $p.enterBytes
                        Metric "$pref/combined" ($d.ms+$p.enterMs)
                    } elseif($tipMeasurement){Assert-True ($null -eq $d.presenter) "spurious auto tip $identity"}
                    foreach($part in 'before','around','after'){Assert-WindowSample $d[$part] "$identity/$part"}
                    Check $identity @($d.k,$d.label,$d.dpi,$d.dx)
                    Metric "$pref/open" $d.ms
                    Metric "$pref/close" $d.closeMs
                    Metric "$pref/alloc" $d.bytes
                    foreach($m in 'cursor','input','frame','audio'){
                        if($null -ne $d.around[$m].max){Metric "$pref/$m" $d.around[$m].max}
                        else{$gaps.Add("$identity/$m")}
                    }
                }
                'switch' {
                    $identity="$id/$($d.i)"
                    Assert-True ($inputs[$id].mode -in 'listen','scroll' -and $d.name -ceq $inputs[$id].name -and
                        $d.i -eq $nextCommand[$id] -and $d.at -ge $inputs[$id].t0 -and
                        $d.at -le $row.timestamp*1000.0/$frequency -and $d.CurrentTick -ge 0 -and
                        $d.CurrentTick -lt 2000L*$inputs[$id].length) "wrong switch $identity"
                    $nextCommand[$id]++
                    if($d.i -in 1,2,4,5 -and $inputs[$id].mode -eq 'listen'){
                        $pref="listen/$($inputs[$id].rate)/$($inputs[$id].tracks)/$($d.i)"
                        Metric "$pref/ms" $d.ms
                        Metric "$pref/jit" $d.jit
                        Metric "$pref/gc" $d.gc
                        if($traced){
                            $inside=@($run.Compiles | Where-Object { $_.Start*1000.0/$frequency -ge $d.at -and $_.End -le $row.timestamp })
                            Assert-True ($inside.Count -le 1) "multiple compiles per action $identity"
                            if($inside.Count){
                                $call=$inside[0]
                                # The log timestamp can follow the end of the UI action.
                                # Use the action's own (rounded) interval as well.
                                Assert-True ($call.End*1000.0/$frequency -le $d.at+$d.ms+0.001 -and
                                    $counterIndex -lt $run.Compiles.Count -and
                                    $call.Start -eq $run.Compiles[$counterIndex].Start) "compile attribution $identity"
                                $counterIndex++
                                Metric "$pref/incremental" (1000.0*($call.End-$call.Start)/$frequency)
                                Metric "$pref/incrementalJitMs" ($call.JitTicks/10000.0)
                            }
                        }
                    }
                }
                'batch' {
                    $identity="$id/$($d.i)"
                    Assert-True ($inputs[$id].mode -eq 'vbatch' -and $d.name -ceq $inputs[$id].name -and
                        $d.i -eq $nextCommand[$id] -and $d.trackCount -eq 400 -and $d.chosen -eq 266 -and
                        $d.audible -ge 0 -and $d.audible -le 400 -and ($d.i -ne 8 -or $d.audible -eq 400)) "batch $identity"
                    $nextCommand[$id]++
                    Check "batch/$($d.i)/audible" $d.audible
                    Metric "batch/$($d.i)/ms" $d.took
                    foreach($counter in 'jit','methods','alloc','gc') {
                        Assert-True ($d.Contains($counter) -eq $monitorTimings) "monitor timing field $counter $identity"
                        if ($monitorTimings) { Metric "batch/$($d.i)/$counter" $d[$counter] }
                    }
                    if ($monitorTimings) {
                        Assert-True ($d.methods -is [long] -and $d.alloc -is [long]) "monitor counts $identity"
                    }
                }
                'rejected' {
                    $identity="$id/$($d.i)"
                    Assert-True ($inputs[$id].mode -eq 'vfail' -and $d.name -ceq $inputs[$id].name -and
                        $d.i -eq $nextCommand[$id] -and $d.audible -eq 1056 -and $d.survived) "rollback $identity"
                    $nextCommand[$id]++
                    Metric 'reject/ms' $d.wall
                }
                'uiloop' {
                    $identity=$id
                    $i=$counts['uiloop']-1
                    $loopTicks=@(1,317,893,2000)[$i]
                    Assert-True ($i -lt 4 -and $d.name -ceq "10-16-160-normal-$i-loop$loopTicks" -and
                        $d.released -and $d.Total -eq $loopTicks*24 -and $d.Repeats -ge 5) "loop cleanup $id"
                    $stops=0; $time=0
                    foreach($state in $d.states){
                        Assert-True ($state.at -ge $time -and $state.at -le $row.timestamp*1000.0/$frequency) "loop state clock $id"
                        $time=$state.at
                        if($state.state -ceq 'Stopping'){$stops++}
                    }
                    Assert-True ($stops -eq $d.Repeats -and $d.states[-1].state -ceq 'Stopped') "loop state count $id"
                    # Five real cold restarts, then the operator Stop. The
                    # transition list is event-driven (not 4 ms sampling).
                    # Keep any Buffering transitions for the separate health check.
                    $sequence=$d.states.state -join ','
                    Assert-True ($sequence -cmatch '^(?:Playing,|Buffering,)*(?:Stopping,Preparing,(?:Playing,|Buffering,)+){5,}Stopping,Stopped$') "loop restart order $id"
                    # Sampling can miss short generations. Check those actually seen.
                    $key=0; $time=0
                    foreach($gSeen in $d.g){
                        Assert-True ($gSeen.key -gt $key -and $gSeen.a -ge $time -and $gSeen.b -ge $gSeen.a -and
                            $gSeen.first -ge 0 -and $gSeen.last -ge $gSeen.first -and $gSeen.last -le $d.Total) "loop generation $id"
                        $key=$gSeen.key; $time=$gSeen.b
                    }
                    Check "loop/$($d.name)" $d.Total
                    Assert-WindowSample $d.all "$id/all"
                    foreach($m in 'input','frame','cursor','audio'){
                        if($null -ne $d.all[$m].max){Metric "loop/$($d.name)/$m" $d.all[$m].max}
                        else{$gaps.Add("$id/all/$m")}
                    }
                }
                'plan' {
                    $identity=$d.Tag
                    $notes=@{tiny=1;one=1;sub=1;odd=2;silent=3;tempo=10;limit=104;long=87}
                    Assert-True ($notes.Contains($identity) -and $d.frames -eq $cycleFrames[$identity] -and $d.frames -eq $d.expected -and
                        !$d.oldNote -and $d.resets -gt 0 -and $d.notes -eq $notes[$identity] -and
                        $d.first -eq $(if($identity -eq 'silent'){7200}else{0}) -and
                        $d.start -eq $(if($identity -eq 'limit'){127}else{83}) -and
                        $d.offs -eq $(if($identity -eq 'limit'){105}else{2}) -and $d.order.Count -gt 0) "loop plan $id"
                    Check "loop-plan/$identity" $d
                    $inputs[$identity]=$d
                }
                'ref' {
                    $identity=$d.Tag
                    Assert-True ($d.equal -and $d.frames -eq $inputs[$identity].frames -and $d.sha256 -cmatch '^[0-9A-F]{64}$') 'reference PCM'
                    Assert-True ($d.peak -gt 0 -and $d.peak -le 0.891252 -and
                        ($identity -cne 'limit' -or $d.peak -ge 0.89125) -and
                        $d.first -ge $(if($identity -ceq 'one'){-1}else{0}) -and $d.first -lt $d.frames) "reference waveform $identity"
                    Check "pcm/$identity" @($d.frames,$d.sha256)
                }
                'offline' {
                    $identity="$($d.Tag)/$($d.kind)"
                    Assert-True ($d.Length -eq $inputs[$d.Tag].frames -and $d.mismatch -eq 0 -and $d.pullAlloc -eq 0 -and $d.UnderrunCount -eq 0 -and
                        $d.firstBad -eq -1 -and $d.ProducerCompleted -and $d.kind -in 'short','ahead' -and
                        $d.output -eq $d.rounds*$d.Length -and $d.output -eq $d.ReadPositionFrame -and $d.output -eq $d.WritePositionFrame) $identity
                    Assert-OfflineSeams $d $identity
                    Check $identity @($d.output,$d.split,$d.requests)
                    Metric "$identity/ms" $d.ms
                }
                'epoch' {
                    Assert-True ($d.barriers -eq 1024 -and $d.UnderrunCount -eq $d.waits -and $d.drops -eq 1024 -and $d.checks -eq 4915200 -and $d.waits -eq 205 -and $d.cross -eq 419) 'invalid injected wait results'
                }
                'continuous' {
                    $identity="$($d.Tag)/$($d.kind)/$($d.induced)"
                    $shortRounds=@{one=120001;tiny=10001;sub=1001;odd=17;silent=13;limit=13}
                    $aheadRounds=@{odd=19;silent=19;tempo=3;limit=19;long=2}
                    $expectedRounds=if($d.induced){if($d.Tag -ceq 'odd' -and $d.kind -ceq 'short'){19}}
                        elseif($d.kind -ceq 'short'){$shortRounds[$d.Tag]}
                        elseif($d.kind -ceq 'ahead'){$aheadRounds[$d.Tag]}
                    Assert-True ($expectedRounds -and $d.rounds -eq $expectedRounds -and $d.Total -eq $d.ConsumedFrameCount -and
                        $d.Calls -le $d.CallbackCount -and $d.AtLastBoundary -lt $d.rounds -and $d.AtLastBoundary -ge 0 -and
                        $d.Setups -eq $(if($d.kind -ceq 'short'){0}else{$d.rounds})) "continuous coverage $identity"
                    Check $identity @($d.rounds,$d.expected,$d.ActualBufferFrameCount)
                    foreach($measurement in 'first','maxFill','maxUs','SetupAlloc','alloc'){
                        Metric "$identity/$measurement" $d[$measurement]
                    }
                    Assert-True ($d.expected -eq $inputs[$d.Tag].frames*$d.rounds -and $d.Total -eq $d.expected -and $d.Corrupt -eq 0 -and $d.CallbackAllocatedBytes -eq 0 -and
                        $d.period -eq $cycleFrames[$d.Tag] -and $d.Calls -gt 0 -and $d.Short -eq 0 -and
                        (!$d.induced -or ($d.Silent -gt 0 -and $d.rec -eq 1 -and $d.at -eq $d.resume -and $d.UnderrunCount -eq 1))) $identity
                    Metric "$identity/ms" $d.wall
                }
                'drain-fault' {
                    $identity=$d.fault
                    $code=@{unaligned=2;stalled=3;lost=0;cancel=0;cancelLost=0}[$identity]
                    $expectedState=if($code){'Faulted'}elseif($identity -cin 'lost','cancelLost'){'OutputDeviceUnavailable'}else{'Stopped'}
                    Assert-True ($inject -and $null -ne $code -and $d.FaultCode -eq $code -and $d.result -ceq $expectedState -and
                        $d.total -eq 7925 -and $d.restartFrames -eq $d.total -and $d.Allocation -eq 0 -and $d.Underruns -eq 0 -and
                        $d.elapsed -gt 0 -and $d.elapsed -lt 5000 -and $d.wait -ge 0 -and
                        ($identity -cne 'stalled' -or $d.elapsed -ge 1000) -and
                        $d.PersistentPlaybackAcceptedGeneration -gt 0 -and
                        $d.PersistentResponseGeneration -eq $d.PersistentPlaybackAcceptedGeneration+[int]($code -ne 0)) "bad fault case $identity"
                    Metric "$identity/outcome" $d.elapsed
                    Metric "$identity/stop" $d.wait
                }
                'tail' {
                    $identity="$($d.Tag)/$($d.i)"
                    $prior=$previousPlayback[$d.Tag]
                    Assert-True ($(if ($null -eq $prior){$d.i -eq 0}else{
                        $d.i -eq $prior.i+1 -and $d.generation -gt $prior.generation
                    })) "non-increasing tail generation $identity"
                    $previousPlayback[$d.Tag]=$d
                    $interrupt=$d.i -eq 2 -and $d.Tag -cin 'odd','silent'
                    if ($d.i -in 4,5) {
                        Assert-True ($tailRebuild -and $d.Tag -cin 'odd','silent' -and
                            $d.monitorAt -ge $d.total-2400 -and ($d.monitorAt -eq $d.total) -eq ($d.i -eq 5) -and
                            $d.monitorQpc -gt $run.Rows[0].timestamp -and $d.monitorQpc -lt $d.handoff) 'missed monitor window'
                    }
                    Assert-True ($drain -and $d.Tag -cin 'one','tiny','silent','odd' -and $d.i -in 0,1,2,3,4,5 -and
                        $id -ceq "endpoint-$($d.Tag)-$($d.i)" -and $d.total -eq $inputs[$d.Tag].frames -and
                        $d.interrupt -eq $interrupt -and $d.first -ceq $(if($interrupt){'Playing'}else{'Completed'}) -and
                        $d.final -ceq $(if($interrupt){'Stopped'}else{'Completed'}) -and $d.released -and
                        $d.generation -gt 0 -and $d.PersistentResponseGeneration -eq $d.generation -and
                        $d.submission -ge $run.Rows[0].timestamp -and $d.handoff -ge $d.submission -and
                        $d.returned -ge $d.handoff -and $d.returned -le $row.timestamp -and
                        $d.FaultCode -eq 0 -and $d.ActualDeviceBufferFrameCount -gt 0 -and
                        $d.CallbackAllocatedBytes -eq 0 -and $d.RenderingAllocatedBytes -eq 0 -and $d.UnderrunCount -ge 0) $identity
                    foreach($k in 'PositionFrame','RenderPositionFrame','LastFrame','Rendered','finalPos','finalRender'){
                        Assert-True ($d[$k] -eq $d.total) "$identity/$k"
                    }
                    Check $identity @($d.total,$d.ActualDeviceBufferFrameCount)
                    Metric "$identity/handoff" (($d.handoff-$d.submission)*1000.0/$first.frequency)
                    Metric "$identity/return" (($d.returned-$d.handoff)*1000.0/$first.frequency)
                }
                'frontier' {
                    $identity="$($d.Tag)/$($d.i)"
                    Check $identity @($d.delay,$d.period,$d.ActualBufferFrameCount)
                    Assert-True ($d.delay -eq $(if($d.i -lt 3){0}else{80}) -and $d.i -ge 0 -and $d.i -lt 6 -and
                        $d.frontier -ge 0 -and $d.frontier -le $d.consumed -and $d.queued -eq ($d.consumed-$d.frontier) -and
                        $d.period -eq $inputs[$d.Tag].frames -and $d.Corrupt -eq 0 -and $d.Total -eq $d.period -and $d.CallbackAllocatedBytes -eq 0) $identity
                    if($d.consumed -eq $d.period){Metric "$($d.Tag)/wait$($d.delay)/queued" $d.queued}
                    else{$gaps.Add("$identity/counter")}
                }
                'zero-actual' {
                    $identity=$d.Tag
                    Assert-True (!$d.locked -and $d.hz -eq 48000 -and $identity -in 'zero','zeroEmpty') "task release $identity"
                    if($d.observed -ne 'no exception'){
                        $parameter=if($identity -eq 'zero'){'startFrame'}else{'bufferingRecoveryMemoryFrameCapacity'}
                        Assert-True ($d.State -eq 5 -and $d.observed -ceq $parameter) "unexpected zero-frame error: $identity"
                        $needsRecovery[$id]=$identity
                    }elseif ($d.Contains('accepted') -or $d.Contains('generation') -or $d.Contains('Starts') -or
                        $d.Contains('Stops') -or $d.Contains('loop')){
                        Assert-True ($d.Contains('accepted') -and $d.Contains('generation') -and $d.Contains('Starts') -and
                            $d.Contains('Stops') -and $d.loop -is [bool] -and !$d.loop -and $d.State -eq 0 -and
                            $d.accepted -ge 0 -and $d.generation -eq $d.accepted -and $d.Starts -eq 0 -and $d.Stops -eq 0) "zero loop backend activity $identity"
                    }else{
                        # This old fixture stops a still-running transport. It cannot prove
                        # a zero-frame loop ended normally before opening a device.
                        Assert-True ($d.State -eq 0) "zero-frame terminal state: $identity"
                        $gaps.Add("$id/zero-frame: confirm no playback or forced Stop via VI-b2")
                    }
                }
                'recover' {
                    $identity=$d.Tag
                    Assert-True ($needsRecovery[$id] -ceq $identity -and !$d.locked -and $d.State -eq 0 -and
                        $d.total -eq $(if($identity -eq 'zero'){537}else{783})) "recovery $identity"
                    $needsRecovery.Remove($id)
                }
                'restart' {
                    $pref="$($d.Tag)/$($d.period)"
                    $identity="$pref/$($d.i)"
                    Check "$pref/clock" @($d.hz,$d.total,$d.deviceBuffer)
                    Assert-True ($d.frames -eq $d.total -and $d.total -eq $cycleFrames[$d.Tag] -and $d.hz -eq 48000 -and
                        ($d.period -eq 33 -or ($d.period -eq 1 -and $d.Tag -eq 'odd')) -and
                        $d.i -ge 0 -and $d.i -lt $(if($d.Tag -eq 'long'){2}else{5})) "restart $identity"
                    Assert-True ($d.stopAt -gt 0 -and $d.deviceBuffer -gt 0 -and
                        (($null -eq $d.poll) -eq ($d.endAt -eq 0)) -and
                        ($null -eq $d.poll -or [Math]::Abs($d.stopAt-$d.endAt-$d.poll) -lt 0.001) -and
                        (($null -eq $d.softwareGap) -eq ($d.lastAt -eq 0 -or $d.nextAt -eq 0)) -and
                        ($null -eq $d.softwareGap -or [Math]::Abs($d.nextAt-$d.lastAt-$d.softwareGap) -lt 0.001) -and
                        $d.update+0.001 -ge ($d.stop+$d.prepare+$d.start)) "restart clock $identity"
                    foreach($key in 'poll','stopReply'){
                        if($null -ne $d[$key]){Metric "$pref/$key" $d[$key] -Signed}else{$gaps.Add("$identity/$key")}
                    }
                    # An update restarts exactly the transport that the next row consumes.
                    $lastRestart=$previousRestart[$pref]
                    Assert-True ($(if($null -eq $lastRestart){$d.i -eq 0}
                        else{$lastRestart.i+1 -eq $d.i -and ($null -eq $lastRestart.next -or $null -eq $d.gen -or $lastRestart.next -eq $d.gen)})) "restart continuity $identity"
                    $previousRestart[$pref]=$d
                    if($null -eq $d.gen -or $null -eq $d.next){$gaps.Add("$identity/generation")}
                    else{Assert-True ($d.next -gt $d.gen) "restart generation $identity"}
                    foreach($key in 'stop','prepare','start','update','softwareGap','roundMs') {
                        if($null -ne $d[$key]){Metric "$pref/$key" $d[$key]}else{$gaps.Add("$identity/$key")}
                    }
                }
                'interrupt' {
                    $identity=$d.name
                    Assert-True ($identity -ceq "$num-$($d.n)" -and $d.n -in 16,64 -and
                        $d.imported -eq ($d.n -eq 64) -and $d.aborts -eq 1 -and $d.bumps.Count -eq 8 -and
                        $d.Starts -eq 8 -and $d.Starts -eq $d.Stops -and $d.exit -and
                        $d.ExitCode -eq 0 -and $d.Allocation -eq 0) "interruption $identity"
                    if ($d.Contains('rebuilds') -or $d.Contains('waiting') -or $first.protocol -eq 11) {
                        Assert-True ($d.Contains('rebuilds') -and $d.Contains('waiting') -and
                            $d.rebuilds.Count -eq 4 -and $d.waiting -ge 0 -and $d.buffering -ge 0) "interruption wait counts $identity"
                        $rebuilt=0
                        foreach ($count in $d.rebuilds) {
                            Assert-True (($count -is [int] -or $count -is [long]) -and $count -ge 0 -and
                                ($first.protocol -eq 11 -or $count -eq 0)) "invalid monitoring wait $identity"
                            $rebuilt+=$count
                        }
                        Assert-True ($d.waiting -eq $d.buffering+$rebuilt) "interruption wait coverage $identity"
                        Metric "interrupt/$($d.n)/rebuildPolls" $rebuilt
                    }
                    $actions='mute','unmute','solo','unsolo','seek','range','wrap','release'
                    for($i=0;$i -lt $actions.Count;$i++){
                        Metric "interrupt/$($d.n)/$($actions[$i])/ms" $d.bumps[$i]
                    }
                    Metric "interrupt/$($d.n)/shutdown" $d.shutdown
                    Assert-True ($d.Contains('releaseTime') -eq $shutdownTimes) 'interruption timing scope'
                    $restartTimes=$shutdownTimes -and $r.InterruptTimings -ceq 'restart-2'
                    Assert-True ($d.Contains('seekStop') -eq $stopTrace -and
                        $d.Contains('seekGeneration') -eq $stopTrace) 'seek trace scope'
                    Assert-True ($d.Contains('restarts') -eq $restartTimes) 'restart timing scope'
                    if ($restartTimes) {
                        $pieces='enter','stop','prepare','start','finish'
                        Assert-True ($d.restarts.Count -eq 20) 'restart timing count'
                        for ($j=0;$j -lt 4;$j++) {
                            $sum=0.0
                            for ($a=0;$a -lt 5;$a++) {
                                $elapsed=$d.restarts[5*$j+$a]
                                Metric "interrupt/$($d.n)/$($actions[4+$j])/$($pieces[$a])" $elapsed
                                $sum+=$elapsed
                            }
                            Assert-True ($d.restarts[5*$j+1] -gt 0 -and $d.restarts[5*$j+3] -gt 0 -and
                                [Math]::Abs($sum-$d.bumps[4+$j]) -lt 0.001) 'restart timing coverage'
                        }
                    }
                    if ($shutdownTimes) {
                        $sum=0.0
                        foreach ($k in 'beforeStop','inStop','afterStop','waitExit') {
                            Metric "interrupt/$($d.n)/$k" $d[$k]
                            $sum+=$d[$k]
                        }
                        Metric "interrupt/$($d.n)/releaseTime" $d.releaseTime
                        Assert-True ($d.shutdownFrame -ge 6240 -and $d.shutdownFrame -le 48000 -and
                            $d.inStop -gt 0 -and $d.afterStop -gt 0 -and
                            [Math]::Abs($sum-$d.releaseTime) -lt 0.001 -and
                            $d.releaseTime -le $d.shutdown+0.001) 'interruption timing coverage'
                    }
                }
                'index' {
                    $identity="$($d.item)/$($d.i)"
                    $blocks=1+[math]::Ceiling(48000.0*$d.sec/16384)
                    Assert-True ($d.channels -in 1,16 -and $d.sec -in 60,600,1800 -and
                        $d.item -ceq "$($d.channels)x$($d.sec)" -and $d.i -ge 0 -and $d.i -lt 6 -and
                        $d.blocks -eq $blocks -and $d.records -eq $blocks*$d.channels -and
                        $d.bytes -eq 96L*$d.records -and $d.files -eq
                        $(if($d.channels -eq 1 -or $d.sec -eq 60){1}elseif($d.sec -eq 600){2}else{6})) "index coverage $identity"
                    Check "index/$($d.item)" @($d.blocks,$d.records,$d.bytes,$d.files)
                    Metric "index/$($d.item)/read" $d.io.read
                    Metric "index/$($d.item)" $d.ms
                }
                'corruption' {
                    $identity=$d.item
                    Assert-True ($d.rejected -eq 5 -and $seen.Contains("index/$identity/5")) 'corruption controls'
                }
                'cache' {
                    $identity="cache/$($d.chunk)/$($d.hold)"
                    Check $identity @($d.channels,$d.frames,$d.blocks)
                    Assert-True ($d.frames -eq 96937 -and $d.channels -eq 16 -and $d.blocks -eq 7 -and
                        $d.calls -eq $(if($d.hold){96}else{16*(5*[math]::Ceiling(16384/$d.chunk)+[math]::Ceiling(15017/$d.chunk))})) "cache reads $identity"
                    Metric "$identity/calls" $d.calls
                    Metric "$identity/read" $d.io.read
                    Metric "$identity/ms" $d.ms
                }
                'read' {
                    $identity="$($d.index)/$($d.n)/$($d.sec)/$($d.position)"
                    $pref="journal/$($d.index)/$($d.n)/$($d.sec)/$($d.buffer)/$($d.opt)"
                    Check $identity @($d['keys'],$d.blocks,$d.total,$d.buffer,$d.opt)
                    Assert-True ($d['keys'] -eq $d.n -and $d.blocks -eq $d.n*(1+[math]::Ceiling(48000*$d.sec/16384.0))) "journal extent count $identity"
                    Metric "$pref/ms" $d.ms
                    Metric "$pref/read" $d.io.read
                }
                'real' {
                    $identity="adopt/$num/$($d.n)/$($d.sec)"
                    Assert-True ($d.JournalPublishedEntryCount -eq $d.n) $identity
                    Metric "$identity/ms" $d.elapsed
                }
                'failure' {throw "Unexpected fatal row $num"}
            }
            if($identity){
                $u="$test/$identity"
                Assert-True (!$seen.Contains($u)) "duplicate $u"
                $seen[$u]=$true
                if($test -cne 'recover'){$schedule.Add("$id/$u")}
            }
        }
        Assert-True ($run.Contains('DrainTrace') -eq ($drainTrace -and !$inject)) 'missing or unexpected endpoint trace'
        if($drainTrace -and !$inject){& "$PSScriptRoot/Test-PlaybackDrainTrace.ps1" -Run $run -Monitor:(!$drain)}
        Check "schedule/$num" $schedule
        $expected=switch($suite){
            'projection' {@{input=16}}
            'solo' {@{input=8;play=16}}
            'block' {@{input=4;play=20;block=20}}
            'slices' {@{experiment=8;pre=8}}
            'prefetch' {@{experiment=8;pre=8;play=8}}
            'matrix' {
                if ($matrixReview) { @{input=$wanted.Count;play=2*$wanted.Count} } else { @{input=16;play=32} }
            }
            'smoke' {@{input=2;play=4}}
            'buffers' {@{input=1;play=2}}
            'calibrate' {@{input=2;play=4}}
            'overhead' {@{input=2;play=4}}
            'end' {@{play=if($num -eq 0){5}else{4}}}
            'range' {@{range=18}}
            'simulated' {@{sim=504}}
            'query' {@{query=48;size=1}}
            'rolling' {@{query=192;size=1}}
            'firstslice' {@{firstslice=8}}
            'boundary' {@{boundary=44;window=12}}
            'cache' {@{cache=10}}
            'index' {@{index=36;corruption=6}}
            'journal' {if($num -eq 0){@{generate=4;read=60;real=4}}else{@{generate=2;read=8;real=2}}}
            'loops' {@{plan=8;offline=14;ref=8;epoch=1}}
            'restart' {@{restart=42;'zero-actual'=2}}
            'endpoint' {if($inject){@{'drain-fault'=5;plan=4}}elseif($tailRebuild){@{tail=20;plan=4}}elseif($drain){@{tail=16;plan=4}}else{@{frontier=24;plan=4}}}
            'prototype' {@{continuous=12;plan=8}}
            'interrupt' {@{interrupt=2}}
            'screen' {
                if($barriers){ @{host=1;auditions=1;command=4;retired=2;barrier=5;untrusted=3;isolation=1} }
                elseif($stopCommands){ @{host=1;auditions=1;command=4;retired=2} }
                elseif($pagedSeek){ @{host=1;pagedseek=1} }
                elseif($frameBoundary){ @{host=1;frames=7} }
                elseif($tipLifecycle){
                    $need=@{host=1;'tip-start'=1;'tip-cycle'=18;'tip-end'=1}
                    if ($inWindow) { $need['tip-check']=$tipChecks.Count }
                    $need
                }
                else { @{host=1;started=4;tip=5;ui=4} }
            }
            'tooltip' {@{host=1;started=1;tip=35;ui=1}}
            'window' {@{host=1;started=32;ui=32;switch=64}}
            'windowend' {@{host=1;started=4;ui=4}}
            'windowcontrol' {@{host=1;started=6;ui=6}}
            'windowloop' {@{host=1;uiloop=4}}
            'monitor' {@{host=1;started=4;ui=4;batch=9;rejected=3}}
            'restore' {@{host=1;started=7;ui=7;switch=48}}
            default {throw "Unknown suite $suite"}
        }
    if($barriers -and $r.StopBarriers -ceq 'stop-barriers-2'){ $expected.cancelLoss=1 }
        $expected.subject=1
        if($r.Audio){$expected.device=2}
        if($r.Window){
            $expected.viewports=1
            $expected.monitors=1
            if($suite -eq 'tooltip' -or $tipLifecycle){
                Assert-True (($counts['screen']+$counts['skip-monitor']) -eq 1) 'tooltip screen not checked'
                if($tipMeasurement -or $tipLifecycle){
                    $target=$num%2
                    $monitors=@($run.Rows.data | Where-Object test -ceq 'monitors')[0]
                    $placement=@($run.Rows.data | Where-Object { $_.test -cin 'skip-monitor','screen' })[0]
                    Assert-True ($placement.n -eq $target -and ($placement.test -ceq 'screen') -eq ($target -lt $monitors.count)) 'wrong tooltip monitor or unexpected skip'
                }
            }
        }
        if($suite -eq 'end'){$expected.long=1}
        if($traced){Assert-True ($counterIndex -eq $run.Compiles.Count) "unassigned compile $num"}
        $expected.start=1
        $expected.complete=1
        foreach($test in $expected.Keys){Assert-True ($expected[$test] -eq $counts[$test]) "row count $test in round $num"}
        foreach($test in $counts.Keys){
            Assert-True ($expected.Contains($test) -or $test -in 'violation','monitors','screen','viewports','skip-monitor','recover') "unknown row $test"
        }
        Assert-True (!$needsRecovery.Count) "zero-frame task recovery $num"
        Assert-True (!$unreported.Count) "missing failure evidence at end of round $num"
        Assert-True ($last.failures -eq ($bad.Count-$err0) -and $last.failures -ge $requiredFailures) 'health counter'
        $num++
    }
    Assert-True ($r.Passed -is [bool] -and $r.Violations -eq $bad.Count -and $r.Passed -eq ($bad.Count -eq 0)) 'failure ledger'
    [ordered]@{Suite=$suite;Commit=$r.Subject.Source.Commit;Changes=$r.Subject.Source.Changes;
        Worker=$r.Subject.Files[$worker];Desktop=$r.Subject.Files['Midora.dll'];Probe=$r.ProbeSha256;
        Protocol=$r.Runs[0].Rows[0].data.protocol;Companion=$r.CacheProbeSha256;
        Experiment=if($r.Subject.Contains('Experiment')){$r.Subject.Experiment}else{'production'};
        Metrics=$metrics;Fixture=$fixture;Failures=$bad;Missing=$gaps;Passed=$r.Passed}
}
$now=Read-Playback $Candidate
$previous=if($Baseline){Read-Playback $Baseline}else{$null}
if($previous){
    if ($MonitoringUpgrade) {
        Assert-True ($previous.Protocol -eq 10 -and $now.Protocol -eq 11 -and
            $previous.Worker -cne $now.Worker) 'expected Worker v10 -> v11'
    }
    Assert-True ($previous.Fixture.Count -eq $now.Fixture.Count) 'different fixtures'
    foreach($key in $now.Fixture.Keys){
        if ($MonitoringUpgrade -and $key -ceq 'WorkerProtocol') { continue }
        Assert-True ($now.Fixture[$key] -ceq $previous.Fixture[$key]) "incompatible fixture or changed reference: $key"
    }
    if($previous.Probe -cne $now.Probe){throw 'Different probe binaries. Rebuild both runs with the same probe.'}
}
$alarms=[Collections.Generic.List[string]]::new()
$computed=[ordered]@{}
foreach($key in $now.Metrics.Keys | Sort-Object){
    $value=Stat $now.Metrics[$key]
    $prior=$null
    $ratio=$null
    if($previous -and $previous.Metrics.Contains($key)){
        $prior=Stat $previous.Metrics[$key]
        if($prior.Median -gt 0){$ratio=$value.Median/$prior.Median}
        # Review at >10% and >0.1 in the named units, then check a second
        # independent run and A/A noise. Do not conflate the natural endpoint
        # wait with blocked input. Independent correctness failures always win.
        if($value.N -ge 3 -and $prior.N -ge 3 -and $ratio -gt 1.1 -and $value.Median-$prior.Median -gt 0.1 -and
            $key -match '/(totalCPU|wallCPU|mainCPU|workerCPU|workerReadMiB|allocMiB|totalAllocMiB|totalWorkerReadMiB|queries|read|planMs|sessionMs|startMs|stopMs|postAck|input|ms|open|totalMs|update|shutdown)$'){
            $alarms.Add($key)
        }
    }
    if(!$SummaryOnly){$computed[$key]=[ordered]@{Candidate=$value;Baseline=$prior;Ratio=$ratio}}
}
$result=[ordered]@{
    Suite=$now.Suite;Commit=$now.Commit;Changes=$now.Changes;Worker=$now.Worker;Desktop=$now.Desktop;Probe=$now.Probe
    Protocol=$now.Protocol;Companion=$now.Companion;Experiment=$now.Experiment
    BaselineCommit=if($previous){$previous.Commit}else{$null}
    Baseline=if($previous){[ordered]@{
        Commit=$previous.Commit;Changes=$previous.Changes;Worker=$previous.Worker;Desktop=$previous.Desktop
        Protocol=$previous.Protocol;Probe=$previous.Probe;Companion=$previous.Companion;Experiment=$previous.Experiment
        Passed=$previous.Passed;Failures=$previous.Failures;Missing=$previous.Missing
    }}else{$null}
    Passed=$now.Passed;Failures=$now.Failures;Missing=$now.Missing;Investigate=$alarms;Metrics=$computed
}
$result | ConvertTo-Json -Depth 12
if($FailOnRegression -and (!$now.Passed -or $alarms.Count -or $now.Missing.Count)){throw 'Correctness, measurement coverage or timing requires review.'}
