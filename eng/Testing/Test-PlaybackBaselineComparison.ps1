#requires -Version 7.2
# Mutate offline copies of reports only. No Worker, window or audio device.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Projection,[Parameter(Mandatory)][string]$Boundary,
    [string]$WindowEnd,[string]$WindowLoop,[string]$Tooltip,[string]$Buffers,[string]$Restart,[string]$Prototype,[string]$End,
    [string]$Interrupt,[string]$IndexReport,[string]$RestoreTrace,[string]$Simulated,[string]$Offline,
    [string]$StopTrace, [string]$SeekTrace, [string]$ReleaseTrace, [string]$MatrixReview,
      [string]$StopCommands, [string]$StopBarriers, [string]$DispatchTrace, [string]$PagedSeek, [string]$FrameBoundary,
      [string]$TipLifecycle, [string]$StopPairDirectory, [string]$TailTrace, [string]$DrainFaults)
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
if ($StopPairDirectory) {
    $pairRunner=Join-Path $PSScriptRoot 'Read-PlaybackStopPairs.ps1'
    $a=Join-Path $StopPairDirectory 'control-end-0.json.gz'
    $b=Join-Path $StopPairDirectory 'end-0.json.gz'
    $next=Join-Path $StopPairDirectory 'control-end-1.json.gz'
    $pair=@(& $pairRunner -Before $a -After $b)
    if($pair.Count -ne 2){throw 'Expected an independent cold-stop pair.'}
    function Reject-Pair([string]$label,[string[]]$left,[string[]]$right,[string]$reason) {
        try { $null=& $pairRunner -Before $left -After $right -RequireTargets }
        catch {
            if($_.Exception.Message -notmatch $reason){throw}
            Write-Host "Rejected: $label"
            return
        }
        throw "Accepted an invalid stop comparison: $label"
    }
    Reject-Pair 'unpaired stop' @($a,$next) $b 'per pair'
    Reject-Pair 'duplicate stop' @($a,$a) @($b,$b) 'Duplicate round'
    Reject-Pair 'changed round' $next $b 'changed reference: First'
    if ($PagedSeek) { Reject-Pair 'substituted short probe' $PagedSeek $PagedSeek 'Requires windowend' }
    foreach($case in 'prior acknowledgement','unlock before stopped','unlock after observation'){
        $target=Read-PlaybackReport $b
        $u=@($target.Runs[0].Rows.data | Where-Object test -eq 'ui')[0]
        switch($case){
            'prior acknowledgement' {
                $u.Reply=$u.T0-1
                $u.afterReply=$u.FirstInput-$u.Reply
            }
            'unlock before stopped' { $u.Unlocked=$u.Stopped-1 }
            'unlock after observation' { $u.Unlocked=$u.FirstInput+60000 }
        }
        $target | ConvertTo-Json -Depth 32 -Compress | Set-Content -LiteralPath $copy -Encoding utf8NoBOM
        Reject-Pair $case $a $copy 'Invalid full-length cold stop measurement'
    }
    foreach($metric in 'ack','queue'){
        $target=Read-PlaybackReport $b
        $u=@($target.Runs[0].Rows.data | Where-Object test -eq 'ui')[0]
        if($metric -eq 'ack'){
            $u.Reply=$u.FirstInput-250.01
            $u.afterReply=$u.FirstInput-$u.Reply
        } else { $u.end.input.max=[math]::Max(100.001,[double]$u.end.input.max) }
        $target | ConvertTo-Json -Depth 32 -Compress | Set-Content -LiteralPath $copy -Encoding utf8NoBOM
        Reject-Pair "missed stop target $metric" $a $copy 'missed a stop target'
    }
    # Run diagnostic rejection checks against private data-only copies.
    $tracePath=Join-Path $StopPairDirectory 'diag-input-x.json.gz'
    if(Test-Path -LiteralPath $tracePath){
        $traceTool=Join-Path $PSScriptRoot 'Read-PlaybackStopDiagnostics.ps1'
        $sourcePair=Join-Path $StopPairDirectory 'control-diag-input-x.json.gz'
        $null=& $traceTool -Directory $StopPairDirectory -Pair 'diag-input-x'
        $traceTarget=Join-Path $root 'diag-input-x.json.gz'
        $index=Read-PlaybackReport (Join-Path $StopPairDirectory 'index.json')
        Copy-Item -LiteralPath $sourcePair -Destination $root
        foreach($why in 'wrong digest','truncated wake','unmatched wait','overlap count','invalid cycles','missing observer'){
            $mutated=Read-PlaybackReport $tracePath
            $d=@($mutated.Runs[0].Rows.data | Where-Object test -eq 'ui')[0]
            $issue=switch($why) {
                'wrong digest' { 'Missing or changed report' }
                'truncated wake' { $d.wakeProbe.observations=50000; 'Truncated or invalid observer' }
                'unmatched wait' { $d.waitTrace.observed++; 'Unmatched or truncated input' }
                'overlap count' { $d.ui.queries.full=$d.ui.queries.count+1; 'Invalid query counters' }
                'invalid cycles' { $d.worker.cycles=-1; 'Bad cycles sample' }
                'missing observer' { $null=$d.Remove('waitTrace'); 'Wrong diagnostic observations' }
            }
            $file=[IO.File]::Create($traceTarget)
            try {
                $zip=[IO.Compression.GZipStream]::new($file,[IO.Compression.CompressionLevel]::Fastest,$true)
                try { $zip.Write([Text.Encoding]::UTF8.GetBytes(($mutated | ConvertTo-Json -Compress -Depth 32))) }
                finally { $zip.Dispose() }
            } finally { $file.Dispose() }
            $index.Reports['diag-input-x'].Sha256=if($why -ceq 'wrong digest'){'0'*64}else{(Get-FileHash -LiteralPath $traceTarget).Hash}
            $index | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $root 'index.json') -Encoding utf8NoBOM
            try { $null=& $traceTool -Directory $root -Pair 'diag-input-x' }
            catch {
                if($_.Exception.Message -notmatch $issue){throw}
                Write-Host "Rejected: $why"
                continue
            }
            throw "Accepted invalid stop diagnostics: $why"
        }
    }
}
if($FrameBoundary){
    $null=& $compare -Candidate $FrameBoundary -Baseline $FrameBoundary -SummaryOnly -FailOnRegression
    Reject 'zero frame opened a stream' {param($r) ($r.Runs[0].Rows.data | Where-Object { $_.test -eq 'frames' -and $_.name -eq 'zero' }).generation++} 'zero frames started' -Report $FrameBoundary
    Reject 'lost preview notification' {param($r) ($r.Runs[0].Rows.data | Where-Object { $_.test -eq 'frames' -and $_.name -eq 'preview' }).notices=0} 'zero frames started' -Report $FrameBoundary
    Reject 'loop anchor overwritten' {param($r) ($r.Runs[0].Rows.data | Where-Object { $_.test -eq 'frames' -and $_.name -eq 'head' }).cursor=800} 'wrong frame stop anchor' -Report $FrameBoundary
    Reject 'single frame delivery skipped' {param($r) ($r.Runs[0].Rows.data | Where-Object { $_.test -eq 'frames' -and $_.name -eq 'one' }).peak=0} 'wrong frame delivery' -Report $FrameBoundary
}
if($PagedSeek){
    $null=& $compare -Candidate $PagedSeek -SummaryOnly
    Reject 'nonadjacent seek request' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'pagedseek').generation++} 'wrong paged seek' -Report $PagedSeek
    Reject 'seek changed anchor' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'pagedseek').anchor=1250} 'wrong paged seek' -Report $PagedSeek
    Reject 'omitted input probes' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'pagedseek').inputCount=0} 'invalid paged seek measurement' -Report $PagedSeek
}
if($StopCommands){
    $null=& $compare -Candidate $StopCommands -SummaryOnly
    Reject 'stop commands without adapter' {param($r) $r.StopCommands='unverified'} 'invalid command adapter' -Report $StopCommands
    Reject 'duplicate stop while saving' {param($r) ($r.Runs[0].Rows.data | Where-Object { $_['action'] -eq 'save' }).stops++} 'window stop command' -Report $StopCommands
    Reject 'unlocked during shutdown' {param($r) ($r.Runs[0].Rows.data | Where-Object { $_['action'] -eq 'reset' }).lockHeld=$false} 'window stop command' -Report $StopCommands
    Reject 'preview owner leak' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'auditions').clean=$false} 'Preview owner leaked' -Report $StopCommands
    $audition=(Read-PlaybackReport $StopCommands).Runs[0].Rows.data | Where-Object test -eq 'auditions'
    if($audition.Contains('gateMeasured') -and $audition.gateMeasured) {
        Reject 'missing keyboard handoff' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'auditions').gateMeasured='false'} 'Invalid keyboard measurement flag' -Report $StopCommands
        Reject 'substituted key release duration' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'auditions').releaseTicks++} 'Keyboard handoff not measured' -Report $StopCommands
        Reject 'unobserved key release' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'auditions').deferred=$null} 'Keyboard handoff not measured' -Report $StopCommands
        Reject 'unobserved immediate edit' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'auditions').interruptedOpen='false'} 'Keyboard handoff not measured' -Report $StopCommands
        Reject 'lost immediate edit' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'auditions').keyboard=3} 'Preview owner leaked' -Report $StopCommands
        if ((Read-PlaybackReport $StopCommands).Runs.Count -gt 1) {
            Reject 'inconsistent keyboard handoff coverage' {param($r)
                $a=$r.Runs[1].Rows.data | Where-Object test -eq 'auditions'
                $a.gateMeasured=$false
                $a.keyboard=3
            } 'changed fixture KeyboardHandoff' -Report $StopCommands
        }
    }
    Reject 'unclean retirement' {param($r) ($r.Runs[0].Rows.data | Where-Object { $_['action'] -eq 'exit' }).clean=$false} 'window retirement' -Report $StopCommands
}
if($StopBarriers){
    $null=& $compare -Candidate $StopBarriers -SummaryOnly
    Reject 'unknown barrier source' {param($r) $r.Subject.ExperimentScript='unknown'} 'invalid barrier suite' -Report $StopBarriers
    Reject 'late callback after a prepare cancellation' {param($r) ($r.Runs[0].Rows.data | Where-Object { $_['stage'] -eq 'accepted' }).PositionFrame++} 'invalid barrier position' -Report $StopBarriers
    Reject 'UI did not render while draining' {param($r) ($r.Runs[0].Rows.data | Where-Object { $_['stage'] -eq 'receive' }).renders=0} 'incomplete stop handshake' -Report $StopBarriers
    Reject 'lost generation reused' {param($r) ($r.Runs[0].Rows.data | Where-Object { $_['stage'] -eq 'future' }).replacementReady=$false} 'bad failure recovery' -Report $StopBarriers
    if((Read-PlaybackReport $StopBarriers).StopBarriers -eq 'stop-barriers-2'){
        Reject 'cancel masked output loss' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'cancelLoss').rejected=$false} 'lost device ignored' -Report $StopBarriers
    }
    Reject 'foreign window stopped' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'isolation').stops++} 'window isolation' -Report $StopBarriers
}
if($DispatchTrace){
    $null=& $compare -Candidate $DispatchTrace -SummaryOnly
    Reject 'unknown dispatch observer' {param($r) $r.StopDispatch='other'} 'invalid dispatch observer' -Report $DispatchTrace
    Reject 'unobserved dispatcher' {param($r) @($r.Runs[0].Rows.data | Where-Object test -eq 'ui')[0].Remove('dispatch')} 'dispatch trace missing' -Report $DispatchTrace
    Reject 'negative starvation gap' {param($r) @($r.Runs[0].Rows.data | Where-Object test -eq 'ui')[0].dispatch.supply.Gap=-1} 'bad supply time' -Report $DispatchTrace
    Reject 'unbounded dispatch' {param($r) @($r.Runs[0].Rows.data | Where-Object test -eq 'ui')[0].dispatch.calls=4097} 'invalid dispatch origin' -Report $DispatchTrace
    Reject 'invalid UI occupation' {param($r) @($r.Runs[0].Rows.data | Where-Object test -eq 'ui')[0].dispatch.untilStopped.occupied=-1} 'invalid dispatch interval' -Report $DispatchTrace
}
if($StopTrace){
    $timings=@(& "$PSScriptRoot/Read-PlaybackStopTimings.ps1" -Path $StopTrace)
    if(!$timings.Count -or !$timings[0].Passed -or !$timings[0].LastVolumeAfterDrain) {
        throw 'Expected a full cold stop trace as the first case.'
    }
    Reject 'unpaired stop trace' {param($r) $r.Runs[0].Remove('workerStops')} 'production mix' -Report $StopTrace
    Reject 'missing worker reply' {param($r) $r.Runs[0].workerStops=@()} 'missing stop timings' -Report $StopTrace
    Reject 'different request in main and worker' {param($r) $r.Runs[0].mainStops[0].Generation++} 'invalid stop order' -Report $StopTrace
    Reject 'same counters attributed to a different command' {
        param($r)
        $r.Runs[0].mainStops[0].Generation++
        $r.Runs[0].workerStops[0].Generation++
    } 'stop command' -Report $StopTrace
    Reject 'unpaired monotonic clocks' {param($r) $r.Runs[0].workerStops[0].Frequency++} 'invalid stop order' -Report $StopTrace
    Reject 'writer join before drain' {param($r) $r.Runs[0].workerStops[0].Values[6]=1} 'writer drain' -Report $StopTrace
    Reject 'seal without forced flush' {param($r) $r.Runs[0].workerStops[0].Values[15]=0} 'directory seal' -Report $StopTrace
    Reject 'last volume omitted' {param($r) $r.Runs[0].workerStops[0].Values[28]=0} 'volume flush' -Report $StopTrace
    Reject 'stale checkpoint timestamp' {param($r) $r.Runs[0].mainStops[0].Values[24]=1} 'index checkpoint' -Report $StopTrace
    Reject 'entire directory flush omitted' {
        param($r)
        foreach ($i in 9,14,15){ $r.Runs[0].workerStops[0].Values[$i]=0 }
    } 'stop flush counts' -Report $StopTrace
    Reject 'entire generation flush omitted' {
        param($r)
        foreach ($i in 18,19){ $r.Runs[0].mainStops[0].Values[$i]=0 }
    } 'stop flush counts' -Report $StopTrace
    Reject 'missing header timing' {param($r) $r.Runs[0].workerStops[0].Values[16]=0} 'worker flush duration' -Report $StopTrace
    Reject 'missing checkpoint timing' {param($r) $r.Runs[0].mainStops[0].Values[20]=0} 'main flush duration' -Report $StopTrace
}
if($WindowEnd){
    function FirstUi($r){ @($r.Runs[0].Rows | Where-Object { $_.data.test -eq 'ui' })[0].data }
    Reject 'UI stopped but locked' {param($r) (FirstUi $r).released=$false} 'UI stop' -Report $WindowEnd
    Reject 'wrong terminal cursor' {param($r) (FirstUi $r).CurrentTick++} 'UI cursor' -Report $WindowEnd
    Reject 'UI state mismatch' {param($r) (FirstUi $r).State=99} 'terminal state' -Report $WindowEnd
    Reject 'lost acknowledgement with time still present' {param($r) (FirstUi $r).Reply=$null} 'without acknowledgement' -Report $WindowEnd
    Reject 'invalid post-ack interval' {param($r) (FirstUi $r).afterReply=90000} 'post-reply timing' -Report $WindowEnd
    Reject 'missing last delivered frame' {param($r) (FirstUi $r).MaxFrame--} 'failure evidence' -Report $WindowEnd
    Reject 'consumed beyond playback' {param($r) (FirstUi $r).MaxFrame=(FirstUi $r).Total+960} 'UI position out of range.*consumed=' -Report $WindowEnd
    Reject 'rendered beyond playback' {param($r) (FirstUi $r).MaxRender=(FirstUi $r).Total+1} 'UI position out of range.*rendered=' -Report $WindowEnd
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
    Reject 'intermediate unlock during wrap' {param($r) (SecondLoop $r).states[1].state='Stopped'} 'loop restart order' -Report $WindowLoop
    Reject 'restart without preparing' {param($r) (SecondLoop $r).states[1].state='Playing'} 'loop restart order' -Report $WindowLoop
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
if($TipLifecycle){
    # This tests the reader, not the mixed-DPI release gate. The normal
    # -FailOnRegression path still fails on all missing measurements.
    $control=(& $compare -Candidate $TipLifecycle -Baseline $TipLifecycle -SummaryOnly) | ConvertFrom-Json
    if(!$control.Passed -or $control.Investigate.Count -or @($control.Missing | Where-Object { $_ -cne 'Missing monitor 1' }).Count -or
       !((Read-PlaybackReport $TipLifecycle).Runs[0].Rows.data | Where-Object { $_.test -ceq 'tip-start' -and $_.window })){
        throw 'Need an intact window-presenter lifecycle run.'
    }
    if($control.Missing.Count){ Write-Warning 'Lifecycle controls only: missing monitor 1. Does not validate a display transition.' }
    Reject 'false display transition' {param($r) ($r.Runs[0].Rows.data | Where-Object { $_.test -cin 'screen','skip-monitor' }).n=15} 'tooltip monitor' -Report $TipLifecycle
    Reject 'initial delay bypassed' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'tip-start').delay=6} 'tip delay' -Report $TipLifecycle
    Reject 'tooltip stops audition' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'tip-cycle')[6].owns=$false} 'tip transport' -Report $TipLifecycle
    Reject 'tooltip callback allocates' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'tip-cycle')[13].CallbackAllocatedBytes=1} 'tip transport' -Report $TipLifecycle
    Reject 'tooltip preview cursor strays' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'tip-end').cursor=176} 'tip lifecycle terminal' -Report $TipLifecycle
    Reject 'omitted tooltip fallback' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'tip-end').Fallback=0} 'tip lifecycle terminal' -Report $TipLifecycle
    Reject 'missed tip check' {param($r) ($r.Runs[0].Rows.data | Where-Object test -eq 'tip-check')[2].name='quick'} 'tip interaction' -Report $TipLifecycle
}
if($Tooltip){
    if((Read-PlaybackReport $Tooltip).Contains('TipMeasurement')){
        function TipEntry($r) { @($r.Runs[0].Rows.data | Where-Object { $_.test -ceq 'tip' -and $_.k -ceq 'auto' })[0] }
        Reject 'ghost tip' { param($r) (TipEntry $r).presenter.closed=$false } 'tip display' -Report $Tooltip
        Reject 'tip remeasures window' { param($r) (TipEntry $r).presenter.layout=$false } 'tip display' -Report $Tooltip
        Reject 'tip intercepts input' { param($r) (TipEntry $r).presenter.hit=$false } 'tip display' -Report $Tooltip
        Reject 'tip not ready at return' { param($r) (TipEntry $r).presenter.ready=$false } 'tip display' -Report $Tooltip
        Reject 'nonboolean tip evidence' { param($r) (TipEntry $r).presenter.ready='false' } 'tip display' -Report $Tooltip
        Reject 'substituted tooltip carrier' {
            param($r)
            $p=(TipEntry $r).presenter
            $p.carrier=if ($p.carrier -ceq 'native') { 'window' } else { 'native' }
        } 'tip display' -Report $Tooltip
        Reject 'tip clipped' { param($r) (TipEntry $r).presenter.complete=$false } 'tip display' -Report $Tooltip
        Reject 'missing tip metadata' { param($r) $r.Remove('TipMeasurement') } 'tip evidence' -Report $Tooltip
    }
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
    if ((PlayArm $testReport 0).Contains('eventProtocol')) {
        Reject 'wrong cleanup channel mask' {param($r) (PlayArm $r 0).cleanupMask=65534} 'wrong terminal cleanup' -Report $Buffers
        Reject 'missing emitted record' {param($r) (PlayArm $r 0).ProducerAtStop.EmittedRecordCount--} 'wrong producer' -Report $Buffers
        Reject 'cleanup resent on all-hit play' {param($r) (PlayArm $r 1).ProducerAtStop.EmittedRecordCount=16} 'wrong producer' -Report $Buffers
        Reject 'unsupported event protocol' {param($r) (PlayArm $r 0).eventProtocol=7} 'wrong terminal cleanup' -Report $Buffers
        if ((PlayArm $testReport 0).eventProtocol -eq 6) {
            Reject 'legacy event exchange with new Worker' {param($r) (PlayArm $r 0).eventProtocol=5} 'mismatched event/Worker ABI' -Report $Buffers
            Reject 'missing event exchange proof' {
                param($r)
                $play=PlayArm $r 0
                $play.Remove('eventProtocol')
                $play.Remove('cleanupMask')
            } 'wrong terminal cleanup' -Report $Buffers
        }
        if ((PlayArm $testReport 0).eventProtocol -in 5,6) {
            Reject 'cold window reported skipped' {param($r) (PlayArm $r 0).ProducerAtStop.FullySuppressedWindowCount=1} 'wrong full-window suppression' -Report $Buffers
            Reject 'all-hit window reported queried' {param($r) (PlayArm $r 1).ProducerAtStop.FullySuppressedWindowCount--} 'wrong full-window suppression' -Report $Buffers
        }
    }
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
    function ZeroArm($r){ @($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'zero-actual' })[0].data }
    if ((ZeroArm $restartReport).Contains('accepted')) {
        Reject 'hidden zero-frame backend start' {param($r) (ZeroArm $r).Starts++} 'zero loop backend activity' -Report $Restart
        Reject 'forced Stop masking zero loop' {param($r) (ZeroArm $r).Stops++} 'zero loop backend activity' -Report $Restart
        Reject 'accepted a zero loop' {param($r) (ZeroArm $r).generation++} 'zero loop backend activity' -Report $Restart
        Reject 'zero loop retained' {param($r) (ZeroArm $r).loop=$true} 'zero loop backend activity' -Report $Restart
        Reject 'partial zero loop evidence' {param($r) (ZeroArm $r).Remove('accepted')} 'zero loop backend activity' -Report $Restart
    }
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
    if ((InterruptionRow (Read-PlaybackReport $Interrupt)).Contains('rebuilds')) {
        Reject 'unexplained waiting' {param($r) (InterruptionRow $r).waiting++} 'interruption wait coverage' -Report $Interrupt
        Reject 'negative monitoring waits' {param($r) (InterruptionRow $r).rebuilds[0]=-1} 'invalid monitoring wait' -Report $Interrupt
        Reject 'real underrun during monitoring' {param($r) (InterruptionRow $r).Underruns++} 'missing failure evidence' -Report $Interrupt
    }
    if ((Read-PlaybackReport $Interrupt).Contains('InterruptTimings')) {
        Reject 'wrong shutdown sample kind' {param($r) $r.InterruptTimings='?' } 'interruption timing version' -Report $Interrupt
        Reject 'omitted shutdown breakdown' {param($r) (InterruptionRow $r).Remove('releaseTime')} 'interruption timing scope' -Report $Interrupt
        Reject 'truncated shutdown duration' {param($r) (InterruptionRow $r).inStop=0} 'interruption timing coverage' -Report $Interrupt
        Reject 'discarded shutdown wait' {param($r) (InterruptionRow $r).waitExit+=1} 'interruption timing coverage' -Report $Interrupt
        Reject 'missing final replay' {param($r) (InterruptionRow $r).shutdownFrame=0} 'interruption timing coverage' -Report $Interrupt
        if ((Read-PlaybackReport $Interrupt).InterruptTimings -ceq 'restart-2') {
            Reject 'missing restart timing' {param($r) (InterruptionRow $r).Remove('restarts')} 'restart timing scope' -Report $Interrupt
            Reject 'short restart vector' {param($r) (InterruptionRow $r).restarts=@(0)} 'restart timing count' -Report $Interrupt
            Reject 'skipped seek stop' {param($r) (InterruptionRow $r).restarts[1]=0} 'restart timing coverage' -Report $Interrupt
            Reject 'shifted range preparation' {param($r) (InterruptionRow $r).restarts[7]+=1} 'restart timing coverage' -Report $Interrupt
            Reject 'skipped loop release' {param($r) (InterruptionRow $r).restarts[18]=0} 'restart timing coverage' -Report $Interrupt
        }
    }
}
if ($SeekTrace) {
    $seekReport=Read-PlaybackReport $SeekTrace
    if ($seekReport.Suite -cne 'interrupt' -or $seekReport.Subject.Experiment -cne 'journal-timing-1') {
        throw 'Expected an instrumented mid-play seek.'
    }
    $null=& $compare -Candidate $SeekTrace -SummaryOnly
    Reject 'missing seek command' {param($r) $r.Runs[0].mainStops=@()} 'missing stop timings' -Report $SeekTrace
    Reject 'different seek generation' {
        param($r) (@($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'interrupt' })[0].data).seekGeneration++
    } 'seek stop interval' -Report $SeekTrace
    Reject 'wrong seek lead' {
        param($r) (@($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'interrupt' })[0].data).seekStop+=5000
    } 'seek stop interval' -Report $SeekTrace
    Reject 'wrong seek stop timing' {
        param($r) (@($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'interrupt' })[0].data).restarts[1]=0
    } 'seek stop interval' -Report $SeekTrace
    Reject 'wrong seek clock' {
        param($r) $r.Runs[0].mainStops[8].Frequency++; $r.Runs[0].workerStops[8].Frequency++
    } 'restart trace order' -Report $SeekTrace
}
if ($ReleaseTrace) {
    $trace=Read-PlaybackReport $ReleaseTrace
    if ($trace.Suite -cne 'interrupt' -or $trace.Subject.Experiment -cne 'journal-release-1') {
        throw 'Expected an instrumented release.'
    }
    $null=& $compare -Candidate $ReleaseTrace -SummaryOnly
    Reject 'invalid release provenance' {param($r) $r.Subject.ReleaseScript='other'} 'release experiment scope' -Report $ReleaseTrace
    Reject 'mismatched release generation' {param($r) $r.Runs[0].mainStops[0].Values[15]++} 'release command' -Report $ReleaseTrace
    Reject 'false stream source' {param($r) $r.Runs[0].mainStops[8].Values[11]=1} 'producer presence' -Report $ReleaseTrace
    Reject 'absent producer has data' {param($r) $r.Runs[0].mainStops[8].Values[6]=1} 'unexpected producer measurement' -Report $ReleaseTrace
    Reject 'missing cancellation marker' {param($r) $r.Runs[0].mainStops[0].Values[14]=0} 'producer exit' -Report $ReleaseTrace
    Reject 'reversed release order' {param($r) $r.Runs[0].mainStops[0].Values[4]=1} 'release order' -Report $ReleaseTrace
    Reject 'release after stop' {param($r) $r.Runs[0].mainStops[0].Values[10]=[long]::MaxValue} 'release interval' -Report $ReleaseTrace
}
if ($MatrixReview) {
    $review=Read-PlaybackReport $MatrixReview
    if ($review.Suite -cne 'matrix' -or $review.MatrixReview -cne 'stop-review-1') {
        throw 'Expected a focused stop matrix.'
    }
    $null=& $compare -Candidate $MatrixReview -SummaryOnly
    Reject 'wrong review marker' {param($r) $r.MatrixReview='other'} 'matrix review scope' -Report $MatrixReview
    Reject 'focused matrix presented as full' {param($r) $r.Remove('MatrixReview')} 'row count' -Report $MatrixReview
    Reject 'review pair in wrong order' {
        param($r)
        $pair=@($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'play' })
        $pair[0].data,$pair[1].data=$pair[1].data,$pair[0].data
    } 'matrix review schedule' -Report $MatrixReview
    Reject 'review playback clock beyond sample' {
        param($r)
        $play=@($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'play' })[0].data
        $play.stop+=5000
        $play.wall+=5000
    } 'transport timing' -Report $MatrixReview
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
if($TailTrace){
    $test=& $compare -Candidate $TailTrace -SummaryOnly | ConvertFrom-Json
    if(!$test.Passed -or $test.Experiment -cne 'endpoint-drain-1'){throw 'Need a passing -DrainExperiment -TailRebuild trace.'}
    Reject 'late receipt masks early completion' {
        param($r)
        ($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'tail' } | Select-Object -First 1).data.PositionFrame=0
    } 'tiny/0|odd/0|silent/0|one/0' -Report $TailTrace
    Reject 'recycled endpoint receipt' {
        param($r)
        $plays=@($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'tail' -and $_.data.Tag -ceq 'odd' })
        $plays[1].data.generation=$plays[1].data.PersistentResponseGeneration=$plays[0].data.generation
    } 'non-increasing tail generation' -Report $TailTrace
    foreach($bad in @(
        @(0,7,960,'content or ring divergence'),
        @(1,5,1,'bad first frontier'),
        @(2,4,1,'incoherent queue snapshot'),
        @(3,4,1,'bad rewind'),
        @(4,6,960,'producer was not reset'),
        @(5,8,1,'incoherent queue snapshot'),
        @(6,5,-480,'Completed before proof'),
        @(7,4,1,'wrong Stop disposition'),
        @(8,4,1,'stop order'),
        @(9,6,-1,'device not quiescent')
    )){
        Reject "corrupt drain tag $($bad[0])" {
            param($r)
            $index=0
            while($index -lt $r.Runs[0].DrainTrace.Count -and $r.Runs[0].DrainTrace[$index][3] -ne $bad[0]){++$index}
            if($index -eq $r.Runs[0].DrainTrace.Count){throw "No trace step $($bad[0]) to mutate"}
            $r.Runs[0].DrainTrace[$index][$bad[1]]+=$bad[2]
        } $bad[3] -Report $TailTrace
    }
}
if($DrainFaults){
    Reject 'stalled device reported success' {
        param($r)
        ($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'drain-fault' -and $_.data.fault -ceq 'stalled' }).data.result='Completed'
    } 'bad fault case' -Report $DrainFaults
    Reject 'stop swallowed a simultaneous device loss' {
        param($r)
        ($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'drain-fault' -and $_.data.fault -ceq 'cancelLost' }).data.result='Stopped'
    } 'bad fault case cancelLost' -Report $DrainFaults
    Reject 'duplicate loss hides untested cancel during loss' {
        param($r)
        ($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'drain-fault' -and $_.data.fault -ceq 'cancelLost' }).data.fault='lost'
    } 'duplicate drain-fault/lost' -Report $DrainFaults
    Reject 'restart after a broken endpoint lost the last frame' {
        param($r)
        ($r.Runs[0].Rows | Where-Object { $_.data.test -ceq 'drain-fault' -and $_.data.fault -ceq 'unaligned' }).data.restartFrames--
    } 'bad fault case unaligned' -Report $DrainFaults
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
