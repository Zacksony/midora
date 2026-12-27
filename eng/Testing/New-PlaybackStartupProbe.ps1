#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Work,[switch]$CompareWarmPcm,[switch]$Slots,[switch]$WorkPoints,[switch]$ReleasePoints,[switch]$AutoRepeat)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
function Read-Source([string]$name) {
    [IO.File]::ReadAllText("$PSScriptRoot/../PlaybackProbe/$name.cs").Replace("`r","")
}
function Change([string]$source,[string]$before,[string]$after) {
    $before=$before.Replace("`r","")
    $after=$after.Replace("`r","")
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
if ($WorkPoints) {
    # Leave standard probe IL and timing untouched. Existing ClockWatch only: keep the maximum on each channel.
    $src=[IO.File]::ReadAllText("$Work/PlaybackStartupCases.cs").Replace("`r","")
    $src=Change $src 'sealed class ClockWatch : IDisposable' 'sealed partial class ClockWatch : IDisposable'
    $src=Change $src 'long from = Interlocked.Exchange(ref pending, 0);' 'inputPause = Volatile.Read(ref postedPause);
            long from = Interlocked.Exchange(ref pending, 0);'
    $src=Change $src '                    _ = dispatcher.InvokeAsync(arrive, DispatcherPriority.Input);' '                {
                    Volatile.Write(ref postedPause, GC.GetTotalPauseDuration().Ticks);
                    _ = dispatcher.InvokeAsync(arrive, DispatcherPriority.Input);
                }'
    $src=Change $src 'max = Math.Max(max, elapsed);' 'if (elapsed > max) PreservePeak(kind, start, end);
            max = Math.Max(max, elapsed);'
    $src=Change $src 'longCounts, pauseOrigin, pauseEnd =' 'peaks, longCounts, pauseOrigin, pauseEnd ='
    $src=Change $src '                var before = Snapshot.Of(ui);' '                WorkPoint entering = WorkPoint.Sample(), queued = default, stopping = default;
                var before = Snapshot.Of(ui);'
    $src=Change $src '                    returned = Stopwatch.GetTimestamp();
                    _ = w.Dispatcher.InvokeAsync(() => { input = Stopwatch.GetTimestamp(); }, DispatcherPriority.Input);' '                    returned = Stopwatch.GetTimestamp();
                    _ = w.Dispatcher.InvokeAsync(() => { input = Stopwatch.GetTimestamp(); queued = WorkPoint.Sample(); }, DispatcherPriority.Input);'
    $src=Change $src '                var up = Snapshot.Of(ui);' '                var observedWork = WorkPoint.Sample();
                var up = Snapshot.Of(ui);'
    $src=Change $src '                        stop = Stopwatch.GetTimestamp();' '                        stop = Stopwatch.GetTimestamp();
                        stopping = WorkPoint.Sample();'
    $src=Change $src '                    test = "startup", name, serial, spec, from, revision, total, hz, buffer, limitMs, wait, posted, returned, input, observed, move,' '                    test = "startup", name, serial, spec, from, revision, total, hz, buffer, limitMs, wait, posted, returned, input, observed, move,
                    work = new { entering, queued, observedWork, stopping, finished = WorkPoint.Sample() },'
    if ($AutoRepeat) {
        # Repeat in ONE project/worker. Do not perturb ordinary Auto or baseline clients.
        $src=Change $src 'string group = Environment.GetEnvironmentVariable("MIDORA_VI_STARTUP")!;' 'Require(Environment.GetEnvironmentVariable("MIDORA_VI_STARTUP") == "auto-repeat", "auto-repeat only");
        string group = "auto";'
        $src=Change $src '                await Play("again", 0, 400);' '                await Play("again", 0, 400);
                for (int n = 2; n <= 8; n++) await Play($"again{n}", 0, 400);
                await Play("through", 0);'
    }
    if ($ReleasePoints) {
        # Test-only Dispatcher and controller notifications. Keep the stock polling cadence.
        Copy-Item -LiteralPath "$PSScriptRoot/PlaybackStartupRelease.cs" -Destination $Work
        $src=Change $src '                WorkPoint entering = WorkPoint.Sample(),' '                using var transitions = new StopWatchpoints(pb, w.Dispatcher);
                WorkPoint entering = WorkPoint.Sample(),'
        $src=Change $src '                    returned = Stopwatch.GetTimestamp();
                    _ = w.Dispatcher.InvokeAsync(() => { input = Stopwatch.GetTimestamp(); queued = WorkPoint.Sample(); }, DispatcherPriority.Input);' '                    returned = Stopwatch.GetTimestamp();
                    transitions.Arm();
                    _ = w.Dispatcher.InvokeAsync(() => { input = Stopwatch.GetTimestamp(); queued = WorkPoint.Sample(); transitions.Arrived(); }, DispatcherPriority.Input);'
        $src=Change $src '                    work = new { entering, queued,' '                    retiring = transitions.Retiring, unlocked = transitions.Unlocked,
                    inputStart = transitions.InputStart, dispatch = transitions.Snapshot(),
                    work = new { entering, queued,'
    }
    [IO.File]::WriteAllText("$Work/PlaybackStartupCases.cs",$src)
    Copy-Item -LiteralPath "$PSScriptRoot/PlaybackStartupWork.cs" -Destination $Work
}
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
  <Compile Include="$(MSBuildThisFileDirectory)PlaybackStartupWork.cs" Condition="Exists('$(MSBuildThisFileDirectory)PlaybackStartupWork.cs')" />
  <Compile Include="$(MSBuildThisFileDirectory)PlaybackStartupRelease.cs" Condition="Exists('$(MSBuildThisFileDirectory)PlaybackStartupRelease.cs')" />
</ItemGroup>
</Project>
'@ | Set-Content -LiteralPath "$Work/StartupProbe.targets" -Encoding utf8NoBOM
