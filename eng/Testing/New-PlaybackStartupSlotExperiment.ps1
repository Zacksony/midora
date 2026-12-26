#requires -Version 7.2
# Only used with the isolated startup pair. The extra hooks must NOT be
# present in the timing subject or in ordinary test / release builds.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination, [switch]$Client)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
function Replace-Once([string]$source,[string]$at,[string]$new) {
    $at=$at.Replace("`r","")
    $i=$source.IndexOf($at,[StringComparison]::Ordinal)
    if ($i -lt 0 -or $i -ne $source.LastIndexOf($at,[StringComparison]::Ordinal)) {
        throw "Check startup slot anchor: $at"
    }
    $source.Replace($at,$new.Replace("`r",""))
}
function Read-Text([string]$path) {
    [IO.File]::ReadAllText((Resolve-Path -LiteralPath $path)).Replace("`r","")
}
function Write-Text([string]$path,[string]$value) {
    [IO.File]::WriteAllText($path,$value,[Text.UTF8Encoding]::new($false))
}
if (!$Client) {
    $dir="$Destination/startup"
    $bridge=Read-Text 'src/midora-audio/Midora.Audio.Bass/UnitPcmCacheIoBridge.cs'
    $bridge=Replace-Once $bridge 'private int _completionRequested;' 'private int _completionRequested;
    private bool _slotHeld, _slotIssued;'
    # Return normal backpressure from the actual reader loop. A thread sleeping
    # inside a synthetic blocking call would also block orderly disposal by fiat.
    $bridge=Replace-Once $bridge 'int index = (int)(produced % ReaderCapacityFrames);' 'if (!_slotIssued && StartupTrace.Read(7) != 0)
        {
            if (!_slotHeld) { _slotHeld = true; StartupTrace.Write(77, produced, free); }
            return false;
        }
        bool initialSlot = !_slotIssued;
        if (initialSlot) { _slotIssued = true; StartupTrace.Write(78, produced, free); }
        int index = (int)(produced % ReaderCapacityFrames);'
    $bridge=Replace-Once $bridge 'Volatile.Write(ref slot.ProducerPosition, produced + frames);' 'Volatile.Write(ref slot.ProducerPosition, produced + frames);
            if (initialSlot) StartupTrace.Write(79, produced, frames);'
    Write-Text "$dir/UnitPcmCacheIoBridge.cs" $bridge
    $worker=Read-Text "$dir/Program.cs"
    $worker=Replace-Once $worker 'if (!control.TryDequeuePendingStop(out _)) return false;' 'if (!control.TryDequeuePendingStop(out _)) return false;
            StartupTrace.Write(80, ring.AvailableFrameCount);'
    $worker=Replace-Once $worker '                        if (prepared.Pending) prepared.Dispose();
                        PublishPersistentResponse(' '                        if (prepared.Pending) prepared.Dispose();
                        if (StartupTrace.Read(8) != 0)
                        {
                            StartupTrace.Write(81, generation);
                            long deadline = Environment.TickCount64 + 8000;
                            while (StartupTrace.Read(8) != 0)
                            {
                                if (Environment.TickCount64 > deadline)
                                    throw new TimeoutException("Test response barrier was not released.");
                                Thread.Sleep(1);
                            }
                            StartupTrace.Write(82, generation);
                        }
                        PublishPersistentResponse('
    Write-Text "$dir/Program.cs" $worker
    $xml=Read-Text "$dir/Startup.targets"
    $xml=Replace-Once $xml '</Project>' @'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Audio.Bass'">
  <Compile Remove="UnitPcmCacheIoBridge.cs"/>
  <Compile Include="$(MSBuildThisFileDirectory)UnitPcmCacheIoBridge.cs"/>
</ItemGroup>
</Project>
'@
    Write-Text "$dir/Startup.targets" $xml
    return
}
$path="$Destination/PlaybackStartupCases.cs"
$case=Read-Text $path
$case=Replace-Once $case '"long" => [new(600,16,160)],' '"slots" => [new(18,16,16000)],
            "long" => [new(600,16,160)],'
$case=Replace-Once $case 'if (held) page.Set(3, 12000);' 'if (held) page.Set(3, 12000);
                bool slotCancel = group == "slots" && name == "slot-cancel";
                bool slotWait = slotCancel || group == "slots" && name == "slot-resume";
                if (slotWait) { page.Set(7, 1); page.Set(8, slotCancel ? 1 : 0); }'
$case=Replace-Once $case '                await pending;
                if (held)' @'
                await pending;
                if (slotWait)
                {
                    try
                    {
                        double deadline = Now + 10000;
                        while (!page.Has(start, 77) || !page.Has(start, 33))
                        {
                            Require(Now < deadline && s.PlaybackFailure == null, "no hit reader/prefill");
                            await Task.Delay(3);
                        }
                        await Task.Delay(120);
                        Require(!page.Has(start, 78) && !page.Has(start, 34)
                            && !page.Has(start, 37) && !page.Has(start, 40) && !s.CanEditProject,
                            "started without PCM or allowed editing during prepare");
                        if (slotCancel)
                        {
                            long trigger = Stopwatch.GetTimestamp();
                            var drain = s.StopPlaybackAsync();
                            while (!page.Has(start, 81))
                            {
                                Require(Now < deadline && !drain.IsCompleted, "missing stop response barrier");
                                await Task.Delay(3);
                            }
                            await Task.Delay(120);
                            bool locked = !s.CanEditProject && !drain.IsCompleted;
                            long release = Stopwatch.GetTimestamp();
                            page.Set(8, 0);
                            await drain;
                            long endStop = Stopwatch.GetTimestamp();
                            System.Windows.Media.CompositionTarget.Rendering -= Render;
                            Log(new { test = "interruption", name, serial, trigger, release, endStop, locked,
                                cancellation = page.Rows(start), editable = s.CanEditProject });
                            Require(locked && s.CanEditProject && !s.IsPlaybackActive && !page.Has(start, 40)
                                && s.PlaybackFailure == null && s.Document!.PublicationRevision == revision,
                                "early unlock, unexpected submission, fault or edit");
                            return;
                        }
                    }
                    finally { page.Set(7, 0); page.Set(8, 0); }
                }
                if (held)
'@
$case=Replace-Once $case 'else if (group is "long-clock" or "quick" or "main" or "cross" or "clock" or "long")' @'
else if (group == "slots")
            {
                await Play("cold", 0);
                await Play("slot-cancel", 0);
                await Play("slot-resume", 0, 2000);
                await Play("hot", 0, 2000);
            }
            else if (group is "long-clock" or "quick" or "main" or "cross" or "clock" or "long")
'@
Write-Text $path $case
