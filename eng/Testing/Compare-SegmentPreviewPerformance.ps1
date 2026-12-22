#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Candidate,
    [string] $Baseline,
    [switch] $FailOnRegression
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($FailOnRegression -and !$Baseline) { throw 'Specify -Baseline to gate performance.' }
$cases = @('warmup','notes','single','flat','mixed','events','paged','navigation','strip')
$steps = @('cold','pan','back','out','all','smaller','again','original','in','back2')
$spans = @{ cold=15360; pan=15360; back=15360; out=49152; all=61440; smaller=122880; again=49152; original=15360; in=8192; back2=15360 }
$points = @{ warmup=64; notes=0; single=1; flat=2048; mixed=2048; events=2048; paged=8192; navigation=2048; strip=2048 }
$fixture = '35E28E281BDA032B58B21875A6E9BB56F37D0DA6A3C20C9E2A5467A10A6E20F7'

function Read-PreviewReport([string] $file) {
    $report = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json -Depth 20
    if ($report.Schema -ne 1 -or $report.Suite -ne 'SegmentPreview' -or $report.Complete -ne $true -or
        $report.Fixture -ne $fixture -or $report.Repeat -lt 1 -or $report.Runs.Count -ne $report.Repeat) {
        throw "Incomplete or incompatible preview report: $file"
    }
    $samples = @{}
    $images = @{}
    function Record([string] $key, $number) {
        if ($number -isnot [ValueType] -or $number -is [bool] -or ![double]::IsFinite($number) -or $number -lt 0) {
            throw "Bad measurement $key"
        }
        if (!$samples.ContainsKey($key)) { $samples[$key] = [Collections.Generic.List[double]]::new() }
        $samples[$key].Add($number)
    }
    function Check-Sha([string] $key, [string] $hash) {
        if ($hash -notmatch '^[0-9A-F]{64}$' -or ($images.ContainsKey($key) -and $images[$key] -ne $hash)) {
            throw "Missing or unstable input/pixels: $key"
        }
        $images[$key] = $hash
    }
    $iteration = 0
    foreach ($run in $report.Runs) {
        $iteration++
        if ($run.Iteration -ne $iteration -or $run.Mode -ne 'preview' -or $run.Guard.exitCode -ne 0 -or $run.Guard.stopReason -or
            $run.Guard.samples -le 0 -or $run.Guard.limitBytes -ne 6GB -or $run.Guard.reserveBytes -ne 3GB -or
            $run.Rows[0].stage -ne 'environment' -or $run.Rows[-1].stage -ne 'complete') { throw "Incomplete iteration $iteration" }
        Record 'guard.private' $run.Guard.peakTreePrivateBytes
        Record 'guard.working' $run.Guard.peakTreeWorkingSetBytes
        $i = 1
        foreach ($name in $cases) {
            $inputRow = $run.Rows[$i++]
            if ($inputRow.stage -ne 'input' -or $inputRow.data.scenario -ne $name -or
                $inputRow.data.tracks -ne 12 -or $inputRow.data.points -ne $points[$name] -or
                ($name -in 'mixed','navigation','strip' -and $inputRow.data.sha -ne $fixture)) { throw "Bad input $name" }
            Check-Sha "$name.input" $inputRow.data.sha
            $navigation = $name -in 'navigation','strip'
            $stages = if ($navigation) { $steps } else { 'cold' }
            $seen = @{}
            foreach ($step in $stages) {
                $row = $run.Rows[$i++]
                $d = $row.data
                $key = "$name.$step"
                if ($row.stage -ne 'frame' -or $d.scenario -ne $name -or $d.kind -ne $step -or
                    $d.start -ne $(if ($step -eq 'pan') { 30720 } else { 0 }) -or
                    $d.span -ne $(if ($navigation) { $spans[$step] } else { 61440 }) -or
                    $d.calls -lt 1 -or $d.first -gt $d.all -or $d.all -gt $d.idle) { throw "Invalid stage $key" }
                Check-Sha "$key.$($d.start).$($d.span)" $d.sha
                $viewport = "$($d.start):$($d.span)"
                if ($seen.ContainsKey($viewport) -and ($seen[$viewport] -ne $d.sha -or $d.added -ne 0)) {
                    throw "Changed pixels or rebuilt cached viewport: $key"
                }
                $seen[$viewport] = $d.sha
                if (($name -eq 'notes' -and $d.red -ne 0) -or ($name -ne 'notes' -and $d.red -lt 1) -or
                    ($step -ne 'cold' -and $d.minHits -lt $(if ($name -eq 'strip') { 1 } else { 12 }))) {
                    throw "Incomplete preview or cold revisit: $key"
                }
                if ($name -eq 'warmup') { continue }
                foreach ($metric in 'first','all','idle','render','content','calls','allocated') { Record "$key.$metric" $d.$metric }
            }
            $row = $run.Rows[$i++]
            if ($row.stage -ne 'hot' -or $row.data.scenario -ne $name -or $row.data.frames -ne 31 -or
                $row.data.conditioning -ne $(if ($name -eq 'warmup') { 512 } else { 64 })) { throw "Bad hot sample $name" }
            if ($name -ne 'warmup') {
                Record "$name.hot.ms" $row.data.ms
                Record "$name.hot.bytes" $row.data.bytes
                Record "$name.hot.layer" $row.data.content
            }
        }
        if ($i -ne ($run.Rows.Count - 1)) { throw "Unexpected rows in iteration $iteration" }
    }
    $medians = @{}
    foreach ($key in $samples.Keys) {
        $values = $samples[$key].ToArray()
        [Array]::Sort($values)
        $medians[$key] = ($values[[math]::Floor(($values.Count - 1)/2)] + $values[[math]::Floor($values.Count/2)]) / 2
    }
    return @{ Report=$report; Medians=$medians; Hashes=$images }
}

