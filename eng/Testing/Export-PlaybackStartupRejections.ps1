#requires -Version 7.2
# Negative evidence only. Never write a modified "passing" observation.
[CmdletBinding(DefaultParameterSetName='Export')]
param(
    [Parameter(Mandatory,ParameterSetName='Export')][hashtable]$Reports,
    [Parameter(Mandatory,ParameterSetName='Export')][string]$Destination,
    [Parameter(Mandatory,ParameterSetName='Check')][string]$Check
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"

function Witness($record) {
    $rows=$record.Rows
    $data=@($rows | ForEach-Object data)
    $seq=0
    foreach($row in $rows){ if($row.seq -ne (++$seq)){ throw 'Rejection lost a row' } }
    $g=$record.Guard
    if($record.Schema -ne 1 -or $record.Suite -cne 'startup-rejected' -or $record.Passed -ne $false -or
        $g.kind -cne 'guard-complete' -or $g.stopReason -or !$g.peakTreePrivateBytes -or
        $g.peakTreePrivateBytes -gt $g.limitBytes -or $data[0].test -cne 'start' -or
        $data[0].repeat -ne $record.Index -or $data[1].test -cne 'subject' -or
        $record.Desktop -cne $data[1].desktop -or $record.Worker -cne $data[1].worker -or
        $record.Probe -cne $data[1].probe -or $data[0].frequency -le 0) {
        throw 'Invalid rejection evidence'
    }
    $final=$data[-1]
    $last=$data[-2]
    if ($g.exitCode -eq 1 -and $final.test -ceq 'failure') {
        if ($record.Case -ceq 'compete' -and $record.Preparation -in 'PW2','Both' -and
            $last.test -ceq 'warm' -and $last.Outcome -ceq 'over' -and !$last.Used -and
            $last.CpuTicks -gt 1000000 -and $final.error.Contains('warm limits')) {
            return 'warm-cpu'
        }
        if ($record.Case -ceq 'interleave' -and $last.test -ceq 'audition' -and $last.name -ceq 'P4-short' -and
            $last.end-$last.pressed -gt 2.3*$data[0].frequency -and $final.error.Contains('exceeds the pairing interval')) {
            return 'fixture-too-short'
        }
    }
    if(!$g.exitCode -and $final.test -ceq 'complete') {
        $sample=@($data | Where-Object test -eq 'startup')[0]
        $marks=$sample.marks
        $out=@($marks | Where-Object {$_[3] -eq 37})[0]
        $call=@($marks | Where-Object {$_[3] -eq 41})[0]
        $allocation=@($marks | Where-Object {$_[3] -eq 52})[0]
        if ($record.Case -ceq 'quick' -and $final.failures -and $call[4] -gt $out[4] -and
            !$call[5] -and $allocation[6] -gt 0) { return 'short-first-request' }
        $commit=@($marks | Where-Object { $_[3] -eq 25 -and $_[4] -ge 2*$sample.hz })[0]
        if ($record.Case -ceq 'cross' -and $data[0].protocol -eq 9 -and $sample.name -ceq 'cold' -and
            $out[1] -lt $commit[1] -and $call[5] -gt 0 -and $call[1] -lt $commit[1]) {
            return 'old-prefix'
        }
    }
    throw 'Unsupported or missing failure evidence'
}

function Describe($file) {
    $record=Read-PlaybackReport $file
    $reason=Witness $record
    try {
        $null=& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $file -AsData
    } catch {
        if ($_.Exception.Message -cne 'Startup report: incompatible version') { throw }
        return [ordered]@{ Reason=$reason; Index=$record.Index; Rows=$record.Rows.Count
            Sha256=(Get-FileHash -LiteralPath $file).Hash }
    }
    throw 'The performance reader accepted rejected evidence'
}

function Valid($key) {
    if($key -cnotmatch '^rejected-[a-z0-9-]{1,32}$') {throw 'Invalid label'}
}

if ($PSCmdlet.ParameterSetName -eq 'Check') {
    $root=(Resolve-Path -LiteralPath $Check).Path
    $index=Read-PlaybackReport (Join-Path $root 'index.json')
    if ($index.Schema -ne 1 -or $index.Suite -cne 'startup-rejected' -or !$index.Reports.Count -or
        @(Get-ChildItem -LiteralPath $root -File -Filter '*.json.gz').Count -ne $index.Reports.Count) {
        throw 'Invalid rejection index'
    }
    foreach ($key in $index.Reports.Keys) {
        Valid $key
        $summary=Describe "$root/$key.json.gz"
        foreach($field in $summary.Keys) {
            if ($summary[$field] -cne $index.Reports[$key][$field]) { throw "Changed rejection $key/$field" }
        }
    }
} else {
    if(!$Reports.Count) { throw 'No input' }
    $root=(New-Item -ItemType Directory -Path $Destination -ErrorAction Stop).FullName
    $index=[ordered]@{ Schema=1; Suite='startup-rejected'; Reports=[ordered]@{} }
    foreach ($key in $Reports.Keys | Sort-Object) {
        Valid $key
        $dir=(Resolve-Path -LiteralPath $Reports[$key]).Path
        $source=Read-PlaybackReport "$dir/results.json"
        if($source.Suite -cne 'startup' -or $source.Startup -cne 'startup-1' -or $source.Repeat -ne 1) {throw 'Expected a single startup run'}
        $round=$source.First
        $guard=Read-PlaybackReport "$dir/$round/guard-result.json"
        $trace=Get-Item -LiteralPath "$dir/$round/child.stdout.log"
        if($trace.Length -gt 32MB) { throw 'Oversized input' }
        $rows=@(Get-Content -LiteralPath $trace.FullName | ForEach-Object { $_ | ConvertFrom-Json -AsHashtable -Depth 32 })
        $record=[ordered]@{
            Schema=1; Suite='startup-rejected'; Index=$round; Passed=$false
            Case=$source.Case; Preparation=$source.Preparation; Probe=$source.ProbeSha256
            Desktop=$source.Subject.Files['Midora.dll']; Worker=$source.Subject.Files['audio-worker/Midora.Audio.Bass.Worker.exe']
            Guard=$guard; Rows=$rows
        }
        $reason=Witness $record
        if($reason -eq 'old-prefix' -and $source.Passed) {
            try {
                $null=& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate "$dir/results.json" -AsData
                throw 'Expected failure on original report'
            } catch {
                if($_.Exception.Message -cne 'Startup report: started before prefix'){throw}
            }
        }
        $json=$record | ConvertTo-Json -Depth 32 -Compress
        if ($json -match '(?i)\b[a-z]:[\\/]|\\\\\\\\[^\\]'){throw 'Check input for local paths'}
        $path="$root/$key.json.gz"
        $output=[IO.File]::Open($path,[IO.FileMode]::CreateNew)
        try {
            $zip=[IO.Compression.GZipStream]::new($output,[IO.Compression.CompressionLevel]::Optimal)
            try { $bytes=[Text.Encoding]::UTF8.GetBytes($json); $zip.Write($bytes,0,$bytes.Length) } finally { $zip.Dispose() }
        } finally { $output.Dispose() }
        $index.Reports[$key]=Describe $path
    }
    $index | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath "$root/index.json" -Encoding utf8NoBOM
}
$index.Reports
