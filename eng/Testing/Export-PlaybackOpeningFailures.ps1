#requires -Version 7.2
# Historical, failed 20/5 evidence. No "passing" rewrite of a failed campaign.
[CmdletBinding(DefaultParameterSetName='Export')]
param(
    [Parameter(Mandatory,ParameterSetName='Export')][hashtable]$Reports,
    [Parameter(Mandatory,ParameterSetName='Export')][string]$Destination,
    [Parameter(Mandatory,ParameterSetName='Check')][string]$Check
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
. "$PSScriptRoot/PlaybackOpeningTrace.ps1"

function Need([bool]$ok,[string]$why) { if (!$ok) { throw "Invalid opening evidence: $why" } }
function Review($record, $name) {
    $r=$record.Report
    $allocation=$name -in 'managed','managed-trace','native-trace'
    $plain=$name -in 'raw-d','raw-e'
    $n=if ($allocation) {0} elseif ($name -eq 'stages') {6} else {3}
    $bad=if ($allocation) {0} elseif ($name -eq 'stages') {2} elseif ($name -eq 'raw-d') {3} else {1}
    Need ($record.Schema -eq 1 -and $record.Suite -ceq 'opening-negative' -and $record.Name -ceq $name -and
        $r.Schema -eq 1 -and !$r.Passed -and $r.Ahead -eq 20 -and $r.Request -eq 5 -and $r.Audio -and
        $r.Subject.Files['audio-worker/Midora.Audio.Bass.Worker.exe'] -cmatch '^[A-F0-9]{64}$' -and
        $r.Runs.Count -eq $n -and $r.Violations -eq $bad -and $r.Complete -ne $allocation) 'invalid campaign'
    if ($plain) { Need ($r.Suite -ceq 'buffers' -and !$r.Window) 'not an ordinary buffer run' }
    else {
        Need ($r.Suite -ceq 'startup' -and $r.Case -ceq 'quick' -and $r.Preparation -ceq 'A' -and
            $r.Window -and $r.StartupDevice -ceq 'D1' -and !$r.Minimal -and
            $r.Subject.Contains('OpeningStages') -eq ($name -ne 'wpf-e')) 'wrong diagnostic scope'
    }
    $round=$r.First
    $found=0
    $trials=if ($allocation) { $record.Abort } else { $r.Runs }
    foreach($run in $trials) {
        $h=$run.Guard
        $rows=$run.Rows.data
        $header=$rows[0]
        Need ($h.kind -ceq 'guard-complete' -and $h.exitCode -eq [int]$allocation -and !$h.stopReason -and
              $h.peakTreePrivateBytes -gt 0 -and $h.peakTreePrivateBytes -le $h.limitBytes -and
              $run.Index -eq $round++ -and $header.test -ceq 'start' -and $header.repeat -eq $run.Index -and
              $header.Ahead -eq 20 -and $header.Request -eq 5 -and $header.volumeDb -eq -90 -and
              $rows[1].worker -ceq $r.Subject.Files['audio-worker/Midora.Audio.Bass.Worker.exe'] -and
              $rows[1].desktop -ceq $r.Subject.Files['Midora.dll'] -and $rows[1].probe -ceq $r.ProbeSha256) 'guard, run or binary'
        $seq=0
        foreach ($item in $run.Rows) { Need ($item.seq -eq (++$seq)) 'missing record' }
        if ($allocation) {
            Need (($rows.test -join ',') -ceq 'start,subject,device,host,adopted,startup,failure' -and
                $rows[-1].error.StartsWith('System.IO.InvalidDataException: active audio allocation') -and
                $rows[5].name -ceq 'cold' -and $rows[5].serial -eq 1 -and
                (@($rows[5].marks | Where-Object { $_[3] -eq 147 }).Count -gt 0) -eq ($name -ne 'managed')) 'allocation failure'
            $null=Read-OpeningTrace $rows[5] $header.frequency allocation
            continue
        }
        $warnings=@($rows | Where-Object test -ceq 'violation')
        Need ($rows[-1].test -ceq 'complete' -and $rows[-1].failures -eq $warnings.Count -and
            $warnings.Count -le 1 -and !$run.ResidualFiles -and !$run.ResidualBytes) 'missing terminal'
        $found+=$warnings.Count
        if ($plain) {
            $plays=@($rows | Where-Object test -ceq 'play')
            Need ($plays.Count -eq 2 -and !$plays[0].hot -and $plays[1].hot) 'cold/hot'
            foreach ($p in $plays) {
                $count=if ($p.hot) {0} else {$warnings.Count}
                Need ($p.Under -eq $count -and $p.buffers -eq $count -and ($p.bufferMs -gt 0) -eq [bool]$count -and
                    $p.Rendered -eq 192000 -and $p.LastFrame -eq 192000 -and !$p.Alloc1 -and !$p.Alloc2 -and $p.released) 'ordinary play'
            }
            if ($warnings.Count) {
                Need ($warnings[0].name -ceq $plays[0].name -and
                    $warnings[0].reason -ceq 'Unexpected underrun or buffering') 'unexpected ordinary failure'
            }
        } else {
            $plays=@($rows | Where-Object test -ceq 'startup')
            Need (($plays.name -join ',') -ceq 'cold,hot' -and $r.EvidenceRejected) 'cold/hot diagnostic'
            foreach ($p in $plays) {
                $count=if ($p.name -ceq 'hot') {0} else {$warnings.Count}
                $under=@($p.marks|Where-Object {$_[3] -eq 51})
                $stop=@($p.marks|Where-Object {$_[3] -eq 52})
                $end=@($p.marks|Where-Object {$_[3] -eq 53})
                Need ($under.Count -eq $count -and $stop.Count -eq 1 -and !$stop[0][4] -and !$stop[0][5] -and
                    $stop[0][6] -eq $count -and $end.Count -eq 1 -and $end[0][4] -eq 192000 -and $end[0][5] -eq 192000 -and
                    $end[0][6] -eq 5) 'inconsistent actual playback'
                if ($count) {
                    Need ($under[0][4] -eq 960 -and $under[0][6] -eq 576 -and $under[0][5] -lt $under[0][6] -and
                        $warnings[0].reason -ceq 'underruns: 1' -and $warnings[0].name -ceq 'cold') 'wrong underrun'
                }
                if ($name -ceq 'stages') {
                    $data=Read-OpeningTrace $p $header.frequency $(if ($count) {'miss'}else{'original'})
                    if ($count) {
                        Need ($data.FreeSignalMs -gt 9 -and $data.FirstRefillMs -gt 9) 'lost producer delay witness'
                    }
                }
            }
        }
    }
    Need ($found -eq $bad) 'missing errors'
    if ($allocation) { 'first-notification-allocation' } else { "first-refill-underrun-$bad" }
}

$names='raw-d','raw-e','wpf-e','stages','managed','managed-trace','native-trace'
$reviewing=$PSCmdlet.ParameterSetName -eq 'Check'
if ($reviewing) {
    $root=(Resolve-Path -LiteralPath $Check).Path
    $index=Read-PlaybackReport "$root/index.json"
    Need ($index.Schema -eq 1 -and $index.Suite -ceq 'opening-negative' -and
        $index.Reports.Count -eq $names.Count -and
        @(Get-ChildItem -LiteralPath $root -Filter '*.json.gz' -File).Count -eq $names.Count) 'index'
} else {
    Need ($Reports.Count -eq $names.Count) 'missing inputs'
    $index=[ordered]@{Schema=1;Suite='opening-negative';Reports=[ordered]@{}}
    $validated=[ordered]@{}
    foreach($name in $names) {
        $path=(Resolve-Path -LiteralPath $Reports[$name]).Path
        $dir=Split-Path -LiteralPath $path
        $record=[ordered]@{Schema=1;Suite='opening-negative';Name=$name;Report=Read-PlaybackReport $path}
        if (!$record.Report.Complete) {
            $log=Get-Item -LiteralPath "$dir/0/child.stdout.log"
            if ($log.Length -gt 16MB) { throw 'Unexpected trace size' }
            $record.Abort=[ordered]@{
                Index=0;Guard=Read-PlaybackReport "$dir/0/guard-result.json"
                Rows=@(Get-Content -LiteralPath $log.FullName | ForEach-Object { $_ | ConvertFrom-Json -AsHashtable -Depth 32 })
            }
        }
        $reason=Review $record $name
        $json=$record | ConvertTo-Json -Depth 40 -Compress
        if ($json -match '(?i)\b[a-z]:[\\/]|\\\\\\\\[^\\]') { throw 'Possible local path' }
        $validated[$name]=$json
        $index.Reports[$name]=[ordered]@{Reason=$reason}
    }
    $root=(New-Item -ItemType Directory -Path $Destination -ErrorAction Stop).FullName
}
foreach ($name in $names) {
    $file="$root/$name.json.gz"
    if (!$reviewing) {
        $stream=[IO.File]::Open($file,[IO.FileMode]::CreateNew)
        try {
            $gzip=[IO.Compression.GZipStream]::new($stream,[IO.Compression.CompressionLevel]::Optimal)
            try { $bytes=[Text.Encoding]::UTF8.GetBytes($validated[$name]); $gzip.Write($bytes,0,$bytes.Length) }
            finally { $gzip.Dispose() }
        } finally { $stream.Dispose() }
        $index.Reports[$name].Sha256=(Get-FileHash -LiteralPath $file).Hash
    }
    Need ((Get-FileHash -LiteralPath $file).Hash -ceq $index.Reports[$name].Sha256 -and
        (Review (Read-PlaybackReport $file) $name) -ceq $index.Reports[$name].Reason) 'changed witness'
}
if (!$reviewing) { $index | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath "$root/index.json" -Encoding utf8NoBOM }
$index.Reports
