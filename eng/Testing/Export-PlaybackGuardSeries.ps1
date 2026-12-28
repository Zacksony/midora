#requires -Version 7.2
# Extract timestamps only; never copy job commands, file names or process IDs.
[CmdletBinding(DefaultParameterSetName='Check')]
param(
    [Parameter(Mandatory,ParameterSetName='Export')][hashtable]$Reports,
    [Parameter(Mandatory,ParameterSetName='Export')][string]$Destination,
    [Parameter(Mandatory,ParameterSetName='Check')][string]$Archive,
    [Parameter(Mandatory,ParameterSetName='Check')][string]$Check
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
$writing=$PSCmdlet.ParameterSetName -ceq 'Export'
if ($writing) {
    $record=[ordered]@{ Schema='guard-intervals-1'; Runs=[ordered]@{} }
    $items=$Reports.Keys
} else {
    $record=Read-PlaybackReport $Check
    if ($record.Schema -cne 'guard-intervals-1') { throw 'Invalid guard archive.' }
    $items=$record.Runs.Keys
}
if (!$items.Count) { throw 'No readings.' }
$windows=foreach ($item in ($items | Sort-Object)) {
    if ($item -cnotmatch '^(?:zm[03][0-5]|zsupply[03]|after|before)$') { throw "Unexpected ordinary name: $item" }
    $file=if ($writing) { (Get-Item -LiteralPath $Reports[$item]).FullName } else { "$Archive/$item.json.gz" }
    $report=Read-PlaybackReport $file
    $failed=$item -cin 'before','after'
    if ($report.Suite -cne 'matrix' -or !$report.Complete -or $report.Passed -eq $failed -or
        $report.Runs.Count -ne $report.Repeat) { throw "Wrong matrix or status: $item" }
    if ($writing) { $record.Runs[$item]=[ordered]@{} }
    $readings=$record.Runs[$item]
    foreach ($run in $report.Runs) {
        $key=[string]$run.Index
        if ($writing) {
            $log="$(Split-Path -LiteralPath $file)/$key/guard.jsonl"
            $ticks=[long[]]@(Get-Content -LiteralPath $log -Encoding utf8 | ConvertFrom-Json -AsHashtable |
                Where-Object kind -CEQ sample | ForEach-Object { ([datetimeoffset]$_.utc).UtcTicks })
            $readings[$key]=[ordered]@{ Stamp=$run.Rows[0].timestamp; SampleUtcTicks=$ticks }
        }
        $entry=$readings[$key]
        if ($entry.Stamp -ne $run.Rows[0].timestamp) { throw 'Wrong process.' }
        $series=@(& "$PSScriptRoot/Read-PlaybackGuardIntervals.ps1" -Rows $run.Rows -UtcTicks $entry.SampleUtcTicks -Samples $run.Guard.samples)
        if (!$series.Count) { throw 'No play window.' }
        foreach ($play in $series) {
            $play | Add-Member -NotePropertyName Sample -NotePropertyValue $item -PassThru
        }
    }
    if ($readings.Count -ne $report.Runs.Count) { throw 'Incomplete guard evidence.' }
}
if ($writing) {
    $out=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
    $f=[IO.File]::Open($out,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
    try {
        $gzip=[IO.Compression.GZipStream]::new($f,[IO.Compression.CompressionLevel]::Optimal,$true)
        try { $gzip.Write([Text.Encoding]::UTF8.GetBytes(($record | ConvertTo-Json -Compress -Depth 10))) }
        finally { $gzip.Dispose() }
        $f.Flush($true)
    } finally { $f.Dispose() }
}
$windows
