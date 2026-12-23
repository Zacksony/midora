#requires -Version 7.0
# C4b: replace the isolated, noninteractive coordination probe, never a desktop install.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$root = Join-Path $repo '.tmp'
$tag = 'slot-' + [guid]::NewGuid().ToString('N')
$run = Join-Path $root $tag
$bin = Join-Path $run 'bin'
$project = 'eng/CoordinationProbe'
$out = "$project/bin/Release/net10.0-windows"
$versions = @{
    C2 = '5aae1e29a93823d48e7d7261148644fc007baa79'
    C3a = 'ae268b685699589c11ea6410a87e47fc10c5951c'
    BatchIV = '3c6bf3bdfffcca6c428ec4cea34f372e1607cf87'
}
$bins = @{ Current = Join-Path $repo $out }
if (!(Test-Path -LiteralPath $root)) { New-Item -ItemType Directory -Path $root | Out-Null }
if ((Get-Item -LiteralPath $root).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe test root.' }
New-Item -ItemType Directory -Path $run | Out-Null
New-Item -ItemType Directory -Path $bin | Out-Null

function Build-Probe([string] $dir) {
    Push-Location -LiteralPath $dir
    try {
        dotnet restore $project --locked-mode -p:NuGetAudit=false -v quiet
        if ($LASTEXITCODE) { throw "Restore failed: $dir" }
        dotnet build $project --no-restore -c Release -m:1 -nr:false -v quiet
        if ($LASTEXITCODE) { throw "Build failed: $dir" }
    } finally { Pop-Location }
}

function Build-History {
    Build-Probe $repo
    foreach ($v in $versions.Keys) {
        $zip = Join-Path $run "$v.zip"
        $dir = Join-Path $run $v
        git -C $repo archive --format zip -o $zip $versions[$v] -- Directory.Build.props global.json eng/Version.props eng/CoordinationProbe src/midora-common src/midora-core src/midora-midi src/midora-audio/Midora.Audio src/midora-audio-device/Midora.AudioDevice src/midora-audio-device/Midora.AudioDevice.Wave
        if ($LASTEXITCODE) { throw "Archived sources unavailable: $v" }
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $dir)
        Build-Probe $dir
        $bins[$v] = Join-Path $dir $out
    }
}

function Start-Case {
    $script:id = [guid]::NewGuid().ToString('N')
    $script:homeDir = Join-Path $bin "c1-$id"
    $script:slotRoot = Join-Path $homeDir 'A'
    foreach ($sub in @('A/Data/SharedClipboard','A/.tmp/SharedClipboard','B')) {
        New-Item -ItemType Directory -Path (Join-Path $homeDir $sub) | Out-Null
    }
    [IO.File]::WriteAllText((Join-Path $homeDir 'owner'),$id)
    $script:signal = [Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,"Local\Midora.Test.$id")
}

function Get-State {
    $all = Get-ChildItem -LiteralPath $slotRoot -File -Recurse -Force | Sort-Object FullName
    return (($all | ForEach-Object { $_.Name + ':' + (Get-FileHash -LiteralPath $_.FullName).Hash }) -join ';')
}

function Invoke-Peer([string] $version, [string] $command, [string] $result) {
    # Replace only build products in this new fixture, after the previous peer has exited.
    foreach ($file in (Get-ChildItem -LiteralPath $bins[$version] -File)) {
        Copy-Item -LiteralPath $file.FullName -Destination $bin -Force
    }
    $before = Get-State
    $info = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $info.WorkingDirectory = $slotRoot
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $info.RedirectStandardOutput = $info.RedirectStandardError = $true
    foreach ($arg in @((Join-Path $bin 'Midora.CoordinationProbe.dll'),'--participant',$id,'0')) { $info.ArgumentList.Add($arg) }
    $p = [Diagnostics.Process]::Start($info)
    try {
        $output = $p.StandardOutput.ReadToEndAsync()
        $errorLog = $p.StandardError.ReadToEndAsync()
        $p.StandardInput.WriteLine("music-$command")
        $p.StandardInput.Close()
        if (!$p.WaitForExit(30000)) { $p.Kill(); throw 'Probe timed out.' }
        $lines = $output.Result.Trim() -split '\r?\n'
        if ($lines[0] -notmatch '^READY [0-9a-f]{32} ') { throw "Handshake failed: $($errorLog.Result)" }
        if ($result -eq 'Unsupported') {
            if ($p.ExitCode -ne 1 -or $errorLog.Result -notmatch 'System.NotSupportedException' -or
                !$before -or $before -ne (Get-State)) { throw "Unexpected refusal: $lines $($errorLog.Result)" }
        } elseif ($p.ExitCode -or $lines.Count -ne 2 -or $lines[1] -cne $result) {
            throw "Expected $result, got $lines $($errorLog.Result)"
        }
        Write-Host "PASS $version $command -> $result"
    } finally { $p.Dispose() }
}

Write-Host "Test root: $run"
Build-History
Start-Case
try {
    Invoke-Peer C2 'send-timeline direct' Copied
    Invoke-Peer Current 'verify-timeline direct' Verified
    Invoke-Peer Current 'send-timeline direct' Copied
    Invoke-Peer C2 'verify-timeline direct' Verified
    Invoke-Peer C3a 'marker copy first' Copied
    Invoke-Peer C2 'verify-timeline direct' Unsupported
    Invoke-Peer Current 'marker paste first' Redone
    Invoke-Peer Current 'marker copy second' Copied
    Invoke-Peer C3a 'marker paste second' Redone
    Invoke-Peer Current 'structure EventInstrument cut' Cut
    Invoke-Peer C3a 'marker paste first' Unsupported
    Invoke-Peer Current 'structure EventInstrument paste' Redone
    Invoke-Peer BatchIV 'arrangement LogicalTrack cut' Cut
    Invoke-Peer Current 'arrangement LogicalTrack paste' Redone
    Invoke-Peer Current 'arrangement PureMidiTrack cut' Cut
    Invoke-Peer BatchIV 'arrangement PureMidiTrack paste' Redone
    Invoke-Peer Current 'arrangement MixedTracks cut' Cut
    Invoke-Peer BatchIV 'arrangement PureMidiTrack paste' Unsupported
    Invoke-Peer Current 'arrangement MixedTracks paste' Redone
} finally { $signal.Dispose() }
Start-Case
try {
    Invoke-Peer C2 'write fixture' Copied
    Invoke-Peer Current 'verify-timeline direct' Unsupported
    Invoke-Peer C2 'read' 'fixture:D'
} finally { $signal.Dispose() }

# Only the unique tree created by this successful run; failed cases remain for diagnosis.
$resolved = (Resolve-Path -LiteralPath $run).Path
if ($resolved -ne (Join-Path $repo ".tmp/$tag").Replace('/','\') -or
    (Get-Item -LiteralPath $resolved).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
    (Get-ChildItem -LiteralPath $resolved -Force -Recurse -Attributes ReparsePoint)) {
    throw 'Refusing cleanup of unexpected test tree.'
}
Remove-Item -LiteralPath $resolved -Recurse -Force
