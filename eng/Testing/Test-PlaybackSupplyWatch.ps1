#requires -Version 7.2
# Bad samples must not pass as evidence of a supply delay. Only run on
# copies in an isolated temporary directory. No Worker or audio device.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Candidate)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
$check=& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Candidate $Candidate -SummaryOnly |
    ConvertFrom-Json -AsHashtable
$src=Read-PlaybackReport $Candidate
if (!$check.Passed -or $check.Missing.Count -or $src.MatrixReview -cne 'supply-review-1') { throw 'Wrong control' }
$parent=[IO.Directory]::CreateDirectory("$PSScriptRoot/../../.tmp")
if ($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe test parent' }
$draft=Join-Path $parent.FullName "VI-supply-test-$([guid]::NewGuid().ToString('N')).json"

function Reject([string]$expected,[scriptblock]$mutation) {
    $copy=Read-PlaybackReport $Candidate
    $d=($copy.Runs[0].Rows | Where-Object { $_.data.test -ceq 'play' } | Select-Object -First 1).data
    $obs=$d.supply
    & $mutation
    $bytes=[Text.Encoding]::UTF8.GetBytes(($copy | ConvertTo-Json -Depth 32 -Compress))
    $stream=[IO.File]::Open($draft,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
    try {
        try { $stream.Write($bytes) } finally { $stream.Dispose() }
        try { $null=& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Candidate $draft -SummaryOnly }
        catch {
            if (!$_.Exception.Message.Contains($expected)) { throw }
            return $expected
        }
        throw "Accepted invalid observer record: $expected"
    } finally { [IO.File]::Delete($draft) }
}
Reject 'supply observer marker' { $d.Remove('supply') }
Reject 'supply clock' { $obs.last.At=$obs.first.At }
Reject 'supply endpoint' { $obs.first.Position=-1 }
Reject 'supply interval observer' { $obs.observer.Before.At=$obs.first.At-1 }
Reject 'supply position play' { $obs.play.After.Position=$d.total+1 }
Reject 'static play interval' { $obs.play.After.Position=$obs.play.Before.Position }
Reject 'static render interval' { $obs.render.After.Rendered=$obs.render.Before.Rendered }
Reject 'supply clock' { $obs.firstUnder=$obs.play }
