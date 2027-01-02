#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Baseline,
    [Parameter(Mandatory)] [string] $Candidate,
    [string] $Group,
    [switch] $FailOnRegression,
    [ValidateRange(0, 1000)] [double] $TolerancePercent = 20
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Read-Results([string] $file) {
    $data = Get-Content -LiteralPath $file -Raw -Encoding utf8 | ConvertFrom-Json
    if ($data.Schema -ne 1 -or $data.Complete -isnot [bool] -or !$data.Complete -or !$data.Runs.Count -or $data.Repeat -lt 1) {
        throw "Incomplete or incompatible report: $file"
    }
    if ($data.Repeat -lt 3) { Write-Warning "$file : fewer than 3 runs. Treat timings as screening data." }
    $series = @{}
    $retentionGroups = @{}
    $lifetimeGroups = @{}
    $retentionWarnings = [Collections.Generic.List[string]]::new()
    foreach ($run in $data.Runs) {
        if ($Group -and $run.Group -ne $Group) { continue }
        $id = "$($run.Group)/$($run.Count)"
        $expected = foreach ($case in $run.Cases) {
            if ($case.StartsWith('warm-')) { continue }
            $case
            if ($case.Contains(':cross')) { $case.Replace(':cross', ':receive') }
        }
        if ($run.Round -lt 1 -or $run.Round -gt $data.Repeat -or !$run.Rows.Count -or
            ($run.Rows.Name -join ' ') -cne ($expected -join ' ') -or
            $run.Tree.samples -lt 1 -or $run.Tree.audioWorkers -ne 0) {
            throw "Incomplete or reordered group: $id"
        }
        foreach ($sample in $run.Rows) {
            if ($sample.Count -ne $run.Count -or $sample.Hash -cnotmatch '^[0-9a-f]{64}$' -or
                $sample.Result -lt 0 -or $sample.Selected -lt -1) {
                throw "Invalid count or fingerprint: $id/$($sample.Name)"
            }
        }
        $hasRetention = $run.PSObject.Properties['Participants'] -and $run.Participants.Count -gt 0
        if ($retentionGroups.ContainsKey($id) -and $retentionGroups[$id] -ne $hasRetention) {
            throw "Inconsistent retention sample coverage: $id"
        }
        $retentionGroups[$id] = $hasRetention
        if ($hasRetention) {
            $expectedChildren = if ($run.Cases -match ':cross') { 2 } else { 1 }
            if ($run.Participants.Count -ne $expectedChildren) { throw "Missing participant: $id" }
            $retained = 0L
            foreach ($participant in $run.Participants) {
                if ($participant.RetainedManagedBytes -le 0) { throw "Invalid end-of-group sample: $id" }
                $retained += $participant.RetainedManagedBytes
                # A single leaked document matters even when the median heap looks fine.
                # Old schema-1 probes predate these optional lifetime measurements.
                $hasLifetime = $null -ne $participant.PSObject.Properties['Fixtures']
                if ($lifetimeGroups.ContainsKey($id) -and $lifetimeGroups[$id] -ne $hasLifetime) {
                    throw "Incomplete lifetime sample coverage: $id"
                }
                $lifetimeGroups[$id] = $hasLifetime
                if ($hasLifetime) {
                    if ($participant.Fixtures -le 0) { throw "Invalid fixture count: $id" }
                    foreach ($field in 'LiveProjects','LiveSessions','LiveDocuments','RetainedEditCacheBytes') {
                        $value = $participant.$field
                        if ($null -eq $value -or $value -lt 0) { throw "Invalid lifetime counter: $id/$field" }
                        if ($value -gt 0) { $retentionWarnings.Add("$id round $($run.Round): $field=$value after full GC") }
                    }
                }
            }
            $run.Tree | Add-Member -NotePropertyName RetainedManagedBytes -NotePropertyValue $retained
        }
        $rows = @($run.Rows) + [PSCustomObject]@{ Name='Tree'; Hash=''; Result=-1; Selected=-1 }
        foreach ($row in $rows) {
            $key = "$id/$($row.Name)"
            $metadata = "$($run.Cases -join ' ')/$($row.Hash)/$($row.Result)/$($row.Selected)"
            # ORD also records the surviving values without endpoint orders.
            # This supplements the full result hash; it never replaces it.
            $fields = $row.PSObject.Properties['ImportedFields']
            $projection = if ($null -ne $fields) { $fields.Value }
            if ($null -ne $projection -and ($projection -isnot [string] -or $projection -cnotmatch '^[0-9a-f]{64}$')) {
                throw "Invalid independent projection: $key"
            }
            if (!$series.ContainsKey($key)) { $series[$key] = @{ Info = $metadata; Fields = $projection; Samples = @{} } }
            $item = $series[$key]
            if ($item.Fields -cne $projection) { throw "Inconsistent independent projection: $key" }
            if ($item.Info -cne $metadata -or $item.Samples.ContainsKey($run.Round)) { throw "Inconsistent baseline or candidate: $key" }
            $item.Samples[$run.Round] = if ($row.Name -eq 'Tree') { $run.Tree } else { $row }
        }
    }
    if (!$series.Count) { throw "Missing comparison group '$Group': $file" }
    foreach ($entry in $series.Values) {
        if ($entry.Samples.Count -ne $data.Repeat) { throw 'Incomplete repetitions.' }
    }
    return @{ Series = $series; Source = $data; Lifetime = $lifetimeGroups; RetentionWarnings = $retentionWarnings }
}

