#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Work,[switch]$CompareWarmPcm,[switch]$Slots)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
function Read-Source([string]$name) {
    [IO.File]::ReadAllText("$PSScriptRoot/../PlaybackProbe/$name.cs").Replace("`r","")
}
function Change([string]$source,[string]$before,[string]$after) {
    $i=$source.IndexOf($before,[StringComparison]::Ordinal)
    if($i -lt 0 -or $i -ne $source.LastIndexOf($before,[StringComparison]::Ordinal)){throw "Check startup anchor: $before"}
    $source.Replace($before,$after)
}
# Only the startup group compiles these different entry points. Existing paired
# playback clients do not link them and retain their historical probe hash.
$src=Change (Read-Source Program) 'bool audio = suite is' 'bool audio = suite is "startup" or'
$src=Change $src 'bool window = suite is' 'bool window = suite is "startup" or'
$src=Change $src 'suite is "buffers" &&' '(suite is "buffers" or "startup" or "startlevel") &&'
$src=Change $src 'case "query":' 'case "startwarm": StartupCases.Proof(); break;
case "startlevel": StartupCases.Offline(); break;
                case "startup": WindowLab.Run(suite, repeat); break;
                case "query":'
if ($CompareWarmPcm) {
    Copy-Item -LiteralPath "$PSScriptRoot/PlaybackStartupPcm.cs" -Destination $Work
    $src=Change $src 'StartupCases.Proof();' 'StartupCases.Proof(); StartupCases.CheckWarmPcm(repeat);'
}
[IO.File]::WriteAllText("$Work/Program.cs",$src)
$src=Change (Read-Source WindowLab) 'SoundFonts = [new(Font(), true, new SoundFontTarget(0, 0, 0))],' 'RealtimeAudio = new(null, Ahead, Request, 500),
            SoundFonts = [new(TestBank ?? Font(), true, TestBank is null ? new SoundFontTarget(0, 0, 0) : null)],'
$src=Change $src 'await WindowCases.Run(suite, round, w, sess);' 'await StartupCases.Run(round, w, sess);'
$src=Change $src 'if (sess.IsPlaybackActive) sess.StopPlayback();' 'if (sess.CanStopPlayback) await sess.StopPlaybackAsync();
            double deadline = Now + 30000;
            while (sess.IsPlaybackActive && Now < deadline) await Task.Delay(10);'
[IO.File]::WriteAllText("$Work/WindowLab.cs",$src)
Copy-Item -LiteralPath "$PSScriptRoot/PlaybackStartupCases.cs" -Destination $Work
if($Slots){ & "$PSScriptRoot/New-PlaybackStartupSlotExperiment.ps1" -Destination $Work -Client }
Copy-Item -LiteralPath "$PSScriptRoot/PlaybackStartupLayouts.cs" -Destination $Work
Copy-Item -LiteralPath "$PSScriptRoot/PlaybackStartupWarm.cs" -Destination $Work
@'
<Project>
<PropertyGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
  <PathMap>$(MSBuildThisFileDirectory)=/_/probe-startup/,$(PathMap)</PathMap>
</PropertyGroup>
<ItemGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
  <Compile Remove="Program.cs;WindowLab.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)Program.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)WindowLab.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)PlaybackStartupCases.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)PlaybackStartupWarm.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)PlaybackStartupLayouts.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)PlaybackStartupPcm.cs" Condition="Exists('$(MSBuildThisFileDirectory)PlaybackStartupPcm.cs')" />
</ItemGroup>
</Project>
'@ | Set-Content -LiteralPath "$Work/StartupProbe.targets" -Encoding utf8NoBOM
