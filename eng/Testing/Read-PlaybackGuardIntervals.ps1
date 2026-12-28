#requires -Version 7.2
# Relative windows from main-process Stopwatch anchored to its own UTC observation.
# Guard intervals are not device periods and do not timestamp the underrun callback.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][object[]]$Rows,
    [Parameter(Mandatory)][long[]]$UtcTicks,
    [Parameter(Mandatory)][int]$Samples
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if ($Samples -lt 2 -or $Samples -ne $UtcTicks.Length -or $Rows[0].data.test -cne 'start') {
    throw 'Guard sample count or row header mismatch.'
}
$hz=[long]$Rows[0].data.frequency
if ($hz -le 0) { throw 'Missing monotonic frequency.' }
for ($i=1;$i -lt $Samples;$i++) {
    if ($UtcTicks[$i] -le $UtcTicks[$i-1]) { throw 'Non-monotone UTC samples.' }
}
$utc0=([datetimeoffset]$Rows[0].utc).UtcTicks
$stamp0=[long]$Rows[0].timestamp
if ($UtcTicks[0] -gt $utc0 -or $UtcTicks[-1] -lt ([datetimeoffset]$Rows[-1].utc).UtcTicks) {
    throw 'Wrong interval source or incomplete coverage.'
}
$next=1
foreach ($r in $Rows) {
    $v=$r.data
    if ($v.test -cne 'play') { continue }
    $utc=([datetimeoffset]$r.utc).UtcTicks
    $offset=($r.timestamp-$stamp0)*1000.0/$hz
    $drift=($utc-$utc0)/10000.0-$offset
    if ([math]::Abs($drift) -gt 10) { throw 'UTC moved relative to Stopwatch.' }
    $t=$r.timestamp*1000.0/$hz
    $begin=$utc-[long](($t-$v.ready)*10000)
    $end=$utc-[long](($t-$v.stop+$v.stopMs)*10000)
    if ($begin -ge $end -or $end -gt $utc) { throw 'Invalid play window.' }
    $intervals=[Collections.Generic.List[long]]::new()
    $longest=0L
    $last=0L
    while ($next -lt $Samples -and $UtcTicks[$next] -le $end) {
        if ($UtcTicks[$next-1] -ge $begin) {
            $dt=$UtcTicks[$next]-$UtcTicks[$next-1]
            $intervals.Add($dt)
            if ($dt -gt $longest) { $longest=$dt; $last=$UtcTicks[$next] }
        }
        $next++
    }
    if (!$intervals.Count) { throw 'No independent intervals in play window.' }
    $intervals.Sort()
    $median=($intervals[($intervals.Count-1) -shr 1]+$intervals[$intervals.Count -shr 1])/20000.0
    [pscustomobject]@{
        Name=$v.name; Under=$v.Under; BufferMs=$v.bufferMs
        Begin=[datetime]::new($begin,[DateTimeKind]::Utc); End=[datetime]::new($end,[DateTimeKind]::Utc)
        Count=$intervals.Count; MaxMs=$longest/10000.0; MedianMs=$median
        LongestEnd=[datetime]::new($last,[DateTimeKind]::Utc); ClockDriftMs=$drift
    }
}
