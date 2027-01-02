#Requires -Version 7.2
# Exercise the comparator itself. No builds, user data, audio or desktop.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$runner = Join-Path $PSScriptRoot 'Compare-BulkEditPerformance.ps1'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$folder = Join-Path $root ('.tmp/BulkEditPerformance/selftest-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $folder
$baseline = Join-Path $folder 'base.json'
$candidate = Join-Path $folder 'candidate.json'
$profile = [ordered]@{
    Schema = 1; Repeat = 3; Complete = $true; OS = 'test'; SDK = 'test'; Runtime = 'test'
    Processor = 'test'; LogicalCores = 1; Suite = 'self-test'
    Runs = @(foreach ($i in 1..3) {
        [ordered]@{
            Group = 'sample'; Count = 8192; Cases = @('warm-note:move','note:move','cc:move')
            Round = $i; Participants = @(@{ RetainedManagedBytes = 1MB; Fixtures = 3; LiveProjects = 0
                LiveDocuments = 0; LiveSessions = 0; RetainedEditCacheBytes = 0 })
            Tree = @{ samples = 1; audioWorkers = 0; peakPrivate = 32MB; peakWorking = 32MB; handles = 1; threads = 1 }
            Rows = @(foreach ($name in 'note:move','cc:move') {
                [ordered]@{
                    Name = $name; Count = 8192; Result = 8192; Selected = 8192; Hash = 'a' * 64
                    ImportedFields = if ($name -eq 'note:move') { 'c' * 64 }
                    DoneMs = 1000; PreparationMs = 100; UndoMs = 1; RedoMs = 1; Allocated = 4MB
                    PeakWorkingBytes = 4MB; PeakResidentBytes = 8MB; PeakSpillBytes = 0; PeakBorrowedPayloadBytes = 0
                }
            })
        }
    })
}
$json = $profile | ConvertTo-Json -Depth 8
$json | Set-Content -LiteralPath $baseline -Encoding utf8NoBOM

function Check([string] $case, [scriptblock] $change, [string] $errorPattern = '', [string] $group = '') {
    $data = $json | ConvertFrom-Json
    & $change $data
    $data | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $candidate -Encoding utf8NoBOM
    $failure = $null
    try {
        & $runner -Baseline $baseline -Candidate $candidate -Group $group -FailOnRegression 6>$null 3>$null
    } catch {
        $failure = $_.Exception.Message
    }
    if (($errorPattern -and !$failure) -or ($failure -and (!$errorPattern -or $failure -notmatch $errorPattern))) {
        throw "Incorrect comparison ($case): expected '$errorPattern', got '$failure'."
    }
    Write-Host "PASS $case"
}

try {
    Check 'identical' {}
    Check 'missing group' {} 'Missing comparison group' 'absent'
    $other = { $extra = $json | ConvertFrom-Json
        foreach ($r in $extra.Runs) { $r.Group = 'other' }
        $args[0].Runs += $extra.Runs
    }
    Check 'different groups without filter' $other 'Different scenario sets'
    Check 'explicit complete group' $other '' 'sample'
    Check 'incomplete filtered group' { $args[0].Runs[1].Rows = @($args[0].Runs[1].Rows[0]) } 'Incomplete' 'sample'
    Check 'one outlier' { $args[0].Runs[0].Rows[0].DoneMs = 5000 }
    Check 'small absolute delta' { foreach ($r in $args[0].Runs) { $r.Rows[1].UndoMs = 5 } }
    Check 'incomplete' { $args[0].Complete = $false } 'Incomplete'
    Check 'case order' { [array]::Reverse($args[0].Runs[1].Rows) } 'reordered'
    Check 'missing row' { $args[0].Runs[1].Rows = @($args[0].Runs[1].Rows[0]) } 'Incomplete'
    Check 'count' { $args[0].Runs[2].Rows[0].Count-- } 'Invalid count'
    Check 'hash' { foreach ($r in $args[0].Runs) { $r.Rows[0].Hash = 'b' * 64 } } 'Different command'
    Check 'new field on legacy case' { foreach ($r in $args[0].Runs) { $r.Rows[1].ImportedFields = 'a' * 64 } }
    Check 'malformed projection' { $args[0].Runs[2].Rows[0].ImportedFields = '' } 'Invalid independent'
    Check 'projection in one run' { $args[0].Runs[1].Rows[0].ImportedFields = 'd' * 64 } 'Inconsistent independent'
    Check 'missing projection' {
        foreach ($r in $args[0].Runs) { $r.Rows[0].PSObject.Properties.Remove('ImportedFields') }
    } 'Missing or different independent'
    Check 'different projection' { foreach ($r in $args[0].Runs) { $r.Rows[0].ImportedFields = 'd' * 64 } } 'Missing or different independent'
    Check 'selection' { $args[0].Runs[2].Rows[1].Selected-- } 'Inconsistent'
    Check 'missing round' { $args[0].Runs = $args[0].Runs[0..1] } 'Incomplete repetitions'
    Check 'lost sample' { $args[0].Runs[0].Participants = @() } 'Inconsistent retention'
    Check 'missing metric' { foreach ($r in $args[0].Runs) { $r.Participants = @() } } 'Missing candidate'
    Check 'wall time' { foreach ($r in $args[0].Runs[0..1]) { $r.Rows[1].DoneMs = 1800 } } 'Potential regressions'
    Check 'memory' { foreach ($r in $args[0].Runs) { $r.Participants[0].RetainedManagedBytes = 30MB } } 'Potential regressions'
    Check 'live owner in one round' { $args[0].Runs[0].Participants[0].LiveDocuments = 1 } 'Potential regressions'
    Check 'stranded cache' { $args[0].Runs[2].Participants[0].RetainedEditCacheBytes = 65536 } 'Potential regressions'
    Check 'lost lifetime counters' {
        foreach ($r in $args[0].Runs) { $r.Participants[0].PSObject.Properties.Remove('Fixtures') }
    } 'Missing candidate lifetime'
} finally {
    foreach ($file in $baseline, $candidate, $folder) {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }
}
