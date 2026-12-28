#requires -Version 7.2
# Optional, separate preparation diagnostic for the short mixed fixture only.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$dir=(Resolve-Path -LiteralPath "$Destination/startup").Path
$path="$dir/PlaybackSpanCacheStaging.cs"
$src=[IO.File]::ReadAllText((Resolve-Path 'src/midora-audio/Midora.Audio.Bass/PlaybackSpanCacheStaging.cs').Path)
$anchors=[ordered]@{
    '        AudioUnitCacheStaging.ValidateSoundFontSetCacheIdentity('=122
    '        string key = PlaybackSpanCacheKey.Create('=123
    '        cache.RegisterReusableAudioGeneration('=124
    '        AudioFormat format = new('=125
    '            FileStream staging = (FileStream)spool.Stream;'=126
    '            bool hit = cache.TryCopyReusableAudio('=127
    '            if (hit && !ValidatePayload('=128
    '            staging.Flush(flushToDisk: true);'=129
    '            return new(spool, key, hit, payloadLength);'=130
}
foreach ($a in $anchors.Keys) {
    $pos=$src.IndexOf($a,[StringComparison]::Ordinal)
    if ($pos -lt 0 -or $pos -ne $src.LastIndexOf($a,[StringComparison]::Ordinal)) {
        throw "Check span anchor: $a"
    }
    $flag=if ($anchors[$a] -eq 130) { ', hit ? 1 : 0' } else { '' }
    $src=$src.Insert($pos,(' '*($a.Length-$a.TrimStart().Length))+"StartupTrace.Write($($anchors[$a])$flag);`n")
}
[IO.File]::WriteAllText($path,$src,[Text.UTF8Encoding]::new($false))
$file="$dir/Startup.targets"
$items=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Audio.Bass'">
  <Compile Remove="PlaybackSpanCacheStaging.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)PlaybackSpanCacheStaging.cs" />
</ItemGroup>
'@
[IO.File]::WriteAllText($file,[IO.File]::ReadAllText($file).Replace('</Project>',$items+'</Project>'),[Text.UTF8Encoding]::new($false))
