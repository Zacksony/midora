#Requires -Version 7.2
<#
.SYNOPSIS
Run the fixed post-edit WPF and compiler regression workload. Same entry point
as Test-BulkEditPerformance -Suite PostEdit. Never overwrites a baseline.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Midi,
    [ValidateRange(1, 20)][int] $Repeat = 1,
    [string] $Baseline,
    [switch] $FailOnRegression,
    [switch] $NoBuild,
    [string] $ReferenceDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use Windows x64.' }
if ($FailOnRegression -and !$Baseline) { throw 'A comparison baseline is required.' }
if ($ReferenceDirectory -and $NoBuild) { throw 'Choose -NoBuild or -ReferenceDirectory.' }
if ($ReferenceDirectory) {
    $ReferenceDirectory = (Resolve-Path -LiteralPath $ReferenceDirectory).Path
    $manifest = Join-Path $ReferenceDirectory 'subject.json'
    $stamp = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json -AsHashtable
    if ($stamp.Schema -ne 1 -or $stamp.Configuration -cne 'Release' -or $stamp.Worker -cne 'NativeAOT/win-x64' -or
        $stamp.Contains('Experiment') -or $stamp.Source.Commit -notmatch '^[0-9a-f]{40}$' -or
        $stamp.Files -isnot [Collections.IDictionary] -or !$stamp.Files.Contains('Midora.dll')) {
        throw 'Expected a frozen non-experimental New-PlaybackBaseline subject.'
    }
    $manifestHash = (Get-FileHash -LiteralPath $manifest).Hash
    function Test-ProductCopies([string] $directory, [string] $probeName) {
        $libraries = @(Get-ChildItem -LiteralPath $directory -File -Filter '*.dll' | Where-Object Name -ne $probeName)
        $expected = @($stamp.Files.Keys | Where-Object { $_ -match '^[^/\\]+\.dll$' })
        if ($libraries.Count -ne $expected.Count) { throw 'Frozen subject DLL set mismatch.' }
        foreach ($file in $libraries) {
            if (!$stamp.Files.Contains($file.Name) -or $stamp.Files[$file.Name] -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
                throw "Frozen subject mismatch: $($file.Name)"
            }
        }
    }
    Test-ProductCopies $ReferenceDirectory ''
}
if ($Baseline) { $Baseline = (Resolve-Path -LiteralPath $Baseline).Path }
$Midi = (Resolve-Path -LiteralPath $Midi).Path
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$fixture = '948fdddfff2f050c1b4e70f240b6138e5ba10939030a82286e149ddcb93e6249'
if ((Get-FileHash -LiteralPath $Midi).Hash -ne $fixture) { throw 'Not the expected 9KX2 fixture.' }
$scenarios = @('human','quant','edge','move','sparse','boundary','concurrent','unselected','burst')
Push-Location $root
try {
    $desktop = 'src/midora-desktop/Midora.Desktop'
    $dll = 'eng/PostEditProbe/bin/Release/net10.0-windows/win-x64/Midora.Desktop.Tests.dll'
    $folder = Join-Path $root ('.tmp/BulkEditPerformance/PostEdit-' + [Guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $folder
    if ($ReferenceDirectory) {
        if ($stamp.Sdk -ne (dotnet --version)) { throw 'Use the same SDK as the frozen subject.' }
        $bin = Join-Path $folder 'probe'
        dotnet build eng/PostEditProbe -c Release -m:1 -nr:false -v:q "-p:MemoryProbeReferenceDirectory=$ReferenceDirectory" `
            "-p:IntermediateOutputPath=$folder/obj/" -o $bin
        if ($LASTEXITCODE -ne 0) { throw 'Frozen PostEdit probe build failed.' }
        $dll = Join-Path $bin 'Midora.Desktop.Tests.dll'
        Test-ProductCopies $bin 'Midora.Desktop.Tests.dll'
        if ((Get-FileHash -LiteralPath $manifest).Hash -ne $manifestHash) { throw 'Frozen subject changed during build.' }
    }
    elseif (!$NoBuild) {
        foreach ($project in $desktop,'eng/PostEditProbe') {
            dotnet build $project -c Release -m:1 -nr:false -v:q
            if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
        }
    }
    $hashes = [ordered]@{}
    foreach ($name in 'Midora','Midora.Application','Midora.Compiler','Midora.Domain','Midora.Desktop.Presentation','Midora.Playback') {
        $hash = (Get-FileHash -LiteralPath (Join-Path (Split-Path $dll) "$name.dll")).Hash
        if (!$ReferenceDirectory -and !$NoBuild -and (Get-FileHash -LiteralPath "$desktop/bin/Release/net10.0-windows/win-x64/$name.dll").Hash -ne $hash) {
            throw "Binary mismatch: $name"
        }
        $hashes[$name] = $hash
    }
    $output = Join-Path $folder 'results.json'
    $runs = [Collections.Generic.List[object]]::new()
    $report = [ordered]@{
        Schema = 1; Suite = 'PostEdit'; Complete = $false; Repeat = $Repeat; Fixture = $fixture
        StartedUtc = [DateTime]::UtcNow.ToString('o'); Commit = (git rev-parse HEAD)
        Changed = @(git status --porcelain -- src eng); Built = !$NoBuild; SDK = (dotnet --version)
        OS = [Environment]::OSVersion.VersionString; LogicalCores = [Environment]::ProcessorCount
        Processor = $env:PROCESSOR_IDENTIFIER; ProbeSha256 = (Get-FileHash -LiteralPath $dll).Hash
        Product = $hashes; Runs = $runs
    }
    if ($ReferenceDirectory) {
        $report['ProbeCommit'] = $report.Commit
        $report['ProbeChanged'] = $report.Changed
        $report['SubjectSha256'] = $manifestHash
        $report.Commit = $stamp.Source.Commit
        $report.Changed = @($stamp.Source.Changes)
    }
    function Save-Report { $report | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $output -Encoding utf8 }
    Save-Report
    Write-Host "Report: $output"
    for ($iteration = 1; $iteration -le $Repeat; $iteration++) {
        foreach ($mode in $scenarios) {
            $dir = Join-Path $folder "$iteration-$mode"
            Write-Host "[$iteration/$Repeat] $mode"
            & dotnet $dll guard $dir $Midi $mode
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
    }
    $report.Complete = $true
    $report.FinishedUtc = [DateTime]::UtcNow.ToString('o')
    Save-Report
    & (Join-Path $PSScriptRoot 'Compare-PostEditPerformance.ps1') -Candidate $output -Baseline $Baseline -FailOnRegression:$FailOnRegression
}
finally { Pop-Location }
