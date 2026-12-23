#requires -Version 7.2
# Mutate offline copies of reports only. No Worker, window or audio device.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Projection,[Parameter(Mandatory)][string]$Boundary,
    [string]$WindowEnd,[string]$WindowLoop,[string]$Tooltip,[string]$Buffers,[string]$Restart,[string]$Prototype,[string]$End,
    [string]$Interrupt,[string]$IndexReport,[string]$RestoreTrace,[string]$Simulated,[string]$Offline)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$compare=Join-Path $PSScriptRoot 'Compare-PlaybackBaseline.ps1'
. "$PSScriptRoot/PlaybackReport.ps1"
$source=Read-PlaybackReport $Projection | ConvertTo-Json -Depth 32 -Compress
$bound=Read-PlaybackReport $Boundary | ConvertTo-Json -Depth 32 -Compress
$parent=[IO.Directory]::CreateDirectory("$PSScriptRoot/../../.tmp")
if($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)){throw 'Unsafe temporary root'}
$root=(New-Item -ItemType Directory -Path "$($parent.FullName)/VI-checks-$([guid]::NewGuid().ToString('N'))").FullName
$copy=Join-Path $root 'mutated.json'
$valid=(& $compare -Candidate $Projection -Baseline $Projection -SummaryOnly -FailOnRegression) | ConvertFrom-Json
if(!$valid.Passed -or $valid.Suite -ne 'projection'){throw 'Need a complete projection run.'}
foreach($property in 'Commit','Worker','Desktop','Protocol','Probe','Companion','Experiment'){
    if(!$valid.$property -or $valid.$property -cne $valid.Baseline.$property){throw "Incorrect comparison provenance: $property"}
}
$counter=(& $compare -Candidate $Boundary -Baseline $Boundary -SummaryOnly) | ConvertFrom-Json
if($counter.Suite -ne 'boundary'){throw 'Need a complete boundary run.'}

