#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Work)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$folder = (Resolve-Path -LiteralPath $Work).Path
$root = Join-Path $folder 'C4-VM-Verification'
$zip = "$root.zip"
$guide = [IO.File]::ReadAllText("$PSScriptRoot/Guide.txt").ReplaceLineEndings([Environment]::NewLine)
$guidePath = "$root/00-START-HERE.txt"
if ((Test-Path -LiteralPath $zip) -or (Test-Path -LiteralPath $guidePath)) { throw 'Require a fresh kit directory.' }
[IO.File]::WriteAllText($guidePath, $guide, [Text.UTF8Encoding]::new($true))
$items = Get-ChildItem -Force -LiteralPath $root -Recurse
foreach ($item in $items) {
    if ($item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        $item.Name -in 'Data','.tmp','.git' -or $item.Extension -in '.pdb','.log','.music','.user','.cs' -or
        ($item.Extension -eq '.exe' -and [IO.Path]::GetRelativePath($root,$item.FullName).Replace('\','/') -notmatch
            '^(C4Check\.exe|(App-A|App-B|Swap)/(Midora\.exe|audio-worker/Midora\.Audio\.Bass\.Worker\.exe))$') -or
        ($item.FullName -match '\\Evidence\\') -or
        ($item.Extension -eq '.zip' -and $item.Name -notin 'Current.zip','C2.zip')) { throw "Unexpected file: $item" }
}
[IO.Compression.ZipFile]::CreateFromDirectory($root,$zip,[IO.Compression.CompressionLevel]::Optimal,$true)
$test = "$folder/rehearsal"
[IO.Compression.ZipFile]::ExtractToDirectory($zip,$test)
$run = "$test/C4-VM-Verification"
foreach ($item in $items.Where({ -not $_.PSIsContainer })) {
    $path = [IO.Path]::GetRelativePath($root, $item.FullName)
    if ((Get-FileHash -LiteralPath "$run/$path").Hash -ne (Get-FileHash -LiteralPath $item.FullName).Hash) {
        throw "Extraction mismatch: $path"
    }
}
Write-Host "Verified package contents: $($items.Where({-not $_.PSIsContainer}).Count) files"
function Test-Tool([string] $mode) {
    dotnet "$run/C4Check.dll" $mode
    if ($LASTEXITCODE) { throw "C4Check $mode failed" }
}
Test-Tool 'check'
# Known, disposable, non-user data in the extracted rehearsal tree.
$sentinels = 'Data/Preferences','Data/SharedClipboard','.tmp/SessionContent'
foreach ($area in $sentinels) {
    $null = [IO.Directory]::CreateDirectory("$run/Swap/$area")
    [IO.File]::WriteAllBytes("$run/Swap/$area/keep.bin",[byte[]](1,7,8))
}
Test-Tool 'current'
Test-Tool 'old'
foreach ($area in $sentinels) {
    if (([IO.File]::ReadAllBytes("$run/Swap/$area/keep.bin") -join ',') -ne '1,7,8') { throw 'Unexpected data change' }
}
@('2','vm-check','3','1','4','CLI only','6','0') | dotnet "$run/C4Check.dll" | Out-Host
if ($LASTEXITCODE) { throw 'CLI failed' }
$results = Get-ChildItem -LiteralPath $run -Filter 'C4-Results*.zip'
$export = [IO.Compression.ZipFile]::OpenRead($results.FullName)
try {
    if ($export.Entries.Count -ne 5) { throw 'Missing results' }
    $logs = foreach ($entry in $export.Entries) {
        if ($entry.FullName -notmatch '^C4-[a-z0-9-]+\.json$') { throw 'Unexpected evidence' }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    }
    if (($logs.Code -join ',') -ne 'CHECK,SWAP-Current,SWAP-C2,SNAP,BASE' -and
        (($logs.Code | Sort-Object) -join ',') -ne 'BASE,CHECK,SNAP,SWAP-C2,SWAP-Current') { throw 'Wrong events' }
    if (@($logs.Installations.Swap.FolderId | Sort-Object -Unique).Count -ne 1) { throw 'Root changed' }
    if ($logs.Where({ $_.Note -eq 'CLI only' -and $_.Code -eq 'BASE' }).Count -ne 1) { throw 'Wrong note' }
} finally { $export.Dispose() }
Write-Host "ZIP OK: $zip $((Get-FileHash -LiteralPath $zip).Hash)"
