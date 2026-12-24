#requires -Version 7.2
# Standalone reader for the isolated journal-timing-1 experiment. Values are
# stopwatch ticks from the same host; no synchronization to wall time.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Path)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
$check=(& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Candidate $Path -SummaryOnly) | ConvertFrom-Json
$report=Read-PlaybackReport $Path
if(!$report.Subject.Contains('Experiment') -or $report.Subject.Experiment -cnotin 'journal-timing-1','journal-release-1'){
    throw 'Expected an isolated journal timing or release experiment report.'
}
function Ms([long]$a,[long]$b) {
    if($a -gt 0 -and $b -gt 0){[Math]::Round(($b-$a)*1000.0/$frequency,4)}
}
function FlushMs([long[]] $values,[int] $field){
    if($values[$field+1]){[Math]::Round($values[$field]*1000.0/$frequency,4)}
}
foreach($run in $report.Runs) {
    if ($report.Suite -ceq 'interrupt') {
        $index=0
        foreach ($ev in ($run.Rows.data | Where-Object { $_.test -ceq 'interrupt' })) {
            $frequency=$run.workerStops[$index].Frequency
            $worker=$run.workerStops[$index].Values
            $main=$run.mainStops[$index].Values
            $observation=[ordered]@{
                Suite=$report.Suite
                Run=$run.Index
                Case=$ev.name
                Command=$ev.seekGeneration
                Passed=$check.Passed
                SeekMs=$ev.bumps[4]
                BackendStopMs=$ev.restarts[1]
                UntilDeviceMs=$worker[0]*1000.0/$frequency-$ev.seekStop
                OutputStopMs=Ms $worker[0] $worker[1]
                RenderStopMs=Ms $worker[1] $worker[2]
                CaptureMs=Ms $worker[2] $worker[7]
                DirectoryFlushes=$worker[15]
                DeviceReleaseMs=Ms $worker[8] $worker[10]
                WorkerStopToPreReplyMs=Ms $worker[0] $worker[11]
                ResponseMs=Ms $worker[11] $main[22]
                PublishMs=Ms $main[22] $main[23]
                CheckpointFlushes=$main[21]
                AfterPublishMs=$ev.seekStop+$ev.restarts[1]-$main[23]*1000.0/$frequency
            }
            if($report.Subject.Experiment -ceq 'journal-release-1'){
                $observation.UntilDisposeMs=Ms $main[23] $main[0]
                $observation.SegmentReleaseMs=Ms $main[0] $main[1]
                $observation.SpanReleaseMs=Ms $main[1] $main[2]
                $observation.Producer=$main[11] -eq 1
                $observation.ProducerReleaseMs=if ($observation.Producer){ Ms $main[2] $main[7] }
                $observation.Phase=if ($observation.Producer){ $main[12] }
                $observation.ExitPhase=if ($observation.Producer){ $main[13] }
                $observation.CancellationObservedMs=if ($observation.Producer){ Ms $main[3] $main[14] }
                $observation.HandlerMs=Ms $main[14] $main[16]
                $observation.UntilJoinedMs=Ms $main[16] $main[5]
                $observation.CancelMs=Ms $main[3] $main[4]
                $observation.JoinMs=Ms $main[4] $main[5]
                $observation.StreamCloseMs=Ms $main[5] $main[6]
                $observation.StreamDeleteMs=Ms $main[6] $main[7]
                $observation.ExchangeReleaseMs=Ms $main[7] $main[8]
                $observation.SessionReturnMs=Ms $main[8] $main[9]
                $observation.RecoveryReleaseMs=Ms $main[9] $main[10]
                $observation.IncludingProbeMs=$ev.seekStop+$ev.restarts[1]-$main[10]*1000.0/$frequency
            }
            [pscustomobject]$observation
            $index+=8
        }
        continue
    }
    $rows=@($run.Rows.data | Where-Object { $_.test -ceq 'ui' })
    for($i=0;$i -lt $rows.Count;$i++) {
        $frequency=$run.workerStops[$i].Frequency
        $worker=$run.workerStops[$i].Values
        $main=$run.mainStops[$i].Values
        $ui=$rows[$i]
        [pscustomobject][ordered]@{
            Suite=$report.Suite
            Run=$run.Index
            Case=$ui.name
            Command=$ui.command
            Passed=$check.Passed
            OutputStopMs=Ms $worker[0] $worker[1]
            RenderStopMs=Ms $worker[1] $worker[2]
            SpanFinishMs=Ms $worker[2] $worker[3]
            CaptureMs=Ms $worker[3] $worker[7]
            DrainMs=Ms $worker[4] $worker[5]
            DrainToJoinMs=Ms $worker[5] $worker[6]
            DrainToSealMs=Ms $worker[5] $worker[9]
            HeaderFlushes=$worker[17]
            HeaderFlushTotalMs=FlushMs $worker 16
            VolumeFlushes=$worker[13]
            VolumeFlushTotalMs=FlushMs $worker 12
            LastVolumeFlushMs=Ms $worker[28] $worker[29]
            LastVolumeAfterDrain=if($worker[28]){$worker[28] -ge $worker[5]}
            DirectoryFlushes=$worker[15]
            DirectoryFlushMs=FlushMs $worker 14
            DeviceReleaseMs=Ms $worker[8] $worker[10]
            WorkerStopToPreReplyMs=Ms $worker[0] $worker[11]
            ReadWaits=$worker[30]
            WriteWaits=$worker[31]
            PublishMs=Ms $main[22] $main[23]
            StageMs=Ms $main[26] $main[27]
            GenerationFlushes=$main[19]
            GenerationFlushMs=FlushMs $main 18
            CheckpointMs=Ms $main[24] $main[25]
            CheckpointFlushes=$main[21]
            CheckpointFlushMs=FlushMs $main 20
            StoppingToInputMs=[Math]::Round($ui.FirstInput-$ui.Stopping,4)
            ObservedReplyToInputMs=$ui.afterReply
            InputQueueMaxMs=$ui.end.input.max
        }
    }
}
