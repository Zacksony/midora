#requires -Version 7.2
# Off-device BASSMIDI decode and byte comparison. No WASAPI initialization.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Subject, [string]$SoundFont)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$repo=(Resolve-Path "$PSScriptRoot/../..").Path
$pair=(Resolve-Path -LiteralPath $Subject).Path
$stamp=Get-Content -Raw -LiteralPath "$pair/subject.json" | ConvertFrom-Json -AsHashtable
if (!$IsWindows -or ![Environment]::Is64BitProcess -or $stamp.Schema -ne 1 -or
    $stamp.Contains('Experiment') -or $stamp.Configuration -ne 'Release' -or $stamp.Worker -cne 'NativeAOT/win-x64') {
    throw 'Expected a normal paired Windows x64 Release subject.'
}
$bank=''
if ($SoundFont) {
    $file=Get-Item -LiteralPath $SoundFont
    if ($file -isnot [IO.FileInfo] -or $file.Extension -ine '.sf2' -or
        [IO.DriveInfo]::new($file.FullName).DriveType -ne 'Fixed') { throw 'Expected a local SF2.' }
    $bank=$file.FullName
}
& "$repo/src/midora-audio/Test-BassNative.ps1" -Directory "$pair/audio-worker" -Architecture win-x64
$parent=[IO.Directory]::CreateDirectory("$repo/.tmp")
if ($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe .tmp.' }
$work=(New-Item -ItemType Directory -Path "$repo/.tmp/VI-stem-$([guid]::NewGuid().ToString('N').Substring(0,10))").FullName
$bin="$work/host"
Write-Host "Run: $work"
dotnet build "$repo/eng/PlaybackStemProbe" -c Release -m:1 -nr:false -v:q -p:NuGetAudit=false -p:RestoreLockedMode=true "-p:PlaybackSubject=$pair" -o $bin
if ($LASTEXITCODE) { throw 'Probe build failed.' }
$probe="$bin/Midora.Audio.Bass.Tests.dll"
foreach ($file in Get-ChildItem -File -Path $bin -Filter '*.dll') {
    if ($file.FullName -eq [IO.Path]::GetFullPath($probe)) { continue }
    if ((Get-FileHash -LiteralPath $file.FullName).Hash -cne $stamp.Files[$file.Name]) { throw "Wrong $file." }
}
$null=New-Item -ItemType Directory -Path "$bin/audio-worker"
foreach ($file in 'bass.dll','bassmidi.dll','basswasapi.dll') {
    [IO.File]::Copy("$pair/audio-worker/$file","$bin/audio-worker/$file")
    if ((Get-FileHash -LiteralPath "$bin/audio-worker/$file").Hash -cne $stamp.Files["audio-worker/$file"]) {
        throw "Wrong native library $file."
    }
}
[IO.File]::Copy("$pair/subject.json","$bin/subject.json")
$psi=[Diagnostics.ProcessStartInfo]::new((Get-Command dotnet -CommandType Application).Source)
$psi.WorkingDirectory=$bin
$psi.Environment['MIDORA_VI_TEST_BANK']=$bank
$psi.Environment['MIDORA_INTERACTIVE_TESTS']='0'
$psi.Environment['MIDORA_REALTIME_AUDIO_TESTS']='0'
$psi.UseShellExecute=$false
$psi.CreateNoWindow=$true
$psi.ArgumentList.Add($probe)
$psi.ArgumentList.Add('guard')
$p=[Diagnostics.Process]::Start($psi)
try {
    if (!$p.WaitForExit(1800000)) { throw 'Measurement deadline exceeded.' }
    if ($p.ExitCode) {
        Get-Content -LiteralPath "$work/child.stderr.log" -Tail 20
        throw "Stem check failed: $($p.ExitCode)"
    }
} finally {
    if (!$p.HasExited) { $p.Kill($true); $p.WaitForExit() }
    $p.Dispose()
}
. "$PSScriptRoot/PlaybackJournalReport.ps1"
$remaining=@(Get-ChildItem -LiteralPath "$bin/.tmp" -File -Recurse -Force)
$report=[ordered]@{
    Schema=1
    Suite='stem-journal'
    ResidualFiles=$remaining.Count
    Commit=$stamp.Source.Commit
    Audio=$stamp.Files['Midora.Audio.dll']
    Bass=$stamp.Files['Midora.Audio.Bass.dll']
    Fixture=if ($bank) { 'sf2-short' } else { 'sfz-long' }
    Probe=(Get-FileHash -LiteralPath $probe).Hash
    Guard=Get-Content -LiteralPath "$work/guard.jsonl" -Tail 1 | ConvertFrom-Json -AsHashtable
    Rows=@(Get-Content -LiteralPath "$work/child.stdout.log" | ForEach-Object { $_ | ConvertFrom-Json -AsHashtable })
}
Assert-JournalEvidence $report
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath "$work/results.json" -Encoding utf8NoBOM
Write-Host "Result: $work/results.json"
$report.Rows | ForEach-Object { [pscustomobject]$_ } |
    Format-Table pass,frames,hits,synthesized,nonzero,volumes,verifiedBytes,seconds
