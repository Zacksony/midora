#Requires -Version 7.2
# Guarded 9KX2 playback queries. No event data or external paths in the summary.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ResultsDirectory,
    [ValidateRange(1,10)][int]$Repetitions=3,
    [switch]$FailOnRegression,
    [switch]$AsData
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $ResultsDirectory).Path
$labels='opening','dense','raw','edited'
$intervals=@{opening=@(0,192);dense=@(168960,169056);raw=@(181200,181400);edited=@(168960,169056)}
$gold=@{}
$subjects=@{}
$ledger=[System.Collections.Generic.List[object]]::new()
$runtime=$null
foreach ($side in 'before','after') {
    if (@(Get-ChildItem -LiteralPath $root -Directory | Where-Object Name -match "^$side-[0-9]+$").Count -ne $Repetitions) {
        throw "Missing or surplus $side rounds"
    }
    foreach ($i in 1..$Repetitions) {
        $tag="$side-$i"
        $guard=Get-Content -Raw -LiteralPath "$root/$tag-guard/guard-result.json" | ConvertFrom-Json
        if ($guard.exitCode -or $guard.limitBytes -ne 8GB -or $guard.reserveBytes -ne 2GB -or $guard.stopReason -or
            $guard.samples -le 0 -or $guard.peakTreePrivateBytes -le 0 -or $guard.peakTreePrivateBytes -ge $guard.limitBytes -or
            $guard.peakTreeWorkingSetBytes -le 0 -or $guard.peakTreeWorkingSetBytes -ge $guard.limitBytes) { throw "Guard $tag" }
        $envInfo=@(Get-Content -LiteralPath "$root/$tag/phases.jsonl" | ConvertFrom-Json)
        if ($envInfo.Count -ne 2 -or $envInfo[1].phase -cne 'import') {throw "Wrong input $tag"}
        $build=$envInfo[0]
        if (!$runtime) {$runtime=$build.runtime}
        if (!$runtime -or $runtime -cne $build.runtime) {throw "Runtime $tag"}
        $data=@(Get-Content -LiteralPath "$root/$tag/windows.jsonl" | ConvertFrom-Json)
        if ($data.Count -ne 12) {throw "Incomplete $tag"}
        $idx=0
        foreach ($kind in $labels) {
            foreach ($step in 512,2400,12000) {
                $d=$data[$idx++]
                $id=@($build.compiler,$build.domain,$d.playback,$d.audio) -join '/'
                if (!$subjects.ContainsKey($side)) {$subjects[$side]=$id}
                if ($id -cne $subjects[$side] -or !$d.playback -or !$d.audio -or !$build.compiler -or !$build.domain) {throw "Mixed subject $tag"}
                if ($d.kind -cne $kind -or $d.step -ne $step -or $d.start -ne $intervals[$kind][0] -or
                    $d.end -ne $intervals[$kind][1] -or $d.frames -le 0 -or $d.events -le 0 -or $d.closures -lt 0 -or
                    $d.closures -gt $d.events -or $d.digest -cnotmatch '^[A-F0-9]{64}$' -or
                    $d.ms -le 0 -or !$d.allocated -or $d.allocated -lt 0) {throw "Record $tag/$kind/$step"}
                $signature=@($d.frames,$d.events,$d.closures,$d.digest) -join ':'
                if (!$gold.ContainsKey($kind)) {$gold[$kind]=$signature}
                if ($signature -cne $gold[$kind]) {throw "Source/order mismatch $tag/$kind/$step"}
                if ($side -eq 'after' -and !$d.stats) {throw "Missing reader $tag"}
                if ($d.stats -and ($d.stats.QueryWindows -ne [math]::Ceiling($d.frames/$step) -or
                    $d.stats.PeakPositions -gt 8192 -or $d.stats.DemandPages -lt 1)) {throw "Budget $tag"}
                $ledger.Add([pscustomobject]@{
                    Tag=$tag; Phase="$kind/$step"; Side=$side
                    Ms=$d.ms; MiB=$d.allocated/1MB; Stats=$d.stats
                    PeakMiB=$guard.peakTreePrivateBytes/1MB
                })
            }
        }
    }
}
if ($gold.dense -ceq $gold.edited) { throw 'Edit did not affect the dense range' }
function Median([double[]]$values) {
    [array]::Sort($values)
    $j=$values.Count -shr 1
    if ($values.Count % 2) {return $values[$j]}
    return ($values[$j-1]+$values[$j])/2
}
$summary=foreach ($group in $ledger | Group-Object Phase) {
    $a=@($group.Group | Where-Object Side -eq before)
    $b=@($group.Group | Where-Object Side -eq after)
    $aMs=Median $a.Ms
    $bMs=Median $b.Ms
    $aMiB=Median $a.MiB
    $bMiB=Median $b.MiB
    [pscustomobject]@{
        Phase=$group.Name; BeforeMs=$aMs; AfterMs=$bMs; BeforeMiB=$aMiB; AfterMiB=$bMiB
        Review=($bMs -gt $aMs*1.3 -and $bMs -gt $aMs+100) -or ($bMiB -gt $aMiB*1.3 -and $bMiB -gt $aMiB+96)
    }
}
$review=@($summary | Where-Object Review)
if ($AsData) {
    [ordered]@{Runtime=$runtime;Builds=$subjects;Checks=$gold;Repetitions=$Repetitions;Summary=$summary;Runs=$ledger} |
        ConvertTo-Json -Depth 8
} else {
    $summary | Format-Table -AutoSize
    Write-Host "$($ledger.Count) playback windows groups; $($review.Count) phase(s) to review."
}
if ($review.Count -and $FailOnRegression) {throw 'Review rolling frame queries'}
