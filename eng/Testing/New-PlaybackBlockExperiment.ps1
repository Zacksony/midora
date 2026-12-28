#requires -Version 7.2
# Reproduce report 15 § readblocks, only in a disposable Native AOT build.
# Fail closed on source drift, never change any product file.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
function Edit([string]$source,[string]$match,[string]$replacement) {
    $match=$match.Replace([string][char]13,'')
    if($source.IndexOf($match,[StringComparison]::Ordinal) -lt 0 -or
        $source.IndexOf($match,[StringComparison]::Ordinal) -ne $source.LastIndexOf($match,[StringComparison]::Ordinal)) {
        throw "Block experiment no longer matches this revision: $match"
    }
    $source.Replace($match,$replacement.Replace([string][char]13,''))
}
function Input-Text([string]$path) {
    $content=[IO.File]::ReadAllText((Resolve-Path -LiteralPath $path)).Replace([string][char]13,'')
    return $content
}
$files=New-Item -Type Directory -Path "$Destination/block"
$bridge=Input-Text 'src/midora-audio/Midora.Audio.Bass/UnitPcmCacheIoBridge.cs'
$worker=Input-Text 'src/midora-audio/Midora.Audio.Bass.Worker/Program.cs'
# One variable inside the same Worker, C/H/X/Y/K. H,K copy each slice
# from a single freshly verified scratch block (the pre-e policy). X,Y
# execute the product code, including its ring, cursor and slot allocator.
$bridge=Edit $bridge '            _slotCount = Math.Min(packStreams, MaximumBlockSlots);' @'
            if (!BlockExperiment.Hold)
            {
                _slotCount = 1;
                _fallback = GC.AllocateUninitializedArray<byte>(MaximumBlockPayloadBytes);
                packStreams = 0;
            }
            else _slotCount = Math.Min(packStreams, MaximumBlockSlots);
'@
$bridge=Edit $bridge '            int length = (int)extent.PayloadLength;' @'
            int length = (int)extent.PayloadLength;
            if (!BlockExperiment.Hold)
            {
                Span<byte> legacy = _fallback.AsSpan(0, length);
                ReadAndValidatePackExtent(entry.Key, entry.PayloadLength, extent, legacy);
                _fallbackReads++;
                legacy.Slice(offset, destination.Length).CopyTo(destination);
                return;
            }
'@
$bridge=Edit $bridge '            Span<byte> header = _headerBuffer;' @'
            long readStart = System.Diagnostics.Stopwatch.GetTimestamp();
            Span<byte> header = _headerBuffer;
'@
$bridge=Edit $bridge '            _payloadBytes += payload.Length;' @'
            _payloadBytes += payload.Length;
            BlockExperiment.Read(key, extent.BlockIndex, payload.Length, readStart);
'@
$bridge=Edit $bridge '            _free.Clear();' @'
            BlockExperiment.Publish(Counts);
            _free.Clear();
'@
$bridge += @'

