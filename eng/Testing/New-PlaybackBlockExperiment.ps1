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
$bridge=Edit $bridge '        private readonly byte[] _blockBuffer = new byte[MaximumBlockPayloadBytes];' @'
        private readonly byte[] _blockBuffer = new byte[MaximumBlockPayloadBytes];
        private sealed class LastBlock
        {
            public readonly byte[] Bytes = new byte[MaximumBlockPayloadBytes];
            public int Index = -1;
        }
        private readonly Dictionary<string,LastBlock> _retained = new();
'@
$bridge=Edit $bridge '                    Span<byte> header = pcmHeader;' @'
                    if (BlockExperiment.Hold && _retained.Count < 16)
                        _retained.Add(entry.Key, new LastBlock());
                    Span<byte> header = pcmHeader;
'@
$checkedRead=@'
                    try { ReadAndValidatePackExtent(key, entry.PayloadLength, extent); }
                    catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
                    {
                        ReportCorruption(key);
                        throw;
                    }
'@
$checkedRead=$checkedRead.Replace([string][char]13,'')
if(!$bridge.Contains($checkedRead,[StringComparison]::Ordinal)){
    $checkedRead='                    ReadAndValidatePackExtent(key, entry.PayloadLength, extent);'
}
# Preserve VI-a1's corruption report as well as the physical check on a miss.
$body=@'
                    BlockExperiment.Requests++;
                    if (_retained.TryGetValue(key, out var slot) && slot.Index == extent.BlockIndex)
                    {
                        slot.Bytes.AsSpan(relative,copied).CopyTo(destination[completed..]);
                    }
                    else
                    {
CHECK_REAL_BLOCK
                        BlockExperiment.Blocks++;
                        BlockExperiment.Bytes += extent.PayloadLength;
                        if (slot != null)
                        {
                            _blockBuffer.AsSpan(0,(int)extent.PayloadLength).CopyTo(slot.Bytes);
                            slot.Index = extent.BlockIndex;
                        }
                        _blockBuffer.AsSpan(relative, copied).CopyTo(destination[completed..]);
                    }
'@
$bridge=Edit $bridge ($checkedRead + [char]10 + '                    _blockBuffer.AsSpan(relative, copied).CopyTo(destination[completed..]);') ($body.Replace('CHECK_REAL_BLOCK',$checkedRead))
$bridge += @'

internal static class BlockExperiment
{
    private static int _index;
    internal static bool Hold;
    internal static long Blocks, Requests, Bytes;
    internal static void Start()
    {
        Hold = ++_index is 3 or 4;
        Blocks = Requests = Bytes = 0;
    }
    internal static void Finish()
    {
        string result = Path.Combine(AppContext.BaseDirectory, "block-samples.csv");
        File.AppendAllText(result, FormattableString.Invariant($"{_index},{(Hold ? 1 : 0)},{Requests},{Blocks},{Bytes}\n"));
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
