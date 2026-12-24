#requires -Version 7.2
# Offline only. No installation, audio output or user project.
[CmdletBinding(DefaultParameterSetName='Dual')]
param(
    [Parameter(Mandatory)][string] $Subject,
    [Parameter(ParameterSetName='Race')][switch] $Coordination,
    [Parameter(ParameterSetName='Fault')][switch] $VolumeFault
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Windows x64 required.' }
$repo = (Resolve-Path "$PSScriptRoot/../..").Path
$pair = (Resolve-Path -LiteralPath $Subject).Path
$stamp = Get-Content -Raw -LiteralPath "$pair/subject.json" | ConvertFrom-Json -AsHashtable
if ($stamp.Schema -ne 1 -or $stamp.Contains('Experiment') -or $stamp.Configuration -ne 'Release') {
    throw 'Expected a normal paired Release subject.'
}
$parent = [IO.Directory]::CreateDirectory("$repo/.tmp")
if ($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe .tmp.' }
$work = (New-Item -Type Directory -Path "$repo/.tmp/VI-dual-$([guid]::NewGuid().ToString('N').Substring(0,10))").FullName
$bin = "$work/journal-probe"
Write-Host "Run: $work"
dotnet build "$repo/eng/PlaybackJournalProbe" -c Release -m:1 -nr:false -v:q -p:NuGetAudit=false -p:RestoreLockedMode=true "-p:PlaybackSubject=$pair" -o $bin
if ($LASTEXITCODE) { throw 'Probe build failed.' }
foreach ($file in 'Midora.Audio.dll','Midora.Common.dll','Midora.AudioDevice.dll','Midora.Midi.dll') {
    if ((Get-FileHash -LiteralPath "$bin/$file").Hash -cne $stamp.Files[$file]) { throw "Wrong $file." }
}
[IO.File]::Copy("$pair/subject.json","$bin/subject.json")
$mode=if ($Coordination){ 'coordination' }elseif ($VolumeFault){ 'volume-fault' }else{ 'guard' }
dotnet "$bin/Midora.Application.Tests.dll" $mode
if ($LASTEXITCODE) {
    Get-Content -LiteralPath "$work/child.stderr.log" -Tail 20
    throw "Journal check failed: $mode."
}
. "$PSScriptRoot/PlaybackJournalReport.ps1"
$report = [ordered]@{
    Schema=1
    Suite=if ($Coordination) { 'coordinated-journal' } elseif ($VolumeFault) { 'rollback-journal' } else { 'paired-journal' }
    Commit=$stamp.Source.Commit
    Audio=$stamp.Files['Midora.Audio.dll']
    Probe=(Get-FileHash -LiteralPath "$bin/Midora.Application.Tests.dll").Hash
    Guard=Get-Content -LiteralPath "$work/guard.jsonl" -Tail 1 | ConvertFrom-Json -AsHashtable
    Rows=@(Get-Content -LiteralPath "$work/child.stdout.log" | ForEach-Object { $_ | ConvertFrom-Json -AsHashtable })
}
Assert-JournalEvidence $report
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath "$work/results.json" -Encoding utf8NoBOM
Write-Host "Result: $work/results.json"
$rows = $report.Rows | ForEach-Object { [pscustomobject]$_ }
if ($Coordination) { $rows; return }
if ($VolumeFault) { [pscustomobject]$rows[0].result; return }
$rows[0..5] | Select-Object channels,seconds,blocks,volumes,checkedPcmBytes,rejected,
    @{n='parseMs';e={$_.parse.ms}}, @{n='acceptMs';e={$_.adopt.ms}} | Format-Table
