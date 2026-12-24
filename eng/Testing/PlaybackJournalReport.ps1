#requires -Version 7.2
# Independent header/PCM and cross-process ownership checks have no audio
# endpoint, controller timings or window. Validate the same data at collection,
# export and read-only verification, without claiming those measurements.
function Assert-JournalEvidence([System.Collections.IDictionary]$report) {
    if ($report.Schema -ne 1 -or $report.Suite -cnotin 'paired-journal','coordinated-journal','stem-journal','rollback-journal' -or
        $report.Commit -cnotmatch '^[0-9a-f]{40}$' -or $report.Audio -cnotmatch '^[0-9A-F]{64}$' -or
        $report.Probe -cnotmatch '^[0-9A-F]{64}$') { throw 'Invalid journal evidence header.' }
    $guard = $report.Guard
    $rows = $report.Rows
    if ($guard.peakTreePrivateBytes -le 0 -or $guard.peakTreeWorkingSetBytes -le 0) { throw 'No memory samples.' }
    if ($guard.kind -ne 'guard-complete' -or $guard.exitCode -ne 0 -or
        $guard.stopReason -or $guard.samples -le 0 -or $guard.limitBytes -ne 8GB -or $guard.reserveBytes -ne 2GB -or
        $guard.peakTreePrivateBytes -ge 8GB -or $guard.peakTreeWorkingSetBytes -ge 8GB) { throw 'Incomplete guard evidence.' }
    if ($report.Suite -ceq 'stem-journal') {
        if ($rows.Count -ne 5 -or $report.ResidualFiles -ne 0 -or $report.Fixture -cnotin 'sf2-short','sfz-long' -or
            $report.Bass -cnotmatch '^[0-9A-F]{64}$') { throw 'Incomplete stem evidence.' }
        $large=$report.Fixture -ceq 'sfz-long'
        $frames=48000L * ($large ? 2896 : 7) + 1433
        $size=(32 + 8 * $frames + (1 + [Math]::Ceiling($frames / 16384)) * 96) * 2
        for ($i=0; $i -lt 5; $i++) {
            $row=$rows[$i]
            $hits=@(0,0,2,1,2)[$i]
            if ($row.test -cne 'stem' -or $row.pass -ne $i -or $row.hits -ne $hits -or
                $row.frames -ne $frames -or $row.synthesized -ne (2-$hits)*$frames -or
                $row.verifiedBytes -ne ($i ? 8*$frames : 0) -or $row.nonzero -le 0 -or
                $row.nonzero -gt $frames*2 -or $row.nonzero -ne $rows[0].nonzero -or
                $row.volumes -ne @(0,($large ? 2 : 1),0,1,0)[$i] -or
                $row.JournalPublishedEntryCount -ne @(0,2,2,3,3)[$i] -or $row.ReusableBytes -ne ($i ? $size : 0) -or
                $row.seconds -le 0 -or ![double]::IsFinite($row.seconds)) { throw "Incomplete stem comparison $i." }
        }
        return
    }
    if ($report.Suite -ceq 'rollback-journal') {
        if ($rows.Count -ne 1 -or $rows[0].test -cne 'rollback' -or $rows[0].residual -ne 0) {
            throw 'Incomplete multi-volume rollback.'
        }
        $r=$rows[0].result
        # One 2-frame entry + the large entry's header; remaining records each
        # contain 16,384 stereo frames. Account for both Pack headers separately.
        $record=96L + 16384 * 8
        $prefix=16L + (32 + 2*8 + 2*96) + (32 + 96)
        $onFirst=[math]::Floor((2GB-$prefix)/$record)
        $index=96L * (2 + 2 + 2 + 1 + 16384)
        if ($r.first -ne $prefix+$onFirst*$record -or $r.second -ne 16+(16384-$onFirst)*$record -or
            $r.index -ne $index -or $r.PeakTransientBytes -ne $r.first+$r.second+$index -or
            $r.DeadReusableBytes -ne $r.first-16 -or $r.Live -ne 240 -or $r.Reserved -ne 0 -or
            $r.JournalPublishedEntryCount -ne 0 -or $r.TransientBytes -ne 0 -or $r.compacted -ne 256 -or
            $r.oldHit -isnot [bool] -or !$r.oldHit) { throw 'Incomplete volume rollback accounting.' }
        return
    }
    if ($report.Suite -ceq 'coordinated-journal') {
        if ($rows.Count -ne 1 -or $rows[0].test -ne 'race' -or $rows[0].rounds -ne 48 -or
            $rows[0].local -lt 0 -or $rows[0].remote -lt 0 -or
            $rows[0].local + $rows[0].remote -ne 48 -or $rows[0].recovery -isnot [bool] -or !$rows[0].recovery -or $rows[0].peerExit -ne 73 -or
            $rows[0].cost -ne 248 -or $rows[0].residual -ne 0) { throw 'Incomplete cross-process evidence.' }
        return
    }
    if ($rows.Count -ne 7 -or $rows[-1].test -ne 'complete' -or $rows[-1].cases -ne 6 -or
        $rows[-1].rejected -ne 30) { throw 'Incomplete dual-read evidence.' }
    for ($i = 0; $i -lt 6; $i++) {
        $row = $rows[$i]
        $owners = if ($i -lt 3) { 1 } else { 16 }
        $seconds = @(60,600,1800)[$i%3]
        $payload = (48000L * $seconds * 8 + 32) * $owners
        $blocks = (1 + [Math]::Ceiling(48000.0 * $seconds / 16384)) * $owners
        if ($row.test -ne 'paired' -or $row.channels -ne $owners -or $row.seconds -ne $seconds -or
            $row.rejected -ne 5 -or $row.checkedPcmBytes -ne $payload -or $row.blocks -ne $blocks -or
            $row.volumes -ne @(1,1,1,1,2,6)[$i] -or $row.ReusableBytes -ne $payload + 96 * $blocks -or
            $row.disk -ne $row.ReusableBytes + 16 * $row.volumes -or $row.directory -ne 96 * ($blocks + $row.volumes + 2) -or
            $row.PeakTransientBytes -ne $row.disk + $row.directory) { throw "Unexpected dual-read result at $i." }
        foreach ($step in 'generate','legacy','parse','adopt','verify') {
            $io = $row[$step]
            foreach ($metric in 'ms','cpu','read','write','reads','writes','alloc','mem','ws','g0','g1','g2') {
                $v = $io[$metric]
                if (($v -isnot [long] -and $v -isnot [int] -and $v -isnot [double]) -or
                    $v -lt 0 -or ![double]::IsFinite($v)) { throw "Invalid journal sample $i/$step/$metric." }
            }
        }
        if ($row.generate.write -lt $row.PeakTransientBytes -or
            $row.legacy.read -lt $blocks * 96 -or $row.verify.read -lt $payload -or
            $row.parse.read -lt $row.directory -or $row.adopt.read -lt $row.directory) {
            throw "Missing physical coverage at $i."
        }
        # Only the isolated dual reader: process counters can also include
        # JIT/measurement housekeeping and short reads. Allow a second full
        # page pass and fixed noise, never a probe of every PCM record, even
        # if the latter is unbuffered and looks cheap in bytes.
        $pages=[math]::Ceiling($row.directory/(512*96))
        $calls=2*$pages+2*$row.volumes+32
        foreach ($step in 'parse','adopt') {
            $io=$row[$step]
            if ($io.reads -lt 1 -or $io.reads -gt $calls -or $io.read -gt 2*$row.directory+64KB) {
                throw "Unexpected dual-read directory I/O at $i/$step."
            }
        }
    }
}
