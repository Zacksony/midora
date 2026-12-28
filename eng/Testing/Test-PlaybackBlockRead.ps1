#requires -Version 7.2
# Data-only positive control and corrupted copies. Never contacts an output device.
[CmdletBinding()]
param(
    [string]$Archive="$PSScriptRoot/Baselines/Playback-VIe"
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
$base=@(0..2 | ForEach-Object { "$Archive/em0$_.json.gz" })
$after=@(0..2 | ForEach-Object { "$Archive/em3$_.json.gz" })
$trace="$Archive/eb.json.gz"
$rollingCheck="$PSScriptRoot/Compare-PlaybackRolling.ps1"
$read="$PSScriptRoot/Compare-PlaybackBaseline.ps1"
$results=(& $rollingCheck -Baseline $base -Candidate $after -BlockReport $trace -FailOnRegression) |
    ConvertFrom-Json -AsHashtable
if (!$results.TargetMet -or $results.Metrics.Count -ne 32 -or $results.Blocks.Count -ne 4) {
    throw 'Incomplete M0/M2 positive control.'
}
$parent=[IO.Directory]::CreateDirectory("$PSScriptRoot/../../.tmp")
if ($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe .tmp root' }
$work=(New-Item -ItemType Directory -Path "$($parent.FullName)/VI-readblocks-$([guid]::NewGuid().ToString('N'))").FullName
$file="$work/invalid.json"
$results=[Collections.Generic.List[string]]::new()
function Reject([string]$reason, [scriptblock]$change, [switch]$Compare) {
    $copy=Read-PlaybackReport $trace
    $run=$copy.Runs[0]
    $v=$run.BlockTrace[2]
    $play=@($run.Rows.data | Where-Object test -ceq play)[2]
    $sample=@($run.Rows.data | Where-Object test -ceq block)[2]
    & $change
    $copy | ConvertTo-Json -Depth 32 -Compress | Set-Content -LiteralPath $file -Encoding utf8NoBOM
    try {
        if ($Compare) { $null=& $rollingCheck -Baseline $base -Candidate $after -BlockReport $file }
        else { $null=& $read -Candidate $file -SummaryOnly }
    } catch {
        if (!$_.Exception.Message.Contains($reason)) {
            throw "Expected rejection '$reason' for $change but received: $($_.Exception.Message)"
        }
        $results.Add($reason)
        return
    }
    throw "Invalid Pack trace accepted: $reason"
}
function Reject-Scope([string]$reason,[scriptblock]$check) {
    try { $null=& $check }
    catch {
        if (!$_.Exception.Message.Contains($reason)) {
            throw "Expected '$reason', received: $($_.Exception.Message)"
        }
        $results.Add($reason)
        return
    }
    throw "Invalid review accepted: $reason"
}
try {
    $smallA=@(0..2 | ForEach-Object { "$Archive/ebr0$_.json.gz" })
    $smallB=@(0..2 | ForEach-Object { "$Archive/ebr3$_.json.gz" })
    $review=& $rollingCheck -Baseline $smallA -Candidate $smallB -BlockReview |
        ConvertFrom-Json -AsHashtable
    if ($review.Diagnostic -cne 'block-stop-review-1' -or $review.Metrics.Count -ne 4 -or
        $review.Contains('TargetMet')) { throw 'Incomplete stop-review control.' }
    Reject-Scope 'cannot replace' { & $rollingCheck -Baseline $smallA -Candidate $smallB -BlockReview -FailOnRegression }
    Reject-Scope 'cannot replace' { & $rollingCheck -Baseline $smallA -Candidate $smallB -BlockReview -BlockReport $trace }
    Reject-Scope 'Baseline/0 ledger' { & $rollingCheck -Baseline $smallA -Candidate $smallB -BlockReport $trace }
    Reject-Scope 'Baseline/0 ledger' { & $rollingCheck -Baseline $base -Candidate $after -BlockReview }
    Reject-Scope 'cannot replace' { & $rollingCheck -Baseline $smallA -Candidate $smallB -FinalStopReview -FailOnRegression }
    Reject-Scope 'single review schedule' { & $rollingCheck -Baseline $smallA -Candidate $smallB -BlockReview -FinalStopReview }
    Reject-Scope 'Baseline/0 ledger' { & $rollingCheck -Baseline $smallA -Candidate $smallB -FinalStopReview }
    $partial=Read-PlaybackReport $smallA[0]
    $partial.MatrixReview='stop-review-1'
    $partial | ConvertTo-Json -Depth 32 -Compress | Set-Content -LiteralPath $file -Encoding utf8NoBOM
    Reject-Scope 'matrix review schedule' { & $read -Candidate $file -SummaryOnly }
    $partial=Read-PlaybackReport $smallA[0]
    $play=@($partial.Runs[0].Rows.data | Where-Object test -ceq play)[2]
    $play.wTotal.Remove('read')
    $partial | ConvertTo-Json -Depth 32 -Compress | Set-Content -LiteralPath $file -Encoding utf8NoBOM
    Reject-Scope 'missing process counter' { & $read -Candidate $file -SummaryOnly }
    Reject 'backend startup timing' { $play.deviceMs=$play.startMs+1 }
    Reject 'backend startup timing' { $play.deviceMs=0 }
    Reject 'missing or unexpected block trace' { $run.Remove('BlockTrace') }
    Reject 'incomplete block trace' { $run.BlockTrace=$run.BlockTrace[0..18] }
    Reject 'block/host pairing' { $v[0]++ }
    Reject 'block/host pairing' { $v[1]=0 }
    Reject 'block/host pairing' { $play.Span=$true }
    Reject 'block lifetime' { $v[13]++ }
    Reject 'block lifetime' { $v[3] = 1 }
    Reject 'block lifetime' { $v[6] += $v[2]*60 }
    Reject 'block lifetime' { $sample.requests++ }
    Reject 'bad block counters' { $v[21]=-1 }
    Reject 'cold cache read' { $run.BlockTrace[0][19]=0 }
    Reject 'cold cache read' { $run.BlockTrace[0][19]-- }
    Reject 'block coverage/bytes' { $v[8]++ }
    Reject 'block coverage/bytes' { $v[7]=$sample.blocks }
    Reject 'block coverage/bytes' { $v[10]=$v[9] }
    Reject 'block coverage/bytes' { $v[6]=$v[5] }
    Reject 'block coverage/bytes' { $v[18]=15 }
    Reject 'block coverage/bytes' { $v[17]=17 }
    Reject 'slot counts' { $v[12]=17 }
    Reject 'slot counts' { $v[11]=17 }
    Reject 'slot counts' { $v[14]=0 }
    Reject 'slot counts' { $v[16]=1 }
    Reject 'reference counts' { $run.BlockTrace[1][16]-- }
    Reject 'unexpected synthesis' { $v[19]=1 }
    Reject 'unexpected synthesis' { $v[21]++ }
    Reject 'unexpected synthesis' { $v[22]=0 }
    Reject 'unexpected synthesis' { $play.rolling.QueryWindows++ }
    Reject 'unexpected event work' { $play.rolling.MultiPageFallbacks++ }
    Reject 'unexpected synthesis' { $play.ProducerAtStop.FullySuppressedWindowCount-- }
    Reject 'unexpected synthesis' { $play.packHits++ }
    Reject 'different product inputs' { $copy.Subject.Source.Commit='a'*40 } -Compare
    Reject 'different endpoint' {
        foreach ($row in $copy.Runs.Rows.data | Where-Object test -ceq device) {
            $row.token='B'*64
        }
    } -Compare
    Reject 'different sample' {
        foreach ($round in $copy.Runs) { $round.Rows[0].data.sample='A'*64 }
    } -Compare
    if ($results.Count -lt 44) { throw 'Incomplete M0/M2 negative controls.' }
    "Verified M0/M2 and rejected $($results.Count) corrupt controls."
} finally {
    if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
    [IO.Directory]::Delete($work)
}
