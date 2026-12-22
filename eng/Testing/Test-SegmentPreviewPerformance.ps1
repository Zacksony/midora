#Requires -Version 7.2
<#
.SYNOPSIS
Silent EP-07 synthetic import -> Arrangement / Segment Strip performance pack.
#>
[CmdletBinding()]
param(
    [string] $ReferenceDirectory,
    [ValidateRange(1, 20)][int] $Repeat = 1,
    [string] $Baseline,
    [switch] $StableJit,
    [switch] $FailOnRegression,
    [switch] $NoBuild
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use Windows x64.' }
if ($FailOnRegression -and !$Baseline) { throw 'A comparison baseline is required.' }
if ($Baseline) { $Baseline = (Resolve-Path -LiteralPath $Baseline).Path }
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$fixture = '35E28E281BDA032B58B21875A6E9BB56F37D0DA6A3C20C9E2A5467A10A6E20F7'
if ($NoBuild -and $ReferenceDirectory) { throw 'Choose -NoBuild or -ReferenceDirectory.' }
if ($ReferenceDirectory) { $ReferenceDirectory = (Resolve-Path -LiteralPath $ReferenceDirectory).Path }
$folder = Join-Path $root ('.tmp/BulkEditPerformance/SegmentPreview-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $folder
$interactive = $env:MIDORA_INTERACTIVE_TESTS
$realtime = $env:MIDORA_REALTIME_AUDIO_TESTS
$tiered = $env:DOTNET_TieredCompilation
Push-Location $root
try {
    $desktop = 'src/midora-desktop/Midora.Desktop'
    $dll = 'eng/PostEditProbe/bin/Release/net10.0-windows/win-x64/Midora.Desktop.Tests.dll'
    $env:MIDORA_INTERACTIVE_TESTS = '0'
    $env:MIDORA_REALTIME_AUDIO_TESTS = '0'
    $reference = "$desktop/bin/Release/net10.0-windows/win-x64"
    if ($ReferenceDirectory) {
        $reference = $ReferenceDirectory
        $bin = Join-Path $folder 'probe'
        $dll = Join-Path $bin 'Midora.Desktop.Tests.dll'
        dotnet build eng/PostEditProbe -c Release -m:1 -nr:false -v:q "-p:MemoryProbeReferenceDirectory=$reference" -o $bin
        if ($LASTEXITCODE -ne 0) { throw 'Frozen reference probe build failed.' }
    } elseif (!$NoBuild) {
        foreach ($project in $desktop,'eng/PostEditProbe') {
            dotnet build $project -c Release -m:1 -nr:false -v:q
            if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
        }
    }
    $hashes = [ordered]@{}
    foreach ($name in 'Midora','Midora.Application','Midora.Compiler','Midora.Domain','Midora.Desktop.Presentation','Midora.Playback') {
        $hash = (Get-FileHash -LiteralPath (Join-Path (Split-Path $dll) "$name.dll")).Hash
        if ((Get-FileHash -LiteralPath "$reference/$name.dll").Hash -ne $hash) {
            throw "Binary mismatch: $name"
        }
        $hashes[$name] = $hash
    }
    $output = Join-Path $folder 'results.json'
    if ($StableJit) { $env:DOTNET_TieredCompilation = '0' }
    $runs = [Collections.Generic.List[object]]::new()
    $report = [ordered]@{
        Schema = 1; Suite = 'SegmentPreview'; ReferenceDirectory = $ReferenceDirectory; Complete = $false; Repeat = $Repeat; Fixture = $fixture
        TieredCompilation = $env:DOTNET_TieredCompilation
        StartedUtc = [DateTime]::UtcNow.ToString('o'); Commit = (git rev-parse HEAD)
        Changed = @(git status --porcelain -- src eng); Built = !$NoBuild; SDK = (dotnet --version)
        OS = [Environment]::OSVersion.VersionString; LogicalCores = [Environment]::ProcessorCount
        Processor = $env:PROCESSOR_IDENTIFIER; ProbeSha256 = (Get-FileHash -LiteralPath $dll).Hash
        Product = $hashes; Runs = $runs
    }
    function Save-Report { $report | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $output -Encoding utf8 }
    Save-Report
    Write-Host "Report: $output"
    for ($iteration = 1; $iteration -le $Repeat; $iteration++) {
        $mode = 'preview'
        $dir = Join-Path $folder "$iteration-$mode"
        Write-Host "[$iteration/$Repeat] $mode"
        & dotnet $dll guard $dir synthetic $mode
        if ($LASTEXITCODE -ne 0) {
            $errFile = Join-Path $dir 'child.stderr.log'
            if (Test-Path -LiteralPath $errFile) { Get-Content -LiteralPath $errFile | Write-Host }
            throw "$mode stopped; inspect $dir"
        }
        $guard = Get-Content -LiteralPath (Join-Path $dir 'guard-result.json') -Raw | ConvertFrom-Json
        $rows = @(Get-Content -LiteralPath (Join-Path $dir 'child.stdout.log') | ForEach-Object { $_ | ConvertFrom-Json })
        if ($guard.exitCode -ne 0 -or $guard.stopReason -or $rows[-1].stage -ne 'complete') {
            throw "Incomplete $mode; inspect $dir"
        }
        $runs.Add([ordered]@{ Iteration = $iteration; Mode = $mode; Guard = $guard; Rows = $rows })
        Save-Report
    }
    $report.Complete = $true
    $report.FinishedUtc = [DateTime]::UtcNow.ToString('o')
    Save-Report
    & (Join-Path $PSScriptRoot 'Compare-SegmentPreviewPerformance.ps1') -Candidate $output -Baseline $Baseline -FailOnRegression:$FailOnRegression
}
finally {
    $env:MIDORA_INTERACTIVE_TESTS = $interactive
    $env:MIDORA_REALTIME_AUDIO_TESTS = $realtime
    $env:DOTNET_TieredCompilation = $tiered
    Pop-Location
}
