#requires -Version 7.2
# One specific interrupted process. The complete-report reader must NOT accept this archive.
[CmdletBinding(DefaultParameterSetName='Check')]
param(
    [Parameter(Mandatory,ParameterSetName='Export')][string]$Source,
    [Parameter(Mandatory,ParameterSetName='Export')][string]$Destination,
    [Parameter(Mandatory,ParameterSetName='Check')][string]$Check,
    [Parameter(Mandatory)][string]$Witness
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"

function Require([bool]$ok, [string]$reason) {
    if (!$ok) { throw "Invalid interruption evidence: $reason" }
}
$other=Read-PlaybackReport $Witness
Require ($other.Suite -ceq 'matrix' -and $other.Complete -and $other.Passed -and
    $other.First -eq 0 -and $other.Repeat -eq 1 -and $other.Runs.Count -eq 1) 'ordinary first full round'
$sha='2D6BA65BEDE10455FDA82084D399FC2511AE73279DAA71E962F29EF42927715C'
$encoding=[Text.UTF8Encoding]::new($false,$true)
$writing=$PSCmdlet.ParameterSetName -ceq 'Export'
if ($writing) {
    $dir=(Get-Item -LiteralPath $Source).FullName
    $empty=Read-PlaybackReport "$dir/results.json"
    Require (!$empty.Complete -and !$empty.Runs.Count -and $empty.Suite -ceq 'matrix' -and
        $empty.First -eq 1 -and $empty.Repeat -eq 1 -and !(Test-Path -LiteralPath "$dir/1/guard-result.json") -and
        !(Get-Item -LiteralPath "$dir/1/child.stderr.log").Length) 'not the interrupted process'
    $bytes=[IO.File]::ReadAllBytes("$dir/1/child.stdout.log")
    # Never copy guard headers (command, local paths or process identities).
    $record=Get-Content -LiteralPath "$dir/1/guard.jsonl" -Encoding utf8 | ConvertFrom-Json -AsHashtable |
        Where-Object kind -CEQ sample
    $ticks=[long[]]@($record | ForEach-Object { ([datetimeoffset]$_.utc).UtcTicks })
    $privatePeak=($record.privateBytes | Measure-Object -Maximum).Maximum
    $workingPeak=($record.workingSetBytes | Measure-Object -Maximum).Maximum
    $available=($record.availableBytes | Measure-Object -Minimum).Minimum
} else {
    $archive=Read-PlaybackReport $Check
    Require ($archive.Schema -ceq 'VIe-matrix-interrupted-1' -and $archive.Complete -eq $false -and
        $archive.ChildSha256 -ceq $sha) 'header'
    $bytes=[Convert]::FromBase64String($archive.ChildBase64)
    $ticks=[long[]]$archive.SampleUtcTicks
    $privatePeak=$archive.PeakPrivateBytes
    $workingPeak=$archive.PeakWorkingBytes
    $available=$archive.MinAvailableBytes
}
Require ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ceq $sha) 'child ledger digest'
$child=$encoding.GetString($bytes)
Require ($child -cnotmatch '(?i)\b[a-z]:[\\/]|\\\\\\\\[^\\]') 'path in child'
$rows=@($child.Trim() -split '\r?\n' | ConvertFrom-Json -AsHashtable)
Require ($rows.Count -eq 43 -and $rows[-1].data.name -ceq '1-16000-100-active-full-C' -and
    $rows[0].data.suite -ceq 'matrix' -and $rows[0].data.repeat -eq 1 -and
    $rows[1].data.worker -ceq $other.Subject.Files['audio-worker/Midora.Audio.Bass.Worker.exe'] -and
    $rows[1].data.desktop -ceq $other.Subject.Files['Midora.dll'] -and
    $rows[1].data.probe -ceq $other.ProbeSha256) 'partial sequence or build'
$bad=@($rows | Where-Object { $_.data.test -ceq 'violation' })
Require ($bad.Count -eq 2 -and $bad[0].seq -eq 21 -and $bad[1].seq -eq 23 -and
    $privatePeak -eq 892108800 -and $workingPeak -eq 515932160 -and $available -eq 19353788416) 'missing failures or memory'
$timeline=@(& "$PSScriptRoot/Read-PlaybackGuardIntervals.ps1" -Rows $rows -UtcTicks $ticks -Samples 3967)
$gaps=@($timeline | Sort-Object MaxMs -Descending | Select-Object -First 2)
Require ($timeline.Count -eq 25 -and $gaps[0].Name -ceq $bad[0].data.name -and
    $gaps[1].Name -ceq $bad[1].data.name -and $gaps[0].Under -eq 1 -and $gaps[1].Under -eq 1) 'unmatched gaps'
$digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
    $encoding.GetBytes(($ticks -join ','))))
Require ($digest -ceq 'C83BC4BF2BE5ED56F233D2C36883E56F83782A04323E68908C83BB04BD9B01F1') 'sample series digest'
if ($writing) {
    $value=[ordered]@{
        Schema='VIe-matrix-interrupted-1'; Complete=$false
        ChildSha256=$sha; ChildBase64=[Convert]::ToBase64String($bytes)
        PeakPrivateBytes=$privatePeak; PeakWorkingBytes=$workingPeak
        MinAvailableBytes=$available; SampleUtcTicks=$ticks
    }
    $output=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
    $f=[IO.File]::Open($output,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
    try {
        $gzip=[IO.Compression.GZipStream]::new($f,[IO.Compression.CompressionLevel]::Optimal,$true)
        try { $gzip.Write($encoding.GetBytes(($value | ConvertTo-Json -Compress -Depth 5))) }
        finally { $gzip.Dispose() }
        $f.Flush($true)
    } finally { $f.Dispose() }
}
$timeline
