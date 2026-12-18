#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Candidate,
    [string] $Baseline,
    [switch] $FailOnRegression,
    [switch] $AsBaseline
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($FailOnRegression -and !$Baseline) { throw 'Specify -Baseline for -FailOnRegression.' }
if ($AsBaseline -and $Baseline) { throw 'Export from one complete report only.' }
$fixture = '948fdddfff2f050c1b4e70f240b6138e5ba10939030a82286e149ddcb93e6249'
$scenarios = @('human','quant','edge','move','sparse','boundary','concurrent','unselected','burst')

function Median([double[]] $values) {
    [Array]::Sort($values)
    $i = $values.Length -shr 1
    if ($values.Length % 2) { return $values[$i] }
    return ($values[$i - 1] + $values[$i]) / 2
}

function Read-Suite([string] $path) {
    $r = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json
    if ($r.Schema -ne 1 -or $r.Suite -ne 'PostEdit' -or $r.Complete -isnot [bool] -or !$r.Complete -or
        $r.Repeat -lt 1 -or $r.Repeat -gt 20 -or $r.Runs.Count -ne ($scenarios.Count * $r.Repeat) -or
        $r.Fixture -ne $fixture) { throw "Incompatible or incomplete post-edit report: $path" }
    $measurements = [ordered]@{}
    $correctness = [ordered]@{}
    $first = $r.Runs[0].Rows[0].data
    function Metric([string] $key, $value) {
        if ($null -eq $value -or $value -is [string] -or $value -is [bool] -or
            ![double]::IsFinite($value) -or [double]$value -lt 0) { throw "Invalid $key" }
        if (!$measurements.Contains($key)) { $measurements[$key] = [Collections.Generic.List[double]]::new() }
        $measurements[$key].Add($value)
    }
    function Check([string] $key, [string] $value) {
        if (!$value -or ($correctness.Contains($key) -and $correctness[$key] -cne $value)) {
            throw "Non-repeatable measurement: $key"
        }
        $correctness[$key] = $value
    }
    $position = 0
    for ($iteration = 1; $iteration -le $r.Repeat; $iteration++) {
        foreach ($mode in $scenarios) {
            $run = $r.Runs[$position++]
            $guard = $run.Guard
            $rows = $run.Rows
            if ($run.Mode -ne $mode -or $run.Iteration -ne $iteration -or $guard.exitCode -ne 0 -or
                $guard.stopReason -or $guard.samples -lt 1 -or $guard.limitBytes -ne 6GB -or $guard.reserveBytes -ne 3GB -or
                $guard.peakTreePrivateBytes -le 0 -or $guard.peakTreeWorkingSetBytes -le 0 -or
                $guard.peakTreePrivateBytes -ge 6GB -or $guard.peakTreeWorkingSetBytes -ge 6GB -or
                $rows[0].stage -ne 'fixture' -or $rows[0].data.sha256 -ne $fixture -or $rows[0].data.mode -ne $mode -or
                $rows[-1].stage -ne 'complete') { throw "Invalid run $mode #$iteration" }
            $stages = @{}
            foreach ($field in 'app','domain','desktop','compiler','presentation','runtime','processors') {
                if (!$first.$field -or $rows[0].data.$field -cne $first.$field) {
                    throw "Mixed build or process environment in $mode #$iteration ($field)"
                }
            }
            $lastRevision = 0
            $lastTime = -1
            foreach ($row in $rows) {
                $d = $row.data
                $stage = $row.stage
                if (($row.ms -isnot [long] -and $row.ms -isnot [int]) -or $row.ms -lt $lastTime) {
                    throw "Invalid time sequence in $mode"
                }
                $lastTime = $row.ms
                if ($stage -eq 'compiled') {
                    $next = if ($d.label -eq 'settled' -and $mode -eq 'burst') { 11 } else { $lastRevision + 1 }
                    if ($d.revision -ne $next -or $d.TotalNoteOnEventCount -le 0 -or
                        $d.TotalEventCount -lt $d.TotalNoteOnEventCount -or $null -eq $d.Fingerprint) {
                        throw "Invalid compilation in $mode"
                    }
                    $lastRevision = $d.revision
                }
                if ($stage -in 'window','query','compiled') { $stage += ".$($d.label)" }
                if ($row.stage -eq 'window') { $stage += ".$($d.span)" }
                if ($stages.ContainsKey($stage)) { throw "Duplicate $mode $stage" }
                $stages[$stage] = $d
            }
            foreach ($stage in 'imported','selected','committed','closed','storage') {
                if (!$stages.ContainsKey($stage)) { throw "Missing $mode $stage" }
            }
            $s = $stages.storage
            if ($stages.imported.Count -ne 1824636 -or $stages.selected.TotalNoteOnEventCount -ne 18000000 -or
                $null -eq $s.PeakWorkingBytes -or $null -eq $s.PeakResidentBytes -or $null -eq $s.PeakSpillBytes -or
                $s.PeakWorkingBytes -gt 64MB -or $s.PeakResidentBytes -gt 64MB -or $s.PeakSpillBytes -gt 16GB -or
                $s.WorkingBytes -ne 0 -or $s.ResidentBytes -ne 0 -or $s.SpillBytes -ne 0 -or $s.BorrowedPayloadBytes -ne 0 -or
                $stages.closed.editCache -ne 0 -or $stages.closed.retained -isnot [array] -or
                $stages.closed.retained.Count -ne 0 -or $stages.closed.watched -lt 5) {
                throw "Resource or fixture failure in $mode #$iteration"
            }
            Metric "$mode.private.MiB" ($guard.peakTreePrivateBytes / 1MB)
            Metric "$mode.ws.MiB" ($guard.peakTreeWorkingSetBytes / 1MB)
            Metric "$mode.staged.MiB" ($s.PeakResidentBytes / 1MB)
            Metric "$mode.work.MiB" ($s.PeakWorkingBytes / 1MB)
            Metric "$mode.spill.MiB" ($s.PeakSpillBytes / 1MB)
            Metric "$mode.commit.ms" $stages.committed.doneMs
            Check "$mode.selection" "$($stages.selected.Count):$($stages.committed.Count):$($stages.committed.selected):$($stages.committed.end)"
            $windows = @()
            $queries = @()
            $compiles = @('edited','undo','redo')
            switch ($mode) {
                { $_ -in 'human','quant' } {
                    foreach ($size in 1024,4096,8192,16384,32768) {
                        $windows += "original.$size", "edited.$size"
                    }
                    $windows += 'undo.8192','redo.8192'
                    $compiles = @()
                    $queries = 'whole','partial','range0','range1','displayFirst','displayRepeat','onsets','overview','selection'
                }
                edge { $windows = 'edited.8192','edited.16384','selected.8192'; $queries = @('overview') }
                boundary { $compiles = 'edited','boundary0','remove0','boundary1','remove1','undo','redo' }
                { $_ -in 'concurrent','unselected' } {
                    $windows = 'warm.1024','edited.8192'
                    $queries = @('overview')
                    if ($stages.concurrency.overlapMs -le 0) { throw "Missing compiler/view overlap in $mode" }
                }
                burst {
                    $windows = @('reference.8192')
                    $compiles = 'edited','settled','undo','redo'
                    if ($stages.burst.revisions -ne 11) { throw 'Incomplete burst' }
                    Metric "$mode.settled.ms" $stages.burst.settle
                    Check "$mode.overview" $stages.burst.overviewSha
                }
            }
            if ($mode -in 'edge','concurrent') {
                if ($stages.selection.Count -ne $stages.committed.selected) { throw "Unresolved selection in $mode" }
                Metric "$mode.selection.ms" $stages.selection.elapsed
            }
            $compiled = @($rows | Where-Object stage -eq compiled)
            if (@($rows | Where-Object stage -eq window).Count -ne $windows.Count -or
                $compiled.Count -ne $compiles.Count -or
                @($rows | Where-Object stage -eq query).Count -ne $queries.Count) { throw "Wrong stage count in $mode" }
            foreach ($label in $windows) {
                $w = $stages["window.$label"]
                if ($w.cacheBytes -le 0 -or $w.cacheBytes -gt 256MB -or $w.elapsed -lt $w.notes -or $w.elapsed -lt $w.velocity -or
                    $w.noteHash -notmatch '^[A-F0-9]{64}$' -or $w.velocityHash -notmatch '^[A-F0-9]{64}$') {
                    throw "Invalid frame $mode.$label"
                }
                Check "$mode.$label.pixels" "$($w.noteHash):$($w.velocityHash)"
                Metric "$mode.$label.notes.ms" $w.notes
                Metric "$mode.$label.velocity.ms" $w.velocity
                Metric "$mode.$label.settled.ms" $w.elapsed
                Metric "$mode.$label.alloc.MiB" ($w.allocated / 1MB)
            }
            for ($i = 0; $i -lt $compiles.Count; $i++) {
                $label = $compiles[$i]
                if ($compiled[$i].data.label -cne $label) { throw "Invalid compilation order in $mode" }
                $c = $stages["compiled.$label"]
                Metric "$mode.$label.compile.ms" $c.elapsed
                Check "$mode.$label.canonical" "$($c.Fingerprint):$($c.TotalEventCount):$($c.TotalNoteOnEventCount)"
            }
            foreach ($label in $queries) {
                $q = $stages["query.$label"]
                if ($label -eq 'overview' -and $q.result -notmatch '^[A-F0-9]{64}$') { throw "Missing overview in $mode" }
                Check "$mode.$label.value" $q.result
                Metric "$mode.$label.ms" $q.elapsed
                if ($label -in 'overview','selection' -and $mode -in 'human','quant') {
                    Metric "$mode.$label.alloc.MiB" ($q.allocated / 1MB)
                }
            }
            if ($mode -in 'human','quant') {
                if ($correctness["$mode.original.8192.pixels"] -cne $correctness["$mode.undo.8192.pixels"] -or
                    $correctness["$mode.edited.8192.pixels"] -cne $correctness["$mode.redo.8192.pixels"]) {
                    throw "Stale frames in $mode"
                }
            }
        }
    }
    if ($correctness['burst.reference.8192.pixels'] -cne $correctness['concurrent.edited.8192.pixels'] -or
        $correctness['concurrent.edited.8192.pixels'] -ceq $correctness['unselected.edited.8192.pixels'] -or
        $correctness['burst.overview'] -cne $correctness['concurrent.overview.value'] -or
        $correctness['unselected.overview.value'] -cne $correctness['concurrent.overview.value']) {
        throw 'Selected, unselected or burst projection mismatch'
    }
    $medians = [ordered]@{}
    foreach ($key in $measurements.Keys) {
        $values = $measurements[$key]
        if ($values.Count -ne $r.Repeat) { throw "Missing repetitions: $key" }
        $medians[$key] = Median $values.ToArray()
    }
    return [ordered]@{ Schema = 1; Suite = 'PostEdit-Median'; Fixture = $fixture; Repeats = $r.Repeat
        ParentCommit = $r.Commit; SDK = $r.SDK; OS = $r.OS; Cpu = $r.Processor; LogicalCores = $r.LogicalCores
        Product = $r.Product; ProbeSha256 = $r.ProbeSha256; Measures = $medians; Checks = $correctness }
}

