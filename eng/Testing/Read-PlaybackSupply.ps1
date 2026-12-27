#requires -Version 7.2
# Offline only. Separate from headline timings: page access includes waiting
# for any concurrent UI readers and this lab's two counter reads.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Report)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
function Require([bool]$ok,[string]$where) { if (!$ok) { throw "Invalid supply trace: $where" } }
$doc=Read-PlaybackReport $Report
Require ($doc.Case -ceq 'cross' -and $doc.StartupDevice -ceq 'D1' -and $doc.Preparation -ceq 'A' -and
    $doc.Subject.SupplyScript -cmatch '^[0-9A-F]{64}$' -and !$doc.Minimal -and
    $doc.Ahead -eq 100 -and $doc.Request -eq 50) 'configuration'
$null=& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $Report -AsData
$legacy = $doc.Subject.SupplyScript -ceq '2C39F90831886D5B7338AFE0ABA7FCC0AF47663FBB2779AE61EE851368F074E9'
$size = if ($legacy) {6} else {7}
$sequence = if ($legacy) {'83,84,85,86,87,25'} else {'83,84,85,86,88,87,25'}
foreach ($run in $doc.Runs) {
    $hz=$run.Rows[0].data.frequency/1000.0
    $plays=@($run.Rows.data | Where-Object test -ceq 'startup')
    Require ($plays.Count -eq 8) 'missing cases'
    $layouts='16:1600','400:16000','400:1600','16:16000'
    if ($run.Index%2) { [array]::Reverse($layouts) }
    $pos=0
    foreach ($d in $plays) {
        $kind=$d.name
        $hot=$kind -ceq 'hot'
        $track=$d.spec.Tracks
        $rate=$d.spec.Density
        Require ($d.Bound -eq 16 -and !$d.Span -and $d.spec.Seconds -eq 18 -and
            $kind -ceq @('cold','hot')[$pos%2] -and
            "${track}:$rate" -ceq $layouts[$pos -shr 1]) 'layout or cache state'
        $pos++
        $tick=0L; $events=0L
        $sample=@($d.marks | Where-Object {$_[3] -in 83,84,85,86,87,88 -or
            ($_[3] -eq 25 -and $_[4] -le 96000)})
        $prior=@($d.marks | Where-Object {$_[3] -eq 24})
        Require ($d.hz -eq 48000 -and $sample.Count -eq 8*$size -and $prior.Count -eq 1 -and
        $prior[0][4] -eq 96000 -and $prior[0][5] -eq 864000) 'window count'
        $time=$prior[0][1]
        for ($i=0;$i -lt 8;$i++) {
            $offset=$i*$size
            $rows=$sample[$offset..($offset+$size-1)]
            if ($legacy) {
                $start,$pages,$work,$cost,$emit,$publish=$rows
                $batch=0,0,0,0,0,0,0
            } else { $start,$pages,$work,$cost,$batch,$emit,$publish=$rows }
            $a=$start[1]; $b=$work[4]; $c=$work[5]; $z=$emit[1]; $p=$publish[1]
            $end=$tick+12000
            $due=if ($hot) {0} else {($i+1)*$rate/2+16}
            $seq=foreach ($j in $offset..($offset+$size-1)) {
                $x=$sample[$j]
                Require ($x[2] -eq $d.uiPid -and ($j -eq 0 -or $x[1] -ge $sample[$j-1][1])) 'producer identity or time'
                $x[3]
            }
            Require (($seq -join ',') -ceq $sequence -and
                $start[4] -eq $tick -and $start[5] -eq $end -and $a -ge $time -and
                $emit[4] -eq $end -and $emit[5] -eq $due-$events -and $work[6] -eq $emit[5] -and
                $publish[4] -eq $end -and $publish[5] -eq $due -and !$publish[6]) 'wrong window'
            Require ($pages[4] -ge $pages[5] -and $pages[5] -ge 0 -and $cost[4] -ge 0 -and
                $cost[5] -ge 0 -and $pages[6] -ge $cost[4] -and
            (($pages[5] -eq 0) -eq ($cost[4] -eq 0))) 'page totals'
            Require ($batch[4] -ge 0 -and $batch[5] -ge 0 -and $batch[5] -le $batch[4] -and
                $batch[4] -le [Math]::Min($track * 2,1024) -and $batch[6] -ge 0 -and
                (($batch[4] -eq 0 -and !$batch[6]) -or ($batch[4] -ge 4 -and !$hot -and !$i -and $batch[6] -gt 0))) 'parallel page totals'
            if ($hot) {
                Require (!$b -and !$c -and !$pages[4] -and !$pages[6]) 'hot source work'
                $b=$a; $c=$a
            } else {
                Require ($pages[4]+$batch[4] -gt 0 -and $b -ge $a+$pages[6]+$batch[6] -and $c -ge $b -and $c -le $z) 'nested times'
            }
            [pscustomobject]@{
                Round=$run.Index; Serial=$d.serial; Name=$kind; Tracks=$track; Density=$rate; Window=$i
                Records=$emit[5]; Reads=$pages[4]+$batch[4]; Misses=$pages[5]+$batch[5]; Bytes=$cost[5]
                BatchReads=$batch[4]; BatchMisses=$batch[5]; BatchMs=$batch[6]/$hz
                GapMs=($a - $time)/$hz; GatherMs=($b-$a)/$hz; SortMs=($c-$b)/$hz
                ProjectionMs=($z-$c)/$hz; PublishMs=($p-$z)/$hz
                PackMs=($pages[6]+$batch[6])/$hz; SerialMissMs=$cost[4]/$hz; TotalMs=($p-$time)/$hz
            }
            $time=$p; $tick=$end; $events=$due
        }
    }
}
