#requires -Version 7.2
# Replay the first complete pair with exactly one changed fact. The reader must
# stop on that fact before it looks for any of the other seven pairs.
[CmdletBinding()]
param(
    [string]$Archive="$PSScriptRoot/Baselines/Playback-VIe",
    [ValidateSet('max','mon','cost','zintr','zrs','zrest')][string[]]$Group=@('max','mon','cost','zintr','zrs','zrest')
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
$parent=[IO.Directory]::CreateDirectory("$PSScriptRoot/../../.tmp")
if ($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe .tmp root' }
$dir=(New-Item -ItemType Directory -Path "$($parent.FullName)/VI-xocheck-$([guid]::NewGuid().ToString('N'))").FullName
$files=[Collections.Generic.List[string]]::new()
function Reject([string]$reason,[scriptblock]$corrupt) {
    $copy=Read-PlaybackReport "$Archive/${prefix}30.json.gz"
    $rows=$copy.Runs[0].Rows.data
    & $corrupt
    $bytes=[Text.Encoding]::UTF8.GetBytes(($copy | ConvertTo-Json -Depth 32 -Compress))
    $out=[IO.File]::Open($right,[IO.FileMode]::CreateNew)
    try {
        $stream=[IO.Compression.GZipStream]::new($out,[IO.Compression.CompressionMode]::Compress)
        try { $stream.Write($bytes,0,$bytes.Length) } finally { $stream.Dispose() }
    } finally { $out.Dispose() }
    try {
        if ($test -eq 'cost') {
            $null=& "$PSScriptRoot/Read-PlaybackWorkerCost.ps1" -Archive $dir
        } else {
            $null=& "$PSScriptRoot/Read-PlaybackBufferPairs.ps1" -Archive $dir -Group $test
        }
    } catch {
        if (!$_.Exception.Message.Contains($reason)) {
            throw "Expected '$reason', received: $($_.Exception.Message)"
        }
        return $reason
    } finally { [IO.File]::Delete($right) }
    throw "Accepted invalid $test buffer pair: $reason"
}
try {
    foreach ($test in $Group) {
        $prefix=if ($test -eq 'cost') { 'costsf' } else { "xo$test" }
        $first="$Archive/${prefix}00.json.gz"
        $control=Read-PlaybackReport $first
        $left="$dir/${prefix}00.json.gz"
        $right="$dir/${prefix}30.json.gz"
        $files.Add($left)
        $files.Add($right)
        [IO.File]::Copy($first,$left)
        if ($test -eq 'cost') {
            Reject 'overlap or wrong order costsf30' { $copy.Started=$control.Started }
            Reject 'changed ProbeReferenceSha256' { $copy.ProbeReferenceSha256='C'*64 }
            Reject 'Worker cost marker' { $copy.Remove('WorkerCost') }
            Reject 'Worker cost window' { $v=@($rows | Where-Object test -ceq play)[0]; $v.workerCost.begin=295 }
            Reject 'Worker role' {
                $v=@($rows | Where-Object test -ceq play)[0]
                $v.workerCost.roles[0].group='unknown'
            }
            Reject 'Worker counter Cycles' {
                $v=@($rows | Where-Object test -ceq play)[1]
                $v.workerCost.roles[0].sums.Remove('Cycles')
            }
            continue
        }
        if ($test -eq 'zrs') {
            Reject 'duplicate zero-actual/zero' {
                $v=$rows | Where-Object { $_.test -ceq 'zero-actual' -and $_.Tag -ceq 'zeroEmpty' }
                $v.Tag='zero'
            }
            Reject 'restart continuity' {
                $v=@($rows | Where-Object test -ceq restart)[0]
                $v.next+=1
            }
            Reject 'restart clock' {
                $v=@($rows | Where-Object test -ceq restart)[0]
                $v.softwareGap+=1
            }
            continue
        }
        if ($test -eq 'zrest') {
            Reject 'UI stop' {
                $v=@($rows | Where-Object test -ceq ui)[-1]
                $v.editable=$false
            }
            Reject 'wrong switch' {
                $v=@($rows | Where-Object test -ceq switch)[-1]
                $v.i-=1
            }
            Reject 'monitor observer order' {
                $v=@($rows | Where-Object test -ceq ui)[-1]
                $v.Terminal=$v.LastValid-1
            }
            continue
        }
        if ($test -eq 'zintr') {
            Reject 'overlap or wrong order a/0' { $copy.Finished=$control.Finished }
            Reject 'interruption timing coverage' {
                $v=@($rows | Where-Object test -ceq interrupt)[0]
                $v.releaseTime+=5
            }
            Reject 'missing failure evidence' {
                $v=$rows | Where-Object { $_.test -ceq 'interrupt' -and $_.n -eq 64 }
                $v.Underruns=1
            }
            continue
        }
        Reject 'overlap or wrong order b/0' { $copy.Started=$control.Started }
        Reject 'changed ProbeReferenceSha256' { $copy.ProbeReferenceSha256='C'*64 }
        Reject 'default/endpoint' {
            foreach ($device in $rows | Where-Object test -ceq device) { $device.token='A'*64 }
        }
        if ($test -eq 'mon') {
            Reject 'post-reply timing' {
                $v=@($rows | Where-Object test -ceq ui)[0]
                $v.Reply+=1
            }
            Reject 'bad monitor UnderrunCount' {
                $v=@($rows | Where-Object test -ceq ui)[0]
                $v.UnderrunCount=1
            }
            Reject 'unexplained terminal gap' {
                $v=$rows | Where-Object { $_.test -ceq 'ui' -and !$_.end.audio.count } | Select-Object -First 1
                $v.Last=$v.Stopping-5
                $v.LastValid=$v.Last
            }
        } else {
            Reject 'completion origin b/0/C' {
                $v=@($rows | Where-Object test -ceq play)[0]
                $v.complete=$v.wall+1000
            }
            Reject 'process total' {
                $v=@($rows | Where-Object test -ceq play)[0]
                $v.uiTotal.alloc++
            }
            Reject 'missing process counter' {
                $v=@($rows | Where-Object test -ceq play)[0]
                $v.uiLive.Remove('alloc')
            }
        }
    }
} finally {
    foreach ($file in $files) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($dir)
}
