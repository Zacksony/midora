#requires -Version 7.2
# Offline controls for the paired hot-read manifest. Mutate isolated copies only.
[CmdletBinding()]
param([string]$Archive = "$PSScriptRoot/Baselines/Playback-VIe",
      [string]$UnderrunArchive,
      [string]$HandoffArchive,
      [string]$ForcedHandoff,
      [string]$HeldStages,
      [string]$PreparationStages,
      [string]$SpanStages,
      [string]$SpanWork,
      [string]$UiStages,
      [string]$Rotated,
      [string]$GateUnderrunArchive,
      [string]$ShortArchive,
      [string]$OpeningStages,
      [string]$GestureWatch)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
. "$PSScriptRoot/PlaybackAuditionGate.ps1"
$reader="$PSScriptRoot/Read-PlaybackHotStartup.ps1"
$parent=[IO.Directory]::CreateDirectory("$PSScriptRoot/../../.tmp")
if ($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe temporary root' }
$temp=(New-Item -ItemType Directory -Path "$($parent.FullName)/VI-check-pairs-$([guid]::NewGuid().ToString('N'))").FullName
$files=@("$temp/xquick0.json.gz","$temp/xquick3.json.gz")
function Write-TestFile($path,$data) {
    $json=ConvertTo-Json -InputObject $data -Compress -Depth 32
    $bytes=[Text.Encoding]::UTF8.GetBytes($json)
    $stream=[IO.File]::Open($path,[IO.FileMode]::Create,[IO.FileAccess]::Write)
    try {
        $gzip=[IO.Compression.GZipStream]::new($stream,[IO.Compression.CompressionLevel]::Fastest)
        try { $gzip.Write($bytes,0,$bytes.Length) } finally { $gzip.Dispose() }
    } finally { $stream.Dispose() }
}
# Independent, integer-ratio oracle for the first and last frame in
# each tick, with half-ties, a nonintegral frame step and the 1-tick floor.
function Test-PresetReleaseBoundaries {
    $data=[pscustomobject]@{
        test='audition'; name='P4-key'; released=1L
        gate=@{ConsumedFrameAtGateEnd=0L; FinalGateLengthTicks=1L}
    }
    $device=[pscustomobject]@{ test='device'; SampleRate=0 }
    $trial=@{Rows=@(@{data=$device},@{data=$data})}
    $checked=0
    foreach ($rate in 8000,44100,48000,48001,96000,192000) {
        $device.SampleRate=$rate
        foreach ($tick in 0,1,2,9,10,11,100,500,1000,10800) {
            $first=[long][math]::Floor(($tick*$rate+1000L)/2000.0)
            $next=[long][math]::Floor((($tick+1)*$rate+1000L)/2000.0)
            foreach ($frame in $first,($next-1)) {
                $data.gate.ConsumedFrameAtGateEnd=$frame
                foreach ($delta in -1,0,1) {
                    $data.gate.FinalGateLengthTicks=[long]([math]::Max(1,$tick)+$delta)
                    try { Assert-PreviewGate $trial 'frames'; $pass=$true }
                    catch {
                        if ($_.Exception.Message -cne 'Unexpected held gate: frames / P4-key') { throw }
                        $pass=$false
                    }
                    if ($pass -ne ($delta -eq 0)) { throw "Preset release: $tick / $rate / $frame / $delta" }
                    $checked++
                }
            }
        }
    }
    if ($checked -ne 360) { throw 'Missing preset release combinations' }
}
function Reject-PreviewGate([string]$name,[int]$delta) {
    $data=Read-PlaybackReport "$Archive/xpreview0.json.gz"
    $item=$data.Runs[0].Rows.data | Where-Object { $_.test -ceq 'audition' -and $_.name -ceq $name }
    $item.gate.FinalGateLengthTicks+=$delta
    $path="$temp/xpreview0.json.gz"
    try {
        Write-TestFile $path $data
        $null=& $reader -Archive $temp -Group xpreview -AsData
    } catch {
        if ($_.Exception.Message -cne "Unexpected held gate: xpreview0 / $name") { throw }
        return "wrong gate $name ($delta)"
    } finally { [IO.File]::Delete($path) }
    throw "Accepted broken gate: $name ($delta)"
}
function Reject($test,[string]$reason,$edit) {
    $before=Read-PlaybackReport "$Archive/xquick0.json.gz"
    $after=Read-PlaybackReport "$Archive/xquick3.json.gz"
    $pair=@($before,$after)
    & $edit
    Write-TestFile $files[0] $pair[0]
    Write-TestFile $files[1] $pair[1]
    try { $null=& $reader -Archive $temp -Group xquick -AsData }
    catch {
        if (!$_.Exception.Message.StartsWith($reason)) { throw }
        return $test
    }
    throw "Accepted broken startup pair: $test"
}
function Reject-Coverage($test,[string]$reason,$edit,[string]$metric='Publish2To6Ms') {
    $cold=Read-PlaybackReport "$Archive/xcross30.json.gz"
    $rows=@($cold.Runs[0].Rows.data | Where-Object test -eq 'startup')
    $item=$rows[0]
    $commits=@($item.marks | Where-Object { $_[3] -eq 25 })
    & $edit
    Write-TestFile $files[1] $cold
    $refs=@(0,2,4 | ForEach-Object { "$Archive/xcross0$_.json.gz" })
    $candidates=@($files[1],"$Archive/xcross32.json.gz","$Archive/xcross34.json.gz")
    try {
        $null=& "$PSScriptRoot/Read-PlaybackStartupPairs.ps1" -Before $refs -After $candidates -Measure $metric -AsData
    } catch {
        if (!$_.Exception.Message.StartsWith($reason)) { throw }
        return $test
    }
    throw "Accepted broken cross coverage: $test"
}
function Reject-FalseUnderrun([string]$test,[string]$expect,$edit) {
    $file='rejected-clock-before-10'
    $study=Read-PlaybackReport "$UnderrunArchive/$file.json.gz"
    $item=@($study.Rows.data | Where-Object { $_.test -ceq 'startup' -and $_.serial -eq 5 })[0]
    $callback=@($item.marks | Where-Object { $_[3] -eq 51 })[0]
    $tally=@($item.marks | Where-Object { $_[3] -eq 52 })[0]
    & $edit
    Write-TestFile "$odd/$file.json.gz" $study
    try { $null=& "$PSScriptRoot/Export-PlaybackStartupRejections.ps1" -Check $odd }
    catch {
        if ($_.Exception.Message -cne $expect) { throw }
        return $test
    }
    throw "Accepted broken clock rejection: $test"
}
function Reject-WrongHandoff([string]$test,[string]$expect,$edit,
                             [string]$source=$HandoffArchive,[string]$file='rejected-handoff-p2') {
    $study=Read-PlaybackReport "$source/$file.json.gz"
    $p=$study.Rows[-2].data
    $ids=@{}
    foreach ($m in $p.marks) { $ids[[int]$m[3]]=$m }
    & $edit
    Write-TestFile "$handoff/$file.json.gz" $study
    try { $null=& "$PSScriptRoot/Export-PlaybackStartupRejections.ps1" -Check $handoff }
    catch {
        if ($_.Exception.Message -cne $expect) { throw }
        return $test
    }
    throw "Accepted broken P2 rejection: $test"
}
function Reject-HeldUnderrun([string]$test,[string]$expect,$edit) {
    $file='rejected-gate-shortfall'
    $study=Read-PlaybackReport "$GateUnderrunArchive/$file.json.gz"
    $p=@($study.Rows.data | Where-Object { $_.test -ceq 'audition' -and $_.name -ceq 'P2-short' })[0]
    $ids=@{}
    foreach ($m in $p.marks) { $ids[[int]$m[3]]=$m }
    & $edit
    Write-TestFile "$short/$file.json.gz" $study
    try { $null=& "$PSScriptRoot/Export-PlaybackStartupRejections.ps1" -Check $short }
    catch {
        if ($_.Exception.Message -cne $expect) { throw }
        return $test
    }
    throw "Accepted broken held underrun: $test"
}
function Reject-Diagnostic([string]$test,[string]$expect,$edit,[string]$route='Single',[string]$path=$ForcedHandoff) {
    $study=Read-PlaybackReport $path
    if ($study.Subject.Contains('OpeningStages')) {
        $rows=@($study.Runs[0].Rows.data | Where-Object test -eq 'startup')
        $p=$rows[0]
    } elseif ($study.Subject.Contains('PreparationStages')) {
        $rows=@($study.Runs[0].Rows.data | Where-Object test -eq 'startup')
        $p=$rows[3]
    } else {
        $rows=@($study.Runs[0].Rows.data | Where-Object test -eq 'audition')
        $p=$rows[1]
    }
    $ids=@{}
    foreach ($m in $p.marks) { $ids[[int]$m[3]]=$m }
    & $edit
    Write-TestFile $files[1] $study
    try {
        switch ($route) {
            Single { $null=& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $files[1] -AsData }
            Baseline { $null=& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $files[1] -Baseline $path -AsData }
            Pair { $null=& "$PSScriptRoot/Read-PlaybackStartupPairs.ps1" -Before $files[1] -After $path -AsData }
            default { throw 'Unknown route' }
        }
    } catch {
        if ($_.Exception.Message -cne $expect) { throw }
        return $test
    }
    throw "Accepted broken diagnostic: $test"
}
try {
    if ($OpeningStages) {
        $null=& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $OpeningStages -AsData
        Reject-Diagnostic 'opening as pair' 'Opening diagnostics are not timing pairs' {} Pair $OpeningStages
        Reject-Diagnostic 'opening reference' 'Startup report: opening isolation' {} Baseline $OpeningStages
        Reject-Diagnostic 'wrong opening capacity' 'Startup report: opening isolation' {
            $study.Ahead=100
        } Single $OpeningStages
        Reject-Diagnostic 'opening flag stripped' 'Startup report: unexpected opening trace' {
            $study.Subject.Remove('OpeningStages')
        } Single $OpeningStages
        Reject-Diagnostic 'notification allocation' 'Mismatch at first notification' {
            $ids[147][5]=296
        } Single $OpeningStages
        Reject-Diagnostic 'signal from wrong owner' 'Startup report: unexpected opening trace' {
            $ids[147][2]=$p.uiPid
        } Single $OpeningStages
        Reject-Diagnostic 'missing cursor' 'Missing signal observations' {
            $p.marks=@($p.marks | Where-Object { $_[3] -ne 147 })
        } Single $OpeningStages
        Reject-Diagnostic 'missing refill' 'Missing or duplicated opening stage 145' {
            $p.marks=@($p.marks | Where-Object { $_[3] -ne 145 })
        } Single $OpeningStages
    }
    if ($PreparationStages) {
        $null=& "$PSScriptRoot/Read-PlaybackPreparationStages.ps1" -Reports $PreparationStages -AsData
        Reject-Diagnostic 'wrong timing owner' 'Startup report: unexpected preparation step' { $ids[108][2]=$p.workerPid } Single $PreparationStages
        Reject-Diagnostic 'missing directory flush' 'Startup report: missing or out-of-order preparation step 112' {
            $p.marks=@($p.marks | Where-Object { $_[3] -ne 112 })
        } Single $PreparationStages
        Reject-Diagnostic 'acquire before register' 'Startup report: missing or out-of-order preparation step 116' {
            $ids[116][1]=$ids[115][1]-1
        } Single $PreparationStages
        Reject-Diagnostic 'wrong read count' 'Startup report: wrong direct read count' { $ids[121][4]++ } Single $PreparationStages
        Reject-Diagnostic 'unexpected stages' 'Startup report: unexpected preparation step' { $study.Subject.Remove('PreparationStages') } Single $PreparationStages
        Reject-Diagnostic 'handovers as timing pairs' 'Preparation stages are not timing pairs' {} Pair $PreparationStages
        Reject-Diagnostic 'handovers as timing baseline' 'Startup report: isolated preparation stages required' {} Baseline $PreparationStages
    }
    if ($SpanStages) {
        $null=& "$PSScriptRoot/Read-PlaybackPreparationStages.ps1" -Reports $SpanStages -AsData
        Reject-Diagnostic 'no span identity' 'Startup report: unexpected span step' { $study.Subject.Remove('SpanStages') } Single $SpanStages
        Reject-Diagnostic 'span from worker' 'Startup report: unexpected span step' { $ids[123][2]=$p.workerPid } Single $SpanStages
        Reject-Diagnostic 'truncated key calculation' 'Startup report: missing or out-of-order preparation step 124' {
            $p.marks=@($p.marks | Where-Object { $_[3] -ne 124 })
        } Single $SpanStages
        Reject-Diagnostic 'span flush before copy' 'Startup report: missing or out-of-order preparation step 130' {
            $ids[130][1]=$ids[128][1]-1
        } Single $SpanStages
        Reject-Diagnostic 'false span hit' 'Startup report: wrong span hit' { $ids[130][4]=1-[int]$p.Span } Single $SpanStages
    }
    if ($SpanWork) {
        $null=& "$PSScriptRoot/Read-PlaybackPreparationStages.ps1" -Reports $SpanWork -AsData
        Reject-Diagnostic 'key trace identity' 'Startup report: missing key diagnostic' { $study.Subject.SpanWork='invalid' } Single $SpanWork
        Reject-Diagnostic 'backwards key compilation' 'Startup report: key work decreased' { $ids[124][4]=$ids[123][4]-1 } Single $SpanWork
        Reject-Diagnostic 'backwards method count' 'Startup report: key work decreased' { $ids[124][5]=$ids[123][5]-1 } Single $SpanWork
        Reject-Diagnostic 'backwards pause' 'Startup report: key work decreased' { $ids[124][6]=$ids[123][6]-1 } Single $SpanWork
    }
    if ($UiStages) {
        $null=& "$PSScriptRoot/Read-PlaybackPreparationStages.ps1" -Reports $UiStages -AsData
        Reject-Diagnostic 'missing UI provenance' 'Startup report: unexpected UI step' { $study.Subject.Remove('UiStages') } Single $UiStages
        Reject-Diagnostic 'wrong thread' 'Startup report: invalid UI handoff' { $ids[102][5]++ } Single $UiStages
        Reject-Diagnostic 'earlier GC total' 'Startup report: invalid UI handoff' { $ids[102][4]=$ids[14][4]-1 } Single $UiStages
        Reject-Diagnostic 'missing queue witness' 'Startup report: invalid UI handoff' {
            $p.marks=@($p.marks | Where-Object { $_[3] -ne 132 })
        } Single $UiStages
        Reject-Diagnostic 'bad operation count' 'Startup report: invalid UI count' { $ids[133][4]++ } Single $UiStages
    }
    if ($Rotated) {
        $null=& "$PSScriptRoot/Read-PlaybackPreparationStages.ps1" -Reports $Rotated -AsData
        Reject-Diagnostic 'rotating another tick' 'Startup report: wrong combined start tick' { $p.from++ } Single $Rotated
        Reject-Diagnostic 'unrecognized rotation' 'Startup report: unexpected start rotation' {
            $study.StartRotation='another'
        } Single $Rotated
    }
    if ($GestureWatch) {
        $null=& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $GestureWatch -AsData
        Reject-Diagnostic 'short trace as pair' 'Gesture watches are not timing samples' {} Pair $GestureWatch
        Reject-Diagnostic 'short trace as reference' 'Startup report: gesture witness only' {} Baseline $GestureWatch
        Reject-Diagnostic 'unmarked gesture watch' 'Startup report: unexpected short gesture witness' {
            $study.Remove('GestureWatch')
        } Single $GestureWatch
        Reject-Diagnostic 'wrong gesture step' 'Startup report: short gesture steps' {
            ($study.Runs[0].Rows.data | Where-Object test -ceq 'shortInput' | Where-Object step -ceq 'delivered').step='timeout'
        } Single $GestureWatch
        Reject-Diagnostic 'missing short key owner' 'Startup report: short gesture delivery' {
            ($study.Runs[0].Rows.data | Where-Object test -ceq 'shortInput' | Where-Object step -ceq 'down').owned=$false
        } Single $GestureWatch
        Reject-Diagnostic 'invented loss' 'Startup report: short gesture lifetime' {
            ($study.Runs[0].Rows.data | Where-Object test -ceq 'shortInput' | Where-Object step -ceq 'down').losses=1
        } Single $GestureWatch
        $expected='Startup report: invalid release stage order or identity'
        Reject-Diagnostic 'freeze after apply' $expected { $ids[70][1]=$ids[47][1]+1 } Single $GestureWatch
        Reject-Diagnostic 'ack before apply' $expected { $ids[71][1]=$ids[47][1]-1 } Single $GestureWatch
        Reject-Diagnostic 'ack on wrong process' $expected { $ids[71][2]=$ids[47][2] } Single $GestureWatch
        Reject-Diagnostic 'different consumed frame' $expected { $ids[70][4]++ } Single $GestureWatch
        Reject-Diagnostic 'missing frozen stage' $expected {
            $p.marks=@($p.marks | Where-Object { $_[3] -ne 70 })
        } Single $GestureWatch
    }
    if ($ForcedHandoff) {
        $null=& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $ForcedHandoff -AsData
        $expected='Startup report: missing interrupted replacement handoff'
        Reject-Diagnostic 'not locked' $expected { $ids[92][5]=1 }
        Reject-Diagnostic 'not stopping' $expected { $ids[92][4]=3 }
        Reject-Diagnostic 'missing stop' $expected { $p.marks=@($p.marks | Where-Object { $_[3] -ne 91 }) }
        Reject-Diagnostic 'stopped too late' $expected { $ids[92][1]=$ids[71][1]+1 }
        Reject-Diagnostic 'natural instead of interrupted' $expected { $ids[53][6]=5 }
        Reject-Diagnostic 'unflagged injection' 'Startup report: unexpected gate stop' { $study.Subject.Remove('HeldHandoff') }
        Reject-Diagnostic 'duplicate stop' 'Startup report: unexpected gate stop' { $ids[71][3]=92 }
        Reject-Diagnostic 'missing acknowledgement' 'Startup report: dedicated handoff count 71' { $ids[71][3]=0 }
        Reject-Diagnostic 'duplicate replacement' 'Startup report: dedicated handoff count 47' { $ids[40][3]=47 }
        Reject-Diagnostic 'wrong owner' 'Startup report: invalid held replacement or cleanup' { $ids[47][2]=$ids[70][2] }
        Reject-Diagnostic 'cleanup before ACK' 'Startup report: invalid held replacement or cleanup' { $ids[52][1]=$ids[71][1]-1 }
        Reject-Diagnostic 'lost queued frames' 'Startup report: invalid held replacement or cleanup' { $p.gate.QueuedLatencyFrameCount-- }
        Reject-Diagnostic 'next key incomplete' 'Startup report: held handoff successor did not complete' {
            foreach ($m in $rows[2].marks) { if ($m[3] -eq 53) { $m[4]-- } }
        }
        Reject-Diagnostic 'forced comparison' 'Startup report: held handoff is a dedicated correctness run' {} Baseline
        Reject-Diagnostic 'forced timing' 'Forced handoffs are not timing samples' {} Pair
    }
    if ($HeldStages) {
        $null=& "$PSScriptRoot/Read-PlaybackHeldStages.ps1" -Reports $HeldStages -AsData
        $expected='Startup report: wrong replacement file or frontier'
        Reject-Diagnostic 'different generation' $expected { $ids[100][4]++ } Single $HeldStages
        Reject-Diagnostic 'different replacement frame' $expected { $ids[101][4]++ } Single $HeldStages
        Reject-Diagnostic 'zero byte file' $expected { $ids[95][4]=0 } Single $HeldStages
        Reject-Diagnostic 'lost Flush' 'Startup report: missing or out-of-order replacement stage 98' {
            $p.marks=@($p.marks | Where-Object { $_[3] -ne 98 })
        } Single $HeldStages
        Reject-Diagnostic 'read before publish' 'Startup report: missing or out-of-order replacement stage 100' {
            $ids[100][1]=$ids[99][1]-1
        } Single $HeldStages
        Reject-Diagnostic 'unexpected worker stage' 'Startup report: unexpected gate stage' { $ids[100][2]=$ids[99][2] } Single $HeldStages
        Reject-Diagnostic 'late release block' 'Startup report: release callback missed boundary' {
            $ids[48][4]=$ids[47][4]+1
        } Single $HeldStages
        Reject-Diagnostic 'block beyond final content' 'Startup report: release callback missed boundary' {
            $ids[48][5]=$ids[53][4]-$ids[48][4]+1
        } Single $HeldStages
        Reject-Diagnostic 'release on wrong owner' 'Startup report: invalid release callback' {
            $ids[48][2]=$ids[70][2]
        } Single $HeldStages
        Reject-Diagnostic 'published by wrong owner' 'Startup report: invalid release publication' {
            $ids[47][2]=$ids[70][2]
        } Single $HeldStages
        Reject-Diagnostic 'unexpected queue length' 'Startup report: invalid release queue' {
            $p.gate.QueuedLatencyFrameCount++
        } Single $HeldStages
        Reject-Diagnostic 'stage as baseline' 'Startup report: held stages require isolated diagnostics' {} Baseline $HeldStages
        Reject-Diagnostic 'stage as timing pair' 'Stage diagnostics are not timing pairs' {} Pair $HeldStages
    }
    if ($GateUnderrunArchive) {
        $null=& "$PSScriptRoot/Export-PlaybackStartupRejections.ps1" -Check $GateUnderrunArchive
        $short=(New-Item -ItemType Directory -Path "$temp/short").FullName
        try {
            Copy-Item -LiteralPath "$GateUnderrunArchive/index.json" -Destination $short
            $expected='Inconsistent held shortfall or replacement'
            Reject-HeldUnderrun 'read full ring' $expected { $ids[51][5]=$ids[51][6] }
            Reject-HeldUnderrun 'shortfall outside freeze' $expected { $ids[51][1]=$ids[47][1]+1 }
            Reject-HeldUnderrun 'different length' $expected { $p.gate.FinalGateLengthTicks++ }
            Reject-HeldUnderrun 'no ACK' 'Missing held underrun gate' { $p.marks=@($p.marks | Where-Object { $_[3] -ne 71 }) }
            Reject-HeldUnderrun 'false clean key' 'Inconsistent held underrun totals' { $ids[52][6]=0 }
            Reject-HeldUnderrun 'hidden allocation' 'Inconsistent held underrun totals' { $ids[52][4]++ }
            Reject-HeldUnderrun 'wrong callback serial' 'Inconsistent held mark owner' { $ids[51][7]-- }
        } finally {
            [IO.File]::Delete("$short/rejected-gate-shortfall.json.gz")
            [IO.File]::Delete("$short/index.json")
            [IO.Directory]::Delete($short)
        }
    }
    if ($HandoffArchive) {
        $null=& "$PSScriptRoot/Export-PlaybackStartupRejections.ps1" -Check $HandoffArchive
        $handoff=(New-Item -ItemType Directory -Path "$temp/handoff").FullName
        try {
            Copy-Item -LiteralPath "$HandoffArchive/index.json" -Destination $handoff
            $expected='Inconsistent P2 replacement, input or drain'
            Reject-WrongHandoff 'unmatched held key' $expected { $ids[66][4]++ }
            Reject-WrongHandoff 'wrong frozen length' $expected { $ids[70][6]++ }
            Reject-WrongHandoff 'wrong handoff frontier' $expected { $ids[47][4]++ }
            Reject-WrongHandoff 'natural instead of stopped' $expected { $ids[53][4]=$ids[53][5] }
            Reject-WrongHandoff 'wrong Worker serial' 'Unexpected P2 handoff mark' { $ids[47][7]-- }
            Reject-WrongHandoff 'reported gate' 'Missing P2 gate rejection' { $p.gate=@{FinalGateLengthTicks=1000} }
        } finally {
            [IO.File]::Delete("$handoff/rejected-handoff-p2.json.gz")
            [IO.File]::Delete("$handoff/index.json")
            [IO.Directory]::Delete($handoff)
        }
    }
    if ($ShortArchive) {
        $null=& "$PSScriptRoot/Export-PlaybackStartupRejections.ps1" -Check $ShortArchive
        $handoff=(New-Item -ItemType Directory -Path "$temp/short-wait").FullName
        try {
            Copy-Item -LiteralPath "$ShortArchive/index.json" -Destination $handoff
            $expected='Missing P2 short wait rejection'
            $failed='rejected-handoff-short'
            Reject-WrongHandoff 'wrong short gesture serial' $expected { $study.Rows[-1].session=$study.Rows[-2].session } $ShortArchive $failed
            Reject-WrongHandoff 'no short gesture wait' $expected { $study.Rows[-1].timestamp=$study.Rows[-2].timestamp } $ShortArchive $failed
            $expected='Wrong stop before short wait rejection'
            Reject-WrongHandoff 'wrong preceding stop' $expected { $ids[53][4]=$ids[53][5] } $ShortArchive $failed
            Reject-WrongHandoff 'preceding callback underrun' $expected { $ids[52][4]++ } $ShortArchive $failed
        } finally {
            [IO.File]::Delete("$handoff/rejected-handoff-short.json.gz")
            [IO.File]::Delete("$handoff/index.json")
            [IO.Directory]::Delete($handoff)
        }
    }
    if ($UnderrunArchive) {
        $null=& "$PSScriptRoot/Export-PlaybackStartupRejections.ps1" -Check $UnderrunArchive
        $odd=(New-Item -ItemType Directory -Path "$temp/underrun").FullName
        try {
            Copy-Item -LiteralPath "$UnderrunArchive/index.json" -Destination $odd
            Reject-FalseUnderrun 'hidden underrun' 'Inconsistent clock underrun totals' { $tally[6]=0 }
            $expected='Missing cold callback shortfall with committed events'
            Reject-FalseUnderrun 'no missing frames' $expected { $callback[5]=$callback[6] }
            Reject-FalseUnderrun 'different worker' $expected { $callback[2]++ }
            Reject-FalseUnderrun 'not cold' $expected { $item.Hits=1 }
            Reject-FalseUnderrun 'missing earlier event visibility' $expected {
                foreach ($m in $item.marks) { if ($m[3] -eq 27) { $m[4]=0 } }
            }
        } finally {
            [IO.File]::Delete("$odd/rejected-clock-before-10.json.gz")
            [IO.File]::Delete("$odd/index.json")
            [IO.Directory]::Delete($odd)
        }
    }
    $rows=@(& $reader -Archive $Archive -Group xquick -AsData)
    if (@($rows | Where-Object { $_.Metric -eq 'Submit' -and $_.N -eq 3 }).Count -ne 2) {
        throw 'Expected distinct cold and hot triplets'
    }
    # Direct plans have the four common preparation intervals, not a
    # rolling request. Inspect all six independent commands in both arms.
    $ordinary=@(& "$PSScriptRoot/Read-PlaybackStartupPairs.ps1" -Before "$Archive/xcombined0.json.gz" `
        -After "$Archive/xcombined3.json.gz" -Measure CompileCallMs,BuildMapMs,GetPlanMs,PrepareToSubmitMs,RequestToStartMs -AsData)
    if ($ordinary.Count -ne 30 -or @($ordinary | Where-Object {
        if ($_.Metric -ceq 'RequestToStartMs') { $_.N -ne 0 -or $_.Unavailable.Count -ne 3 }
        else { $_.N -ne 3 -or $_.Unavailable.Count }
    }).Count) { throw 'Wrong direct-plan preparation coverage' }
    $direct=Read-PlaybackReport "$Archive/xcombined3.json.gz"
    $cmd=$direct.Runs[0].Rows.data | Where-Object test -eq 'startup' | Select-Object -First 1
    foreach ($m in $cmd.marks) { if ($m[3] -eq 23) { $m[3]=24 } }
    Write-TestFile $files[1] $direct
    $refused=$false
    try {
        $null=& "$PSScriptRoot/Read-PlaybackStartupPairs.ps1" -Before "$Archive/xcombined0.json.gz" `
            -After $files[1] -Measure RequestToStartMs -AsData
    } catch {
        if ($_.Exception.Message -cne 'Startup report: missing rolling producer') { throw }
        $refused=$true
    }
    if (!$refused) { throw 'Accepted a rolling watermark without a producer' }
    'direct plan with unexpected request'
    # Both families use ui #6..11, but they compare different products.
    # Mixing them in the default archive replay must not compare gj B to zj A.
    $overlap=@(& $reader -Archive $Archive -Group gjuia,gjuib,zjuia,zjuib -Measure Submit -AsData)
    if (@($overlap.Group | Sort-Object -Unique).Count -ne 4) { throw 'Missing UI mirror family' }
    $copies=[Collections.Generic.List[string]]::new()
    try {
        foreach ($part in 'gjuia','gjuib') {
            foreach ($i in 6..11) {
                foreach ($arm in 0,3) {
                    $name="$part$arm$i.json.gz"
                    $copies.Add("$temp/$name")
                    $doc=Read-PlaybackReport "$Archive/$name"
                    if ($name -ceq 'gjuia06.json.gz') {
                        # A still has the correct internal order (3 then 0),
                        # but ends after B has started in the SAME family.
                        $doc.Finished=(Read-PlaybackReport "$Archive/gjuib06.json.gz").Finished
                    }
                    Write-TestFile "$temp/$name" $doc
                }
            }
        }
        $refused=$false
        try { $null=& $reader -Archive $temp -Group gjuib,gjuia -Measure Submit -AsData }
        catch {
            if ($_.Exception.Message -cne 'Reversed or concurrent mirror pairs: ui #6') { throw }
            $refused=$true
        }
        if (!$refused) { throw 'Accepted two concurrent halves of a mirror' }
        'overlapping UI mirror pairs'
    } finally {
        foreach ($path in $copies) { [IO.File]::Delete($path) }
    }
    Test-PresetReleaseBoundaries
    Reject-PreviewGate P2-short 1
    Reject-PreviewGate P2 -1
    Reject-PreviewGate P4-short 1
    Reject-PreviewGate P4-key -1
    Reject 'swapped files' 'Reversed or concurrent' { [array]::Reverse($pair) }
    Reject 'overlapping timers' 'Reversed or concurrent' { $after.Finished=$before.Started }
    Reject 'wrong first index' 'Unexpected run' { $before.First++ }
    Reject 'skipped process' 'Unexpected run' { $after.Repeat-- }
    Reject 'replaced probe' 'Missing or changed probe (' { $after.ProbeSha256='A'*64 }
    Reject 'replaced reference' 'Missing or changed probe reference' { $before.Remove('ProbeReferenceSha256') }
    Reject 'wrong buffer position' 'Unexpected run' { $after.Request=200 }
    Reject 'minimal path' 'Unexpected run' { $before.Minimal=$true }
    Reject 'unexpected bank' 'Wrong bank' { $before.Runs[0].Rows[0].data.bank=@{Length=123} }
    Reject 'same Worker' 'Same audio-worker' {
        $worker='audio-worker/Midora.Audio.Bass.Worker.exe'
        $after.Subject.Files[$worker]=$before.Subject.Files[$worker]
    }
    Reject 'reused process' 'Duplicate process' { $before.Runs[2]=$after.Runs[0] }
    Reject 'no early read count' 'Startup report: invalid preWorker read' {
        $item=$after.Runs[0].Rows.data | Where-Object test -eq 'startup' | Select-Object -First 1
        $item.preWorker.Remove('read')
    }
    Reject-Coverage 'preparation on the wrong process' 'Invalid playback preparation marker: 13' {
        foreach ($m in $item.marks) { if ($m[3] -eq 13) { $m[2]=$item.workerPid } }
    } GetPlanMs
    Reject-Coverage 'preparation out of order' 'Invalid playback preparation marker: 13' {
        foreach ($m in $item.marks) { if ($m[3] -eq 13) { $m[1]=$item.marks[0][1] } }
    } PrepareToSubmitMs
    Reject-Coverage 'preparation stage missing' 'Invalid playback preparation marker: 13' {
        $item.marks=@($item.marks | Where-Object { $_[3] -ne 12 })
    } BuildMapMs
    Reject-Coverage 'preparation stage duplicated' 'Invalid playback preparation marker: 12' {
        foreach ($m in $item.marks) { if ($m[3] -eq 13) { $m[3]=12 } }
    } CompileCallMs
    Reject-Coverage 'producer without request' 'Startup report: missing rolling producer' {
        $item.marks=@($item.marks | Where-Object { $_[3] -ne 24 })
    } RequestToStartMs
    Reject-Coverage 'skipped rolling window' 'Incomplete measured cross publication' { $commits[12][4]++ }
    Reject-Coverage 'wrong final record total' 'Invalid terminal publication' { $commits[-1][5]-- }
    Reject-Coverage 'terminal time rewound' 'Reversed cross publication' { $commits[-1][1]=$commits[0][1] }
    Reject-Coverage 'only a partial hot prefix' 'Wrong terminal cross coverage' { $rows[1].producer.ProducedThroughFrame-- }
    Reject-Coverage 'hidden cold event omission' 'Wrong terminal cross coverage' { $item.producer.EmittedRecordCount-- }
    Reject-Coverage 'queried an unsuppressed hot window' 'Wrong terminal cross coverage' {
        $rows[1].producer.FullySuppressedWindowCount--
    }
} finally {
    foreach ($path in $files) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path } }
    [IO.Directory]::Delete($temp)
}
