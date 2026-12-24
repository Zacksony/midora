#requires -Version 7.2
# Only mutate in-memory copies of isolated reports. No file, window, or Worker creation.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Dual, [Parameter(Mandatory)][string]$Coordination,
    [string]$Stem, [string]$VolumeFault)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
. "$PSScriptRoot/PlaybackJournalReport.ps1"

function Check([string]$path, [string]$suite, [System.Collections.IDictionary]$cases) {
    $original = Read-PlaybackReport $path
    Assert-JournalEvidence $original
    if ($original.Suite -cne $suite) { throw "Need $suite." }
    foreach ($case in $cases.Keys) {
        $copy = Read-PlaybackReport $path
        & $cases[$case] $copy
        try { Assert-JournalEvidence $copy }
        catch {
            if ($_.Exception.Message -notmatch '^(Invalid journal|Incomplete|Unexpected dual|No memory|Missing physical)') { throw }
            Write-Host "Rejected: $case"
            continue
        }
        throw "Journal verification incorrectly accepted: $case"
    }
}
Check $Dual 'paired-journal' ([ordered]@{
    'wrong sample count' = { param($r) $r.Rows[0].checkedPcmBytes -= 8 }
    'missing short block' = { param($r) $r.Rows[4].blocks-- }
    'missing last volume' = { param($r) $r.Rows[5].volumes-- }
    'incorrect directory size' = { param($r) $r.Rows[4].directory-- }
    'incorrect staging peak' = { param($r) $r.Rows[4].PeakTransientBytes-- }
    'missing byte verification' = { param($r) $r.Rows[0].verify.read = 0 }
    'incomplete fault suite' = { param($r) $r.Rows[2].rejected-- }
    'missing read totals' = { param($r) $r.Rows[4].adopt.read = -1 }
    'zero directory read count' = { param($r) $r.Rows[0].parse.reads = 0 }
    'per-record parse reads' = { param($r) $r.Rows[0].parse.reads = $r.Rows[0].blocks }
    'per-record adoption reads' = { param($r) $r.Rows[5].adopt.reads = $r.Rows[5].blocks }
    'full volume read in parse' = { param($r) $r.Rows[2].parse.read = $r.Rows[2].disk }
    'full volume read in adoption' = { param($r) $r.Rows[3].adopt.read = $r.Rows[3].disk }
    'unattributed probe' = { param($r) $r.Probe = '' }
    'incomplete run' = { param($r) $r.Rows = $r.Rows[0..5] }
})
Check $Coordination 'coordinated-journal' ([ordered]@{
    'race lost owner' = { param($r) $r.Rows[0].local-- }
    'double charge' = { param($r) $r.Rows[0].cost *= 2 }
    'child did not abandon lease' = { param($r) $r.Rows[0].peerExit = 0 }
    'recovery not confirmed' = { param($r) $r.Rows[0].recovery = $false }
    'files left behind' = { param($r) $r.Rows[0].residual = 1 }
    'limit not enforced' = { param($r) $r.Guard.limitBytes += 1 }
    'memory warning' = { param($r) $r.Guard.stopReason = 'memory' }
})
if ($VolumeFault) {
    Check $VolumeFault 'rollback-journal' ([ordered]@{
        'second volume missing' = { param($r) $r.Rows[0].result.second=0 }
        'forgot adopted bytes' = { param($r) $r.Rows[0].result.DeadReusableBytes=0 }
        'incorrect rollback peak' = { param($r) $r.Rows[0].result.PeakTransientBytes-- }
        'leaked reservation' = { param($r) $r.Rows[0].result.Reserved++ }
        'partial publication' = { param($r) $r.Rows[0].result.JournalPublishedEntryCount++ }
        'old hit lost' = { param($r) $r.Rows[0].result.oldHit=$false }
        'not compacted' = { param($r) $r.Rows[0].result.compacted++ }
        'rollback left files' = { param($r) $r.Rows[0].residual++ }
    })
}
if ($Stem) {
    Check $Stem 'stem-journal' ([ordered]@{
        'missing warm pass' = { param($r) $r.Rows=$r.Rows[0..3] }
        'mixed cache hit count' = { param($r) $r.Rows[3].hits=0 }
        'hot pass synthesized a frame' = { param($r) $r.Rows[2].synthesized++ }
        'skipped last frame' = { param($r) $r.Rows[1].verifiedBytes-=8 }
        'silent pass' = { param($r) $r.Rows[3].nonzero=0 }
        'missing synthesis volume' = { param($r) $r.Rows[1].volumes-- }
        'missing rebuilt stem' = { param($r) $r.Rows[4].JournalPublishedEntryCount-- }
        'missing synthesis source' = { param($r) $r.Bass='' }
        'cache survived disposal' = { param($r) $r.ResidualFiles=1 }
    })
}