$new = Read-Suite $Candidate
if ($AsBaseline) { return $new }
$old = if ($Baseline) {
    $reference = Get-Content -Raw -LiteralPath $Baseline | ConvertFrom-Json -AsHashtable
    if ($reference.Suite -ne 'PostEdit-Median') { Read-Suite $Baseline }
    else {
        if ($reference.Schema -ne 1 -or $reference.Fixture -ne $fixture -or $reference.Repeats -lt 1 -or
            $reference.Measures.Count -ne $new.Measures.Count -or $reference.Checks.Count -ne $new.Checks.Count) {
            throw 'Incompatible PostEdit reference'
        }
        foreach ($key in $new.Measures.Keys) {
            $value = $reference.Measures[$key]
            if (!$reference.Measures.Contains($key) -or $null -eq $value -or $value -is [string] -or
                $value -is [bool] -or ![double]::IsFinite($value) -or $value -lt 0) { throw "Invalid reference: $key" }
        }
        $reference
    }
} else { $null }
if ($old) {
    if ($old.Cpu -ne $new.Cpu) { Write-Warning 'Different CPUs; do not infer a code regression from these times.' }
    if ($old.Repeats -lt 3 -or $new.Repeats -lt 3) { Write-Warning 'Single-run signals need repeat measurements.' }
    foreach ($key in $new.Checks.Keys) {
        if (!$old.Checks.Contains($key) -or $old.Checks[$key] -cne $new.Checks[$key]) {
            throw "Output changed: $key"
        }
    }
}
$summary = foreach ($key in $new.Measures.Keys) {
    $limit = switch -Regex ($key) {
        '^(human|quant)\.edited\.8192\.(notes|velocity)\.ms$' { 350 }
        '^(human|quant)\.edited\.16384\.(notes|velocity)\.ms$' { 600 }
        '^boundary\.boundary1\.compile\.ms$' { 300 }
        '^concurrent\.edited\.compile\.ms$' { 1000 }
        default { 0 }
    }
    $value = $new.Measures[$key]
    $ref = if ($old) { $old.Measures[$key] } else { $null }
    $minimum = if ($key.EndsWith('.MiB')) { 96 } else { 100 }
    $flag = if ($limit -gt 0 -and $value -gt $limit) { 'Target' }
        elseif ($old -and $value -gt $ref * 1.3 -and $value -gt $ref + $minimum) { 'Review' }
        else { '' }
    [pscustomobject]@{
        Metric = $key; Median = [math]::Round($value,2)
        Reference = if ($old) { [math]::Round($ref,2) }
        Limit = if ($limit -gt 0) { $limit }
        Flag = $flag
    }
}
$issues = @($summary | Where-Object Flag)
$summary | Where-Object { $_.Flag -or $_.Limit -or $_.Metric -match '\.(selection|overview|commit|private)\.(ms|MiB)$' } | Format-Table -AutoSize
Write-Host "$($new.Checks.Count) outputs verified, $($summary.Count) metrics, $($issues.Count) signals to review."
if ($issues.Count -gt 0 -and $FailOnRegression) { throw 'Post-edit performance signal(s) exceeded the threshold.' }
