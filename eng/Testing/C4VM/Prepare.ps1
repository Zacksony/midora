#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string] $BassNativeDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = (Resolve-Path -LiteralPath "$PSScriptRoot/../../..").Path
$native = (Resolve-Path -LiteralPath $BassNativeDirectory).Path
& "$repo/src/midora-audio/Test-BassNative.ps1" -Directory $native -Architecture win-x64
$tmp = [IO.Directory]::CreateDirectory("$repo/.tmp")
if ($tmp.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected temp root' }
$job = New-Item -ItemType Directory -Path (Join-Path $tmp.FullName ('vm-' + [guid]::NewGuid().ToString('N').Substring(0,12)))
Write-Host "Stage: $($job.FullName)"
$versions = [ordered]@{Current=(git -C $repo rev-parse HEAD); C2='5aae1e29a93823d48e7d7261148644fc007baa79'}
if ($LASTEXITCODE) { throw 'Git checkout required' }
$versions | ConvertTo-Json | Set-Content -LiteralPath "$job/commits.json" -Encoding utf8
foreach ($tag in $versions.Keys) {
    $sha = $versions[$tag]
    $dir = Join-Path $job.FullName $tag
    $archive = "$dir.zip"
    [string[]]$extra = if ($tag -eq 'C2') { 'eng/C2Candidate/Program.cs' } else {
        'eng/CoordinationProbe','eng/Midora.ProductIcon.targets','eng/Pack-ProductIcon.ps1'
    }
    git -C $repo archive --format zip -o $archive $sha -- Directory.Build.props global.json LICENSE THIRD-PARTY-NOTICES.md eng/Version.props src @extra
    if ($LASTEXITCODE) { throw "Archive: $tag" }
    [IO.Compression.ZipFile]::ExtractToDirectory($archive,$dir)
    # Only copy LFS objects whose bytes match the committed pointers.
    foreach ($file in (git -C $repo ls-tree -r --name-only $sha -- assets)) {
        $oid = git -C $repo show "$($sha):$file" | Select-String '^oid sha256:([a-f0-9]{64})$'
        if (!$oid -or (Get-FileHash -LiteralPath "$repo/$file").Hash -ne $oid.Matches[0].Groups[1].Value) { throw "LFS mismatch: $file" }
        $null = [IO.Directory]::CreateDirectory((Split-Path "$dir/$file"))
        [IO.File]::Copy("$repo/$file","$dir/$file")
    }
    Push-Location -LiteralPath $dir
    try {
        $desktop = 'src/midora-desktop/Midora.Desktop'
        $targets = @($desktop, 'src/midora-audio/Midora.Audio.Bass.Worker')
        if ($tag -eq 'Current') { $targets += 'eng/CoordinationProbe' }
        foreach ($target in $targets) {
            $isWorker = $target.EndsWith('.Worker')
            $rid = if ($isWorker) { @('-r', 'win-x64') } else { @() }
            & dotnet restore $target --locked-mode -p:NuGetAudit=false -v:q @rid
            if ($LASTEXITCODE) { throw "Restore: $tag $target" }
            $options = @($target,'-c','Release','--no-restore','-m:1','-nr:false','-v:q',"-p:SourceRevisionId=$sha")
            if ($isWorker) {
                & dotnet publish @options @rid "-p:BassNativeDirectory=$native" -o "$dir/worker"
            } else {
                if ($tag -eq 'C2' -and $target -eq $desktop) {
                    $options += "-p:DirectoryBuildTargetsPath=$PSScriptRoot/C2Startup.targets"
                }
                & dotnet build @options
            }
            if ($LASTEXITCODE) { throw "Build: $tag $target" }
        }
    } finally { Pop-Location }
}
Write-Host "Ready: $($job.FullName)"
