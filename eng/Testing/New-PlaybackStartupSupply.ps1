#requires -Version 7.2
# Diagnostic only: extra producer-thread observations in a private measurement
# build. No extra I/O, allocations or managed code on callback or render threads.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$dir="$Destination/startup"
function Once([string]$source,[string]$at,[string]$text) {
    $at=$at.Replace("`r","")
    $i=$source.IndexOf($at,[StringComparison]::Ordinal)
    if ($i -lt 0 -or $i -ne $source.LastIndexOf($at,[StringComparison]::Ordinal)) {
        throw "Audit the supply anchor: $at"
    }
    $source.Replace($at,$text.Replace("`r",""))
}
function Source([string]$path) {
    [IO.File]::ReadAllText((Resolve-Path -LiteralPath $path)).Replace("`r","")
}
function Generate([string]$name,[string]$text) {
    [IO.File]::WriteAllText("$dir/$name",$text,[Text.UTF8Encoding]::new($false))
}
$prod=Source "$dir/MidiRenderEventStreamProtocol.cs"
$prod=Once $prod '                int bufferedRecords = 0;' '                bool measureWindow = producedThrough < 96000;
                if (measureWindow) {
                    StartupTrace.Write(83, producedThrough, sliceEnd);
                    RollingProbe.Begin();
                }
                int bufferedRecords = 0;'
$prod=Once $prod '                if (interruptedForRewind)' '                if (measureWindow) {
                    RollingProbe.Send(StartupTrace.Write);
                    StartupTrace.Write(87, sliceEnd, emittedThisSlice);
                }
                if (interruptedForRewind)'
Generate 'MidiRenderEventStreamProtocol.cs' $prod
$pure=Source 'src/midora-core/Midora.Compiler/PureMidiPagedCanonicalSource.cs'
$pure=Once $pure '            foreach (CanonicalMidiRenderEventPage page in sorter.ReadPages(cancellationToken))' '            RollingProbe.Gathered();
            foreach (CanonicalMidiRenderEventPage page in sorter.ReadPages(cancellationToken))'
Generate 'PureMidiPagedCanonicalSource.cs' $pure
$sort=Source 'src/midora-core/Midora.Compiler/BoundedCanonicalMidiRenderEventSorter.cs'
$sort=Once $sort '            _buffer.Sort(_comparer);' '            _buffer.Sort(_comparer);
            RollingProbe.Sorted(_buffer.Count);'
