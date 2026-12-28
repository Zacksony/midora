#requires -Version 7.2
# VI-e. Additional observer only; not the ordinary overhead or throughput matrix.
[CmdletBinding()]
param([string]$Archive="$PSScriptRoot/Baselines/Playback-VIe", [switch]$AsData)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"

function Require([bool]$ok,[string]$reason) {
    if (!$ok) { throw "Bad Worker observation: $reason" }
}
function Pin([string]$key,$value) {
    $json=ConvertTo-Json -Depth 24 -Compress -InputObject $value
    if ($pin.Contains($key)) { Require ($pin[$key] -ceq $json) "changed $key" }
    else { $pin[$key]=$json }
}
$pin=@{}
$finish=[datetimeoffset]::MinValue
$orders='03z','3z0','z03','z30','0z3','30z'
$result=foreach ($round in 0..5) {
    $reference="$Archive/costsf0$round.json.gz"
    foreach ($arm in $orders[$round].ToCharArray()) {
        $tag="costsf$arm$round"
        $path="$Archive/$tag.json.gz"
        $pair=@{Candidate=$path;SummaryOnly=$true}
        if ($arm -cne '0') { $pair.Baseline=$reference }
        $ledger=(& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" @pair) | ConvertFrom-Json -AsHashtable
        Require ($ledger.Passed -and !$ledger.Failures.Count -and !$ledger.Missing.Count -and
            $ledger.Experiment -ceq 'production') "ledger $tag"
        $doc=Read-PlaybackReport $path
        Require ($doc.Suite -ceq 'buffers' -and $doc.WorkerCost -ceq 'process-threads-1' -and
            $doc.First -eq $round -and $doc.Repeat -eq 1 -and $doc.Audio -and !$doc.Window) "workload $tag"
        Require ($finish -le [datetimeoffset]$doc.Started -and
            [datetimeoffset]$doc.Started -lt [datetimeoffset]$doc.Finished) "overlap or wrong order $tag"
        $finish=[datetimeoffset]$doc.Finished
        Pin "subject/$arm" $doc.Subject
        Pin sdk $doc.Subject.Sdk
        Pin "worker/$arm" $ledger.Worker
        foreach ($key in 'OS','LogicalCores','Processor','ProbeSha256','CacheProbeSha256','ProbeReferenceSha256') {
            Pin $key $doc[$key]
        }
        $one=$doc.Runs[0]
        Require (!$one.ResidualFiles -and !$one.ResidualBytes) "residuals $tag"
        $header=$one.Rows[0].data
        Require ($header.bank -and $header.volumeDb -eq -90) "bank/volume $tag"
        foreach ($key in $header.Keys) {
            if ($key -cne 'repeat') { Pin "header/$key" $header[$key] }
        }
        $rows=$one.Rows.data
        $inputData=$rows | Where-Object test -ceq input
        Pin fixture @($inputData.input,$inputData.Exact,$inputData.Musical)
        Pin endpoint @($rows | Where-Object test -ceq device)
        $plays=@($rows | Where-Object test -ceq play)
        foreach ($j in 0,1) {
            $d=$plays[$j]
            $mode=if ($j) { 'H' } else { 'C' }
            Require ($d.name -ceq "$round-1600-16-active-full-$mode" -and $d.hot -eq [bool]$j -and
                $d.Hits -eq (16*$j) -and $d.Bound -eq 16 -and !$d.Span -and $d.total -eq 192000 -and
                $d.LastFrame -eq $d.total -and $d.Rendered -eq $d.total -and $d.released -and
                !$d.Under -and !$d.buffers -and !$d.Alloc1 -and !$d.Alloc2) "play $tag/$mode"
            Pin "audio/$mode" @($d.hz,$d.buf,$d.mode,$d.ProducerAtStop.EmittedRecordCount)
            $w=$d.workerCost
            $duration=$w.end-$w.begin
            $cycles=($w.roles.sums.Cycles | Measure-Object -Sum).Sum
            $ratio=$cycles/$w.total.Cycles
            # No forced reconciliation of non-atomic OS counters. Keep the
            # unmatched count and sum/process ratio even for small samples.
            foreach ($group in @([pscustomobject]@{group='process';count=1;sums=$w.total})+@($w.roles)) {
                $c=$group.sums
                [pscustomobject]@{
                    Arm=[string]$arm;Round=$round;Play=$mode;Role=$group.group;Members=$group.count
                    Elapsed=$duration;SampleMs=[math]::Max($w.firstMs,$w.lastMs)
                    Entered=$w.entered;Exited=$w.exited;CycleCoverage=$ratio
                    UserMsPerSecond=$c.User/(10.0*$duration)
                    KernelMsPerSecond=$c.Kernel/(10.0*$duration)
                    CyclesPerMs=$c.Cycles/$duration
                    CpuMsPerSecond=($c.Kernel+$c.User)/(10.0*$duration)
                    Read=$w.read;Write=$w.write;LiveCpu=$d.wLive.cpu*1000/$d.wLive.ms
                }
            }
        }
    }
}
Require ((@('0','3','z') | ForEach-Object { $pin["worker/$_"] } | Sort-Object -Unique).Count -eq 3) 'repeated build'
if ($AsData) { $result } else { $result | ConvertTo-Json -Depth 5 }
