#requires -Version 7.2
# Offline T1 check. These are UI timing targets, not audio deadlines.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Before,
    [Parameter(Mandatory)][string]$After,
    [switch]$RequireTargets
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
$pair=(& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Candidate $After -Baseline $Before) | ConvertFrom-Json -AsHashtable
if ($pair.Suite -cne 'tooltip' -or !$pair.Passed -or !$pair.Baseline.Passed) {
    throw 'Two complete, healthy Tooltip runs with the same inputs and probe are required.'
}

function Median([double[]]$values) {
    [array]::Sort($values)
    $n=$values.Length
    if (!$n) { throw 'Empty measurement' }
    $middle=$n -shr 1
    if ($n%2) { return $values[$middle] }
    return ($values[$middle-1]+$values[$middle])/2
}

$beforeRecord=Read-PlaybackReport $Before
$afterRecord=Read-PlaybackReport $After
if ($beforeRecord.Subject.Sdk -cne $afterRecord.Subject.Sdk -or
    $beforeRecord.Contains("ProbeReferenceSha256") -ne $afterRecord.Contains("ProbeReferenceSha256") -or
    ($beforeRecord.Contains("ProbeReferenceSha256") -and $beforeRecord.ProbeReferenceSha256 -cne $afterRecord.ProbeReferenceSha256)) {
    throw 'T1 comparison requires the same SDK and probe reference.'
}
$ok=$false
foreach ($arm in 'Before','After') {
    $data=if ($arm -eq 'Before') { $beforeRecord } else { $afterRecord }
    if ($data.TipMeasurement -cne 'window-tips-1' -or $data.Repeat -lt 3 -or $data.Subject.Contains('Experiment')) {
        throw 'T1 needs at least three uninstrumented production rounds with the presenter check.'
    }
    $order='none auto inside warm exact warm inside auto none exact inside auto warm none exact auto warm inside none exact auto inside warm exact none exact warm inside auto none exact inside auto warm none'
    $all=@(foreach ($run in $data.Runs) {
        $rows=@($run.Rows.data | Where-Object test -CEQ 'tip')
        if (($rows.k -join ' ') -cne $order) { throw "Changed T1 order or count: $arm/$($run.Index)" }
        $rows
    })
    $cold=@($all | Where-Object index -eq 1)
    $auto=@($all | Where-Object k -CEQ 'auto')
    $static=@($all | Where-Object k -CEQ 'none')
    $carriers=@($auto.presenter.carrier | Sort-Object -Unique)
    if ($carriers.Count -ne 1 -or @($cold | Where-Object k -CNE 'auto').Count -or $cold.Count -ne $data.Repeat) {
        throw "Inconsistent presenter or first opening: $arm"
    }
    # Do not let a missing measurement turn into a zero, or a native fallback
    # pass as a successful migration. Compare against the same run's idle group.
    foreach ($row in $all) {
        if (!$row.after.input['count']) { throw "Missing close input interval: $arm/$($row.k)" }
        if ($row.k -ceq 'auto' -and !$row.presenter.validBefore) { throw "Invalid initial root layout: $arm" }
        foreach ($metric in 'input','cursor','frame','audio') {
            if (!$row.around[$metric]['count']) { throw "Missing open interval: $arm/$($row.k)/$metric" }
        }
    }
    if ($arm -eq 'After' -and $carriers[0] -cne 'window') { throw 'The candidate did not use the window presenter.' }
    $open=Median $auto.ms
    $combined=Median @($auto | ForEach-Object { $_.ms+$_.presenter.enterMs })
    $gap=Median $auto.around.cursor.max
    $rest=Median $static.around.cursor.max
    $interval=Median $static.around.frame.p50
    $inTarget=$open -le 5 -and $combined -le 5 -and [Math]::Abs($gap-$rest) -le $interval
    if ($arm -eq 'After') { $ok=$inTarget }
    $counts=if ($arm -eq 'Before') { $pair.Baseline } else { $pair }
    [pscustomobject]@{
        Arm=$arm
        Carrier=$carriers[0]
        Count=$auto.Count
        FirstOpenMs=$cold.ms
        RepeatOpenMs=Median @($auto | Where-Object index -ne 1 | ForEach-Object ms)
        OpenMs=$open
        CombinedMs=$combined
        CloseMs=Median $auto.closeMs
        OpenBytes=Median $auto.bytes
        CombinedBytes=Median @($auto | ForEach-Object { $_.bytes+$_.presenter.enterBytes })
        WorstCursorMs=($auto.around.cursor.max | Measure-Object -Maximum).Maximum
        WorstCloseQueueMs=($auto.after.input.max | Measure-Object -Maximum).Maximum
        WorstQueueMs=($auto.around.input.max | Measure-Object -Maximum).Maximum
        CursorMs=$gap
        IdleMs=$rest
        RefreshMs=$interval
        InTarget=$inTarget
        Missing=$counts.Missing
        Investigate=if ($arm -eq 'After') { $pair.Investigate }
    }
}
if ($RequireTargets -and !$ok) { throw 'Candidate misses the T1 targets.' }
