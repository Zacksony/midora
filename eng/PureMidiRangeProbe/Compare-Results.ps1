#Requires -Version 7.2
<#
.SYNOPSIS
Compare a completed serial PureMidiRangeProbe run. Only for the validated
9KX2 range boundary/metadata oracle, not historical intentionally bad inputs.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ResultsDirectory,
    [ValidateRange(1,10)][int] $Repetitions = 3,
    [switch] $FailOnRegression
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $ResultsDirectory).Path

function Median([double[]] $values) {
    [Array]::Sort($values)
    $mid = $values.Count -shr 1
    if ($values.Count % 2) { return $values[$mid] }
    return ($values[$mid - 1] + $values[$mid]) / 2
}

$phases = @(
    'import','full-cold','full-warm','opening-window','dense-window-cold','dense-window-warm',
    'seek-natural-end-cold','seek-natural-end-warm','seek-opening-window',
    'early-end-cold','early-end-query-cold','early-end-warm','early-end-query-warm',
    'raw-area-end-cold','raw-area-query-cold','raw-area-end-warm','raw-area-query-warm',
    'edited-incremental','edited-full','edited-query','clear-cache'
)
$paired = $phases | Where-Object { $_ -notin 'import','edited-incremental','clear-cache' }
$expected = @{}
$ids = @{}
$runs = @{}
foreach ($side in 'before','after') {
    $folders = @(Get-ChildItem -LiteralPath $root -Directory | Where-Object { $_.Name -match "^$side-[0-9]+$" })
    if ($folders.Count -ne $Repetitions) { throw "Wrong number of $side results" }
    $runs[$side] = @(foreach ($index in 1..$Repetitions) {
        $label = "$side-$index"
        $guard = Get-Content -Raw -LiteralPath (Join-Path $root "$label-guard/guard-result.json") | ConvertFrom-Json
        if ($guard.exitCode -ne 0 -or $guard.limitBytes -ne 8GB -or $guard.reserveBytes -ne 2GB -or
            $guard.stopReason -or $guard.samples -le 0 -or
            $guard.peakTreePrivateBytes -le 0 -or $guard.peakTreeWorkingSetBytes -le 0 -or
            $guard.peakTreePrivateBytes -ge $guard.limitBytes -or $guard.peakTreeWorkingSetBytes -ge $guard.limitBytes) {
            throw "Failed guard in $label"
        }
        $log = @(Get-Content -LiteralPath (Join-Path $root "$label/phases.jsonl"))
        $header = $log[0] | ConvertFrom-Json
        if (!$header.compiler -or !$header.domain -or !$header.runtime) { throw "No build identity in $label" }
        if ($ids.ContainsKey($side) -and $ids[$side] -cne $log[0]) { throw "Mixed builds in $side" }
        $ids[$side] = $log[0]
        if ($side -eq 'before' -and $index -eq 1) { $runtime = $header.runtime }
        elseif ($header.runtime -cne $runtime) { throw "Mismatched runtime in $label" }
        $timings = @{}
        $results = @{}
        foreach ($line in $log[1..($log.Count - 1)]) {
            $row = $line | ConvertFrom-Json
            $phase = $row.phase
            if ($phase.EndsWith('-result')) {
                $name = $phase.Substring(0, $phase.Length - 7)
                if ($name -cnotin $paired -or $results.ContainsKey($name)) { throw "Invalid $label result $phase" }
                if ($name -like '*window*' -or $name -like '*query*') {
                    if ($null -eq $row.hash -or $row.count -le 0 -or $row.ons -lt 0 -or $row.offEnd -lt 0) {
                        throw "Missing event digest in $label at $name"
                    }
                }
                elseif ($row.StartTick -lt 0 -or $row.EndTick -le $row.StartTick -or
                    $row.TotalEventCount -le 0 -or $row.TotalNoteOnEventCount -le 0) {
                    throw "Missing canonical metadata in $label at $name"
                }
                # Compare raw, deterministic System.Text.Json output. Do not
                # round 64-bit event hashes by converting them through double.
                if ($expected.ContainsKey($name) -and $expected[$name] -cne $line) {
                    throw "Different event result in $label at $name"
                }
                $expected[$name] = $line
                $results[$name] = $row
                continue
            }
            if ($timings.Count -ge $phases.Count -or $phases[$timings.Count] -cne $phase -or
                $null -eq $row.ms -or ![double]::IsFinite($row.ms) -or $row.ms -lt 0 -or
                $null -eq $row.allocated -or $row.allocated -lt 0) {
                throw "Invalid phase or order in $label at $phase"
            }
            $timings[$phase] = $row
        }
        if ($results.Count -ne $paired.Count -or $timings.Count -ne $phases.Count) {
            throw "Incomplete $label"
        }
        foreach ($prefix in 'early-end','raw-area-end') {
            foreach ($heat in 'cold','warm') {
                $meta = $results["$prefix-$heat"]
                $read = $results["$($prefix -replace '^raw-area-end$', 'raw-area')-query-$heat"]
                if ($meta.TotalEventCount -ne $read.count -or $meta.TotalNoteOnEventCount -ne $read.ons) {
                    throw "Range count mismatch at $label $prefix $heat"
                }
            }
        }
        $edited = $results['edited-query']
        $full = $results['edited-full']
        if ($edited.count -ne $full.TotalEventCount -or $edited.ons -ne $full.TotalNoteOnEventCount) {
            throw "Edited incremental / full count mismatch at $label"
        }
        $timings
    })
}
$summary = foreach ($phase in $phases) {
    $metrics = @{}
    foreach ($side in 'before','after') {
        $metrics[$side] = Median @($runs[$side] | ForEach-Object { $_[$phase].ms })
        $metrics["$side-MiB"] = Median @($runs[$side] | ForEach-Object { $_[$phase].allocated / 1MB })
    }
    $review = $metrics.after -gt ($metrics.before * 1.3) -and $metrics.after -gt ($metrics.before + 100)
    $more = $metrics['after-MiB'] -gt ($metrics['before-MiB'] * 1.3) -and
        $metrics['after-MiB'] -gt ($metrics['before-MiB'] + 96)
    [pscustomobject]@{
        Phase = $phase
        BeforeMs = [math]::Round($metrics.before, 2)
        AfterMs = [math]::Round($metrics.after, 2)
        BeforeAllocatedMiB = [math]::Round($metrics['before-MiB'], 2)
        AfterAllocatedMiB = [math]::Round($metrics['after-MiB'], 2)
        Review = $review -or $more
    }
}
$issues = @($summary | Where-Object Review)
$summary | Format-Table -AutoSize
Write-Host "$($paired.Count) range outputs match; $Repetitions pairs; $($issues.Count) phase(s) to review."
if ($FailOnRegression -and $issues.Count) { throw 'Range comparison requires review.' }
