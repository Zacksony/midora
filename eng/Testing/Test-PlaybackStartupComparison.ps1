#requires -Version 7.2
# Offline reader checks. Do not start the reported subjects or extract files.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Quick,
    [Parameter(Mandatory)][string]$Gesture,
    [Parameter(Mandatory)][string]$Pitch,
    [Parameter(Mandatory)][string]$Cancel,
    [string]$Preview,
    [string]$Settings,
    [string]$Edit,
    [string]$Seek,
    [string]$Quota,
    [string]$Previews,
    [string]$Change,
    [string]$Protected,
    [string]$Held,
    [string]$Slots,
    [string]$Auditions,
    [string]$LongClock,
    [string]$WorkProbe,
    [string]$ReleaseProbe,
    [string]$AutoRepeatProbe,
    [string]$Lease,
    [string]$BoundStop,
    [string]$OutputOwner,
    [string]$Retention,
    [string]$Handoff,
    [string]$Interleave
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
. "$PSScriptRoot/PlaybackStartupReport.ps1"
$reader="$PSScriptRoot/Compare-PlaybackStartup.ps1"
$parent=[IO.Directory]::CreateDirectory("$PSScriptRoot/../../.tmp")
if($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)){ throw 'Unsafe temporary root' }
$work=(New-Item -ItemType Directory -Path "$($parent.FullName)/VI-check-startup-$([guid]::NewGuid().ToString('N'))").FullName
$path=Join-Path $work 'variant.json'

function Reject($description, $edit, [switch]$Stopped) {
    $copy=$raw | ConvertFrom-Json -AsHashtable -Depth 32
    $run=$copy.Runs[0]
    $values=@($run.Rows | ForEach-Object data)
    $items=@($values | Where-Object { $_.test -in 'gesture','pitch','audition','startup','interruption' })
    $item=$items[0]
    & $edit
    $copy | ConvertTo-Json -Depth 32 -Compress | Set-Content -LiteralPath $path -Encoding utf8NoBOM
    try {
        if ($Stopped) { $null = & "$PSScriptRoot/Test-PlaybackStoppedOutput.ps1" -Report $path -CheckPitchHandoff:($scenario -in 'handoff','interleave') }
        else { $null = & $reader -Candidate $path -Baseline $subject -AsData }
    }
    catch {
        if (!$_.Exception.Message.StartsWith('Startup report:') -and
            !($Stopped -and $_.Exception.Message.StartsWith('Stopped output ('))) { throw }
        return $description
    }
    throw "Accepted damaged report: $description"
}
function Mark([int]$kind) {
    foreach($m in $item.marks) { if ($m[3] -eq $kind) { return ,$m } }
    throw "Missing mark $kind"
}

function Reject-Offline($test, $expected, $edit) {
    $copy=$raw | ConvertFrom-Json -AsHashtable -Depth 32
    $values=@($copy.Runs[0].Rows | ForEach-Object data)
    & $edit
    $copy | ConvertTo-Json -Depth 32 -Compress | Set-Content -LiteralPath $path -Encoding utf8NoBOM
    try { $null=& "$PSScriptRoot/Export-PlaybackBaseline.ps1" -Inspect $path }
    catch {
        if (!$_.Exception.Message.StartsWith($expected)) { throw }
        return $test
    }
    throw "Accepted broken offline report: $test"
}

