#requires -Version 7.0
[CmdletBinding()]
param([ValidateSet('Debug','Release')][string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$project = 'src/midora-core/Midora.Persistence'
$schemas = "$project/Schemas/Json"

# Do not derive expected values from a checkout under test, or normalize any bytes.
$expected = @{}
$entries = 0
foreach ($v in (1..4) + @('presentation-5')) {
    $file = if ($v -eq 'presentation-5') { 'project-presentation-v5.schema-set.sha256' } else { "midora-json-v$v.schema-set.sha256" }
    $list = Get-Content -LiteralPath "$repo/$schemas/$file"
    if (!$list) { throw "No frozen hashes for V$v." }
    foreach ($line in $list) {
        if ($line -cnotmatch '^([0-9a-f]{64})  ([a-z0-9-]+\.schema\.json)$') {
            throw "Malformed frozen V$v schema entry: $line"
        }
        $name = $Matches[2]
        $hash = $Matches[1]
        if ($expected.ContainsKey($name) -and $expected[$name] -ne $hash) {
            throw "Conflicting hashes for $name."
        }
        $expected[$name] = $hash
        $entries++
    }
}

function Assert-Schemas([string]$Folder, [string]$Label) {
    foreach ($name in $expected.Keys) {
        $actual = (Get-FileHash -LiteralPath "$Folder/$name" -Algorithm SHA256).Hash
        if ($actual -ne $expected[$name]) {
            throw "$Label / $name expected $($expected[$name]), got $actual."
        }
    }
    Write-Output "PASS $Label ($entries entries; $($expected.Count) unique raw SHA-256)"
}

Assert-Schemas "$repo/$schemas" 'source'
foreach ($path in $project, "$project.Tests") {
    Assert-Schemas "$repo/$path/bin/$Configuration/net10.0/Schemas/Json" "$path $Configuration"
}

# Keep every git write inside an isolated empty repository, including when called by a hook.
foreach ($key in 'GIT_DIR','GIT_COMMON_DIR','GIT_WORK_TREE','GIT_INDEX_FILE','GIT_OBJECT_DIRECTORY') {
    if (Test-Path "Env:$key") { throw "Run outside a Git hook (inherited $key)." }
}
$obj = (New-Item -ItemType Directory -Path "$PSScriptRoot/obj" -Force).FullName
$leaf = 'schema-' + [guid]::NewGuid().ToString('N')
$copy = (New-Item -ItemType Directory -Path (Join-Path $obj $leaf)).FullName
function Invoke-SchemaGit {
    & git -C $copy -c core.safecrlf=false @args
    if ($LASTEXITCODE -ne 0) { throw "Isolated git failed: $args" }
}

try {
    Invoke-SchemaGit init --quiet --template=
    if (!(Test-Path -LiteralPath "$copy/.git" -PathType Container)) { throw 'Expected a private test repository.' }
    Copy-Item -LiteralPath "$repo/.gitattributes" -Destination $copy
    $null = New-Item -ItemType Directory -Path "$copy/$schemas" -Force
    foreach ($name in $expected.Keys) {
        Copy-Item -LiteralPath "$repo/$schemas/$name" -Destination "$copy/$schemas"
    }
    Invoke-SchemaGit -c core.autocrlf=true add -f -- .gitattributes $schemas
    foreach ($mode in 'false','true') {
        Invoke-SchemaGit -c core.autocrlf=$mode -c core.eol=lf checkout-index --all "--prefix=checkout-$mode/"
        Assert-Schemas "$copy/checkout-$mode/$schemas" "checkout autocrlf=$mode"
    }
}
finally {
    $target = Get-Item -LiteralPath $copy
    if ($target.Parent.FullName -ne $obj -or $target.Name -ne $leaf -or
        ($target.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected schema test directory.' }
    Remove-Item -LiteralPath $target.FullName -Recurse -Force
}