$now = Read-PreviewReport $Candidate
$old = if ($Baseline) { Read-PreviewReport $Baseline }
if ($old) {
    if ($now.Report.TieredCompilation -ne $old.Report.TieredCompilation) { throw 'Use the same JIT settings for both reports.' }
    foreach ($key in $now.Hashes.Keys) {
        if ($now.Hashes[$key] -ne $old.Hashes[$key]) { throw "Changed input or WPF content pixels: $key" }
    }
    foreach ($key in 'OS','LogicalCores','Processor','SDK') {
        if ($old.Report.$key -ne $now.Report.$key) { Write-Warning "$key changed. Timing comparisons are indicative only." }
    }
}
# A percentage and a noise floor must both be exceeded; never tolerate pixel drift.
$floors = @{ first=30; all=30; idle=40; render=20; content=10; calls=4; allocated=2MB; ms=1; layer=0.4; bytes=32KB; private=32MB; working=32MB }
$alerts = 0
$rows = foreach ($key in ($now.Medians.Keys | Sort-Object)) {
    $value = $now.Medians[$key]
    $metric = $key.Split('.')[-1]
    $before = if ($old) { $old.Medians[$key] }
    $worse = $old -and ($value -gt (1.30 * $before)) -and (($value - $before) -gt $floors[$metric])
    if ($worse) { $alerts++ }
    if ($worse -or $key -match '\.(all|idle|calls|ms|bytes|private)$') {
        [pscustomobject]@{ Metric=$key; Baseline=$before; Current=[math]::Round($value, 3); Flag=if ($worse) { 'REGRESSION' } }
    }
}
$rows | Format-Table -AutoSize
Write-Host "Validated $($now.Report.Repeat) run(s); $($now.Hashes.Count) input/frame fingerprints; $alerts regression(s)."
if ($FailOnRegression -and $alerts) { throw "Preview performance regressions: $alerts" }