internal static class BlockExperiment
{
    private static int _index;
    internal static bool Hold;
    private static long _accepted, _first, _last, _start, _before, _bytes, _ticks, _early;
    private static long _native, _readWaits, _writeWaits;
    private static int _keys, _published;
    private static readonly string?[] Keys = new string?[16];
    private static readonly ulong[] Seen = new ulong[16];
    private static SegmentPcmCacheIoBridge.PackReadCounts _stats;
    internal static void Start()
    {
        _accepted = System.Diagnostics.Stopwatch.GetTimestamp();
        Hold = ++_index is 3 or 4;
        _first = _last = _start = _before = _bytes = _ticks = _early = 0;
        _native = _readWaits = _writeWaits = -1;
        _keys = _published = 0;
        _stats = default;
        Array.Clear(Seen);
        Array.Clear(Keys);
    }
    internal static void StartingDevice()
    {
        Volatile.Write(ref _start, System.Diagnostics.Stopwatch.GetTimestamp());
    }
    internal static void Read(string key, int index, int count, long begin)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_first == 0) _first = begin;
        _last = now;
        _ticks += now - begin;
        long cutoff = Volatile.Read(ref _start);
        if (cutoff == 0 || now < cutoff)
        {
            _before++;
            _bytes += count;
            _early += now - begin;
        }
        int i = 0;
        while (i < _keys && !ReferenceEquals(Keys[i], key)) i++;
        if (i == _keys) Keys[_keys++] = key;
        if ((uint)index >= 54 || (index == 0 ? count != 32 : index == 53 ? count != 96256 : count != 131072))
            throw new InvalidDataException("Unexpected PCM extent size.");
        Seen[i] |= 1UL << index;
    }
    internal static void Publish(SegmentPcmCacheIoBridge.PackReadCounts counts)
    {
        _stats = counts;
        _published++;
    }
    internal static void AfterJoin(BassMidiRenderer renderer)
    {
        _native = renderer.NativeSynthesisFrameCountForDiagnostics;
        _readWaits = renderer.CacheReadWaitCountForDiagnostics;
        _writeWaits = renderer.CacheWriteWaitCountForDiagnostics;
    }
    internal static void Finish()
    {
        var s = _stats;
        string root = AppContext.BaseDirectory;
        File.AppendAllText(Path.Combine(root, "block-samples.csv"),
            FormattableString.Invariant($"{_index},{(Hold ? 1 : 0)},{s.Blocks + s.Reused},{s.Blocks},{s.PayloadBytes}\n"));
        long complete = 0;
        foreach (ulong mask in Seen)
            if (mask == (1UL << 54) - 1) complete++;
        long[] fields = [_index, Hold ? 1 : 0, System.Diagnostics.Stopwatch.Frequency, _accepted,
            _first, _start, _last, _before, _bytes, _early, _ticks, s.SlotCount, s.PeakHeld,
            s.Held, s.Direct, s.Reused, s.Fallback, _keys, complete, _native, _readWaits, _writeWaits,
            _published];
        File.AppendAllText(Path.Combine(root, "block-trace.csv"), string.Join(',', fields) + "\n");
    }
}
'@
$worker=Edit $worker '        _ = MidoraWindowsApplicationIdentity.TryApplyToCurrentProcess();' @'
        if (Environment.GetEnvironmentVariable("MIDORA_REALTIME_AUDIO_TESTS") != "1" ||
            !File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "probe-subject.json")))
            return 125;
        _ = MidoraWindowsApplicationIdentity.TryApplyToCurrentProcess();
'@
$worker=Edit $worker '                        control.PublishPersistentPlaybackAcceptance(generation);' @'
                        BlockExperiment.Start();
                        control.PublishPersistentPlaybackAcceptance(generation);
'@
$worker=Edit $worker @'
                            soundFont,
                            librariesLoaded: true, prepared: prepared.Pending ? prepared : null, owner: parent, exchange: generation);
                        prepared.Dispose();
                        PublishPersistentResponse(
'@ @'
                            soundFont,
                            librariesLoaded: true, prepared: prepared.Pending ? prepared : null, owner: parent, exchange: generation);
                        prepared.Dispose();
                        BlockExperiment.Finish();
                        PublishPersistentResponse(
'@
$worker=Edit $worker @'
        if (CancelBeforeOutput()) return 0;
        output.Start();
'@ @'
        if (CancelBeforeOutput()) return 0;
        BlockExperiment.StartingDevice();
        output.Start();
'@
$worker=Edit $worker '        renderer.FinalizeCacheCapture();' @'
        renderer.FinalizeCacheCapture();
        BlockExperiment.AfterJoin(renderer);
'@
$inputs=[ordered]@{
    'UnitPcmCacheIoBridge.cs'=$bridge
    'Program.cs'=$worker
    'Block.targets'=@'
<Project>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Audio.Bass'">
    <Compile Remove="UnitPcmCacheIoBridge.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)UnitPcmCacheIoBridge.cs" />
  </ItemGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Audio.Bass.Worker'">
    <Compile Remove="Program.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Program.cs" />
  </ItemGroup>
</Project>
'@
}
foreach($item in $inputs.GetEnumerator()){
    [IO.File]::WriteAllText("$($files.FullName)/$($item.Key)",$item.Value,[Text.UTF8Encoding]::new($false))
}
