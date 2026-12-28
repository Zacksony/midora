#requires -Version 7.2
# Data only. No subject paths, device, worker, or warmup needed.
[CmdletBinding()]
param([Parameter(Mandatory)][string[]]$Reports, [switch]$AsData)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
$seen=@{}
$source=$null
$all=foreach ($path in $Reports) {
    $d=Read-PlaybackReport $path
    if (!$d.Subject.Contains('HeldStages')) { throw 'Expected a held stage diagnostic' }
    $null=& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $path -AsData
    $identity=$d.Subject.HeldStages + $d.Subject.Files['Midora.dll'] +
        $d.Subject.Files['audio-worker/Midora.Audio.Bass.Worker.exe'] + $d.ProbeSha256
    if ($source -and $source -cne $identity) { throw 'Changed diagnostic source' }
    $source=$identity
    foreach ($trial in $d.Runs) {
        if ($seen.ContainsKey($trial.Index)) { throw 'Reused round' }
        $seen[$trial.Index]=$true
        $ms=1000.0/$trial.Rows[0].data.frequency
        $rows=@($trial.Rows.data | Where-Object { $_.test -ceq 'audition' -and $_.released })
        if ($rows.Count -ne 6) { throw 'Missing gate' }
        foreach ($key in $rows) {
            $t=@{}
            foreach ($m in $key.marks) { $t[[int]$m[3]]=$m[1] }
            [pscustomobject]@{
                Round=$trial.Index; Key=$key.name; Gate=$key.gate.FinalGateLengthTicks
                Frame=$key.gate.ProducerFrontierFrame
                QueuedMs=$key.gate.QueuedLatencyMilliseconds
                ToFreeze=($t[70]-$key.released)*$ms
                Compile=($t[93]-$t[70])*$ms
                Plan=($t[94]-$t[93])*$ms
                Serialize=($t[95]-$t[94])*$ms
                Create=($t[96]-$t[95])*$ms
                Write=($t[97]-$t[96])*$ms
                Flush=($t[98]-$t[97])*$ms
                Close=($t[99]-$t[98])*$ms
                PublishToRead=($t[100]-$t[99])*$ms
                Read=($t[101]-$t[100])*$ms
                Replace=($t[47]-$t[101])*$ms
                FrozenToApplied=($t[47]-$t[70])*$ms
                Ack=($t[71]-$t[47])*$ms
                ReleasedToDevice=if ($t.ContainsKey(48)) { ($t[48]-$key.released)*$ms }
            }
        }
    }
}
if ($AsData) { $all } else { $all | Format-Table Round,Key,ToFreeze,Compile,Plan,Create,Flush,PublishToRead,Read,FrozenToApplied,Ack,ReleasedToDevice }
