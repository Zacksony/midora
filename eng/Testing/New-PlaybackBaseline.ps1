#requires -Version 7.2
# Build a paired measurement subject. Does not launch either executable.
[CmdletBinding()]
param(
    [string] $BassNativeDirectory,
    [switch] $BlockExperiment,
    [switch] $RangeExperiment,
    [switch] $StopExperiment,
    [switch] $ReleaseTimings,
    [switch] $StopBarriers,
    [switch] $DrainExperiment,
    [switch] $StartupExperiment,
    [switch] $HeldHandoff,
    [switch] $HeldStages,
    [switch] $OpeningStages,
    [switch] $PreparationStages,
    [switch] $SpanStages,
    [switch] $SpanWork,
    [switch] $UiStages,
    [switch] $StartupSlots,
    [switch] $StartupSupply,
    [switch] $AllowProductChanges
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if ($StartupSlots -and !$StartupExperiment) { throw 'StartupSlots requires -StartupExperiment.' }
if ($OpeningStages -and (!$StartupExperiment -or $StartupSlots -or $StartupSupply -or $HeldHandoff -or
    $HeldStages -or $PreparationStages)) {
    throw 'Opening stages require an isolated startup build.'
}
if ($SpanWork -and !$SpanStages) { throw 'Key work requires span stages.' }
if ($SpanStages -and !$PreparationStages) { throw 'Span stages require preparation tracing.' }
if ($UiStages -and (!$PreparationStages -or $SpanStages)) { throw 'UI stages require isolated preparation tracing.' }
if ($PreparationStages -and (!$StartupExperiment -or $StartupSlots -or $StartupSupply -or $HeldHandoff -or $HeldStages)) {
    throw 'Preparation tracing requires its own startup experiment.'
}
if (($HeldHandoff -or $HeldStages) -and (!$StartupExperiment -or $StartupSlots -or $StartupSupply -or ($HeldHandoff -and $HeldStages))) {
    throw 'Each held-key probe requires its own startup experiment.'
}
if ($StartupSupply -and (!$StartupExperiment -or $StartupSlots)) { throw 'StartupSupply requires an isolated startup build.' }
if ($StartupExperiment -and ($DrainExperiment -or $StopExperiment -or $StopBarriers -or $ReleaseTimings -or $BlockExperiment -or $RangeExperiment)) {
    throw 'Startup instrumentation must run by itself.'
}
if ($DrainExperiment -and ($StopExperiment -or $StopBarriers -or $ReleaseTimings -or $BlockExperiment -or $RangeExperiment)) {
    throw 'Drain instrumentation requires an isolated Worker.'
}
if ($ReleaseTimings -and !$StopExperiment) { throw 'Release timings extend the isolated Stop experiment.' }
if ($StopBarriers -and ($StopExperiment -or $ReleaseTimings -or $BlockExperiment -or $RangeExperiment)) {
    throw 'Stop barrier builds must be isolated from timing experiments.'
}
if(($RangeExperiment -and $BlockExperiment) -or ($StopExperiment -and ($RangeExperiment -or $BlockExperiment))){
    throw 'Cannot combine distinct experiments.'
}
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Windows x64 required.' }
$repo = (Resolve-Path "$PSScriptRoot/../..").Path
if (!$BassNativeDirectory) {
    $BassNativeDirectory = "$repo/src/midora-desktop/Midora.Desktop/bin/Release/net10.0-windows/win-x64/audio-worker"
}
$native = (Resolve-Path -LiteralPath $BassNativeDirectory).Path
& "$repo/src/midora-audio/Test-BassNative.ps1" -Directory $native -Architecture win-x64 | Out-Host

$inputs = @('src','assets','Directory.Build.props','global.json','eng/Version.props','eng/Midora.ProductIcon.targets','eng/Pack-ProductIcon.ps1')
function Get-Source {
    $commit = git rev-parse HEAD
    if ($LASTEXITCODE) { throw 'Cannot identify the source commit.' }
    $changed = @(git diff --name-only HEAD -- @inputs)
    if ($LASTEXITCODE) { throw 'Cannot check source changes.' }
    $changed += @(git ls-files --others --exclude-standard -- @inputs)
    if ($LASTEXITCODE) { throw 'Cannot check new sources.' }
    if ($changed.Count -and !$AllowProductChanges) { throw "Product changes require -AllowProductChanges: $changed" }
    $differences = foreach ($file in $changed | Sort-Object -Unique) {
        $sha = if (Test-Path -LiteralPath $file -PathType Leaf) { (Get-FileHash -LiteralPath $file).Hash } else { 'removed' }
        [ordered]@{ Path=$file; Sha256=$sha }
    }
    [ordered]@{ Commit=$commit; Changes=@($differences) }
}
function Build-Subject($project, $destination, [switch] $Worker) {
    $options = @('--artifacts-path', "$work/build", '-p:NuGetAudit=false','-m:1','-nr:false','-v:q')
    if ($Worker) {
        $options += @('-r','win-x64')
        if ($DrainExperiment) {
            & "$PSScriptRoot/New-PlaybackDrainExperiment.ps1" -Destination $work
            $options += "-p:CustomAfterMicrosoftCommonTargets=$work/drain/Drain.targets"
        }
        if($BlockExperiment){
            & "$PSScriptRoot/New-PlaybackBlockExperiment.ps1" -Destination $work
            $options += "-p:CustomAfterMicrosoftCommonTargets=$work/block/Block.targets"
        }
    }
    if(!$Worker -and $RangeExperiment){
        & "$PSScriptRoot/New-PlaybackRangeExperiment.ps1" -Destination $work
        $options += "-p:CustomAfterMicrosoftCommonTargets=$work/range/Range.targets"
    }
    if($StopExperiment -or $StopBarriers){ $options += "-p:CustomAfterMicrosoftCommonTargets=$work/stop-timing/Stop.targets" }
    if($StartupExperiment){ $options += "-p:CustomAfterMicrosoftCommonTargets=$work/startup/Startup.targets" }
    dotnet restore $project --locked-mode @options | Out-Host
    if ($LASTEXITCODE) { throw "Locked restore failed: $project" }
    $action = if ($Worker) { 'publish' } else { 'build' }
    if ($Worker) { $options += "-p:BassNativeDirectory=$native" }
    dotnet $action $project --no-restore -c Release -o $destination @options | Out-Host
    if ($LASTEXITCODE) { throw "Build failed: $project" }
}
Push-Location $repo
try {
    $source = Get-Source
    $parent = [IO.Directory]::CreateDirectory("$repo/.tmp")
    if ($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe .tmp.' }
    $work = (New-Item -Type Directory -Path "$repo/.tmp/VI-Pair-$([guid]::NewGuid().ToString('N').Substring(0,10))").FullName
    $pair = "$work/subject"
    Write-Host "Building: $pair"
    if($StartupExperiment){ & "$PSScriptRoot/New-PlaybackStartupExperiment.ps1" -Destination $work }
    if($HeldHandoff){ & "$PSScriptRoot/New-PlaybackHeldHandoff.ps1" -Destination $work }
    if($HeldStages){ & "$PSScriptRoot/New-PlaybackHeldStages.ps1" -Destination $work }
    if($OpeningStages){ & "$PSScriptRoot/New-PlaybackOpeningStages.ps1" -Destination $work }
    if($PreparationStages){ & "$PSScriptRoot/New-PlaybackPreparationStages.ps1" -Destination $work }
    if($SpanStages){ & "$PSScriptRoot/New-PlaybackSpanStages.ps1" -Destination $work }
    if($SpanWork){ & "$PSScriptRoot/New-PlaybackSpanWork.ps1" -Destination $work }
    if($UiStages){ & "$PSScriptRoot/New-PlaybackUiStages.ps1" -Destination $work }
    if($StartupSlots){ & "$PSScriptRoot/New-PlaybackStartupSlotExperiment.ps1" -Destination $work }
    if($StartupSupply){ & "$PSScriptRoot/New-PlaybackStartupSupply.ps1" -Destination $work }
    if($ReleaseTimings){ & "$PSScriptRoot/New-PlaybackReleaseExperiment.ps1" -Destination $work }
    elseif($StopExperiment){ & "$PSScriptRoot/New-PlaybackStopExperiment.ps1" -Destination $work }
    elseif($StopBarriers){ & "$PSScriptRoot/New-PlaybackBarrierExperiment.ps1" -Destination $work }
    Build-Subject 'src/midora-desktop/Midora.Desktop' $pair
    Build-Subject 'src/midora-audio/Midora.Audio.Bass.Worker' "$pair/audio-worker" -Worker
    & "$repo/src/midora-audio/Test-BassNative.ps1" -Directory "$pair/audio-worker" -Architecture win-x64 | Out-Host
    foreach ($file in 'Midora.exe','Midora.dll','Midora.Playback.dll','Midora.Audio.dll','audio-worker/Midora.Audio.Bass.Worker.exe','audio-worker/native-manifest.json') {
        if (!(Test-Path -LiteralPath "$pair/$file" -PathType Leaf)) { throw "Missing: $file" }
    }
    if ((Get-Source | ConvertTo-Json -Depth 6) -cne ($source | ConvertTo-Json -Depth 6)) { throw 'Source changed during build.' }
    $files = [ordered]@{}
    foreach ($item in (Get-ChildItem -LiteralPath $pair -Recurse -File | Sort-Object FullName)) {
        if ($item.Extension -eq '.pdb') { continue }
        $files[[IO.Path]::GetRelativePath($pair, $item.FullName).Replace('\','/')] = (Get-FileHash -LiteralPath $item.FullName).Hash
    }
    $manifest = [ordered]@{
        Schema=1; Source=$source; Sdk=(dotnet --version); BuiltUtc=[DateTime]::UtcNow.ToString('O')
        Worker='NativeAOT/win-x64'; Configuration='Release'; Files=$files
    }
    if($StartupExperiment){
        $manifest.Experiment='startup-qpc-1'
        $manifest.ExperimentScript=(Get-FileHash "$PSScriptRoot/New-PlaybackStartupExperiment.ps1").Hash
        $manifest.StartupSource=(Get-FileHash "$PSScriptRoot/PlaybackStartupTrace.cs").Hash
        if($HeldHandoff){ $manifest.HeldHandoff=(Get-FileHash "$PSScriptRoot/New-PlaybackHeldHandoff.ps1").Hash }
        if($HeldStages){ $manifest.HeldStages=(Get-FileHash "$PSScriptRoot/New-PlaybackHeldStages.ps1").Hash }
        if($OpeningStages){ $manifest.OpeningStages=(Get-FileHash "$PSScriptRoot/New-PlaybackOpeningStages.ps1").Hash }
        if($PreparationStages){ $manifest.PreparationStages=(Get-FileHash "$PSScriptRoot/New-PlaybackPreparationStages.ps1").Hash }
        if($SpanStages){ $manifest.SpanStages=(Get-FileHash "$PSScriptRoot/New-PlaybackSpanStages.ps1").Hash }
        if($SpanWork){ $manifest.SpanWork=(Get-FileHash "$PSScriptRoot/New-PlaybackSpanWork.ps1").Hash }
        if($UiStages){ $manifest.UiStages=(Get-FileHash "$PSScriptRoot/New-PlaybackUiStages.ps1").Hash }
        if($StartupSlots){ $manifest.SlotScript=(Get-FileHash "$PSScriptRoot/New-PlaybackStartupSlotExperiment.ps1").Hash }
        if($StartupSupply){ $manifest.SupplyScript=(Get-FileHash "$PSScriptRoot/New-PlaybackStartupSupply.ps1").Hash }
    }
    if($DrainExperiment){
        $manifest.Experiment='endpoint-drain-1'
        $manifest.ExperimentScript=(Get-FileHash "$PSScriptRoot/New-PlaybackDrainExperiment.ps1").Hash
        $manifest.DrainSource=(Get-FileHash "$PSScriptRoot/PlaybackDrainTrace.cs").Hash
    }
    if($BlockExperiment){
        $manifest.Experiment='readblocks-2'
        $manifest.ExperimentScript=(Get-FileHash "$PSScriptRoot/New-PlaybackBlockExperiment.ps1").Hash
    }
    if($RangeExperiment){
        $manifest.Experiment='range-jit-1'
        $manifest.ExperimentScript=(Get-FileHash "$PSScriptRoot/New-PlaybackRangeExperiment.ps1").Hash
    }
    if($StopBarriers){
        $manifest.Experiment='stop-barriers-1'
        $manifest.ExperimentScript=(Get-FileHash "$PSScriptRoot/New-PlaybackBarrierExperiment.ps1").Hash
    }
    if($StopExperiment){
        $manifest.Experiment='journal-timing-1'
        $manifest.ExperimentScript=(Get-FileHash "$PSScriptRoot/New-PlaybackStopExperiment.ps1").Hash
        if ($ReleaseTimings) {
            $manifest.Experiment='journal-release-1'
            $manifest.ReleaseScript=(Get-FileHash "$PSScriptRoot/New-PlaybackReleaseExperiment.ps1").Hash
        }
    }
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath "$pair/subject.json" -Encoding utf8NoBOM
    Write-Output $pair
} finally { Pop-Location }