function Reject([string]$label,[scriptblock]$edit,[string]$message,[switch]$BoundaryData,[string]$Report) {
    $txt=if($Report){Read-PlaybackReport $Report | ConvertTo-Json -Depth 32 -Compress}elseif($BoundaryData){$bound}else{$source}
    $base=if($Report){$Report}elseif($BoundaryData){$Boundary}else{$Projection}
    $data=$txt | ConvertFrom-Json -AsHashtable -Depth 32
    & $edit $data
    $data | ConvertTo-Json -Depth 32 -Compress | Set-Content -LiteralPath $copy -Encoding utf8NoBOM
    try {$null=& $compare -Candidate $copy -Baseline $base -SummaryOnly}
    catch {
        if($_.Exception.Message -notmatch $message){throw}
        Write-Host "Rejected: $label"
        return
    }
    throw "Accepted a corrupt result: $label"
}
Reject 'unfinished' {param($r) $r.Complete=$false} 'incomplete'
Reject 'missing product diff' {param($r) $r.Subject.Source.Remove('Changes')} 'missing provenance'
Reject 'reversed wall clock' {param($r) $r.Finished='2000-01-01T00:00:00Z'} 'reversed run times'
Reject 'wrong origin' {param($r) $r.Runs[0].Rows[1].session='foreign'} 'session origin'
Reject 'invalid first timestamp' {param($r) $r.Runs[0].Rows[0].timestamp=0} 'session origin'
Reject 'residual bytes but no files' {param($r) $r.Runs[0].ResidualBytes=10} 'cleanup'
Reject 'mislabelled device access' {param($r) $r.Audio=$true} 'test group'
Reject 'mislabelled window access' {param($r) $r.Window=$true} 'test group'
Reject 'mutated guard limit' {param($r) $r.Runs[0].Guard.peakTreeWorkingSetBytes=8GB} 'guard'
Reject 'unfinished guard disguised as success' {param($r) $r.Runs[0].Guard.kind='guard-sample'} 'guard'
Reject 'lost cleanup counts' {param($r) $r.Runs[0].Remove('ResidualBytes')} 'cleanup'
Reject 'lost clock frequency' {param($r) $r.Runs[0].Rows[0].data.frequency=0} 'fixture|probe defaults'
Reject 'mismatched companion' {param($r) $r.Runs[0].Rows[1].data.cacheProbe='0'*64} 'deployed binary'
Reject 'missing round' {param($r) $r.Repeat++} 'incomplete'
Reject 'mismatched process' {param($r) $r.Runs[0].Rows[1].data.worker='0'*64} 'deployed binary'
Reject 'guard limit' {param($r) $r.Runs[0].Guard.peakTreePrivateBytes=9GB} 'guard'
Reject 'truncated round' {param($r) $r.Runs[0].Rows=$r.Runs[0].Rows[0..3]} 'envelope'
Reject 'duplicated row' {param($r) $r.Runs[0].Rows[3].session=$r.Runs[0].Rows[2].session} 'duplicate'
Reject 'reordered first two inputs with timestamps intact' {
    param($r)
    $first=$r.Runs[0].Rows[2]
    $second=$r.Runs[0].Rows[3]
    $first.session,$second.session=$second.session,$first.session
    $first.data,$second.data=$second.data,$first.data
} 'fixture.*schedule'
Reject 'missing sample' {param($r) $r.Runs[0].Rows[2].data.notes--} 'source'
Reject 'clock reversal' {param($r) $r.Runs[0].Rows[3].timestamp=1} 'sequence'
Reject 'mutated provenance' {param($r) $r.Runs[0].Rows[2].data.Exact='0'*64} 'fixture'
Reject 'sample bank' {param($r) $r.Runs[0].Rows[0].data.sample='1'*64} 'fixture'
Reject 'different protocol in all rounds' {
    param($r)
    foreach($run in $r.Runs){$run.Rows[0].data.protocol++}
} 'fixture.*WorkerProtocol'
Reject 'bad count' {param($r) $r.Violations++} 'ledger'
Reject 'coincident wrong event in reference and output' {
    param($r)
    $d=@($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'window' })[0].data
    $d.expected[0]='0:0:0:3403D90'
    $d.actual[0]=$d.expected[0]
} 'window reference' -BoundaryData
Reject 'shared wrong boundary rounding' {
    param($r)
    $d=@($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'boundary' -and $_.data.kind -eq 'half' })[0].data
    $d.actual=0
    $d.expected=0
} 'boundary frame model' -BoundaryData
Reject 'merged real tick gap' {
    param($r)
    $d=@($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'boundary' -and $_.data.kind -eq 'gap' })[0].data
    $d.spans=@(@{StartFrame=0;EndFrame=$d.actual})
} 'wrong span' -BoundaryData
Reject 'hidden counterexample' {
    param($r)
    $window=@($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'window' })[0]
    $window.data.actual[0]='unknown'
    $window.data.matches=$true
} 'resident' -BoundaryData
if(!$counter.Passed){
    Reject 'failure attributed to another session' {
        param($r)
        $fault=@($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'violation' })[0]
        $fault.session='another-session'
    } 'missing failure evidence' -BoundaryData
    Reject 'failed run reported green' {param($r) $r.Passed=$true} 'ledger' -BoundaryData
    Reject 'window failure attributed to different projection' {
        param($r)
        @($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'violation' -and $_.session -like 'windows-*' })[0].data.name+='wrong'
    } 'missing failure evidence' -BoundaryData
}
function Assert-Review([string]$file,[string]$why) {
    try { $null=& $compare -Candidate $file -Baseline $file -SummaryOnly -FailOnRegression }
    catch {
        if($_.Exception.Message -notlike '*timing requires review*'){throw}
        Write-Host "Rejected: $why"
        return
    }
    throw "Strict gate ignored $why"
}
if(!$counter.Passed){Assert-Review $Boundary 'known failure without waiver'}
# A complete report with missing evidence may be archived but cannot pass strict review.
$leak=$source | ConvertFrom-Json -AsHashtable -Depth 32
$leak.Runs[0].ResidualFiles=1
$leak.Runs[0].ResidualBytes=4096
$leak | ConvertTo-Json -Depth 32 -Compress | Set-Content -LiteralPath $copy -Encoding utf8NoBOM
Assert-Review $copy 'incomplete cleanup'
# Archived WPF runs can be checked without touching the desktop.
if($WindowEnd){
    function FirstUi($r){ @($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'ui' })[0].data }
    Reject 'UI stopped but locked' {param($r) (FirstUi $r).released=$false} 'UI stop' -Report $WindowEnd
    Reject 'wrong terminal cursor' {param($r) (FirstUi $r).CurrentTick++} 'UI cursor' -Report $WindowEnd
    Reject 'UI state mismatch' {param($r) (FirstUi $r).State=99} 'terminal state' -Report $WindowEnd
    Reject 'lost acknowledgement with time still present' {param($r) (FirstUi $r).Reply=$null} 'without acknowledgement' -Report $WindowEnd
    Reject 'invalid post-ack interval' {param($r) (FirstUi $r).afterReply=90000} 'post-reply timing' -Report $WindowEnd
    Reject 'missing last delivered frame' {param($r) (FirstUi $r).MaxFrame--} 'failure evidence' -Report $WindowEnd
    Reject 'ignored callback allocation' {param($r) (FirstUi $r).alloc1=64} 'failure evidence' -Report $WindowEnd
    Reject 'ignored renderer allocation' {param($r) (FirstUi $r).alloc2=64} 'failure evidence' -Report $WindowEnd
    Reject 'different endpoint format' {
        param($r)
        @($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'device' })[0].data.SampleFormat=0
    } 'default device' -Report $WindowEnd
}
if($Offline){
    function OddStream($r) {
        @($r.Runs[0].Rows | Where-Object {
            $_.data.test -ceq 'offline' -and $_.data.Tag -ceq 'odd' -and $_.data.kind -ceq 'ahead'
        })[0].data
    }
    Reject 'lost PCM seam without losing a frame' {param($r) (OddStream $r).split--} 'offline seam coverage' -Report $Offline
    Reject 'skipped a pull' {param($r) (OddStream $r).requests--} 'offline seam coverage' -Report $Offline
    Reject 'forgotten reinitialization' {param($r) (OddStream $r).Setups--} 'offline cycles' -Report $Offline
    Reject 'reference over ceiling' {
        param($r)
        @($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'ref' })[0].data.peak=1.1
    } 'reference waveform' -Report $Offline
}
if($Simulated){
    function SimSample($r,$tag,$size){
        @($r.Runs[0].Rows | Where-Object {
            $_.data.test -ceq 'sim' -and $_.data.hz -eq 48000 -and $_.data.tag -ceq $tag -and
            $_.data.size -eq $size -and $_.data.stall
        })[0].data
    }
    Reject 'missing terminal pull at zero frames' {
        param($r)
        $d=SimSample $r 'marker-0' 257
        $d.callbacks=$d.submitted=$d.pad=0
    } 'last pull' -Report $Simulated
    Reject 'wrong last callback position with correct totals' {
        param($r)
        (SimSample $r 'marker-8195' 4096).first--
    } 'last pull' -Report $Simulated
    Reject 'changed tempo sample padded to the same length' {
        param($r)
        $d=SimSample $r 'tempo' 960
        $d.frames--; $d.delivered--; $d.pad++
    } 'last pull' -Report $Simulated
}
if($WindowLoop){
    function SecondLoop($r){ @($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'uiloop' })[1].data }
    Reject 'wrong observed rollover count' {param($r) (SecondLoop $r).Repeats++} 'loop state count' -Report $WindowLoop
    Reject 'position past the loop end' {
        param($r)
        $a=SecondLoop $r
        $a.g[0].last=$a.Total+1
    } 'loop generation' -Report $WindowLoop
    Reject 'NA interval mislabeled as zero' {
        param($r)
        $a=(SecondLoop $r).all.audio
        $a['count']=0; $a.max=0
    } 'window distribution' -Report $WindowLoop
}
if($Tooltip){
    Reject 'inverted input percentiles' {
        param($r)
        $d=@($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'tip' })[0].data.around.input
        $d.p50=$d.p95+1
    } 'window distribution' -Report $Tooltip
    Reject 'displaced tooltip sequence' {
        param($r)
        @($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'tip' })[0].data.index=23
    } 'tooltip sequence' -Report $Tooltip
    Reject 'lost tooltip' {
        param($r)
        @($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'tip' -and $_.data.k -ne 'none' })[0].data.open=$false
    } 'tooltip-' -Report $Tooltip
}
# The remaining fixtures can also be checked with just the compressed archive.
if($Buffers){
    function PlayArm($r,$which){ @($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'play' })[$which].data }
    $testReport=Read-PlaybackReport $Buffers
    if($testReport.Suite -ne 'buffers'){throw 'Expected the brief buffer sweep.'}
    if(@($testReport.Runs[0].Rows | Where-Object { $_.data.test -ceq 'violation' }).Count){
        Reject 'buffer failure attributed to the wrong play' {
            param($r)
            $fault=@($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'violation' })[0]
            $fault.data.name+='/another-play'
        } 'missing failure evidence' -Report $Buffers
        Reject 'wrong reason for starvation' {
            param($r)
            @($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'violation' })[0].data.reason='allocation'
        } 'missing failure evidence' -Report $Buffers
    }
    Reject 'cache miss reported hot' {param($r) (PlayArm $r 1).Hits=0; (PlayArm $r 1).Span=$false} 'incorrect execution' -Report $Buffers
    Reject 'wrong Stop acknowledgement' {param($r) (PlayArm $r 0).ack++} 'wrong acknowledgement' -Report $Buffers
    Reject 'count right but prefix incomplete' {
        param($r)
        $a=(PlayArm $r 0).ProducerAtStop
        $a.ProducedThroughFrame--; $a.ProducerLagFrames++
    } 'producer progress' -Report $Buffers
    Reject 'discarded raw overshoot' {param($r) (PlayArm $r 1).ProducerAtStop.ProducerLagFrames++} 'producer lag' -Report $Buffers
    Reject 'nonzero callback allocation' {param($r) (PlayArm $r 0).Alloc1=16} 'incorrect execution' -Report $Buffers
    Reject 'fake worker-wide allocations' {param($r) (PlayArm $r 0).wTotal.alloc=0} 'unobserved remote counter' -Report $Buffers
    Reject 'reported total lost one logical read' {param($r) (PlayArm $r 0).uiTotal.reads--} 'process total' -Report $Buffers
    Reject 'missing one side of a sampled interval' {param($r) (PlayArm $r 0).wLive=$null} 'partial counters' -Report $Buffers
    Reject 'steady CPU missing from total' {param($r) (PlayArm $r 0).uiTotal.cpu+=10} 'process clock' -Report $Buffers
}
if($Restart){
    function RestartRow($r){ @($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'restart' -and $_.data.i -eq 1 })[0].data }
    $restartReport=Read-PlaybackReport $Restart
    if(@($restartReport.Runs[0].Rows | Where-Object { $_.data.test -ceq 'violation' }).Count){
        Reject 'zero length case attributed to another session' {
            param($r)
            @($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'violation' })[0].data.name='zero'
        } 'missing failure evidence' -Report $Restart
    }
    Reject 'unrelated monotonic generations' {
        param($r)
        $d=RestartRow $r
        $d.gen+=100; $d.next+=100
    } 'restart continuity' -Report $Restart
    Reject 'inaccurate interval between cycles' {param($r) (RestartRow $r).softwareGap+=50} 'restart clock' -Report $Restart
    Reject 'skipped restart frame' {param($r) (RestartRow $r).frames--} 'restart ' -Report $Restart
}
if($Prototype){
    function Injected($r){ @($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'continuous' -and $_.data.induced })[0].data }
    Reject 'skip at forced underrun' {param($r) (Injected $r).resume++} 'odd/short/' -Report $Prototype
    Reject 'corrupt PCM across rollover' {param($r) (Injected $r).Corrupt++} 'odd/short/' -Report $Prototype
    Reject 'no injected wait' {param($r) (Injected $r).Silent=0} 'odd/short/' -Report $Prototype
}
if($End){
    function StopRow($r,$key){ @($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'play' -and $_.data.name -eq $key })[0].data }
    Reject 'unexpected stop cursor' {param($r) (StopRow $r 'full-cold').CurrentTick++} 'stop cursor' -Report $End
    Reject 'transport stop shorter than its internal stop' {
        param($r)
        $d=StopRow $r 'full-cold'
        $d.stopMs=$d.deviceStop-1
    } 'transport timing' -Report $End
    Reject 'time without a stop acknowledgement' {param($r) (StopRow $r 'full-cold').ack=$null} 'inconsistent acknowledgement' -Report $End
    Reject 'replayed stop generation with matching old reply' {
        param($r)
        $first=StopRow $r 'full-cold'
        $later=StopRow $r 'full-hot'
        $later.command=$first.command
        $later.ack=$first.ack
    } 'reused stop generation' -Report $End
    Reject 'both device readings before playback' {
        param($r)
        $rows=$r.Runs[0].Rows
        $rows[3].data,$rows[-2].data=$rows[-2].data,$rows[3].data
    } 'device observations' -Report $End
    $lost=Read-PlaybackReport $End
    $miss=StopRow $lost 'full-cold'
    $miss.ack=$miss.reply=$miss.postReply=$null
    $lost | ConvertTo-Json -Depth 32 -Compress | Set-Content -LiteralPath $copy -Encoding utf8NoBOM
    $summary=(& $compare -Candidate $copy -SummaryOnly) | ConvertFrom-Json
    foreach($item in 'ack','reply','postReply'){
        if($summary.Missing -cnotcontains "end-60-960/full-cold/$item"){throw "Unidentified missing long run sample: $item"}
    }
    Assert-Review $copy 'missed stop observation'
    Reject 'full playback instead of tail' {param($r) (StopRow $r 'tail-hot').from=0} 'wrong long playback' -Report $End
    Reject 'manual stop reported as natural' {
        param($r)
        $d=StopRow $r 'tail-stop'
        $d.LastFrame=$d.total
    } 'incorrect execution' -Report $End
}
if($Interrupt){
    function InterruptionRow($r){ @($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'interrupt' })[0].data }
    Reject 'missing device re-selection case' {param($r) (InterruptionRow $r).Stops--} 'interruption' -Report $Interrupt
    Reject 'lost cancellation guard' {param($r) (InterruptionRow $r).aborts=0} 'interruption' -Report $Interrupt
    Reject 'omitted command timing' {param($r) (InterruptionRow $r).bumps=@(0)} 'interruption' -Report $Interrupt
}
if($IndexReport){
    function IndexRow($r){ @($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'index' })[-1].data }
    Reject 'omitted directory volume' {param($r) (IndexRow $r).files--} 'index coverage' -Report $IndexReport
    Reject 'truncated directory' {param($r) (IndexRow $r).bytes--} 'index coverage' -Report $IndexReport
    Reject 'incorrect record count' {param($r) (IndexRow $r).records--} 'index coverage' -Report $IndexReport
    Reject 'unaccounted damaged-directory case' {
        param($r)
        @($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'corruption' })[-1].data.rejected--
    } 'corruption controls' -Report $IndexReport
}
if($RestoreTrace){
    Reject 'incremental call falls outside command' {
        param($r)
        $part=$r.Runs[0]
        $call=$part.Compiles[0]
        $hz=$part.Rows[0].data.frequency
        $row=@($part.Rows | Where-Object {
            $_.data.test -ceq 'switch' -and $_.data.at -le $call.Start*1000.0/$hz -and $_.timestamp -ge $call.End
        })[0]
        $row.data.ms=0
    } 'compile attribution' -Report $RestoreTrace
    Reject 'unassigned incremental call' {
        param($r)
        $part=$r.Runs[0]
        $last=$part.Compiles[-1]
        $last.Start=$last.End=$part.Rows[-1].timestamp
    } 'unassigned compile' -Report $RestoreTrace
}
# Do not accept a large time regression just because the events are unchanged.
if($valid.Passed -and ($source | ConvertFrom-Json -Depth 32).Repeat -ge 3){
    $slow=$source | ConvertFrom-Json -AsHashtable -Depth 32
    foreach($part in $slow.Runs){
        foreach($row in $part.Rows){ if($row.data.test -eq 'input'){ $row.data.compile+=30000 } }
    }
    $slow | ConvertTo-Json -Depth 32 -Compress | Set-Content -LiteralPath $copy -Encoding utf8NoBOM
    $flag=(& $compare -Candidate $copy -Baseline $Projection -SummaryOnly) | ConvertFrom-Json
    if(!$flag.Passed -or $flag.Investigate.Count -ne 16){throw 'Timing regression not identified on all layouts.'}
    $caught=$false
    try { $null=& $compare -Candidate $copy -Baseline $Projection -SummaryOnly -FailOnRegression }
    catch { if($_.Exception.Message -notlike '*timing requires review*'){throw}; $caught=$true }
    if(!$caught){throw 'Strict gate ignored timing regression.'}
    Write-Host 'Rejected: timing regression without correctness change'
}
Write-Host 'Playback report negative controls completed.'