Generate 'BoundedCanonicalMidiRenderEventSorter.cs' $sort
$pack=Source 'src/midora-core/Midora.Domain/PureMidiContentPack.cs'
$pack=Once $pack '        object result = _decodedCache.GetOrAdd(' '        long rollingStart = RollingProbe.StartAccess();
        object result = _decodedCache.GetOrAdd('
$pack=Once $pack '        if (cacheHit) Interlocked.Increment(ref _pageCacheHitCount);' '        RollingProbe.FinishAccess(rollingStart, cacheHit);
        if (cacheHit) Interlocked.Increment(ref _pageCacheHitCount);'
Generate 'PureMidiContentPack.cs' $pack
# Capture one batch wall interval on the producer, not a sum of
# overlapping GetDecodedPage times. Helpers only update local counts.
$batchPath = 'src/midora-core/Midora.Domain/PureMidiContentPack.ColdBatch.cs'
if (Test-Path -LiteralPath $batchPath) {
    $batch = Source $batchPath
    $batch = Once $batch '                Parallel.For(0, Count, options, (i, loop) =>' '                var trace = RollingProbe.StartBatch();
                Parallel.For(0, Count, options, (i, loop) =>'
    $batch = Once $batch '                        slot.Value = slot.Pack.GetDecodedPage(slot.Page.Index, token);' '                        RollingProbe.Enter(trace);
                        try { slot.Value = slot.Pack.GetDecodedPage(slot.Page.Index, token); }
                        finally { RollingProbe.Exit(); }'
    $batch = Once $batch '                return lanes;' '                RollingProbe.EndBatch(trace, Count);
                return lanes;'
    Generate 'PureMidiContentPack.ColdBatch.cs' $batch
}
$impl=@'
using System;
using System.Diagnostics;

// The producer emits all timestamps. Job counters are bound for the duration
// of a single GetDecodedPage call, including on the initiating thread.
public static class RollingProbe
{
    [ThreadStatic] private static bool active;
    [ThreadStatic] private static long accessed, missed, accessTicks, missTicks, gathered, sorted, count, initialBytes;
    [ThreadStatic] private static Batch? job;
    [ThreadStatic] private static long readParallel, missedParallel, wallParallel;
    public sealed class Batch
    {
        internal long Reads, Misses;
        internal readonly long Start = Stopwatch.GetTimestamp();
    }
    public static Batch? StartBatch() => active ? new() : null;
    public static void Enter(Batch? trace) => job = trace;
    public static void Exit() => job = null;
    public static void EndBatch(Batch? trace, int expected)
    {
        if (trace is null) return;
        if (!active || readParallel != 0 || trace.Reads != expected)
            throw new InvalidOperationException("Missing or duplicate parallel supply.");
        wallParallel = Stopwatch.GetTimestamp() - trace.Start;
        readParallel = trace.Reads;
        missedParallel = trace.Misses;
    }
    public static void Begin()
    {
        accessed = missed = accessTicks = missTicks = gathered = sorted = count = 0;
        readParallel = missedParallel = wallParallel = 0;
        initialBytes = GC.GetAllocatedBytesForCurrentThread();
        active = true;
    }
    public static long StartAccess() => active && job is null ? Stopwatch.GetTimestamp() : 0;
    public static void FinishAccess(long start, bool hit)
    {
        if (job is not null)
        {
            System.Threading.Interlocked.Increment(ref job.Reads);
            if (!hit) System.Threading.Interlocked.Increment(ref job.Misses);
            return;
        }
        if (start == 0) return;
        long ticks = Stopwatch.GetTimestamp() - start;
        accessed++;
        accessTicks += ticks;
        if (!hit) { missed++; missTicks += ticks; }
    }
    public static void Gathered()
    {
        if (active) gathered = Stopwatch.GetTimestamp();
    }
    public static void Sorted(int n)
    {
        if (active) { sorted = Stopwatch.GetTimestamp(); count = n; }
    }
    public static void Send(Action<int,long,long,long> emit)
    {
        active = false;
        emit(84, accessed, missed, accessTicks);
        emit(85, gathered, sorted, count);
        emit(86, missTicks, GC.GetAllocatedBytesForCurrentThread() - initialBytes, 0);
        emit(88, readParallel, missedParallel, wallParallel);
    }
}
'@
Generate 'RollingProbe.cs' $impl
$targets=Source "$dir/Startup.targets"
$targets=Once $targets '</Project>' @'
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Common'">
    <Compile Include="$(MSBuildThisFileDirectory)RollingProbe.cs"/>
  </ItemGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Domain'">
    <Compile Remove="PureMidiContentPack.cs"/>
    <Compile Include="$(MSBuildThisFileDirectory)PureMidiContentPack.cs"/>
    <Compile Remove="PureMidiContentPack.ColdBatch.cs" Condition="Exists('PureMidiContentPack.ColdBatch.cs')"/>
    <Compile Include="$(MSBuildThisFileDirectory)PureMidiContentPack.ColdBatch.cs" Condition="Exists('PureMidiContentPack.ColdBatch.cs')"/>
  </ItemGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Compiler'">
    <Compile Remove="PureMidiPagedCanonicalSource.cs;BoundedCanonicalMidiRenderEventSorter.cs"/>
    <Compile Include="$(MSBuildThisFileDirectory)PureMidiPagedCanonicalSource.cs"/>
    <Compile Include="$(MSBuildThisFileDirectory)BoundedCanonicalMidiRenderEventSorter.cs"/>
  </ItemGroup>
</Project>
'@
Generate 'Startup.targets' $targets
