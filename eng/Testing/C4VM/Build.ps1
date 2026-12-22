#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Stage)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = (Resolve-Path -LiteralPath "$PSScriptRoot/../../..").Path
$stageDir = (Resolve-Path -LiteralPath $Stage).Path
$ids = Get-Content -LiteralPath "$stageDir/commits.json" -Raw | ConvertFrom-Json
$work = New-Item -ItemType Directory -Path "$stageDir/pack-$([guid]::NewGuid().ToString('N').Substring(0,8))"
$root = "$work/C4-VM-Verification"
Write-Host "Work: $work"
foreach ($name in 'Versions','Projects','Restricted','Samples','Evidence') {
    $null = [IO.Directory]::CreateDirectory("$root/$name")
}
dotnet build "$repo/eng/C4VmCheck" -c Release -p:NuGetAudit=false -m:1 -nr:false -v:q
if ($LASTEXITCODE) { throw 'Check tool build failed' }
$bin = "bin/Release/net10.0-windows/win-x64"
foreach ($suffix in 'exe','dll','runtimeconfig.json','deps.json') {
    [IO.File]::Copy("$repo/eng/C4VmCheck/$bin/C4Check.$suffix","$root/C4Check.$suffix")
}
$probe = "$stageDir/Current/eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll"
foreach ($mode in 'c2','c3') {
    $results = dotnet $probe "--$mode-samples"
    if ($LASTEXITCODE -or $results[0] -notlike 'Verified: *') { throw "Sample generator failed: $mode" }
    $samples = Split-Path $results[0].Substring(10)
    if ($mode -eq 'c2') {
        foreach ($name in 'A','B') { [IO.File]::Copy("$samples/$name.midora","$root/Projects/$name.midora") }
        [IO.File]::Copy("$samples/A.midora","$root/Projects/Lock.midora")
        [IO.File]::Copy("$samples/B.midora","$root/Restricted/Denied.midora")
    } else {
        [IO.File]::Copy("$samples/A-480.midora","$root/Projects/Orbit.midora")
    }
}

[IO.File]::WriteAllText("$root/Samples/silent.sfz",'<region> sample=silent.wav key=60 volume=-144')
$w = [IO.BinaryWriter]::new([IO.File]::Create("$root/Samples/silent.wav"))
try {
    $w.Write('RIFF'.ToCharArray())
    $w.Write(9636)
    $w.Write('WAVEfmt '.ToCharArray())
    $w.Write(16)
    $w.Write([int16]1)
    $w.Write([int16]1)
    $w.Write(48000)
    $w.Write(96000)
    $w.Write([int16]2)
    $w.Write([int16]16)
    $w.Write('data'.ToCharArray())
    $w.Write(9600)
    $w.Write([byte[]]::new(9600))
} finally { $w.Dispose() }
# 30 seconds at the default 120 BPM.
$track = @(0,255,81,3,7,161,32) + @(0,144,60,80,135,64,128,60,0)*30 + @(0,255,47,0)
[IO.File]::WriteAllBytes("$root/Samples/Pulse.mid",[byte[]](@(77,84,104,100,0,0,0,6,0,0,0,1,1,224,77,84,114,107,0,0,1,25)+$track))
foreach ($tag in 'Current','C2') {
    $app = if ($tag -eq 'Current') { "$root/App-A" } else { "$root/Swap" }
    $null = [IO.Directory]::CreateDirectory($app)
    $source = "$stageDir/$tag/src/midora-desktop/Midora.Desktop/$bin"
    foreach ($item in (Get-ChildItem -LiteralPath $source)) {
        if ($item.Name -in 'Data','.tmp') { throw 'Contaminated build' }
        # Schema fixtures differ by revision and are never part of runtime deployments.
        if ($item.Extension -eq '.pdb' -or $item.Name -eq 'Schemas') { continue }
        Copy-Item -LiteralPath $item.FullName -Destination "$app/$($item.Name)" -Recurse
    }
    $null = [IO.Directory]::CreateDirectory("$app/audio-worker")
    foreach ($file in 'Midora.Audio.Bass.Worker.exe','bass.dll','bassmidi.dll','basswasapi.dll','LICENSE','native-manifest.json','THIRD-PARTY-NOTICES.md') {
        [IO.File]::Copy("$stageDir/$tag/worker/$file","$app/audio-worker/$file")
    }
    if (!(Get-Item -LiteralPath "$app/Midora.dll").VersionInfo.ProductVersion.Contains($ids.$tag)) { throw "Wrong version: $tag" }
    # Verify the multi-window entry without opening a window. The C2 default is single-instance.
    $reader = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead("$app/Midora.dll"))
    try {
        $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($reader)
        $token = $reader.PEHeaders.CorHeader.EntryPointTokenOrRelativeVirtualAddress
        $method = $metadata.GetMethodDefinition([Reflection.Metadata.Ecma335.MetadataTokens]::MethodDefinitionHandle($token -band 0xffffff))
        $type = $metadata.GetTypeDefinition($method.GetDeclaringType())
        $entry = "$($metadata.GetString($type.Namespace)).$($metadata.GetString($type.Name)).$($metadata.GetString($method.Name))"
        $expected = if ($tag -eq 'C2') { 'Midora.C2Candidate.Program.Main' } else { 'Midora.Desktop.App.Main' }
        if ($entry -cne $expected) { throw "Wrong entry point for ${tag}: $entry" }
    } finally { $reader.Dispose() }
    Write-Host "Reading samples with $tag"
    dotnet build "$PSScriptRoot/FixtureRead" -c Release --no-incremental -v:q -m:1 -nr:false -p:NuGetAudit=false "-p:VMReferences=$app" -o "$work/read-$tag"
    if ($LASTEXITCODE) { throw 'Failed to build verifier' }
    dotnet "$work/read-$tag/FixtureRead.dll" $app $root
    if ($LASTEXITCODE) { throw 'Open failed' }
    if (Test-Path -LiteralPath "$app/Data") { throw 'Unexpected runtime data' }
    [IO.Compression.ZipFile]::CreateFromDirectory($app,"$root/Versions/$tag.zip")
}
Copy-Item -LiteralPath "$root/App-A" -Destination "$root/App-B" -Recurse
$manifest = [ordered]@{
    Current=$ids.Current
    C2=$ids.C2
    CurrentZip=(Get-FileHash -LiteralPath "$root/Versions/Current.zip").Hash
    C2Zip=(Get-FileHash -LiteralPath "$root/Versions/C2.zip").Hash
    Samples=[ordered]@{}
}
foreach ($file in (Get-ChildItem -LiteralPath "$root/Projects","$root/Samples",$root -File)) {
    $key = [IO.Path]::GetRelativePath($root,$file.FullName).Replace('\','/')
    $manifest.Samples[$key] = (Get-FileHash -LiteralPath $file.FullName).Hash
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath "$root/kit.json" -Encoding utf8
Write-Host "Images ready: $root"
