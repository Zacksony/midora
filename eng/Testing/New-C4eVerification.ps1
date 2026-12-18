#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string] $BassNativeDirectory)

# E16: stage two clean program roots. No Desktop/Worker execution, real audio,
# system clipboard, window automation, user profiles, existing Data or dist.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = (Resolve-Path -LiteralPath "$PSScriptRoot/../..").Path
$native = (Resolve-Path -LiteralPath $BassNativeDirectory).Path
& "$repo/src/midora-audio/Test-BassNative.ps1" -Directory $native -Architecture win-x64

function New-Root([string]$parent, [string]$leaf) {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $repo $parent))
    if ($dir.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw "Unexpected parent: $parent" }
    (New-Item -ItemType Directory -Path (Join-Path $dir.FullName $leaf)).FullName
}
$id = 'C4e-' + [guid]::NewGuid().ToString('N').Substring(0,8)
$work = New-Root '.tmp' $id
$uat = New-Root 'outputs' $id
Write-Host "Validation: $work"
Write-Host "UAT: $uat"

function Build([string]$project, [string]$output, [switch]$Worker) {
    $rid = if ($Worker) { @('-r','win-x64') } else { @() }
    dotnet restore "$repo/$project" --locked-mode -p:NuGetAudit=false -v:q @rid
    if ($LASTEXITCODE) { throw "Restore failed: $project" }
    $options = @("$repo/$project",'-c','Release','--no-restore','-m:1','-nr:false','-v:q','-o',"$work/$output")
    if ($Worker) {
        dotnet publish @options @rid "-p:BassNativeDirectory=$native"
    } else {
        dotnet build @options
    }
    if ($LASTEXITCODE) { throw "Build failed: $project" }
}

function Copy-Clean([string]$from, [string]$to, [string[]]$omit = @()) {
    $null = [IO.Directory]::CreateDirectory($to)
    foreach ($item in Get-ChildItem -Force -LiteralPath $from) {
        if ($item.Name -in 'Data','.tmp' -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected build content: $($item.Name)"
        }
        if ($item.Name -in $omit -or $item.Extension -eq '.pdb') { continue }
        $dest = Join-Path $to $item.Name
        if ($item.PSIsContainer) { Copy-Clean $item.FullName $dest }
        else { [IO.File]::Copy($item.FullName, $dest) }
    }
}

function Equal-Bytes([string]$a, [string]$b) {
    if ((Get-FileHash -LiteralPath $a).Hash -ne (Get-FileHash -LiteralPath $b).Hash) {
        throw "Build mismatch: $a / $b"
    }
}

Build 'eng/C2Candidate' 'entries'
Build 'src/midora-desktop/Midora.Desktop.Tests' 'tests'
Build 'eng/CoordinationProbe' 'samples'
Build 'src/midora-audio/Midora.Audio.Bass.Worker' 'worker' -Worker

# C2Candidate references the real WPF executable. Use the identical compiled
# graph, removing only the other apphost and its private launcher metadata.
Copy-Clean "$work/entries" "$uat/Ordinary" @('Midora.C2Candidate.exe','Midora.C2Candidate.dll',
    'Midora.C2Candidate.deps.json','Midora.C2Candidate.runtimeconfig.json')
Copy-Clean "$work/entries" "$uat/Candidate" @('Midora.exe','Midora.deps.json','Midora.runtimeconfig.json')
if (!(Test-Path -LiteralPath "$uat/Ordinary/Midora.exe") -or
    !(Test-Path -LiteralPath "$uat/Candidate/Midora.C2Candidate.exe")) { throw 'Missing apphost' }
foreach ($dir in 'Ordinary','Candidate') {
    $worker = "$uat/$dir/audio-worker"
    $null = [IO.Directory]::CreateDirectory($worker)
    foreach ($file in 'Midora.Audio.Bass.Worker.exe','bass.dll','bassmidi.dll','basswasapi.dll','LICENSE',
        'native-manifest.json','THIRD-PARTY-NOTICES.md') {
        [IO.File]::Copy("$work/worker/$file","$worker/$file")
    }
    & "$repo/src/midora-audio/Test-BassNative.ps1" -Directory $worker -Architecture win-x64
}
Equal-Bytes "$uat/Ordinary/audio-worker/Midora.Audio.Bass.Worker.exe" "$uat/Candidate/audio-worker/Midora.Audio.Bass.Worker.exe"
$assemblies = @(Get-ChildItem -LiteralPath "$uat/Ordinary" -Filter 'Midora*.dll')
if ('Midora.dll' -notin $assemblies.Name) { throw 'Missing Desktop assembly' }
foreach ($assembly in $assemblies) {
    Equal-Bytes $assembly.FullName "$uat/Candidate/$($assembly.Name)"
    Equal-Bytes $assembly.FullName "$work/tests/$($assembly.Name)"
}


foreach ($dir in 'Ordinary','Candidate') {
    $verify = "$work/check-$dir"
    Copy-Clean "$work/tests" $verify
    # Exercise the app's deployed assemblies rather than a test-only rebuild.
    foreach ($assembly in $assemblies) {
        [IO.File]::Copy("$uat/$dir/$($assembly.Name)", "$verify/$($assembly.Name)", $true)
    }
    $filter = ('DesktopWindowLaunchTests','ClipboardSelectionRoutingTests','WorkspaceNavigationRoundTripTests',
        'WorkspaceNavigationRecoveryTests','FormatMigrationDesktopTests',
        'ComboAndScrollBarThemesProvideDedicatedTemplatesAndChevronGeometry' |
        ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
    Write-Host "Silent route check: $dir"
    dotnet test "$verify/Midora.Desktop.Tests.dll" -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter $filter
    if ($LASTEXITCODE) { throw "Route check failed: $dir" }
}

function Samples([string]$mode) {
    $result = @(dotnet "$work/samples/Midora.CoordinationProbe.dll" "--$mode-samples")
    if ($LASTEXITCODE -or $result[0] -notlike 'Verified: *') { throw "Sample creation failed: $mode" }
    return Split-Path $result[0].Substring(10)
}
$pair = Samples 'c2'
$trio = Samples 'c3'
$projects = "$uat/Projects"
$null = [IO.Directory]::CreateDirectory($projects)
[IO.File]::Copy("$pair/A.midora","$projects/P.midora")
[IO.File]::Copy("$pair/B.midora","$projects/Q.midora")
[IO.File]::Copy("$trio/A-480.midora","$projects/P-external.midora")
$files = @(Get-ChildItem -LiteralPath $projects -Filter '*.midora')
if (@($files | Get-FileHash | Select-Object -ExpandProperty Hash -Unique).Count -ne 3) {
    throw 'Expected three distinct projects'
}

foreach ($dir in 'Ordinary','Candidate') {
    foreach ($name in 'Data','.tmp') {
        if (Test-Path -LiteralPath "$uat/$dir/$name") { throw "Test contaminated the $dir program root." }
    }
}
$files + @(Get-Item -LiteralPath "$uat/Ordinary/Midora.dll","$uat/Ordinary/audio-worker/Midora.Audio.Bass.Worker.exe") |
    Get-FileHash | ForEach-Object { Write-Host "$($_.Hash) $($_.Path)" }
Write-Host "PASS $($assemblies.Count) paired assemblies. Ordinary UAT: $uat/Ordinary/Midora.exe"
