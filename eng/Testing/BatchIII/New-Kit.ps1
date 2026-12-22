#requires -Version 7.0
[CmdletBinding()]
param([string]$Destination = 'outputs\Batch-III-Skydive-v2')

$ErrorActionPreference = 'Stop'
$base = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).ProviderPath
$root = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Destination, $base))
$zip = "$root.zip"
if ((Test-Path -LiteralPath $root) -or (Test-Path -LiteralPath $zip)) {
    throw "Choose a new destination. Existing results will not be replaced: $root"
}
if (!$root.StartsWith(($base + '\outputs\'), [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use a new folder inside the repository outputs directory.'
}
function Invoke-DotNet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed ($LASTEXITCODE)" }
}
Push-Location $base
try {
    $build = @('-c','Release','-m:2','-nr:false','--no-restore','-v:q')
    $runner = Join-Path $PSScriptRoot 'Runner\Midora.UAT.csproj'
    Invoke-DotNet restore $runner '--locked-mode' '-v:q'
    Invoke-DotNet build $runner @build
    $scratch = Join-Path $base ('.tmp\batch-iii-build-' + [Guid]::NewGuid().ToString('N'))
    $samples = Join-Path $root 'Samples'
    Invoke-DotNet build eng/CoordinationProbe @build
    Invoke-DotNet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --batch-iii-samples $samples
    $after = Join-Path $PSScriptRoot 'KitCheck.targets'
    Invoke-DotNet test src/midora-desktop/Midora.Desktop.Tests @build "-p:CustomAfterMicrosoftCommonTargets=$after" -e "MIDORA_UAT_ROOT=$samples" -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter 'FullyQualifiedName~BatchIIIKitCheck' --logger 'console;verbosity=minimal'
    Invoke-DotNet build src/midora-desktop/Midora.Desktop @build -o $scratch
    $app = (New-Item -ItemType Directory -Path (Join-Path $root 'App')).FullName
    $runnerOutput = Join-Path $PSScriptRoot 'Runner\bin\Release\net10.0-windows\win-x64'
    foreach ($suffix in 'exe','dll','runtimeconfig.json','deps.json') {
        Copy-Item -LiteralPath "$runnerOutput\Midora.UAT.$suffix" -Destination $root
    }
    # Only fresh build output. No BASS binaries, user settings, session or shared music data.
    foreach ($file in Get-ChildItem -LiteralPath $scratch -Recurse -File) {
        $relative = [IO.Path]::GetRelativePath($scratch, $file.FullName)
        if ($relative -notmatch '^(Midora\.(exe|deps\.json|runtimeconfig\.json)|[^\\]+\.dll|LICENSE|THIRD-PARTY-NOTICES.md|licenses\\.*\.txt|[a-zA-Z-]+\\[^\\]+\.resources\.dll)$') { continue }
        $out = Join-Path $app $relative
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($out))
        Copy-Item -LiteralPath $file.FullName -Destination $out
    }
    foreach ($name in 'Midora.exe','Midora.dll','Midora.deps.json','Midora.runtimeconfig.json','LICENSE','THIRD-PARTY-NOTICES.md','licenses') {
        if (!(Test-Path -LiteralPath (Join-Path $app $name))) { throw "Missing $name" }
    }
    $cases = Get-Content -Raw -LiteralPath "$PSScriptRoot\Cards.json" -Encoding utf8 | ConvertFrom-Json
    if (($cases.id | Sort-Object -Unique).Count -ne $cases.Count) { throw 'Duplicate step id' }
    foreach ($uat in '05.a','05.b','05.c','05.d','05.e','06.a','06.b','06.c','06.d','06.e') {
        if (!($cases.id -like "$uat.*")) { throw "Missing $uat" }
    }
    foreach ($item in $cases) {
        $used = @($item.file) + @([regex]::Matches($item.steps,'\{([^{}]+)\}') | ForEach-Object { $_.Groups[1].Value })
        foreach ($sample in $used) {
            if ($sample -notmatch '^0[56][a-e]-[A-Za-z]+$' -or !(Test-Path -LiteralPath "$samples\$sample.midora")) {
                throw "Missing project for step $($item.id): $sample"
            }
        }
    }
    $desktop = (Get-FileHash "$app\Midora.dll" -Algorithm SHA256).Hash.Substring(0,12)
    $hashes = [ordered]@{}
    foreach ($sample in Get-ChildItem -LiteralPath $samples -Filter '*.midora' -File | Sort-Object Name) {
        $hashes[$sample.BaseName] = (Get-FileHash -LiteralPath $sample.FullName).Hash
    }
    $queue = [ordered]@{
        build = $desktop
        cards = @($cases | Select-Object id,title,file,steps)
        samples = $hashes
    }
    $queue | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath "$root\Queue.json" -Encoding utf8
    Invoke-DotNet "$root\Midora.UAT.dll" --verify-kit
    $payload = ($cases | ConvertTo-Json -Depth 5 -Compress).Replace('<','\u003c')
    $html = Get-Content -Raw -LiteralPath "$PSScriptRoot\Start.html" -Encoding utf8
    $page = $html.Replace('/*CARDS*/[]', $payload).Replace('@@BUILD@@',$desktop)
    $page | Set-Content -LiteralPath "$root\Review.html" -Encoding utf8
    Copy-Item -LiteralPath "$PSScriptRoot\使用说明.txt" -Destination $root
    if ((Test-Path -LiteralPath "$root\Results") -or (Test-Path -LiteralPath "$app\Data") -or
        (Test-Path -LiteralPath "$app\.tmp")) { throw 'Refusing to pack a directory in use.' }
    $files = Get-ChildItem -LiteralPath $root -File -Recurse | Sort-Object FullName
    $records = foreach ($file in $files) {
        '{0}  {1}' -f (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash, [IO.Path]::GetRelativePath($root,$file.FullName)
    }
    $records | Set-Content -LiteralPath "$root\SHA256SUMS.txt" -Encoding utf8
    [IO.Compression.ZipFile]::CreateFromDirectory($root, $zip, [IO.Compression.CompressionLevel]::Optimal, $true, [Text.Encoding]::UTF8)
    Write-Host "Built $zip ($($cases.Count) checks; Midora.dll $desktop)"
}
finally { Pop-Location }
