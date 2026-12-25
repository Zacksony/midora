#requires -Version 7.2
# Decode an isolated trace. Columns: response generation, QPC, output epoch, step, A..E.
# Reconstruct the frontier independently, without trusting the Worker's Drained bit.
[CmdletBinding()]
param([Parameter(Mandatory)]$Run, [switch]$Monitor, [switch]$Summary, [switch]$Rewinds)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if($Rewinds -and (!$Monitor -or $Summary)){throw 'Use -Rewinds with -Monitor and without -Summary.'}
function Need($condition,[string]$what) {
    if(!$condition){throw "Output trace $name : $what"}
}
$name="round $($Run.Index)"
$hz=$Run.Rows[0].data.frequency
$plays=@($Run.Rows | Where-Object { $_.data.test -ceq $(if($Monitor){'ui'}else{'tail'}) })
Need ($plays.Count -in $(if($Monitor){4}else{16,20})) 'unexpected session count'
$prev=$Run.Rows[0].timestamp
$at=0
foreach($play in $plays){
    $name=$play.session
    $d=$play.data
    $manual=!$Monitor -and $d.interrupt
    $frames=if($Monitor){$d.Total}else{$d.total}
    $tailMonitor=!$Monitor -and $d.i -in 4,5
    $events=[Collections.Generic.List[object]]::new()
    while($at -lt $Run.DrainTrace.Count){
        $v=$Run.DrainTrace[$at]
        if ($v[1] -gt $play.timestamp) {break}
        Need ($v.Count -eq 9 -and $v[0] -gt 0 -and $v[1] -gt $prev -and $v[2] -gt 0 -and $v[3] -in 0..9) 'invalid trace row'
        if(!$Monitor){ Need ($v[0] -eq $d.generation) 'wrong request' }
        $events.Add($v)
        $at++
    }
    $prev=$play.timestamp
    Need ($events.Count -gt 0) 'no observations'
    $since=0L
    if ($Rewinds) {
        $changes=@($Run.Rows | Where-Object { $_.session -ceq $name -and $_.data.test -ceq 'batch' })
    }
    $start=0L; $valid=0L; $tail=0L; $submitted=0L; $epoch=0; $last=0L
    $proof=0L; $first=0L; $cut=0L; $stop=0L; $release=0L
    $previousLast=0L; $rebuilds=0; $requestCount=0
    $reset=-1L; $ready=$false; $resetOrigin=-1L; $pending=-1L; $waits=0; $firstRequest=0
    $blocks=[Collections.Generic.List[object]]::new()
    # Callback and control buffers are distinct. Only observations excluded
    # by the device lock require cross-thread ordering; control rows are first at ties.
    $timeline=$events | Sort-Object -Stable {$_[1]}
    foreach($v in $timeline){
        $gen,$qpc,$turn,$kind,$a,$b,$c,$e,$f=$v
        Need ($gen -eq $events[0][0] -and $release -eq 0) 'cross-request or post-release callback'
        if($kind -eq 1) {
            Need ($turn -eq $epoch+1 -and $f -eq $frames -and $a -eq $b -and $a -le $c -and
                $c -le $frames -and $c-$b -le $e -and $e -gt 0 -and !$cut -and
                $(if(!$epoch){$a -eq 0}else{$ready -and $a -eq $reset})) 'bad first frontier'
            $epoch=$turn; $start=$a; $valid=$a; $tail=$submitted=$proof=0L
            $last=if($start -eq $frames){$previousLast}else{0L}
            $blocks.Clear(); $ready=$false; $reset=$resetOrigin=$pending=-1L
            continue
        }
        Need ($epoch -gt 0 -and $turn -eq $epoch) 'wrong epoch'
        switch ($kind) {
            0 {
                Need ($resetOrigin -lt 0 -and $a -gt 0 -and $b -ge 0 -and $b -le $a) 'invalid callback'
                if(!$firstRequest){ $firstRequest=$a }
                if ($b -gt 0) {
                    Need (!$proof -and !$first -and !$stop) 'content after completion'
                    $last=$qpc
                    $tail=$submitted+$b
                    $valid+=$b
                } elseif($valid -lt $frames){$waits++}
                $submitted+=$a
                Need ($submitted -eq $c -and $valid -eq $e -and $valid -eq $f -and $valid -le $frames) 'content or ring divergence'
                $blocks.Add($v)
            }
            {$_ -in 2,5} {
                Need ($a -eq $submitted -and $b -eq $tail -and $valid -eq $c -and
                    $e -ge 0 -and $f -eq [int](!$tail -or $a-$e -ge $b) -and
                    $resetOrigin -lt 0 -and !$cut) 'incoherent queue snapshot'
                if ($kind -eq 2) {
                    if ($tailMonitor) {Need ($qpc -ge $d.monitorQpc) 'unexpected rewind before monitoring'}
                    $previousLast=$last
                    $rebuilds++
                    $snapshotAt=$qpc; $queued=$e
                    $resetOrigin=$start
                    $left=[Math]::Max(0L, [long]($submitted-$e))
                    foreach($block in $blocks){
                        if (!$left){break}
                        $resetOrigin += [Math]::Min([long]$block[5], [long]$left)
                        $left -= [Math]::Min([long]$block[4], [long]$left)
                    }
                } else {
                    Need ($valid -eq $frames -and $last -gt 0 -and $qpc -ge $last) 'premature observation'
                    if($pending -lt 0){$pending=if($b){[Math]::Max(0L,[long]($b-($a-$e)))}else{0L}}
                    if ($f -and !$proof){$proof=$qpc}
                }
            }
            3 {
                Need ($resetOrigin -ge 0 -and $a -eq $resetOrigin -and $b -eq $valid -and $reset -lt 0) 'bad rewind'
                $reset=$a
                if ($Rewinds) {
                    # A batch row is written after the UI has enqueued the commands.
                    # Include the first following callback as the publication of
                    # its content position can precede its diagnostic timestamp.
                    # This is a conservative cross-check, not an IPC command log.
                    $group=@($changes | Where-Object { $_.timestamp -gt $since -and $_.timestamp -le $snapshotAt })
                    $bound=$lag=$margin=$null
                    if ($group.Count) {
                        $when=$group[-1].timestamp
                        $lag=($snapshotAt-$when)*1000.0/$hz
                        $bound=0L
                        foreach($sample in $timeline){
                            if ($sample[1] -gt $snapshotAt){break}
                            if ($sample[3] -ne 0){continue}
                            $bound=[Math]::Max([long]$bound,[long]$sample[7])
                            if ($sample[1] -gt $when){break}
                        }
                        $margin=$a-[Math]::Max(0L,[long]($bound-$d.buffer))
                    }
                    [pscustomobject]@{
                        name=$name; epoch=$turn; buffer=$d.buffer; queued=$queued; valid=$valid; origin=$a
                        commands=($group | ForEach-Object {$_.data.i}) -join ','
                        lagMs=$lag; upper=$bound; margin=$margin
                    }
                    $since=$qpc
                }
            }
            4 {
                Need ($reset -ge 0 -and $a -eq $reset -and $a -eq $b -and $a -eq $c -and $a -eq $e -and $f -gt 0) 'producer was not reset'
                $ready=$true
                $requestCount+=$f
            }
            6 {
                Need (!$manual -and !$first -and $proof -gt 0 -and $last -le $proof -and $proof -le $qpc -and
                    $a -eq $frames -and $b -eq $frames -and $reset -lt 0) 'Completed before proof'
                $first=$qpc
            }
            7 {
                Need (!$cut -and $a -eq [int]$manual -and $b -eq $frames -and
                    $(if($manual){!$proof -and !$first -and $qpc -ge $d.handoff}else{$first -gt 0})) 'wrong Stop disposition'
                $cut=$qpc
            }
            8 {
                Need ($cut -gt 0 -and !$stop -and $a -eq $frames) 'stop order'
                $stop=$qpc
            }
            9 {
                Need ($stop -gt 0 -and $a -eq $frames -and $a -eq $b -and $a -eq $c) 'device not quiescent'
                $release=$qpc
            }
        }
    }
    Need ($release -gt 0 -and $last -gt 0 -and $cut -ge $last -and
        $valid -eq $frames -and $resetOrigin -lt 0 -and !$ready) 'incomplete tail'
    if (!$Monitor) {
        Need ($release -le $d.returned -and $first -le $d.handoff) 'invalid generation handoff'
        if($tailMonitor){
            Need ($epoch -ge 2 -and $requestCount -ge $(if($d.i -eq 4){2}else{4})) 'missing tail replacement'
        } else { Need ($epoch -eq 1) 'unexpected generation' }
    } elseif ($d.name -like '*-vbatch') { Need ($epoch -gt 1) 'monitor update did not rebuild' }
    Need ($epoch -eq $rebuilds+1) 'a generation was lost'
    if ($Summary) {
        [pscustomobject]@{
            name=$name; frames=$frames; stop=$manual; generations=$epoch; firstRequest=$firstRequest
            waits=$waits; last=$last; pending=$pending; proof=$proof; first=$first; cut=$cut; release=$release
            drainMs=if($proof){($proof-$last)*1000.0/$hz}; stopMs=($stop-$cut)*1000.0/$hz
        }
    }
}
Need ($at -eq $Run.DrainTrace.Count) 'trailing unassigned observation'
