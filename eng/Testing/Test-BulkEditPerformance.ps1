#Requires -Version 7.2
<#
.SYNOPSIS
Offline, guarded Release micro/macro benchmarks. No desktop, audio or system clipboard.
.EXAMPLE
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite Full -Repeat 3
#>
[CmdletBinding()]
param(
    [ValidateSet('Quick','Full','P3','P4','P5','CC','Extras','P1P2','Controls','Partial','SplitCurve','9KX2','PostEdit','SegmentPreview','PointPaste')]
    [string] $Suite = 'Quick',
    [ValidateRange(4097, 1000000)] [int] $Count = 1000000,
    [ValidateRange(1, 20)] [int] $Repeat = 1,
    [string] $Baseline,
    [string] $Midi,
    [switch] $StableJit,
    [switch] $FailOnRegression,
    [switch] $NoBuild
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use Windows x64.' }
if ($FailOnRegression -and !$Baseline) { throw 'Specify -Baseline for -FailOnRegression.' }
if ($StableJit -and $Suite -ne 'SegmentPreview') { throw '-StableJit is only available for SegmentPreview.' }
if ($Suite -eq 'SegmentPreview') {
    if ($Midi -or $PSBoundParameters.ContainsKey('Count')) { throw 'SegmentPreview generates fixed SMF fixtures.' }
    & (Join-Path $PSScriptRoot 'Test-SegmentPreviewPerformance.ps1') -Repeat $Repeat -Baseline $Baseline `
        -NoBuild:$NoBuild -FailOnRegression:$FailOnRegression -StableJit:$StableJit
    return
}
if ($Suite -eq 'PostEdit') {
    if (!$Midi -or $PSBoundParameters.ContainsKey('Count')) { throw 'PostEdit uses -Midi and fixed selection sizes.' }
    & (Join-Path $PSScriptRoot 'Test-PostEditPerformance.ps1') -Midi $Midi -Repeat $Repeat -Baseline $Baseline `
        -NoBuild:$NoBuild -FailOnRegression:$FailOnRegression
    return
}
if ($Suite -eq 'Quick' -and !$PSBoundParameters.ContainsKey('Count')) { $Count = 8192 }
if ($Suite -eq 'SplitCurve' -and $PSBoundParameters.ContainsKey('Count')) { throw 'SplitCurve has fixed sizes.' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if ($Baseline) { $Baseline = (Resolve-Path -LiteralPath $Baseline).Path }
if ($Suite -eq '9KX2') {
    if (!$Midi) { throw 'The 9KX2 suite requires -Midi <path to exact sample>.' }
    $Midi = (Resolve-Path -LiteralPath $Midi).Path
} elseif ($Midi) { throw 'Use -Midi only with -Suite 9KX2.' }
$plans = [ordered]@{
    Quick = 'warm-note:quant warm-cc:quant note:quant cc:quant note:human note:split cc:collapse note:right note:move cc:move note:cross cc:cross cc:crossreplace logical:quant template:move'
    P3 = 'warm-note:quant warm-cc:quant note:quant cc:quant note:human cc:collapse'
    P4 = 'warm-note:split note:split'
    P5 = 'warm-note:move warm-cc:move note:move cc:move note:right note:props cc:props note:flip note:delete cc:delete note:join'
    CC = 'warm-cc:cross cc:cross cc:crossreplace cc:crosscut cc:same cc:local'
    Extras = 'warm-note:scale warm-cc:scale note:scale cc:scale note:vflip note:transpose note:left note:batch cc:batch cc:flip note:duplicate cc:duplicate'
    P1P2 = 'warm-note:cross note:cross note:local note:same dense-cc:cross sparse-cc:cross'
    Controls = 'warm-logical:move logical:move logical:quant parameter:move parameter:quant template:move template:quant template-cc:move template-cc:quant logical:delete parameter:delete template:delete template-cc:delete'
    Partial = 'warm-partial-note:move warm-partial-cc:move partial-note:move partial-cc:move partial-note:split'
}
$groups = switch ($Suite) {
    Full { $plans.Keys | Where-Object { $_ -ne 'Quick' } }
    SplitCurve { 'P4' }
    default { $Suite }
}
if ($Suite -eq '9KX2') { $plans['9KX2'] = 'warm-note:quant 9kx2:quant 9kx2:human' }
if ($Suite -eq 'PointPaste') { $plans['PointPaste'] = 'warm-point-cc:cross point-cc:cross point-cc:crossreplace point-bend:cross' }
$sizes = if ($Suite -eq 'SplitCurve') { 100000, 200000, 400000, 1000000 } else { $Count }

function Read-Tree([string] $line) {
    $tree = [ordered]@{}
    foreach ($pair in $line.Split(' ')) {
        $key, $value = $pair.Split('=')
        $tree[$key] = [long] $value
    }
    if ($tree.samples -lt 1 -or $tree.audioWorkers -ne 0) { throw "Invalid tree: $line" }
    return $tree
}

Push-Location $root
try {
    $assembly = 'eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll'
    if (!$NoBuild) {
        dotnet build eng/CoordinationProbe -c Release -m:1 -nr:false -v:q
        if ($LASTEXITCODE -ne 0) { throw 'Probe build failed.' }
    }
    $guard = & dotnet $assembly --music-guard 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -or $guard -notmatch 'PASS guard stopped' -or $guard -notmatch 'Tree budget exceeded') {
        throw "Memory guard not verified: $guard"
    }
    $stamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff')
    $directory = Join-Path $root ".tmp/BulkEditPerformance/$stamp-$([Guid]::NewGuid().ToString('N').Substring(0,8))"
    $null = New-Item -ItemType Directory -Path $directory
    $resultPath = Join-Path $directory 'results.json'
    $application = Join-Path (Split-Path $assembly) 'Midora.Application.dll'
    $runs = [Collections.Generic.List[object]]::new()
    $report = [ordered]@{
        Schema = 1
        Complete = $false
        StartedUtc = [DateTime]::UtcNow.ToString('o')
        Commit = (git rev-parse HEAD)
        Changed = @(git status --porcelain -- src eng)
        SDK = (dotnet --version)
        Runtime = $null
        OS = [Environment]::OSVersion.VersionString
        Processor = $env:PROCESSOR_IDENTIFIER
        LogicalCores = [Environment]::ProcessorCount
        Built = !$NoBuild
        ProbeSha256 = (Get-FileHash -LiteralPath $assembly).Hash
        ApplicationSha256 = (Get-FileHash -LiteralPath $application).Hash
        Suite = $Suite
        Repeat = $Repeat
        Runs = $runs
    }
    Write-Host "Guard verified. Results: $resultPath"
    # Always create a new output path. An interrupted run is never a valid baseline.
    function Save-Report { $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $resultPath -Encoding utf8NoBOM }
    Save-Report
    $signatures = @{}
    for ($round = 1; $round -le $Repeat; ++$round) {
        foreach ($group in $groups) {
            foreach ($n in $sizes) {
                $cases = $plans[$group].Split(' ')
                $expected = foreach ($scenario in $cases) {
                    if ($scenario.StartsWith('warm-')) { continue }
                    $scenario
                    if ($scenario.Contains(':cross')) { $scenario.Replace(':cross', ':receive') }
                }
                Write-Host "Round $round/$Repeat : $group x $n"
                $rows = [Collections.Generic.List[object]]::new()
                $log = Join-Path $directory "$round-$group-$n.log"
                $tree = $null
                $retention = [Collections.Generic.List[object]]::new()
                $clock = [Diagnostics.Stopwatch]::StartNew()
                $fixture = @()
                if ($Suite -eq '9KX2') { $fixture = @('--9kx2', $Midi) }
                & dotnet $assembly --bulk $n @fixture @cases 2>&1 | ForEach-Object {
                    $line = $_.ToString()
                    Add-Content -LiteralPath $log -Value $line -Encoding utf8NoBOM
                    if ($line.StartsWith('BULK ')) {
                        $row = ConvertFrom-Json -InputObject $line.Substring(5)
                        $rows.Add($row)
                        Write-Host ('  {0,-23} {1,11:F1} ms   Undo {2,8:F1} ms   Redo {3,8:F1} ms   {4}' -f
                            $row.Name, $row.DoneMs, $row.UndoMs, $row.RedoMs, $row.Hash.Substring(0,10))
                    } elseif ($line.StartsWith('samples=')) { $tree = Read-Tree $line }
                    elseif ($line.StartsWith('RETAINED ')) {
                        $sample = ConvertFrom-Json -InputObject $line.Substring(9)
                        $retention.Add($sample)
                        Write-Host ('  Participant {0}: end heap {1:F1} MiB, after GC {2:F1} MiB' -f
                            ($retention.Count - 1), ($sample.NaturalManagedBytes / 1MB), ($sample.RetainedManagedBytes / 1MB))
                        if ($sample.PSObject.Properties['Fixtures'] -and
                            ($sample.LiveProjects -or $sample.LiveSessions -or $sample.LiveDocuments -or $sample.RetainedEditCacheBytes)) {
                            Write-Warning "Check post-GC fixtures or edit page cache in $log"
                        }
                    }
                    elseif ($line.StartsWith('runtime=')) { $report.Runtime = $line.Substring(8) }
                    elseif (!$line.StartsWith('WARM ')) { Write-Host $line }
                }
                if ($LASTEXITCODE -ne 0 -or !$tree -or ($rows.Name -join ' ') -cne ($expected -join ' ')) {
                    throw "Probe incomplete/failed. See $log"
                }
                foreach ($row in $rows) {
                    $key = "$group/$n/$($row.Name)"
                    $value = "$($row.Hash)/$($row.Result)/$($row.Selected)"
                    if ($row.Count -ne $n -or ($signatures.ContainsKey($key) -and $signatures[$key] -cne $value)) {
                        throw "Wrong count or nondeterministic result: $key"
                    }
                    $signatures[$key] = $value
                }
                $expectedParticipants = if ($cases -match ':cross') { 2 } else { 1 }
                if ($retention.Count -ne $expectedParticipants) {
                    if (!$NoBuild -or $retention.Count) { throw "Missing retention sample: $log" }
                    Write-Warning 'Probe predates end-of-group retention samples. Rebuild for memory diagnostics.'
                }
                $runs.Add([ordered]@{ Round = $round; Group = $group; Count = $n; Cases = $cases; Tree = $tree
                    Rows = $rows; WallMs = $clock.Elapsed.TotalMilliseconds; Participants = $retention })
                Save-Report
            }
        }
    }
    $report.Complete = $true
    Save-Report
    if ($Baseline) {
        # A single suite can reuse its full-size reference within a Full run.
        # Never silently take the intersection for Full or a scale curve.
        $options = @{}
        if ($Suite -notin 'Full','Quick','SplitCurve','9KX2') { $options.Group = $Suite }
        & (Join-Path $PSScriptRoot 'Compare-BulkEditPerformance.ps1') -Baseline $Baseline -Candidate $resultPath -FailOnRegression:$FailOnRegression @options
    }
} finally { Pop-Location }