try {
    foreach ($offline in $Protected,$Held) {
        if (!$offline) { continue }
        $null=& "$PSScriptRoot/Export-PlaybackBaseline.ps1" -Inspect $offline
        $raw=Read-PlaybackReport $offline | ConvertTo-Json -Depth 32 -Compress
        if ($offline -eq $Protected) {
            Reject-Offline 'pitch output gain' 'Invalid protected pitch level' { $values[2].peak=1.0 }
            Reject-Offline 'pitch maximum voices' 'Invalid protected pitch level' { $values[2].voices=500 }
            Reject-Offline 'wrong protected key' 'Invalid protected pitch level' { $values[2].key-- }
            Reject-Offline 'missing level check' 'Missing startup levels' { $values[-2].maximum=1.0 }
        } else {
            Reject-Offline 'PW1/PW2 difference' 'Mismatched warm PCM' {
                $pcm=@($values | Where-Object test -eq 'held-pcm')
                $pcm[4].digest='0'*64
            }
            Reject-Offline 'gate length replaced with frontier' 'Invalid warm PCM' {
                $pcm=@($values | Where-Object test -eq 'held-pcm')
                $pcm[0].held=$pcm[0].Tick
            }
            Reject-Offline 'allocation in pitch preparation' 'Invalid pitch measurement' { $values[-2].allocation=1 }
            Reject-Offline 'two identical protection modes' 'Missing pitch cost measurement' { $values[-2].limiter=$false }
            Reject-Offline 'negative pull time' 'Invalid pitch measurement clock' { $values[-2].pullUs[0]=-1 }
        }
    }
    foreach ($subject in $Retention,$Handoff,$Interleave) {
        if (!$subject) { continue }
        $report=Read-PlaybackReport $subject
        $raw=$report | ConvertTo-Json -Depth 32 -Compress
        $scenario=if ($subject -eq $Retention) { 'retention' } elseif ($subject -eq $Interleave) { 'interleave' } else { 'handoff' }
        if ($report.Case -cne $scenario -or $report.StartupDevice -cne 'DX2') { throw "Expected DX2 $scenario." }
        $null = & "$PSScriptRoot/Test-PlaybackStoppedOutput.ps1" -Report $subject -CheckPitchHandoff:($scenario -in 'handoff','interleave')
        if ($scenario -eq 'interleave') {
            Reject 'shortened interleave control gap' {
                ($values | Where-Object { $_.test -ceq 'idle' -and $_.serial -eq 2 }).wait=200
                $items[1].wait=200
            } -Stopped
            Reject 'missing interleave end gap' {
                $run.Rows=@($run.Rows | Where-Object { $_.data.test -cne 'idle' -or $_.data.serial -ne 11 })
            } -Stopped
            Reject 'different end gap in command' { $items[-1].wait++ } -Stopped
            Reject 'interleaved P1 shared native device' { $item=$items[2]; (Mark 161)[3]=0 } -Stopped
            continue
        }
        Reject 'reuse exactly at deadline' { $item=$items[1]; (Mark 57)[6]=5000 } -Stopped
        Reject 'lease not acquired from actual owner' { $item=$items[1]; (Mark 57)[4]++ } -Stopped
        Reject 'wrong target task' { $item=$items[1]; (Mark 57)[5]++ } -Stopped
        Reject 'source never detached' { (Mark 56)[3]=0 } -Stopped
        Reject 'another worker parked the device' { (Mark 56)[2]++ } -Stopped
        if ($scenario -eq 'retention') {
            Reject 'unreported invalidation' { $item=$items[8]; (Mark 58)[4]=1 } -Stopped
            Reject 'abandoned before Free' { $item=$items[8]; (Mark 150)[3]=0 } -Stopped
            Reject 'substituted parked generation' { $item=$items[8]; (Mark 58)[6]++ } -Stopped
            Reject 'failed Free reported as safe' { $item=$items[8]; (Mark 150)[5]=1 } -Stopped
            Reject 'lost record after idle' { $items[2].marks[-1][0]-- } -Stopped
            Reject 'idle attached to another request' {
                ($values | Where-Object { $_.test -ceq 'idle' -and $_.serial -eq 4 }).serial++
            } -Stopped
        } else {
            Reject 'P1 accepted the stopped output' { $item=$items[-2]; (Mark 58)[4]=4 } -Stopped
            Reject 'P1 started before Free' { $item=$items[-2]; (Mark 150)[1]=(Mark 60)[1] } -Stopped
            Reject 'P1 not released before returning to main' { $item=$items[-1]; (Mark 64)[3]=0 } -Stopped
            Reject 'P1 skipped fresh Init' { $item=$items[-2]; (Mark 161)[3]=0 } -Stopped
            Reject 'return without fresh Init' { $item=$items[-1]; (Mark 162)[3]=0 } -Stopped
            Reject 'P1 hinted by wrong Worker' { $item=$items[-2]; (Mark 163)[2]++ } -Stopped
            Reject 'P1 hint before release' { $item=$items[-2]; (Mark 163)[1]=(Mark 58)[1] } -Stopped
            Reject 'no evidence of reverse lookup' { $item=$items[-1]; (Mark 163)[3]=0 } -Stopped
        }
    }
    foreach ($subject in $Quick,$Gesture,$Pitch,$Cancel,$Preview,$Settings,$Edit,$Seek,$Quota,$Previews,$Change,$Slots,$Auditions,$LongClock,$WorkProbe,$ReleaseProbe,$AutoRepeatProbe,$Lease,$BoundStop,$OutputOwner) {
        if (!$subject) { continue }
        $report=Read-PlaybackReport $subject
        $raw=$report | ConvertTo-Json -Depth 32 -Compress
        $reference=@(& $reader -Candidate $subject -Baseline $subject -AsData)
        if (!$reference.Count -or ($reference | Where-Object Delta)) { throw 'Bad positive pair' }
    if ($subject -eq $AutoRepeatProbe) {
        if ($report.Case -cne 'auto-repeat') { throw 'Expected repeated Auto commands.' }
        Reject 'hot plan changed owner' { $items[4].Hits=15 }
        Reject 'hot partial span' { $items[2].Span=$false }
        Reject 'unexpected producer' { $items[8].producer=@{EmittedRecordCount=0} }
        Reject 'extra wait before repeated command' { $items[6].wait=1 }
        Reject 'skipped final long replay' { $items[-1].name='again9' }
        Reject 'incorrect short stop' { $items[3].limitMs=300 }
        continue
    }
        if ($subject -eq $ReleaseProbe) {
            if ($report.WorkPoints -cnotin 'desktop-release-1','desktop-release-max-1') { throw 'Expected transition probe.' }
            Reject 'no stop entry' { $item.Remove('retiring') }
            Reject 'no unlock' { $item.Remove('unlocked') }
            Reject 'retire before playback' { $item.retiring=$item.observed-1 }
            Reject 'unlock before Worker receipt' { $item.retiring=$item.unlocked=(Mark 53)[1]-1 }
            if ($report.WorkPoints -ceq 'desktop-release-max-1') {
                Reject 'wrong max release ahead' { $copy.Ahead=100 }
                Reject 'wrong max release request' { $copy.Request=50 }
                Reject 'unmarked max release' { $copy.WorkPoints='desktop-release-1' }
                Reject 'wrong max release bank' { $values[0].bank=@{Length=1234} }
                Reject 'wrong max release scope' { $items[1].Hits=$items[1].Bound=15 }
                Reject 'wrong max release span' { $items[1].Span=$true }
                Reject 'missing handoff marker' { (Mark 21)[3]=0 }
            } elseif ($report.Case -ceq 'cross') {
                Reject 'unlocked before actual end' { $items[5].unlocked=$items[5].observed-1 }
                Reject 'reversed fixture order' { $copy.First++; $run.Index++; $values[0].repeat++; $values[-1].repeat++ }
                Reject 'different number of hit owners' { $items[5].Bound=$items[5].Hits=15 }
            } else {
                Reject 'retire before manual stop' {
                    $limited=@($items | Where-Object stop)[0]
                    $limited.retiring=$limited.stop-1
                }
            }
            Reject 'unlock before retire' { $item.unlocked=$item.retiring-1 }
            Reject 'unlock after test' { $item.unlocked=$item.end+1 }
            Reject 'late input marker' { $item.inputStart=$item.input+1 }
            Reject 'missing Dispatcher list' { $item.Remove('dispatch') }
            Reject 'impossible priority' { $item.dispatch=@(@{Priority=11; Start=$item.returned; End=$item.inputStart}) }
            Reject 'overlapping slices' { $item.dispatch=@(@{Priority=7; Start=$item.returned; End=$item.inputStart},@{Priority=9; Start=$item.returned; End=$item.inputStart}) }
            Reject 'wrong transition probe' { $copy.WorkPoints='desktop-jit-1' }
            continue
        }
        if ($subject -eq $WorkProbe) {
            if ($report.WorkPoints -cne 'desktop-jit-1') { throw 'Expected startup work counters.' }
            Reject 'missing desktop scope' { $item.Remove('work') }
            Reject 'work outside lifetime' { $item.work.observedWork.Stamp=1 }
            Reject 'work sample rewound' { $item.work.finished.AllCpu=0 }
            Reject 'not a method count' { $item.work.finished.Methods+=.5 }
            Reject 'unpaired tier' { $copy.WorkTier=if ($copy.WorkTier -eq 'normal') { 'off' } else { 'normal' } }
            Reject 'missing tier' { $copy.Remove('WorkTier') }
            Reject 'not observed by end' { $item.work.queued.Stamp=$item.end+1 }
            Reject 'missing desktop counter' { $item.work.entering.Remove('Pause') }
            if ($report.Case -in 'clock','long-clock') {
                Reject 'dropped peak' { ($values | Where-Object test -eq clock)[0].Remove('peaks') }
                Reject 'peak mismatch' { ($values | Where-Object test -eq clock)[0].peaks[1][2]+=10000 }
                Reject 'input pause rewind' { ($values | Where-Object test -eq clock)[0].peaks[1][6]=-1 }
                Reject 'incorrect number of outliers' { ($values | Where-Object test -eq clock)[0].longCounts[0]=-1 }
                Reject 'fractional clock outlier count' { ($values | Where-Object test -eq clock)[0].longCounts[0]+=.25 }
                Reject 'clock observation crossed into next command' {
                    $windows=@($values | Where-Object test -eq clock)
                    $windows[-2].end=$windows[-1].begin
                }
            }
            continue
        }
        switch ($report.Case) {
            'quick' {
                Reject 'incomplete' { $copy.Complete=$false }
                Reject 'sticky rejection' { $copy['EvidenceRejected']=$true }
                Reject 'unmatched probe' { $values[1].probe='different' }
                Reject 'guard' { $run.Guard.stopReason='timeout' }
                Reject 'clock' { $values[4].initialization[1][4]++ }
                Reject 'row order' { $run.Rows[3].seq++ }
                Reject 'owner' { $item.serial++ }
                Reject 'pid' { (Mark 40)[2]=$item.uiPid }
                Reject 'creation' { (Mark 29)[4]++ }
                Reject 'zero content' { (Mark 40)[5]=0 }
                Reject 'early submission' { (Mark 40)[1]=(Mark 2)[1]-1 }
                Reject 'duplicate submission' { $item.marks+=,@(16000,(Mark 40)[1],$item.workerPid,40,1,1,1,1) }
                Reject 'overrun' { (Mark 52)[6]++ }
                Reject 'allocation' { (Mark 52)[4]++ }
                Reject 'missing CPU witness' { $item.Remove('preWorker') }
                Reject 'invalid Worker time' { $item.worker.ms=0 }
                Reject 'non-numeric CPU' { $item.ui.cpu='0' }
                Reject 'Worker CPU rewound' { $item.preWorker.cpu=$item.worker.cpu+1 }
                Reject 'UI snapshot rewound' { $item.preUi.ms=$item.ui.ms+1 }
                Reject 'Worker read rewound' { $item.preWorker.read=$item.worker.read+1 }
                Reject 'missing UI write' { $item.ui.Remove('write') }
                Reject 'fractional read count' { $item.ui.reads=1.25 }
                Reject 'negative early write count' { $item.preWorker.writes=-1 }
                Reject 'UI allocation rewound' { $item.preUi.alloc=$item.ui.alloc+1 }
                Reject 'terminal' { (Mark 53)[4]-- }
                Reject 'wrong input' { $values[4].input='different' }
                Reject 'wrong rate' { (Mark 30)[4]++ }
                Reject 'wrong buffer' { (Mark 36)[4]++ }
                Reject 'device' { @($values | Where-Object { $_.test -eq 'device' })[-1].token='different' }
                Reject 'wrong revision' { $item.revision++ }
                Reject 'incorrect partial match' { $item.Hits++ }
                Reject 'hot missing block' { $items[1].Hits-- }
                Reject 'unmatched interval' { $item.wait+=50 }
                Reject 'wrong stop' { $item.stop = $item.end }
                Reject 'no PCM' { (Mark 34)[4]=0 }
                Reject 'wrong coverage' { (Mark 24)[4]-- }
                Reject 'publication before demand' { (Mark 25)[1]=(Mark 24)[1]-1 }
                Reject 'reversed prefix' { @($item.marks | Where-Object { $_[3] -eq 25 })[1][4]=(Mark 25)[4]-1 }
                Reject 'missing first slice' { $omit=(Mark 25)[0]; $item.marks=@($item.marks | Where-Object { $_[0] -ne $omit }) }
                Reject 'decreasing prefix count' { @($item.marks | Where-Object { $_[3] -eq 25 })[1][5]=0 }
                Reject 'premature terminal' { (Mark 25)[6]=1 }
                Reject 'visible before demand' { (Mark 27)[1]=(Mark 24)[1]-1 }
                Reject 'missing hot silence' { foreach($m in $items[1].marks){ if($m[3] -eq 25){$m[5]=1; break} } }
                Reject 'metadata without events' { $item.producer=$null }
                Reject 'not committed' { foreach($m in $item.marks){ if($m[3] -eq 25){$m[4]=0} } }
                Reject 'late publication' { foreach($m in $item.marks){ if($m[3] -eq 25){$m[1]=$item.end} } }
                Reject 'empty data' { $copy.Runs=@() }
                # Repacking changes the physical file hash, not the process.
                $raw | Set-Content -LiteralPath $path -Encoding utf8NoBOM
                if ((Get-FileHash -LiteralPath $path).Hash -eq (Get-FileHash -LiteralPath $subject).Hash) {
                    Add-Content -LiteralPath $path -Value ' ' -Encoding utf8NoBOM
                }
                try {
                    $null=& "$PSScriptRoot/Read-PlaybackStartupPairs.ps1" -Before $subject -After $path -AsData
                    throw 'Accepted a second copy of the same run as independent data'
                } catch {
                    if (!$_.Exception.Message.StartsWith('Repeated process witness:')) { throw }
                    'repacked process'
                }
                # Duplicate the finalization path, not just the offline reader.
                $output=Join-Path $work 'results.json'
                try {
                    $null=Complete-StartupReport $report $work
                    $published=Read-PlaybackReport $output
                    if (!$published.Passed) { throw 'A complete valid run did not publish' }
                    $sample=@($published.Runs[0].Rows | ForEach-Object data | Where-Object test -eq 'startup')[0]
                    $eventStream=$sample.marks
                    foreach ($m in $eventStream) {
                        if ($m[3] -eq 25) { $m[1]=$sample.end }
                    }
                    try {
                        $null=Complete-StartupReport $published $work
                        throw 'Published invalid timing as a successful measurement'
                    } catch {
                        if ($_.Exception.Message -cne 'Startup report: started before prefix') { throw }
                    }
                    $bad=Read-PlaybackReport $output
                    if ($bad.Passed -or !$bad.EvidenceRejected -or !$bad.Complete -or $bad.Violations -or
                        $bad.Runs[0].Rows.Count -ne $report.Runs[0].Rows.Count) { throw 'Lost evidence verdict' }
                    'late publication on disk'
                } finally {
                    if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output }
                    $pending=Join-Path $work 'results.new'
                    if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending }
                }
            }
            'gestures' {
                Reject 'retracted' { $item.success=$true }
                Reject 'action removed' { $item.action='key-focus' }
                Reject 'lost ending' {
                    $item=@($items | Where-Object { $_.test -eq 'gesture' -and $_.action -eq 'key-tail' })[0]
                    (Mark 47)[3]=0
                }
                Reject 'lost key' { @($items | Where-Object { $_.test -eq 'gesture' -and $_.action -eq 'key-tail' })[0].success=$false }
            }
            'pitch' {
                Reject 'unprotected' { $item=@($items | Where-Object { $_.test -eq 'pitch' })[0]; (Mark 60)[5]=0 }
                Reject 'wrong pitch handed off' { $item=@($items | Where-Object { $_.test -eq 'pitch' })[0]; (Mark 61)[4]-- }
                Reject 'wrong velocity handed off' { $item=@($items | Where-Object { $_.test -eq 'pitch' })[0]; (Mark 61)[5]++ }
                Reject 'empty pitch buffer' { $item=@($items | Where-Object { $_.test -eq 'pitch' })[0]; (Mark 61)[6]=0 }
                Reject 'empty pitch copy' { $item=@($items | Where-Object { $_.test -eq 'pitch' })[0]; (Mark 62)[4]=0 }
                Reject 'pitch copied before takeover' { $item=@($items | Where-Object { $_.test -eq 'pitch' })[0]; (Mark 62)[1]=(Mark 61)[1]-1 }
                Reject 'pitch key and witness both changed' {
                    $item=@($items | Where-Object { $_.test -eq 'pitch' })[0]
                    $item.pitch=65
                    (Mark 61)[4]=65
                }
                Reject 'normal key relabeled short' { @($items | Where-Object { $_.test -eq 'pitch' })[0].quick=$true }
                Reject 'missing pitch release time' { @($items | Where-Object { $_.test -eq 'pitch' })[0].Remove('release') }
                Reject 'pitch released before input' { $item=@($items | Where-Object { $_.test -eq 'pitch' })[0]; $item.release=$item.down-1 }
                Reject 'release before takeover' { $item=@($items | Where-Object { $_.test -eq 'pitch' })[0]; (Mark 63)[1]=(Mark 61)[1]-1 }
                Reject 'unreleased' { $item=@($items | Where-Object { $_.test -eq 'pitch' })[0]; (Mark 63)[3]=0 }
            }
            'cancel' {
                Reject 'late delivery' { $item.cancellation[-1][3]=40 }
                Reject 'locked' { $item.editable=$false }
                Reject 'never stalled' { foreach($m in $item.cancellation){ if($m[3] -eq 55){$m[3]=0} } }
            }
            'preview' {
                Reject 'lost physical release' { (Mark 47)[3]=0 }
                Reject 'no output after release' { (Mark 48)[3]=0 }
                Reject 'late notification charged to gate' { (Mark 66)[6]+=5000 }
                Reject 'delivery is from another frontier' { (Mark 48)[6]++ }
                Reject 'wrong input owner' { (Mark 65)[4]++ }
                Reject 'selector release missing' {
                    $item=@($items | Where-Object { $_.test -eq 'audition' -and $_.name -eq 'P4-short' })[0]
                    (Mark 74)[3]=0
                }
            }
            'settings' {
                Reject 'old worker not closed' { $item.closed=$false }
                Reject 'unrelated worker' { $item.replaced++ }
                Reject 'cancellation not early' { $item.released=$item.end }
                Reject 'wrong duration after replacing worker' { $items[1].gate.FinalGateLengthTicks++ }
            }
            'edit' {
                Reject 'prior revision' { $items[2].revision-- }
            }
            'seek' {
                Reject 'wrong start tick' { $items[2].from++ }
                Reject 'missing plan handoff' { (Mark 14)[3]=99 }
                Reject 'duplicate plan handoff' { $item.marks+=,@(16000,(Mark 14)[1],$item.uiPid,14,0,0,0,1) }
                Reject 'wrong plan handoff process' { (Mark 14)[2]=$item.workerPid }
                Reject 'cache before plan' { (Mark 21)[1]=(Mark 14)[1]-1 }
            }
            'quota' {
                Reject 'quota still bound' { $items[1].Bound++ }
                Reject 'stale cache' { $items[3].Hits++ }
                Reject 'more than the edited track' { $items[3].producer.EmittedRecordCount++ }
                Reject 'unexpected transfer on undo' { $items[5].producer.EmittedRecordCount++ }
            }
            'previews' {
                Reject 'reused canceled gesture' { ($values | Where-Object test -eq 'warm')[0].Used=$true }
                Reject 'wrong warm mode' { ($values | Where-Object test -eq 'warm')[1].mode='corrupt' }
                Reject 'over budget' { ($values | Where-Object test -eq 'warm')[2].Outcome='over' }
                Reject 'unreported preparation' { ($values | Where-Object test -eq 'warm')[3].test='skip' }
                Reject 'bad preparation name' { ($values | Where-Object test -eq 'warm')[4].name='missing' }
            }
            'auditions' {
                Reject 'wrong SubVoice selection' { $items[2].keyboardSub=$false }
                Reject 'unexpected solo' { $items[0].keyboardSub=$true }
            }
            'long-clock' {
                Reject 'shortened cold' { $items[0].producer.EmittedRecordCount-- }
                Reject 'wrong hot cutoff' { $items[1].limitMs=1000 }
                Reject 'clock before playback' { ($values | Where-Object test -eq clock)[0].begin=$items[0].observed-1 }
                Reject 'lost long clock' { ($values | Where-Object test -eq clock)[0].serial++ }
                Reject 'bad pause accounting' { ($values | Where-Object test -eq clock)[0].pauseOrigin=-1 }
                Reject 'missing slow channel' { ($values | Where-Object test -eq clock)[0].longCounts[2]=-1 }
                Reject 'negative window count' { $items[0].producer.QueriedWindowCount=-1 }
                Reject 'missing suppression count' { $items[1].producer.Remove('FullySuppressedWindowCount') }
                Reject 'fractional window count' { $items[1].producer.QueriedWindowCount=3.5 }
                Reject 'negative desktop allocation' { $items[0].ui.alloc=-1 }
            }
            'output-owner' {
                Reject 'owner still running' { ($values | Where-Object test -eq 'retired' | Where-Object transition -eq 'reset').closed=$false }
                Reject 'recycled worker identity' {
                    $entry=$values | Where-Object test -eq 'retired' | Where-Object transition -eq 'settings'
                    $entry.next=$entry.prior
                }
                Reject 'missing release on close' {
                    foreach($m in ($values | Where-Object test -eq 'retired' | Where-Object transition -eq 'close').marks){ if($m[3] -eq 150){$m[3]=0} }
                }
            }
            'lease' {
                Reject 'no timer expiry' { (Mark 58)[3]=0 }
                Reject 'released before deadline' { (Mark 58)[5]=4999 }
                Reject 'driver failure on idle close' { (Mark 150)[5]=42 }
                Reject 'lease renewed during cleanup' { (Mark 150)[1]=(Mark 152)[1] }
                Reject 'old expiry touched active device' { $item=$items[2]; (Mark 57)[3]=58 }
                Reject 'expired checkout' { $item=$items[2]; (Mark 57)[6]=5000 }
                Reject 'wrong previous task' { $item=$items[2]; (Mark 57)[4]=2 }
                Reject 'new task did not cross old deadline' { $item=$items[2]; (Mark 57)[6]=0 }
                Reject 'missing race delay' {
                    ($values | Where-Object { $_.test -ceq 'idle' -and $_.serial -eq 5 }).wait=5000
                }
                Reject 'lost record before racing command' { $items[3].marks[-1][0]-- }
                Reject 'missing racing Free or checkout' {
                    $waitRow=$values | Where-Object { $_.test -ceq 'idle' -and $_.serial -eq 5 }
                    foreach ($m in ($waitRow.marks + $items[4].marks)) { if ($m[3] -in 150,57) { $m[3]=0 } }
                }
                Reject 'failed racing Free or expired checkout' {
                    $waitRow=$values | Where-Object { $_.test -ceq 'idle' -and $_.serial -eq 5 }
                    foreach ($m in ($waitRow.marks + $items[4].marks)) {
                        if ($m[3] -eq 150) { $m[5]=42 } elseif ($m[3] -eq 57) { $m[6]=5000 }
                    }
                }
            }
            'bound-stop' {
                Reject 'no late cancellation' { foreach($m in $items[1].cancellation){ if ($m[3] -eq 153){$m[3]=0} } }
                Reject 'callback after cancellation' { foreach($m in $items[1].cancellation){ if ($m[3] -eq 154){$m[5]++} } }
                Reject 'canceled reservation not released' { foreach($m in $items[1].cancellation){ if ($m[3] -eq 154){$m[6]=1} } }
                Reject 'canceled output reused' { $item=$items[2]; (Mark 46)[3]=57 }
            }
            'slots' {
                Reject 'missing slot build' { $copy.Subject.Remove('SlotScript') }
                Reject 'never held the read' { foreach($m in $items[1].cancellation){ if($m[3] -eq 77){$m[3]=0} } }
                Reject 'edit allowed before response' { $items[1].locked=$false }
                Reject 'wrong reply generation' { foreach($m in $items[1].cancellation){ if($m[3] -eq 82){$m[4]++} } }
                Reject 'insufficient hot prefix' { foreach($m in $items[1].cancellation){ if($m[3] -eq 25){$m[4]=0} } }
                Reject 'empty first slot' { $item=$items[2]; (Mark 79)[5]=0 }
                Reject 'no retry' { $items[3].Hits=0 }
            }
            'change' {
                Reject 'batch edit missing revision' { $items[5].revision-- }
                Reject 'stale end marker' { $items[11].total=$items[10].total }
                Reject 'incorrect undo hit' { $items[8].Hits=0 }
            }
            default { throw 'Unknown case' }
        }
    }
} finally {
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    [IO.Directory]::Delete($work)
}
