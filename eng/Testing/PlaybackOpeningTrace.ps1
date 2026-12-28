#requires -Version 7.2
# Isolated 20/5 ms tracing only. This does not authorize comparing instrumented
# startup cost with normal timing runs, or skipping any release checks.
function Read-OpeningTrace($item, [long]$frequency, [ValidateSet('pass','original','miss','allocation')][string]$expect='pass') {
    if ($item.test -cne 'startup' -or $item.name -cnotin 'cold','hot' -or $frequency -le 0 -or
        $item.hz -le 0 -or $item.total -ne (4*$item.hz) -or $item.spec.Density -ne 1600 -or
        $item.spec.Tracks -ne 16 -or $item.from -ne 0) { throw 'Unexpected opening workload' }
    $marks=$item.marks
    $points=@{}
    $previous=0
    foreach($m in $marks) {
        $code=[int]$m[3]
        if ($m.Count -ne 8 -or $m[0] -le $previous -or $m[7] -ne $item.serial -or $m[1] -le 0) {
            throw 'Broken opening sequence'
        }
        $previous=$m[0]
        if ($code -notin 37,40,51,52,53,141,142,143,144,145,146,147) { continue }
        if ($m[2] -ne $item.workerPid) { throw 'Cross-worker opening trace' }
        if (!$points.ContainsKey($code)) { $points[$code]=[Collections.Generic.List[object]]::new() }
        $points[$code].Add($m)
    }
    foreach ($code in 37,40,52,53,141,142,143,144,145,146) {
        if (!$points.ContainsKey($code) -or ($code -lt 100 -and $points[$code].Count -ne 1)) {
            throw "Missing or duplicated opening stage $code"
        }
    }
    $bytes=if ($expect -eq 'allocation') {296} else {0}
    $miss=[int]($expect -eq 'miss')
    $c=$points[52][0]
    $t=$points[53][0]
    if ($c[4] -ne $bytes -or $c[5] -ne 0 -or $c[6] -ne $miss -or
        $t[4] -ne $item.total -or $t[5] -ne $item.total -or $t[6] -ne 5 -or
        $points.ContainsKey(51) -ne [bool]$miss) { throw 'Unexpected opening terminal' }
    $reads=$points[146]
    $first=$reads[0]
    if ($reads.Count -lt 2 -or $first[4] -ne 0 -or $first[5] -lt $first[6] -or
        $first[6] -le 0 -or $points[40][0][4] -ne $first[6] -or $first[1] -lt $points[37][0][1] -or
        $reads[1][4] -ne $first[6] -or $reads[1][1] -le $first[1]) {throw 'Invalid first device pull'}
    if ($miss) {
        $m=$points[51][0]
        if ($points[51].Count -ne 1 -or $m[4] -ne $reads[1][4] -or $m[5] -ne $reads[1][5] -or
            $m[6] -ne $reads[1][6] -or $m[5] -ge $m[6]) {throw 'Mismatch at second device pull'}
    } elseif ($expect -eq 'pass' -or $points.ContainsKey(147)) {
        if (!$points.ContainsKey(147) -or $points[147].Count -ne $reads.Count) {throw 'Missing signal observations'}
        for($i=0;$i -lt $reads.Count;$i++){
            $n=$points[147][$i]
            if ($n[4] -ne $reads[$i][4] -or $n[5] -ne $(if (!$i) {$bytes} else {0}) -or
                $n[6] -ne $reads[$i][6] -or $n[1] -lt $reads[$i][1]) { throw 'Mismatch at first notification' }
        }
    }
    $wake=@($points[142] | Where-Object {$_[1] -ge $first[1] -and $_[5] -gt 0})
    $next=@($points[143] | Where-Object {$_[1] -ge $first[1]})
    $write=@($points[145] | Where-Object {$_[1] -ge $first[1] -and $_[4] -ge $first[5]})
    if (!$next.Count -or !$write.Count -or $write[0][5] -le $write[0][4] -or
        $write[0][1] -lt $next[0][1]) { throw 'No refill after opening' }
    $scale=1000.0/$frequency
    [pscustomobject]@{
        Mode=$item.name
        FreeSignalMs=if ($wake.Count -and $wake[0][1] -le $next[0][1]) {($wake[0][1]-$first[1])*$scale}
        FirstRefillMs=($write[0][1]-$first[1])*$scale
        PullMs=($reads[1][1]-$first[1])*$scale
        Remaining=$reads[1][5]
        Requested=$reads[1][6]
    }
}
