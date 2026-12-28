#requires -Version 7.2
# Data only. Read already validated ABBA / BAAB blocks from one local archive.
# Both comparisons share a block; they are NOT independent observations.
[CmdletBinding()]
param(
    [string]$Archive = "$PSScriptRoot/Baselines/Playback-VIe",
    [ValidateSet('jclock','jbarrier','jcancel','jsilent','gjhandoff','gjui',
        'gjauditions','gjrenew','gjpreview','zjui','d0jseek','d0jquota','d0jcombined')]
    [string[]]$Block=@('jclock'),
    [string[]]$Measure=@('Submit','InputMs','ToReadyMs','PlanToStageMs','CacheStageMs',
        'WorkerCpuMs','TotalCpuMs','Stop','PollMaxMs'),
    [switch]$AsData
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'

function Median([double[]]$items) {
    $s=[double[]]$items.Clone()
    [array]::Sort($s)
    $mid=$s.Length -shr 1
    ($s[$mid]+$s[($s.Length-1) -shr 1])/2.0
}
$cases=@($Block | ForEach-Object { $_.ToLowerInvariant() })
if (!$cases.Count -or @($cases | Sort-Object -Unique).Count -ne $cases.Count) {
    throw 'Request each mirror block once'
}
$names=foreach ($k in $cases) { "${k}a"; "${k}b" }
$rows=@(& "$PSScriptRoot/Read-PlaybackHotStartup.ps1" -Archive $Archive -Group $names -Measure $Measure -AsData)
$pairs=@{}
foreach ($item in $rows) {
    $key="$($item.Group):$($item.Test):$($item.Metric)"
    if ($pairs.ContainsKey($key)) { throw "Ambiguous mirror input: $key" }
    $pairs[$key]=$item
}
$result=foreach ($a in $rows) {
    if (!$a.Group.EndsWith('a')) { continue }
    $tag=$a.Group.Substring(0,$a.Group.Length-1)
    $b=$pairs["${tag}b:$($a.Test):$($a.Metric)"]
    if (!$b) { throw "Missing mirror for $tag/$($a.Test)/$($a.Metric)" }
    # The reader rejects missing or repeated trials; absence of a *metric*
    # can be legitimate (e.g. a key superseded before first submission).
    $allA=@($a.Rounds)+@($a.Unavailable)
    $allB=@($b.Rounds)+@($b.Unavailable)
    if ((($allA | Sort-Object) -join ',') -cne (($allB | Sort-Object) -join ',')) {
        throw "Mismatched mirror rounds: $tag"
    }
    $trials=foreach ($i in ($allA | Sort-Object)) {
        $x=[array]::IndexOf([array]$a.Rounds,$i)
        $y=[array]::IndexOf([array]$b.Rounds,$i)
        if ($x -lt 0 -or $y -lt 0) { continue }
        $u=$a.Before.Raw[$x]; $v=$a.After.Raw[$x]
        $w=$b.Before.Raw[$y]; $z=$b.After.Raw[$y]
        [pscustomobject]@{
            Round=$i; BeforeA=$u; AfterA=$v; BeforeB=$w; AfterB=$z
            DeltaA=[Math]::Round($v-$u,3); DeltaB=[Math]::Round($z-$w,3)
            BeforeAbs=[Math]::Round([Math]::Abs($w-$u),3)
            AfterAbs=[Math]::Round([Math]::Abs($z-$v),3)
        }
    }
    $matched=@($trials | Where-Object { $null -ne $_ })
    $missing=@($a.Unavailable)+@($b.Unavailable)
    $summary=$null
    if ($matched.Count) {
        $da=@($matched.DeltaA)+@($matched.DeltaB)
        $same=@($matched.BeforeAbs)+@($matched.AfterAbs)
        $summary=[pscustomobject]@{
            BeforeA=Median $matched.BeforeA
            AfterA=Median $matched.AfterA
            BeforeB=Median $matched.BeforeB
            AfterB=Median $matched.AfterB
            Delta=Median $da
            BeforeAbs=Median $matched.BeforeAbs
            AfterAbs=Median $matched.AfterAbs
            SameAbs=Median $same
            Positive=@($da | Where-Object { $_ -gt 0 }).Count
        }
    }
    [pscustomobject]@{
        Block=$tag; Test=$a.Test; Metric=$a.Metric; N=$matched.Count
        Missing=@($missing | Sort-Object -Unique); Summary=$summary; Rounds=$matched
    }
}
if (2 * @($result).Count -ne $rows.Count) { throw 'Unpaired mirror output' }
if ($AsData) { $result } else { ConvertTo-Json -InputObject @($result) -Depth 7 }
