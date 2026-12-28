#requires -Version 7.2
# Offline only. Keep the pre-reader handover distinct from both Workspace
# timing pairs and the actual PCM read loop.
[CmdletBinding()]
param([Parameter(Mandatory)][string[]]$Reports, [switch]$AsData)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
$seen=@{}
$source=$null
$all=foreach ($path in $Reports) {
    $d=Read-PlaybackReport $path
    if (!$d.Subject.Contains('PreparationStages')) { throw 'Expected a preparation diagnostic' }
    $null=& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $path -AsData
    $identity=$d.Subject.PreparationStages + $d.Subject['SpanStages'] + $d.Subject['UiStages'] + $d.Subject.Files['Midora.dll'] +
        $d.Subject.Files['audio-worker/Midora.Audio.Bass.Worker.exe'] + $d.Subject['SpanWork'] + $d.ProbeSha256
    if ($source -and $source -cne $identity) { throw 'Changed preparation source' }
    $source=$identity
    foreach ($run in $d.Runs) {
        $round="$($d.Case):$($run.Index)"
        if ($seen.ContainsKey($round)) { throw 'Repeated case' }
        $seen[$round]=$true
        $ms=1000.0/$run.Rows[0].data.frequency
        foreach ($row in $run.Rows.data) {
            if ($row.test -cne 'startup') { continue }
            $t=@{}
            foreach ($m in $row.marks) {
                if (!$t.ContainsKey([int]$m[3])) { $t[[int]$m[3]]=$m[1] }
            }
            $ui=$t.ContainsKey(133)
            $keyWork=$d.Subject.Contains('SpanWork')
            if ($keyWork) {
                $left=$row.marks | Where-Object { $_[3] -eq 123 }
                $right=$row.marks | Where-Object { $_[3] -eq 124 }
            }
            if ($ui) {
                $busy=0L; $longest=0L; $priority=$null; $queued=$null; $gap=$null
                foreach ($e in $row.marks) {
                    switch ([int]$e[3]) {
                        14 { $pauseStart=$e[4] }
                        102 { $pauseEnd=$e[4] }
                        131 {
                            $duration=$e[1]-[Math]::Max([long]$e[4],[long]$t[14])
                            if ($duration -gt 0) { $busy+=$duration }
                            if ($duration -gt $longest) { $longest=$duration; $priority=$e[6] }
                        }
                        132 {
                            if ($e[5] -gt 0) {
                                $queued=($e[4]-$e[5])*$ms
                                $gap=($e[5]-$t[14])*$ms
                            }
                        }
                        133 { $completed=$e[4]; $depth=$e[5] }
                    }
                }
            }
            [pscustomobject]@{
                Case=$d.Case; Name=$row.name; Round=$run.Index; Hits=$row.Hits
                ToDevice=($t[40]-$t[2])*$ms
                Handover=($t[21]-$t[14])*$ms
                Dispatch=($t[102]-$t[14])*$ms
                ThreadPool=($t[103]-$t[102])*$ms
                Recovery=($t[104]-$t[103])*$ms
                Host=($t[105]-$t[104])*$ms
                Root=($t[106]-$t[105])*$ms
                Claim=($t[107]-$t[106])*$ms
                NewDir=($t[108]-$t[107])*$ms
                LockFile=($t[109]-$t[108])*$ms
                Manifest=($t[110]-$t[109])*$ms
                Write=($t[111]-$t[110])*$ms
                Flush=($t[112]-$t[111])*$ms
                Close=($t[21]-$t[112])*$ms
                Stage=($t[22]-$t[21])*$ms
                Span=($t[113]-$t[21])*$ms
                SpanHit=$row.Span
                SpanEnabled=if ($t.ContainsKey(122)) { ($t[122]-$t[21])*$ms }
                SpanNative=if ($t.ContainsKey(123)) { ($t[123]-$t[122])*$ms }
                SpanKey=if ($t.ContainsKey(124)) { ($t[124]-$t[123])*$ms }
                KeyJit=if ($keyWork) { ($right[4]-$left[4])/10000.0 }
                KeyMethods=if ($keyWork) { $right[5]-$left[5] }
                KeyPause=if ($keyWork) { ($right[6]-$left[6])/10000.0 }
                SpanRegister=if ($t.ContainsKey(125)) { ($t[125]-$t[124])*$ms }
                SpanSpool=if ($t.ContainsKey(126)) { ($t[126]-$t[125])*$ms }
                SpanCopy=if ($t.ContainsKey(128)) { ($t[128]-$t[127])*$ms }
                SpanPayload=if ($t.ContainsKey(129)) { ($t[129]-$t[128])*$ms }
                SpanFlush=if ($t.ContainsKey(130)) { ($t[130]-$t[129])*$ms }
                SpanReturn=if ($t.ContainsKey(130)) { ($t[113]-$t[130])*$ms }
                Keys=if ($t.ContainsKey(114)) { ($t[114]-$t[113])*$ms }
                Register=if ($t.ContainsKey(115)) { ($t[115]-$t[114])*$ms }
                Lease=if ($t.ContainsKey(116)) { ($t[116]-$t[115])*$ms }
                Spool=if ($t.ContainsKey(117)) { ($t[117]-$t[116])*$ms }
                Bind=if ($t.ContainsKey(118)) { ($t[118]-$t[117])*$ms }
                StageFlush=if ($t.ContainsKey(119)) { ($t[119]-$t[118])*$ms }
                Rebuild=if ($t.ContainsKey(120)) { ($t[120]-$t[119])*$ms }
                ReadList=if ($t.ContainsKey(121)) { ($t[121]-$t[120])*$ms }
                Journal=if ($t.ContainsKey(121)) { ($t[22]-$t[121])*$ms }
                SendPlan=($t[23]-$t[22])*$ms
                Completed=if ($ui) { $completed }
                Depth=if ($ui) { $depth }
                PostGap=if ($ui) { $gap }
                Queued=if ($ui) { $queued }
                Busy=if ($ui) { $busy*$ms }
                Longest=if ($ui) { $longest*$ms }
                Priority=if ($ui) { $priority }
                GcPause=if ($ui) { ($pauseEnd-$pauseStart)/10000.0 }
                Tracks=$row.spec.Tracks
                Density=$row.spec.Density
                Serial=$row.serial
                From=$row.from
            }
        }
    }
}
if ($AsData) { $all } else { $all | Format-Table Case,Name,Round,ToDevice,Handover,Dispatch,ThreadPool,Recovery,Host,Claim,NewDir,Flush,Stage,ReadList }
