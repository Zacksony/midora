#Requires -Version 7.2
<#
.SYNOPSIS
Validate the PostEdit comparator using an existing real report. No rebuild or MIDI required.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Report)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$runner = Join-Path $PSScriptRoot 'Compare-PostEditPerformance.ps1'
$reportText = Get-Content -LiteralPath $Report -Raw
$reference = & $runner -Candidate $Report -AsBaseline
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$folder = Join-Path $root ('.tmp/BulkEditPerformance/postedit-selftest-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $folder
$baseline = Join-Path $folder 'baseline.json'
$candidate = Join-Path $folder 'candidate.json'
function Verify-Rejection([string] $case, [scriptblock] $change, [string] $match) {
    $data = $reportText | ConvertFrom-Json
    & $change $data
    $data | ConvertTo-Json -Depth 16 -Compress | Set-Content -LiteralPath $candidate -Encoding utf8
    try {
        & $runner -Candidate $candidate -Baseline $baseline -FailOnRegression *> $null
    }
    catch {
        if ($_.Exception.Message -notmatch $match) { throw }
        Write-Host "Rejected as expected: $case"
        return
    }
    throw "Unexpected acceptance: $case"
}
try {
    $reference | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $baseline -Encoding utf8
    & $runner -Candidate $Report -Baseline $baseline | Out-Null
    Verify-Rejection incomplete { param($s) $s.Complete = $false } 'incomplete'
    Verify-Rejection budget { param($s) $s.Runs[0].Guard.limitBytes = 8GB } 'Invalid run'
    Verify-Rejection missingPeak { param($s) ($s.Runs[1].Rows | Where-Object stage -eq storage).data.PeakWorkingBytes = $null } 'Resource'
    Verify-Rejection timeOrder { param($s) $s.Runs[0].Rows[-1].ms = -1 } 'Invalid time sequence'
    Verify-Rejection mixedBuild { param($s) $s.Runs[2].Rows[0].data.presentation = [guid]::NewGuid().ToString() } 'Mixed build'
    Verify-Rejection wrongOrder { param($s)
        $rows = @($s.Runs[2].Rows | Where-Object stage -eq compiled)
        $rows[0].data.label = 'redo'
        $rows[2].data.label = 'edited'
    } 'Invalid compilation'
    Verify-Rejection retained { param($s) ($s.Runs[1].Rows | Where-Object stage -eq closed).data.retained = @('Window') } 'Resource'
    Verify-Rejection overlay { param($s) ($s.Runs[1].Rows | Where-Object stage -eq storage).data.ResidentBytes++ } 'Resource'
    Verify-Rejection revision { param($s) ($s.Runs[2].Rows | Where-Object stage -eq compiled)[1].data.revision = 1 } 'Invalid compilation'
    Verify-Rejection missing { param($s) $s.Runs[0].Rows = @($s.Runs[0].Rows | Where-Object stage -ne window) } 'Wrong stage count'
    Verify-Rejection hash { param($s)
        foreach ($r in $s.Runs | Where-Object Mode -eq human) { ($r.Rows | Where-Object stage -eq window)[0].data.noteHash = '0' * 64 }
    } 'Output changed'
    Verify-Rejection overlap { param($s) ($s.Runs[6].Rows | Where-Object stage -eq concurrency).data.overlapMs = 0 } 'Missing compiler/view overlap'
    Verify-Rejection slowdown { param($s)
        foreach ($r in $s.Runs | Where-Object Mode -eq human) { ($r.Rows | Where-Object stage -eq committed).data.doneMs *= 10 }
    } 'performance signal'
}
finally {
    foreach ($owned in $candidate,$baseline,$folder) {
        if (Test-Path -LiteralPath $owned) { Remove-Item -LiteralPath $owned -Force }
    }
}
