#requires -Version 7.2
# Offline proof for the DX2 product-path experiment and its D1 counterfactual.
# Uses separate reports, never approximates a hit from elapsed wall time.
[CmdletBinding()]
param([Parameter(Mandatory)][string[]] $Report, [switch] $CheckPitchHandoff)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/PlaybackReport.ps1"

function Require([bool]$ok, [string]$message) {
    if (!$ok) { throw "Stopped output ($file): $message" }
}

foreach ($file in $Report) {
    $null = & "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $file -AsData
    $r = Read-PlaybackReport $file
    Require ($r.StartupDevice -cin 'D1','DX2' -and !$r.Minimal -and
        $r.Case -cin 'retention','idle','handoff','main','interleave') 'wrong comparison or incomplete tracing'
    $dx = $r.StartupDevice -ceq 'DX2'
    foreach ($run in $r.Runs) {
        $previous = $null
        $idle = @()
        $wait = 0
        $opens = $hits = $freed = $handoffs = 0
        $oldest = 0L
        $pitch = $false
        $adopted = @($run.Rows.data | Where-Object test -eq adopted)
        Require ($adopted.Count -eq 1) 'expected one project'
        $worker = $adopted[0].worker
        $lastSlot = 0
        $command = 0
        foreach ($item in $run.Rows.data) {
            if ($item.test -ceq 'idle') {
                Require (!$wait -and $item.wait -gt 0 -and $item.end -gt $item.now -and
                    $item.serial -eq $command + 1) 'invalid idle period'
                $idle = $item.marks
                foreach ($idleMark in $idle) {
                    Require ($idleMark.Count -eq 8 -and $idleMark[0] -eq (++$lastSlot) -and
                        $idleMark[7] -eq $command -and $idleMark[3] -in 58,150) 'unrelated or missing idle record'
                }
                $wait = $item.wait
                continue
            }
            if ($item.test -cnotin 'startup','audition','pitch') { continue }
            $isPitch = $item.test -ceq 'pitch'
            $name = if ($isPitch) { 'P1' } else { $item.name }
            $command = $item.serial
            # Interleave names the two 3500 ms waits by role, not by duration.
            # Pin the expected interval to the schedule, never to the observed row.
            $expectedWait = if ($r.Case -ceq 'interleave' -and $name -cin 'control','end') {
                3500
            } elseif ($name -cmatch '^wait-([0-9]+)$') { [int]$Matches[1] } else { 0 }
            if ($wait -or $expectedWait) {
                Require ($wait -eq $expectedWait -and $wait -eq $item.wait -and
                    $item.marks[0][0] -eq $lastSlot + 1) 'missing or different idle interval'
            }
            $lastSlot = $item.marks[-1][0]
            # Expiry starts in the idle interval and may finish after the UI
            # command. Check the union in trace order, not independent rows.
            $steps = @{}
            $codes = foreach ($mark in ($idle + $item.marks)) {
                $code = [int]$mark[3]
                if ($code -notin 28,29,43,45,46,52,53,56,57,58,60,64,150) { continue }
                Require ($mark.Count -eq 8 -and $mark[2] -eq $worker -and !$steps.Contains($code)) "$name duplicate or unrelated $code"
                $steps[$code] = $mark
                $code
            }
            $idle = @()
            $wait = 0
            $order = $codes -join ' '
            $expiry = $name -cin 'wait-5000','wait-5300','wait-30000','wait-120000' -or
                ($name -ceq 'wait-4600' -and $steps.Contains(58))
            $drop = $dx -and ($expiry -or $isPitch -or $name -ceq 'invalidated')
            if ($drop) {
                $reason = if ($expiry) { 1 } elseif ($isPitch) { 5 } else { 4 }
                Require ($null -ne $previous -and $steps.Contains(58) -and $steps.Contains(150)) "$name missing Free"
                $retire = $steps[58]
                $free = $steps[150]
                Require ($retire[4] -eq $reason -and $retire[6] -eq $previous[6] -and
                    $retire[5] -ge 0 -and ($retire[5] -ge 5000) -eq $expiry -and
                    $previous[1] -le $retire[1] -and $retire[1] -le $free[1] -and
                    $free[4] -ge $retire[5] -and $free[5] -eq 0) "$name wrong reason, age, owner or Free"
                $previous = $null
                $freed++
            }
            if ($CheckPitchHandoff) {
                # No device lease may cross P1. Verify a fresh Init and a
                # one-shot lookup in BOTH directions on a stable endpoint.
                $detail = @($item.marks | Where-Object { $_[3] -in 28,43,46,57,58,60,64,150,155,156,157,158,159,160,161,162,163 })
                $hint = if ($dx) { '163 ' } else { '' }
                if ($isPitch -or $pitch) {
                    $want = if ($isPitch) {
                        $(if ($dx) { '58 150 ' } else { '' }) + "155 156 ${hint}157 160 161 162 158 60"
                    } else { "64 28 159 ${hint}46 160 161 162 43" }
                    Require (($detail.ForEach({ $_[3] }) -join ' ') -ceq $want) "$name wrong hint / fresh Init sequence"
                    $time = 0
                    foreach ($event in $detail) {
                        Require ($event[2] -eq $worker -and $event[1] -ge $time) "$name inconsistent release / init"
                        $time = $event[1]
                    }
                    $handoffs++
                } else {
                    Require (!@($detail | Where-Object { $_[3] -eq 163 }).Count) "$name unexpected lookup hint"
                }
            }
            if ($isPitch) {
                Require (!$pitch -and ((!$dx -and $order -ceq '60') -or
                    ($dx -and $order -ceq '58 150 60' -and $steps[150][1] -lt $steps[60][1]))) 'P1 did not get exclusive ownership'
                $pitch = $true
                continue
            }
            $expected = if ($pitch) { '64 ' } else { '' }
            if ($drop) {
                # Timer can run before, during, or after receipt of the probe,
                # but Free must finish before opening a replacement.
                Require ($steps.Contains(46) -and $steps[150][1] -lt $steps[46][1] -and
                    $order -match '^(58 150 28|58 28 150|28 58 150) 46 ') "$name unsafe reopen"
                $order = '28 46 ' + ($order -split ' 46 ',2)[1]
            }
            $kind = if ($item.test -ceq 'startup') { 1 } else { 2 }
            $expected += '28 '
            if ($null -eq $previous) {
                $expected += '46 43 '
                $opens++
            } else {
                Require ($steps.Contains(57)) "$name missing revalidation"
                $take = $steps[57]
                Require ($take[4] -eq $previous[4] -and $take[5] -eq $kind -and $take[6] -ge 0 -and
                    $take[6] -lt 5000 -and $take[1] -ge $previous[1]) "$name stale or wrong lease"
                $oldest = [Math]::Max($oldest,[long]$take[6])
                $expected += '57 '
                $hits++
            }
            $expected += '45 29 '
            if ($dx) {
                Require ($steps.Contains(56) -and $steps[56][4] -eq $kind -and $steps[56][6] -gt 0) "$name did not park a used device"
                $previous = $steps[56]
                $expected += '56 '
            }
            $expected += '52 53'
            Require ($order -ceq $expected) "$name expected $expected, got $order"
            $pitch = $false
        }
        Require (!$pitch -and !$wait -and $opens -gt 0) 'incomplete schedule'
        if ($CheckPitchHandoff) { Require ($handoffs -eq 2) 'incomplete P1 round trip' }
        [pscustomobject]@{
            Scenario=$r.Case; Policy=$r.StartupDevice; Run=$run.Index
            Fresh=$opens; Reused=$hits; FreeBeforeNext=$freed; MaxReuseAgeMs=$oldest
        }
    }
}
