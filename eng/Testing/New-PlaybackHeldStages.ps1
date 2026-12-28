#requires -Version 7.2
# Observations only: no delay, extra file, forced reproduction or changed flush.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$dir=(Resolve-Path -LiteralPath "$Destination/startup").Path
function Before([string]$file,[string]$at,[string]$statement) {
    $path=Join-Path $dir $file
    $src=[IO.File]::ReadAllText($path).Replace("`r","")
    $p=$src.IndexOf($at,[StringComparison]::Ordinal)
    if ($p -lt 0 -or $p -ne $src.LastIndexOf($at,[StringComparison]::Ordinal)) {
        throw "Check held stage anchor in ${file}: $at"
    }
    $pad=$at.Length-$at.TrimStart().Length
    [IO.File]::WriteAllText($path,$src.Insert($p,' '*$pad+$statement+"`n"),[Text.UTF8Encoding]::new($false))
}
# Only decorate the temporary copy. MidiRenderPlanFile sits in the same
# assembly as the already instrumented rolling writer. Initial plan writes
# must not be mixed into the release; arm the markers just for the latter.
$source=(Resolve-Path -LiteralPath 'src/midora-audio/Midora.Audio/MidiRenderPlanFile.cs').Path
Copy-Item -LiteralPath $source -Destination $dir
Before 'PlaybackStartupTrace.cs' '    public const int Capacity = 16384, Stride = 8, Header = 64;' '[ThreadStatic] public static bool MeasuringGate;'
Before 'PlaybackController.cs' '            RequireConsumablePreview(continuation);' 'StartupTrace.Write(93);'
Before 'PersistentBassMidiAudioWorkerSession.cs' '        MidiRenderPlanFile.Write(path, plan);' @'
StartupTrace.Write(94);
        StartupTrace.MeasuringGate = true;
        try
        {
'@
Before 'PersistentBassMidiAudioWorkerSession.cs' '        if (!_host.Control.TryEnqueueHeldPreviewApplyPlan(generation))' @'
}
        finally { StartupTrace.MeasuringGate = false; }
        StartupTrace.Write(99, generation);
'@
Before 'MidiRenderPlanFile.cs' '        using FileStream file = new(' 'if (StartupTrace.MeasuringGate) StartupTrace.Write(95, payloadBytes.Length);'
Before 'MidiRenderPlanFile.cs' '        file.Write(payloadBytes);' 'if (StartupTrace.MeasuringGate) StartupTrace.Write(96);'
Before 'MidiRenderPlanFile.cs' '        file.Flush(flushToDisk: true);' 'if (StartupTrace.MeasuringGate) StartupTrace.Write(97);'
$plan="$dir/MidiRenderPlanFile.cs"
$content=[IO.File]::ReadAllText($plan)
$flush='        file.Flush(flushToDisk: true);'
[IO.File]::WriteAllText($plan,$content.Replace($flush,$flush+"`n        if (StartupTrace.MeasuringGate) StartupTrace.Write(98);"),[Text.UTF8Encoding]::new($false))
Before 'Program.cs' '                    MidiRenderPlan replacement = MidiRenderPlanFile.Read(replacementPath);' 'StartupTrace.Write(100, command.Payload);'
Before 'Program.cs' '                    renderer.ReplaceFuturePlan(replacement, frontier);' 'StartupTrace.Write(101, frontier);'
Before 'Startup.targets' '</Project>' @'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Audio'">
  <Compile Remove="MidiRenderPlanFile.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)MidiRenderPlanFile.cs" />
</ItemGroup>
'@