function Median($samples, [string] $metric) {
    $values = @($samples | ForEach-Object {
        $value = $_.$metric
        if ($null -eq $value -or ![double]::IsFinite([double]$value) -or $value -lt 0) {
            throw "Invalid metric: $metric"
        }
        [double]$value
    } | Sort-Object)
    $last = $values.Length - 1
    return ($values[[Math]::Floor($last / 2)] + $values[[Math]::Ceiling($last / 2)]) / 2
}

if ($Group) { Write-Host "Comparing only the complete group: $Group" }
$before = Read-Results $Baseline
$after = Read-Results $Candidate
foreach ($field in 'OS','LogicalCores','Processor','SDK','Runtime') {
    if (!$before.Source.PSObject.Properties[$field] -or !$after.Source.PSObject.Properties[$field]) {
        Write-Warning "$field unavailable; verify the environment manually."
        continue
    }
    if ($before.Source.$field -ne $after.Source.$field) { Write-Warning "$field differs; timing comparison may not be representative." }
}
if ($before.Series.Count -ne $after.Series.Count) { throw 'Different scenario sets. Match profile and size.' }
$limits = [ordered]@{
    DoneMs = 100; PreparationMs = 100; UndoMs = 40; RedoMs = 40
    Allocated = 16MB; PeakWorkingBytes = 4MB; PeakResidentBytes = 4MB; PeakSpillBytes = 32MB; PeakBorrowedPayloadBytes = 4MB
}
$treeLimits = [ordered]@{ peakWorking = 128MB; peakPrivate = 128MB; handles = 50; threads = 10 }
$regressions = [Collections.Generic.List[string]]::new()
foreach ($id in $before.Lifetime.Keys) {
    if ($before.Lifetime[$id] -and !$after.Lifetime[$id]) { throw "Missing candidate lifetime counters: $id" }
}
foreach ($line in $after.RetentionWarnings) {
    $regressions.Add($line)
    Write-Warning $line
}
foreach ($key in ($before.Series.Keys | Sort-Object)) {
    $left = $before.Series[$key]
    $right = $after.Series[$key]
    if (!$right -or $left.Info -cne $right.Info) { throw "Different command order, size, result, selection or change ranges: $key" }
    if ($null -ne $left.Fields -and $left.Fields -cne $right.Fields) {
        throw "Missing or different independent projection: $key"
    }
    $metrics = $limits
    if ($key.EndsWith('/Tree')) {
        $metrics = [ordered]@{} + $treeLimits
        if (@($left.Samples.Values)[0].PSObject.Properties['RetainedManagedBytes']) {
            if (!@($right.Samples.Values)[0].PSObject.Properties['RetainedManagedBytes']) {
                throw "Missing candidate retention sample: $key"
            }
            $metrics['RetainedManagedBytes'] = 16MB
        } else {
            Write-Warning "$key : no baseline for managed retention."
        }
    } elseif ($key.StartsWith('9KX2/', [StringComparison]::OrdinalIgnoreCase)) {
        $metrics = $limits + [ordered]@{ ImportMs = 100; SessionMs = 100; SelectMs = 100 }
    }
    foreach ($metric in $metrics.Keys) {
        $a = Median $left.Samples.Values $metric
        $b = Median $right.Samples.Values $metric
        $delta = if ($a -gt 0) { '{0:+0.0;-0.0;0.0}%' -f (($b / $a - 1) * 100) } else { 'n/a' }
        $line = '{0,-37} {1,-24} {2,12:F1} -> {3,12:F1}  {4,9}' -f $key,$metric,$a,$b,$delta
        if ($b -gt $a * (1 + $TolerancePercent / 100) -and $b - $a -gt $metrics[$metric]) {
            $regressions.Add($line)
            Write-Warning $line
        } elseif ($metric -in 'DoneMs','peakPrivate','peakWorking','RetainedManagedBytes') { Write-Host $line }
    }
}
Write-Host "All result fingerprints match; $($regressions.Count) performance flags."
if ($regressions.Count -and $FailOnRegression) { throw 'Potential regressions: review warnings.' }
