#requires -Version 7.2
# Isolated first-fill tracing. No delays, synthetic underruns, timer changes,
# callback allocations or polling from an extra thread.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$dir=(Resolve-Path -LiteralPath "$Destination/startup").Path
function Edit([string]$name,[string]$anchor,[string]$text) {
    $path=Join-Path $dir $name
    $src=[IO.File]::ReadAllText($path).Replace("`r","")
    $position=$src.IndexOf($anchor,[StringComparison]::Ordinal)
    if ($position -lt 0 -or $position -ne $src.LastIndexOf($anchor,[StringComparison]::Ordinal)) {
        throw "Check opening stage anchor: $name $anchor"
    }
    [IO.File]::WriteAllText($path,$src.Replace($anchor,$text),[Text.UTF8Encoding]::new($false))
}
$worker='AudioRenderAheadWorker.cs'
Edit $worker '                int free = _destination.FreeFrameCount;' @'
                int free = _destination.FreeFrameCount;
                long traceAt = _destination.WritePositionFrame;
                bool traceEarly = traceAt < 4096;
'@
Edit $worker '            while (Volatile.Read(ref _stopRequested) == 0)' @'
            int waits = 0;
            while (Volatile.Read(ref _stopRequested) == 0)
'@
$signal=[IO.File]::ReadAllText("$dir/$worker").Contains('_destination.WaitForSpace(')
$gate=if ($signal) {'                if (_destination.NeedsSpace(free, _workFrameCount))'}
      else {'                    && _destination.CapacityFrameCount - free >= _destination.PrefillFrameCount))'}
$wait=if ($signal) {'                    _destination.WaitForSpace(_workFrameCount, ref _stopRequested, ref _pauseRequested);'}
      else {'                    Thread.Sleep(1);'}
Edit $worker "$gate`n                {`n$wait" @"
$gate
                {
                    bool logWait = traceEarly && waits++ < 64;
                    if (logWait) StartupTrace.Write(141, traceAt, free);
$wait
                    if (logWait) StartupTrace.Write(142, traceAt, _destination.FreeFrameCount);
"@
Edit $worker '                AudioPullResult result = _source.PullFrames(_workBuffer, requested);' @'
                if (traceEarly) StartupTrace.Write(143, traceAt, requested);
                AudioPullResult result = _source.PullFrames(_workBuffer, requested);
                if (traceEarly) StartupTrace.Write(144, traceAt, result.FrameCount, (int)result.Status);
'@
Edit $worker '                if (result.Status == AudioPullStatus.EndOfStream)' @'
                if (traceEarly) StartupTrace.Write(145, traceAt, _destination.WritePositionFrame);
                if (result.Status == AudioPullStatus.EndOfStream)
'@
Edit 'AudioFrameRingBuffer.cs' '        int availableFrames = (int)(write - read);' @'
        int availableFrames = (int)(write - read);
        if (read < 4096) StartupTrace.Write(146, read, availableFrames, requestedFrameCount);
'@
if ($signal) {
    Edit 'AudioFrameRingBuffer.cs' '        Volatile.Write(ref _readPosition, read + copiedFrames);
        SignalProducer();' @'
        Volatile.Write(ref _readPosition, read + copiedFrames);
        long beforeSignal = GC.GetAllocatedBytesForCurrentThread();
        SignalProducer();
        long onSignal = GC.GetAllocatedBytesForCurrentThread() - beforeSignal;
        if (read < 4096 || onSignal != 0) StartupTrace.Write(147, read, onSignal, copiedFrames);
'@
}
