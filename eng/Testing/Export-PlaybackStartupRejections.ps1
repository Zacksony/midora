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
        if ($record.Case -ceq 'handoff' -and $final.error.StartsWith(
            'System.IO.InvalidDataException: missing short gesture: P2-short',[StringComparison]::Ordinal)) {
            # No audition row: there is no recorded page for the timed-out key.
            # Check its position and the preceding clean stop, not an invented
            # Gate failure, window deactivation, underrun or negative latency.
            if ($record.Preparation -cne 'A' -or $rows.Count -ne 8 -or
                ($data.test -join ',') -cne 'start,subject,device,host,adopted,startup,startup,failure' -or
                $data[5].name -cne 'initial' -or $data[5].serial -ne 1 -or
                $last.name -cne 'main' -or $last.serial -ne 2 -or $last.limitMs -ne 300 -or
                $rows[-1].session -cne "startup-$($record.Index)-3" -or
                $rows[-1].timestamp-$rows[-2].timestamp -lt 20*$data[0].frequency) {
                throw 'Missing P2 short wait rejection'
            }
            $counts=@($last.marks|Where-Object { $_[3] -eq 52 })
            $end=@($last.marks|Where-Object { $_[3] -eq 53 })
            if ($counts.Count -ne 1 -or $end.Count -ne 1 -or $counts[0][2] -ne $last.workerPid -or
                $counts[0][7] -ne 2 -or $counts[0][4] -or $counts[0][5] -or $counts[0][6] -or
                $end[0][7] -ne 2 -or $end[0][2] -ne $last.workerPid -or $end[0][6] -ne 7 -or
                $end[0][4] -le 0 -or $end[0][4] -ge $end[0][5] -or $end[0][5] -ne $last.total) {
                throw 'Wrong stop before short wait rejection'
            }
            return 'held-short-wait-timeout'
        }
        if ($record.Case -ceq 'handoff') {
            # Distinguish a lost gate handoff from a wrong physical interval,
            # an old-key event, a normal end or a realtime underrun.
            $notice=$data[-3]
            $short=$data[-4]
            if ($record.Preparation -cne 'A' -or $last.test -cne 'audition' -or $last.name -cne 'P2' -or
                $short.name -cne 'P2-short' -or $short.gate.FinalGateLengthTicks -ne 100 -or
                $last.serial -ne $short.serial+1 -or $null -ne $last.gate -or
                $notice.test -cne 'violation' -or $notice.name -cne 'End Held Preview' -or
                $notice.reason -cne 'Playback is already stopping.' -or !$final.error.Contains('wrong input length P2')) {
                throw 'Missing P2 gate rejection'
            }
            $p=@{}
            foreach ($m in $last.marks) {
                $id=[int]$m[3]
                if ($id -notin 67,66,70,47,52,53,71,48,51) { continue }
                if ($id -in 71,48,51 -or $p.ContainsKey($id) -or $m[7] -ne $last.serial -or
                    $m[2] -ne $(if ($id -in 67,66,70) { $last.uiPid } else { $last.workerPid })) {
                    throw 'Unexpected P2 handoff mark'
                }
                $p[$id]=$m
            }
            if ($p.Count -ne 6 -or $p[67][4] -ne $p[66][4] -or $p[67][5] -ne $p[66][5] -or
                $p[66][6]-$p[67][6] -ne 5000000 -or $p[70][6] -ne 1000 -or
                $p[70][4] -le 0 -or $p[70][4] -gt $p[70][5] -or $p[70][5] -ne $p[47][4] -or
                $p[52][4] -or $p[52][5] -or $p[52][6] -or $p[53][6] -ne 7 -or $p[53][4] -ge $p[53][5] -or
                $p[67][1] -ge $p[66][1] -or $p[66][1] -ge $p[70][1] -or $p[70][1] -ge $p[47][1] -or
                $p[47][1] -ge $p[52][1] -or $p[52][1] -gt $p[53][1]) {
                throw 'Inconsistent P2 replacement, input or drain'
            }
            return 'stopped-during-held-command'
        }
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
        if ($record.Case -ceq 'preview' -and $final.failures) {
            $issues=@($data | Where-Object test -ceq 'violation')
            $keys=@($data | Where-Object test -ceq 'audition')
            if ($record.Preparation -cne 'A' -or $keys.Count -ne 10 -or $issues.Count -ne $final.failures -or
                $data[0].Ahead -ne 100 -or $data[0].Request -ne 50) { throw 'Missing held underrun report' }
            $i=0
            foreach ($cmd in $keys) {
                $p=@{}
                foreach ($m in $cmd.marks) {
                    $id=[int]$m[3]
                    if ($id -notin 66,67,70,71,47,48,51,52,53) { continue }
                    if ($p.ContainsKey($id) -or $m[7] -ne $cmd.serial -or
                        $m[2] -ne $(if ($id -in 66,67,70,71) { $cmd.uiPid } else { $cmd.workerPid })) {
                        throw 'Inconsistent held mark owner'
                    }
                    $p[$id]=$m
                }
                if (!$p.ContainsKey(52) -or !$p.ContainsKey(53) -or $cmd.failure -or
                    $p[52][4] -or $p[52][5] -or $p[52][6] -ne [int]$p.ContainsKey(51)) {
                    throw 'Inconsistent held underrun totals'
                }
                if (!$p.ContainsKey(51)) { continue }
                if ($i -ge $issues.Count -or $issues[$i].name -cne $cmd.name -or
                    $issues[$i].reason -cne 'active audio allocation or underrun' -or
                    $cmd.name -cnotin 'P2-short','P2','P2-again','P2-sub' -or $p.Count -ne 9 -or !$cmd.gate) {
                    throw 'Missing held underrun gate'
                }
                $length=if ($cmd.name -ceq 'P2-short') { 100 } else { 1000 }
                if ($cmd.gate.FinalGateLengthTicks -ne $length -or $p[70][6] -ne $length -or $p[71][6] -ne $length -or
                    $p[66][6]-$p[67][6] -ne 5000*$length -or $p[70][4] -ne $cmd.gate.ConsumedFrameAtGateEnd -or
                    $p[70][5] -ne $cmd.gate.ProducerFrontierFrame -or $p[47][4] -ne $p[70][5] -or $p[71][5] -ne $p[70][5] -or
                    $p[48][6] -ne $p[70][5] -or $p[48][4]+$p[48][5] -le $p[70][5] -or
                    $p[51][4] -lt $p[70][4] -or $p[51][4] -ge $p[70][5] -or $p[51][5] -lt 0 -or $p[51][5] -ge $p[51][6] -or
                    $p[70][1] -ge $p[51][1] -or $p[51][1] -ge $p[47][1] -or $p[47][1] -gt $p[71][1] -or
                    $p[47][1] -gt $p[48][1] -or $p[48][1] -gt $p[52][1] -or
                    $p[53][6] -ne 5 -or $p[53][4] -ne $p[53][5]) { throw 'Inconsistent held shortfall or replacement' }
                $i++
            }
            if ($i -ne $issues.Count) { throw 'Mismatched held failures' }
            return 'held-replacement-underrun'
        }
        if ($record.Case -ceq 'clock' -and $final.failures -eq 1) {
            # Preserve an isolated cold underrun, not as a usable member of
            # the performance matrix. A stale or unrelated violation is not
            # sufficient: the callback, worker total and report must agree.
            $commands=@($data | Where-Object test -ceq 'startup')
            $windows=@($data | Where-Object test -ceq 'clock')
            $bad=@($data | Where-Object test -ceq 'violation')
            if ($commands.Count -ne 8 -or $windows.Count -ne 8 -or $bad.Count -ne 1 -or
                $bad[0].name -cne 'cold' -or $bad[0].reason -cne 'underruns: 1') {
                throw 'Missing clock underrun report'
            }
            $faults=0
            foreach ($cmd in $commands) {
                $lost=@($cmd.marks | Where-Object { $_[3] -eq 51 })
                $stats=@($cmd.marks | Where-Object { $_[3] -eq 52 })
                $end=@($cmd.marks | Where-Object { $_[3] -eq 53 })
                if ($stats.Count -ne 1 -or $stats[0][4] -or $stats[0][5] -or $stats[0][6] -ne $lost.Count -or
                    $end.Count -ne 1 -or $end[0][4] -ne $cmd.total -or $end[0][5] -ne $cmd.total) {
                    throw 'Inconsistent clock underrun totals'
                }
                if (!$lost.Count) { continue }
                $faults+=$lost.Count
                $gap=$lost[0]
                $range=@($cmd.marks | Where-Object {
                    $_[3] -eq 27 -and $_[1] -lt $gap[1] -and $_[4] -ge ($gap[4]+$gap[6])
                })
                if ($cmd.name -cne 'cold' -or $cmd.Hits -ne 0 -or $cmd.Span -or !$range.Count -or
                    $gap[7] -ne $cmd.serial -or $gap[2] -ne $cmd.workerPid -or $gap[1] -ge $stats[0][1] -or
                    $gap[4] -le 0 -or $gap[5] -lt 0 -or $gap[5] -ge $gap[6]) {
                    throw 'Missing cold callback shortfall with committed events'
                }
            }
            if ($faults -ne 1) { throw 'Expected one clock underrun' }
            return 'clock-cold-underrun'
        }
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
        if($source.Suite -cne 'startup' -or $source.Startup -cne 'startup-1') {throw 'Expected startup evidence'}
        $round=$source.First
        if ($source.Case -ceq 'handoff') {
            if ($source.Passed -or $source.Complete -or $source.Runs.Count -ge $source.Repeat) {
                throw 'Expected an interrupted handoff campaign'
            }
            $round+=$source.Runs.Count
        } elseif ($source.Case -ceq 'preview') {
            $failed=@($source.Runs | Where-Object { $_.Rows[-1].data.failures -gt 0 })
            if (!$source.Complete -or $source.Passed -or !$source.EvidenceRejected -or $failed.Count -ne 1 -or
                $source.Violations -ne $failed[0].Rows[-1].data.failures) { throw 'Expected one rejected preview round' }
            $round=$failed[0].Index
        } elseif ($source.Repeat -ne 1) { throw 'Expected a single startup run' }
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
        if ($reason -ceq 'clock-cold-underrun' -and
            (!$source.Complete -or $source.Passed -or !$source.EvidenceRejected -or $source.Violations -ne 1)) {
            throw 'Expected one completed, rejected clock run'
        }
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
