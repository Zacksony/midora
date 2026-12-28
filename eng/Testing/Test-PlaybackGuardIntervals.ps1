#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Archive)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
$data=Read-PlaybackReport "$Archive-GuardSeries.json.gz"
$run=(Read-PlaybackReport "$Archive/zm00.json.gz").Runs[0]
$times=[long[]]$data.Runs.zm00.'0'.SampleUtcTicks

function Reject([string]$expected,[scriptblock]$action) {
    try { $null=& $action }
    catch {
        if (!$_.Exception.Message.Contains($expected)) { throw }
        return $expected
    }
    throw "Accepted invalid guard input: $expected"
}
function Read-TestIntervals([long[]]$ticks) {
    & "$PSScriptRoot/Read-PlaybackGuardIntervals.ps1" -Rows $run.Rows -UtcTicks $ticks -Samples $run.Guard.samples
}

$good=@(Read-TestIntervals $times)
if ($good.Count -ne 32 -or @($good | Where-Object { $_.MaxMs -lt $_.MedianMs -or $_.Count -lt 1 }).Count) {
    throw 'Invalid guard control'
}
Reject 'Guard sample count' { Read-TestIntervals $times[1..($times.Length-1)] }
$mutated=$times.Clone()
$mutated[1]=$mutated[0]
Reject 'Non-monotone UTC' { Read-TestIntervals $mutated }
Reject 'Wrong interval source' { Read-TestIntervals ($times | ForEach-Object { $_+1000000000L }) }
$run.Rows[0].timestamp+=1000000L
Reject 'UTC moved relative' { Read-TestIntervals $times }
Reject 'partial sequence or build' {
    & "$PSScriptRoot/Export-PlaybackInterruptedMatrix.ps1" -Check "$Archive-Matrix-Interrupted.json.gz" -Witness "$Archive/zm00.json.gz"
}
