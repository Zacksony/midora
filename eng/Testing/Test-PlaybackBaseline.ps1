#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Subject,
    [ValidateSet('startup','startlevel','startwarm','projection','slices','prefetch','block','solo','simulated','range','index','cache','journal','interrupt','screen','window','tooltip','windowend','windowcontrol','windowloop','monitor','restore','boundary','loops','restart','prototype','endpoint','query','rolling','firstslice','smoke','calibrate','matrix','end','buffers','overhead')][string] $Suite='projection',
    [ValidateRange(0,99)][int] $First=0,
    [ValidateRange(1,100)][int] $Repeat=1,
    [ValidateRange(20,2000)][int] $Ahead=100,
    [ValidateRange(5,200)][int] $Request=50,
    [string] $SoundFont,
    [string] $ProbeReference,
    [switch] $RangeExperiment,
    [switch] $StopExperiment,
    [switch] $InterruptTimings,
    [switch] $MatrixReview,
    [switch] $BlockReview,
    [switch] $FinalStopReview,
    [switch] $SupplyReview,
    [switch] $ProjectionTimings,
    [switch] $QueryTiming,
    [switch] $WorkerCost,
    [switch] $MonitorTimings,
    [switch] $WindowTransport,
    [switch] $StopCommands,
    [switch] $StopBarriers,
    [switch] $Drain,
    [switch] $DrainExperiment,
    [switch] $TailRebuild,
    [switch] $DrainFaults,
    [switch] $PagedSeek,
    [switch] $FrameBoundary,
    [switch] $TipLifecycle,
    [ValidateSet('quick','idle','retention','lease','bound-stop','output-owner','main','cross','clock','change','seek','edit','cancel','fault','barrier','preview','auditions','pitch','handoff','gestures','settings','delayed','silent','lead','logical','auto','auto-repeat','combined','quota','invalid','ui-pitch','interleave','fresh','long','long-clock','slots','landing','previews','compete','primed')]
    [string] $StartupCase='quick',
    [ValidateSet('D1','D2','D3','DX2','DX3','DH')][string]$StartupDevice='D1',
    [ValidateSet('Original','A','Landing','Both','PW0','PW1','PW2')][string]$Preparation='A',
    [switch] $MinimalStartup,
    [switch] $StartupSupply,
    [switch] $StartupWork,
    [switch] $StartupRelease,
    [switch] $HeldHandoff,
    [switch] $HeldStages,
    [switch] $OpeningStages,
    [switch] $PreparationStages,
    [switch] $SpanStages,
    [switch] $SpanWork,
    [switch] $UiStages,
    [switch] $RotateStarts,
    [switch] $ObserveGesture,
    [switch] $LegacyPitch,
    [switch] $AllowRealtimeAudio,
    [switch] $AllowWindow
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Windows x64 required.' }
$repo=(Resolve-Path -LiteralPath "$PSScriptRoot/../..").Path
$pair=(Resolve-Path -LiteralPath $Subject).Path
$Suite=$Suite.ToLowerInvariant()
if ($FinalStopReview) {
    if ($SoundFont -or $Ahead -ne 100 -or $Request -ne 50 -or $MatrixReview -or $BlockReview -or $SupplyReview -or
        !$ProbeReference -or $First -gt 5 -or $Repeat -ne 1) {
        throw 'Final Stop review requires the frozen probe, one round (0..5), synthetic input and default buffers only.'
    }
    $MatrixReview=$true
}
if ($SupplyReview) {
    if ($SoundFont -or $Ahead -ne 100 -or $Request -ne 50 -or $MatrixReview -or $BlockReview -or !$ProbeReference -or $First -ne 0 -or $Repeat -ne 3) {
        throw 'Supply review requires the plain matrix, a reference probe and three new processes from round zero.'
    }
    $MatrixReview=$true
}
if ($BlockReview) {
    if ($MatrixReview) { throw 'Choose a single matrix review schedule.' }
    $MatrixReview=$true
}
$audio=$Suite -in 'startup','block','prefetch','solo','smoke','calibrate','matrix','end','buffers','overhead','restart','prototype','endpoint','screen','window','tooltip','windowend','windowcontrol','windowloop','monitor','restore','interrupt'
$window=$Suite -in 'startup','screen','window','tooltip','windowend','windowcontrol','windowloop','monitor','restore'
$startup=$Suite -in 'startup','startlevel','startwarm'
if($startup -and ($RangeExperiment -or $StopExperiment -or $InterruptTimings -or $MatrixReview -or $WindowTransport -or $StopCommands -or $StopBarriers -or $Drain -or $DrainExperiment -or $TailRebuild -or $DrainFaults -or $PagedSeek -or $FrameBoundary -or $TipLifecycle)){throw 'Run startup cases separately.'}
if($Suite -ne 'startup' -and ($MinimalStartup -or $PSBoundParameters.ContainsKey('StartupCase'))){throw 'Choose -Suite startup.'}
$StartupCase=$StartupCase.ToLowerInvariant()
if ($ObserveGesture -and ($Suite -ne 'startup' -or $StartupCase -ne 'handoff' -or $Preparation -ne 'A' -or
    $StartupDevice -ne 'D1' -or $Ahead -ne 100 -or $Request -ne 50 -or $SoundFont -or $LegacyPitch -or
    $StartupWork -or $StartupRelease -or $HeldHandoff -or $HeldStages -or $StartupSupply -or $PreparationStages -or
    $SpanStages -or $UiStages -or $MinimalStartup -or $ProbeReference)) {
    throw 'Observe only the isolated default handoff gesture.'
}
if ($SpanWork -and !$SpanStages) { throw 'Key work requires span stages.' }
if ($RotateStarts -and (!$SpanStages -or $Suite -ne 'startup' -or $StartupCase -ne 'combined')) {
    throw 'Rotating starts require the combined span diagnostic.'
}
if ($UiStages -and (!$PreparationStages -or $SpanStages)) {
    throw 'UI stages require isolated preparation tracing.'
}
if ($SpanStages -and (!$PreparationStages -or ($Suite -eq 'startup' -and $StartupCase -ne 'combined'))) {
    throw 'Span stages require isolated combined preparation.'
}
if ($OpeningStages -and ($Suite -notin 'startup','startlevel' -or
    ($Suite -eq 'startup' -and ($StartupCase -ne 'quick' -or $Ahead -ne 20 -or $Request -ne 5)) -or
    $HeldHandoff -or $HeldStages -or $StartupWork -or $StartupSupply -or $ProbeReference -or $MinimalStartup -or
    $SoundFont -or $LegacyPitch -or $PreparationStages -or $StartupDevice -ne 'D1' -or $Preparation -ne 'A')) {
    throw 'Use only the isolated opening trace with startlevel or quick 20/5.'
}
$pitchStages = $Suite -eq 'startup' -and $StartupCase -in 'handoff','interleave' -and
    $StartupDevice -in 'D1','DX2' -and !$UiStages -and !$SpanStages
$retentionUi = $Suite -eq 'startup' -and $StartupCase -eq 'retention' -and
    $StartupDevice -in 'D1','DX2' -and $UiStages -and !$SpanStages
if ($PreparationStages -and ($Suite -notin 'startup','startlevel' -or
    (!$pitchStages -and !$retentionUi -and (($Suite -eq 'startup' -and $StartupCase -notin 'seek','combined','quota','cross') -or $StartupDevice -ne 'D1')) -or
    $Preparation -ne 'A' -or $HeldHandoff -or $HeldStages -or $StartupWork -or $StartupSupply -or $ProbeReference -or
    $MinimalStartup -or $SoundFont -or $LegacyPitch -or $Ahead -ne 100 -or $Request -ne 50)) {
    throw 'Use isolated preparation stages only.'
}
if (($HeldHandoff -or $HeldStages) -and (($HeldHandoff -and $HeldStages) -or $Suite -notin 'startup','startlevel' -or
    ($Suite -eq 'startup' -and $StartupCase -ne 'preview') -or $ProbeReference -or $MinimalStartup -or $LegacyPitch -or
    $StartupWork -or $StartupSupply -or $SoundFont -or $Ahead -ne 100 -or $Request -ne 50 -or $StartupDevice -ne 'D1')) {
    throw 'Use the isolated held handoff subject with startlevel or startup/preview only.'
}
if ($MinimalStartup -and $StartupCase -ne 'quick') { throw 'MinimalStartup is only for quick calibration.' }
$slotProbe=$Suite -eq 'startup' -and $StartupCase -eq 'slots'
if ($StartupCase -eq 'auto-repeat' -and !$StartupWork) { throw 'auto-repeat requires -StartupWork.' }
if($slotProbe -and $StartupDevice -ne 'D1'){ throw 'Slot barriers require D1.' }
# Isolate the max-buffer shutdown check; it is not a default-buffer work probe.
$releaseMax = $StartupRelease -and $StartupCase -eq 'quick' -and $Ahead -eq 2000 -and $Request -eq 200
if ($StartupRelease -and (!$StartupWork -or (!$releaseMax -and $StartupCase -notin 'change','main','edit','quota','cross'))) {
    throw 'StartupRelease requires -StartupWork with change, main, edit, quota, cross or quick at 2000/200.'
}
if ($StartupWork -and ($Suite -ne 'startup' -or $StartupSupply -or $MinimalStartup -or $SoundFont -or
    $StartupDevice -ne 'D1' -or $Preparation -ne 'A' -or (!$releaseMax -and ($Ahead -ne 100 -or $Request -ne 50)) -or
    ($StartupCase -notin 'auto','auto-repeat','logical','combined','handoff','main','change','edit','quota','ui-pitch','quick','clock','long-clock' -and
        !($StartupCase -eq 'cross' -and $StartupRelease)))) {
    throw 'StartupWork requires the default synthetic D1 startup comparison.'
}
if ($StartupSupply -and ($Suite -notin 'startup','startlevel' -or
    ($Suite -eq 'startup' -and $StartupCase -ne 'cross') -or $StartupDevice -ne 'D1' -or
    $MinimalStartup -or $SoundFont -or $Ahead -ne 100 -or $Request -ne 50)) {
    throw 'Supply tracing requires isolated D1 cross or offline startlevel at standard settings.'
}
if ($StartupCase -eq 'previews' -and $Preparation -notlike 'PW*' -or $StartupCase -eq 'landing' -and $Preparation -like 'PW*' -or
    $StartupCase -in 'compete','primed' -and $Preparation -notin 'A','Landing','PW2','Both' -or
    $StartupCase -notin 'previews','landing','compete','primed' -and $Preparation -ne 'A') { throw 'Pair preparation with landing or previews/compete.' }
if ($StartupDevice -ne 'D1' -and ($Suite -ne 'startup' -or $MinimalStartup)) {throw 'Device experiments require full startup instrumentation.'}
if ($StartupCase -in 'lease','bound-stop','output-owner' -and ($Suite -ne 'startup' -or $StartupDevice -ne 'DX2')) { throw 'Use startup DX2 for the stopped-output probe.' }
if($LegacyPitch -and ($Suite -ne 'startlevel' -or $SoundFont)){throw 'Synthetic offline P1 only.'}
if($Suite -eq 'startup' -and $SoundFont -and $StartupCase -ne 'quick'){throw 'Use quick for the 4 s extension.'}
if ($audio -and !$AllowRealtimeAudio) { throw 'Missing -AllowRealtimeAudio. Current user permission is required.' }
if ($window -and !$AllowWindow) { throw 'Missing -AllowWindow. Current user permission is required.' }
if ($Suite -eq 'end' -and $First+$Repeat -gt 6) { throw 'end: indices 0..5' }
if ($Suite -eq 'journal' -and $First+$Repeat -gt 3) { throw 'journal: indices 0..2' }
if ($Drain -and $Suite -ne 'endpoint') { throw 'Drain cases require the endpoint suite.' }
if ($TailRebuild -and (!$Drain -or $Request -ne 50 -or $Ahead -ne 100)) { throw 'Tail rebuild requires -Drain and default buffers.' }
if ($DrainFaults -and (!$Drain -or !$DrainExperiment -or $TailRebuild -or $Request -ne 50 -or $Ahead -ne 100)) { throw 'Drain fault tests require -Drain -DrainExperiment, default buffers and no -TailRebuild.' }
if ($DrainExperiment -and !($Drain -or $Suite -eq 'monitor')) { throw 'Trace only the dedicated drain or monitoring cases.' }
if ($Suite -notin 'buffers','startup' -and !$Drain -and ($Ahead -ne 100 -or $Request -ne 50)) { throw 'Only buffers and drain accept other settings.' }

if ($RangeExperiment -and $Suite -notin 'restore','range'){throw 'Range instrumentation requires range or restore.'}
if ($StopExperiment -and $Suite -notin 'windowend','windowcontrol' -and !($Suite -eq 'interrupt' -and $InterruptTimings)){
    throw 'Stop instrumentation requires windowend, windowcontrol or interrupt with -InterruptTimings.'
}
if ($InterruptTimings -and $Suite -ne 'interrupt'){throw 'Interrupt timings require interrupt.'}
if ($MatrixReview -and $Suite -ne 'matrix'){throw 'Matrix review requires matrix.'}
if ($ProjectionTimings -and $Suite -ne 'projection'){throw 'Projection timings require projection.'}
if ($QueryTiming -and ($Suite -notin 'query','rolling' -or !$ProbeReference -or
    $Repeat -ne 1 -or $First -notin 0..7 -or $env:COMPlus_TieredCompilation -or
    ($env:DOTNET_TieredCompilation -and $env:DOTNET_TieredCompilation -cnotin '0','1'))) {
    throw 'Query timing needs one controlled query/rolling process, round 0..7, and a probe reference.'
}
if ($WorkerCost -and ($Suite -ne 'buffers' -or !$ProbeReference -or !$SoundFont -or
    $Repeat -ne 1 -or $First -notin 0..7 -or $Ahead -ne 100 -or $Request -ne 50)) {
    throw 'Worker cost requires one controlled buffers run, round 0..7, a reference, a SoundFont and default buffers.'
}
if ($MonitorTimings -and $Suite -ne 'monitor'){throw 'Monitor timings require monitor.'}
if ($WindowTransport -and $Suite -notin 'screen','windowend','windowcontrol','windowloop') { throw 'Window transport requires an interactive stop suite.' }
if ($StopBarriers -and !$StopCommands) { throw 'Stop barriers require the dedicated Stop commands suite.' }
if ($StopCommands -and ($Suite -ne 'screen' -or $WindowTransport -or $ProbeReference)) {
    throw 'Stop commands require an isolated screen suite using the current candidate.'
}
if ($PagedSeek -and ($Suite -ne 'screen' -or $StopCommands -or $WindowTransport)) {
    throw 'Paged seek requires the isolated screen suite.'
}
if ($FrameBoundary -and ($Suite -ne 'screen' -or $StopCommands -or $WindowTransport -or $PagedSeek -or $ProbeReference)) {
    throw 'Frame boundary requires the isolated screen suite and its matching reference.'
}
if ($TipLifecycle -and ($Suite -ne 'screen' -or $StopCommands -or $WindowTransport -or $PagedSeek -or $FrameBoundary)) {
    throw 'Tip lifecycle requires an isolated screen suite.'
}
$measureTips=$Suite -eq 'tooltip' -or ($Suite -eq 'screen' -and !$StopCommands -and !$PagedSeek -and !$FrameBoundary -and !$TipLifecycle)
$bank=''
if($SoundFont){
    if ($Suite -notin 'buffers','startup','startlevel') { throw 'Extra SF2 allowed only with buffers.' }
    $item=Get-Item -LiteralPath $SoundFont
    if ($item -isnot [IO.FileInfo] -or $item.Extension -ine '.sf2' -or
        [IO.DriveInfo]::new($item.FullName).DriveType -ne 'Fixed') { throw 'Expected local SF2.' }
    $bank=$item.FullName
}
function Assert-Subject([string]$pair) {
    $path="$pair/subject.json"
    $stamp=Get-Content -Raw -LiteralPath $path | ConvertFrom-Json -AsHashtable
    if ($stamp.Schema -ne 1 -or $stamp.Worker -cne 'NativeAOT/win-x64' -or $stamp.Configuration -cne 'Release') {
        throw 'Unrecognized subject manifest.'
    }
    if ($stamp.Contains('HeldHandoff') -ne $HeldHandoff.IsPresent -or
        ($HeldHandoff -and $stamp.HeldHandoff -cne (Get-FileHash "$PSScriptRoot/New-PlaybackHeldHandoff.ps1").Hash)) {
        throw 'Held handoff probe and subject must be paired.'
    }
    if ($stamp.Contains('OpeningStages') -ne $OpeningStages.IsPresent -or
        ($OpeningStages -and $stamp.OpeningStages -cne (Get-FileHash "$PSScriptRoot/New-PlaybackOpeningStages.ps1").Hash)) {
        throw 'Opening probe and subject must be paired.'
    }
    if ($stamp.Contains('PreparationStages') -ne $PreparationStages.IsPresent -or
        ($PreparationStages -and $stamp.PreparationStages -cne (Get-FileHash "$PSScriptRoot/New-PlaybackPreparationStages.ps1").Hash)) {
        throw 'Preparation trace and subject must be paired.'
    }
    if ($stamp.Contains('SpanStages') -ne $SpanStages.IsPresent -or
        ($SpanStages -and $stamp.SpanStages -cne (Get-FileHash "$PSScriptRoot/New-PlaybackSpanStages.ps1").Hash)) {
        throw 'Span trace and subject must be paired.'
    }
    if ($stamp.Contains('SpanWork') -ne $SpanWork.IsPresent -or
        ($SpanWork -and $stamp.SpanWork -cne (Get-FileHash "$PSScriptRoot/New-PlaybackSpanWork.ps1").Hash)) {
        throw 'Key work and subject must be paired.'
    }
    if ($stamp.Contains('UiStages') -ne $UiStages.IsPresent -or
        ($UiStages -and $stamp.UiStages -cne (Get-FileHash "$PSScriptRoot/New-PlaybackUiStages.ps1").Hash)) {
        throw 'UI trace and subject must be paired.'
    }
    if ($stamp.Contains('HeldStages') -ne $HeldStages.IsPresent -or
        ($HeldStages -and $stamp.HeldStages -cne (Get-FileHash "$PSScriptRoot/New-PlaybackHeldStages.ps1").Hash)) {
        throw 'Held stage probe and subject must be paired.'
    }
    if ($stamp.Contains('SupplyScript') -ne $StartupSupply.IsPresent -or
        ($StartupSupply -and $stamp.SupplyScript -cne (Get-FileHash "$PSScriptRoot/New-PlaybackStartupSupply.ps1").Hash)) {
        throw 'Supply probe and subject must be paired.'
    }
    if($stamp.Contains('SlotScript') -ne $slotProbe -or
        ($slotProbe -and $stamp.SlotScript -cne (Get-FileHash "$PSScriptRoot/New-PlaybackStartupSlotExperiment.ps1").Hash)) {
        throw 'Slot injection and the selected test must match exactly.'
    }
    if($stamp.Contains('Experiment') -ne (($startup -and !$LegacyPitch -and ($Suite -eq 'startup' -or $stamp.Contains('Experiment') -and $stamp.Experiment -eq 'startup-qpc-1')) -or $Suite -eq 'block' -or $RangeExperiment -or $StopExperiment -or $StopBarriers -or $DrainExperiment) -or
        ($Suite -eq 'startup' -and ($stamp.Experiment -cne 'startup-qpc-1' -or
            $stamp.StartupSource -cne (Get-FileHash "$PSScriptRoot/PlaybackStartupTrace.cs").Hash)) -or
        ($DrainExperiment -and ($stamp.Experiment -cne 'endpoint-drain-1' -or
        $stamp.DrainSource -cne (Get-FileHash "$PSScriptRoot/PlaybackDrainTrace.cs").Hash -or
        $stamp.ExperimentScript -cne (Get-FileHash "$PSScriptRoot/New-PlaybackDrainExperiment.ps1").Hash)) -or
        ($StopBarriers -and ($stamp.Experiment -cne 'stop-barriers-1' -or
        $stamp.ExperimentScript -cne (Get-FileHash "$PSScriptRoot/New-PlaybackBarrierExperiment.ps1").Hash)) -or
        ($StopExperiment -and ($stamp.Experiment -cnotin 'journal-timing-1','journal-release-1' -or
        ($stamp.Experiment -ceq 'journal-release-1' -and (!$InterruptTimings -or
        $stamp.ReleaseScript -cne (Get-FileHash "$PSScriptRoot/New-PlaybackReleaseExperiment.ps1").Hash)) -or
        $stamp.ExperimentScript -cne (Get-FileHash "$PSScriptRoot/New-PlaybackStopExperiment.ps1").Hash)) -or
        ($RangeExperiment -and ($stamp.Experiment -cne 'range-jit-1' -or
        $stamp.ExperimentScript -cne (Get-FileHash "$PSScriptRoot/New-PlaybackRangeExperiment.ps1").Hash)) -or
        ($Suite -eq 'block' -and ($stamp.Experiment -cne 'readblocks-2' -or
        $stamp.ExperimentScript -cne (Get-FileHash "$PSScriptRoot/New-PlaybackBlockExperiment.ps1").Hash))){
        throw 'Experiments and normal paired builds are not interchangeable.'
    }
    foreach ($file in 'Midora.dll','Midora.Application.dll','Midora.Playback.dll','audio-worker/Midora.Audio.Bass.Worker.exe','audio-worker/native-manifest.json') {
        if (!$stamp.Files.Contains($file)) { throw "Not a paired build: $file" }
    }
    foreach ($file in $stamp.Files.Keys) {
        if ($file -notmatch '^[a-zA-Z0-9_.\/-]+$' -or $file -match '(^/|\.\.|^Data/|^\.tmp/)' -or
            (Get-FileHash -LiteralPath "$pair/$file").Hash -cne $stamp.Files[$file]) { throw "Invalid subject file: $file" }
    }
    & "$repo/src/midora-audio/Test-BassNative.ps1" -Directory "$pair/audio-worker" -Architecture win-x64 | Out-Host
    return $stamp
}
function Invoke-Guard($directory,$index) {
    $probe="$directory/host/Midora.Desktop.Tests.dll"
    $psi=[Diagnostics.ProcessStartInfo]::new((Get-Command dotnet -CommandType Application).Source)
    $psi.WorkingDirectory="$directory/host"
    $psi.Environment['MIDORA_VI_TEST_BANK']=$bank
    $psi.Environment['MIDORA_VI_PREPARE']=$Preparation
    $psi.Environment['MIDORA_VI_STARTUP']=$StartupCase
    $psi.Environment['MIDORA_VI_STRATEGY']=[string]@{D1=1;D2=2;D3=3;DX2=12;DX3=13;DH=21}[$StartupDevice]
    $psi.Environment['MIDORA_VI_STARTUP_LIGHT']=[string][int]$MinimalStartup.IsPresent
    $null=$psi.Environment.Remove('MIDORA_VI_QPC')
    $null=$psi.Environment.Remove('MIDORA_VI_LEGACY')
    if ($LegacyPitch) {
        $psi.Environment['MIDORA_VI_LEGACY']=(Resolve-Path -LiteralPath "$pair/../build/bin/Midora.Audio.Bass.Worker/release_win-x64/Midora.Audio.Bass.Worker.dll").Path
    }
    $psi.Environment['MIDORA_VI_RANGE_TRACE']=[string][int]$RangeExperiment.IsPresent
    $psi.Environment['MIDORA_VI_STOP_TRACE']=[string][int]$StopExperiment.IsPresent
    $psi.Environment['MIDORA_VI_BARRIERS']=[string][int]$StopBarriers.IsPresent
    $psi.Environment['MIDORA_VI_DRAIN']=[string][int]$DrainExperiment.IsPresent
    $psi.Environment['MIDORA_VI_TAIL_REBUILD']=[string][int]$TailRebuild.IsPresent
    $psi.Environment['MIDORA_VI_DRAIN_FAULTS']=[string][int]$DrainFaults.IsPresent
    $null=$psi.Environment.Remove('MIDORA_VI_DRAIN_INJECT')
    $psi.Environment['MIDORA_VI_PEER']='0'
    $psi.UseShellExecute=$false
    $psi.CreateNoWindow=$true
    $psi.Environment['MIDORA_INTERACTIVE_TESTS']=[string][int]$window
    $psi.Environment['MIDORA_REALTIME_AUDIO_TESTS']=[string][int]$audio
    $access=if($window){'both'}elseif($audio){'audio'}else{'silent'}
    foreach($arg in $probe,'guard',$Suite,$index,$Ahead,$Request,$access) { $psi.ArgumentList.Add([string]$arg) }
    $process=[Diagnostics.Process]::Start($psi)
    try {
        if (!$process.WaitForExit(7200000)) { throw 'Measurement deadline exceeded.' }
        if ($process.ExitCode -ne 0) {
            if(Test-Path -LiteralPath "$directory/child.stderr.log"){Get-Content -Tail 20 -LiteralPath "$directory/child.stderr.log" | Out-Host}
            throw "Measurement failed ($($process.ExitCode)): $directory"
        }
    } finally {
        if (!$process.HasExited) { $process.Kill($true); $process.WaitForExit() }
        $process.Dispose()
    }
}

Push-Location $repo
try {
    $stamp=Assert-Subject $pair
    # Only bind the test assemblies to this reference. The process runs the subject's binaries.
    $reference=$pair
    if ($ProbeReference) {
        $reference=(Resolve-Path -LiteralPath $ProbeReference).Path
        $null=Assert-Subject $reference
    }
    $parent=[IO.Directory]::CreateDirectory("$repo/.tmp")
    if ($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe .tmp.' }
    $work=(New-Item -ItemType Directory -Path "$repo/.tmp/VI-$Suite-$([guid]::NewGuid().ToString('N').Substring(0,10))").FullName
    Write-Host "Run: $work"
    $bin="$work/probe"
    $probeOptions=@()
    if ($Suite -eq 'firstslice') {
        # Preserve the original probe binary for old comparisons. Only the
        # dedicated offline host uses the VI-d reader factory.
        $program=Get-Content -Raw -LiteralPath "$repo/eng/PlaybackProbe/Program.cs"
        $anchor='case "rolling": QueryCost.Run(repeat, compare: true); break;'
        if (!$program.Contains($anchor)) { throw 'First-slice probe: dispatch anchor changed.' }
        $program.Replace($anchor,'case "firstslice": FirstSlice.Run(repeat); break;') |
            Set-Content -LiteralPath "$work/Program.cs" -Encoding utf8NoBOM
        Copy-Item -LiteralPath "$PSScriptRoot/PlaybackFirstSlice.cs" -Destination "$work/PlaybackFirstSlice.cs"
        @'
<Project>
  <PropertyGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
    <PathMap>$(MSBuildThisFileDirectory)=/_/probe-first/,$(PathMap)</PathMap>
  </PropertyGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
    <Compile Remove="Program.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Program.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)PlaybackFirstSlice.cs" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath "$work/FirstSlice.targets" -Encoding utf8NoBOM
        $probeOptions+="-p:CustomAfterMicrosoftCommonTargets=$work/FirstSlice.targets"
    }
    if ($startup) {
        & "$PSScriptRoot/New-PlaybackStartupProbe.ps1" -Work $work -CompareWarmPcm:($Suite -eq 'startwarm') -Slots:$slotProbe -WorkPoints:$StartupWork -ReleasePoints:$StartupRelease -AutoRepeat:($StartupCase -eq 'auto-repeat')
        if ($ObserveGesture) {
            & "$PSScriptRoot/New-PlaybackGestureWatch.ps1" -Work $work
        }
        if ($RotateStarts) {
            # Only this copy is compiled. Do not alter the standard timing pair's probe.
            $file="$work/PlaybackStartupCases.cs"
            $src=[IO.File]::ReadAllText($file).Replace("`r","")
            $triplet=@'
                    await Play("before", 2249, 300);
                    await Play("at", 2250, 300);
                    await Play("after", 2251, 300);
'@
            $rotated=@'
                    foreach (char which in (round % 6) switch
                    {
                        0 => "012", 1 => "201", 2 => "120",
                        3 => "210", 4 => "021", _ => "102"
                    })
                    {
                        switch (which)
                        {
                            case '0': await Play("before", 2249, 300); break;
                            case '1': await Play("at", 2250, 300); break;
                            case '2': await Play("after", 2251, 300); break;
                        }
                    }
'@
            $triplet=$triplet.Replace("`r","")
            if ($src.IndexOf($triplet,[StringComparison]::Ordinal) -lt 0 -or
                $src.IndexOf($triplet,[StringComparison]::Ordinal) -ne $src.LastIndexOf($triplet,[StringComparison]::Ordinal)) {
                throw 'Check combined start order'
            }
            [IO.File]::WriteAllText($file,$src.Replace($triplet,$rotated.Replace("`r","")),[Text.UTF8Encoding]::new($false))
        }
        $probeOptions+="-p:CustomAfterMicrosoftCommonTargets=$work/StartupProbe.targets"
        $instrumentDispatch=$false
    }
    if ($Drain) {
        Copy-Item -LiteralPath "$PSScriptRoot/PlaybackDrainCases.cs" -Destination "$work/PlaybackDrainCases.cs"
        @'
<Project>
  <PropertyGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
    <PathMap>$(MSBuildThisFileDirectory)=/_/probe-drain/,$(PathMap)</PathMap>
  </PropertyGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
    <Compile Remove="Endpoint.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)PlaybackDrainCases.cs" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath "$work/Drain.targets" -Encoding utf8NoBOM
        $probeOptions+="-p:CustomAfterMicrosoftCommonTargets=$work/Drain.targets"
    }
    if ($WorkerCost) {
        $trial=Get-Content -LiteralPath "$repo/eng/PlaybackProbe/Trial.cs" -Raw
        $anchors=[ordered]@{
            'var initialProducer = cache.Producer?.Snapshot;' = '$0 var workerCost = new PlaybackWorkerCost(child, ready);'
            'c.Update(); updates++;' = 'workerCost.Observe(Now); $0'
            'test = "play",' = '$0 workerCost = workerCost.Finish(),'
        }
        foreach ($key in $anchors.Keys) {
            if ($trial.IndexOf($key,[StringComparison]::Ordinal) -lt 0 -or
                $trial.IndexOf($key,[StringComparison]::Ordinal) -ne $trial.LastIndexOf($key,[StringComparison]::Ordinal)) {
                throw "Review Worker cost timing anchor $key."
            }
            $trial=$trial.Replace($key,$anchors[$key].Replace('$0',$key))
        }
        $trial | Set-Content -LiteralPath "$work/Trial.cs" -Encoding utf8NoBOM
        Copy-Item -LiteralPath "$PSScriptRoot/PlaybackWorkerCost.cs" -Destination "$work/PlaybackWorkerCost.cs"
        @'
<Project>
  <PropertyGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
    <PathMap>$(MSBuildThisFileDirectory)=/_/probe-worker/,$(PathMap)</PathMap>
  </PropertyGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
    <Compile Remove="Trial.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Trial.cs;$(MSBuildThisFileDirectory)PlaybackWorkerCost.cs" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath "$work/WorkerCost.targets" -Encoding utf8NoBOM
        $probeOptions+="-p:CustomAfterMicrosoftCommonTargets=$work/WorkerCost.targets"
    }
    if ($MatrixReview -or $ProjectionTimings) {
        $matrix=Get-Content -LiteralPath "$repo/eng/PlaybackProbe/Matrix.cs" -Raw
        if ($MatrixReview) {
            # Repeat only the layouts flagged by the associated investigation.
            # Preserve fixture generation, exact duration, cold/hot pairs and sampling.
            $anchor='var (tracks, kind) = Layouts[i];'
            $review=@'
if (!(rate == 1600 && i is 0 or 6 or 7 || rate == 16000 && i is 1 or 7)) continue;
                var (tracks, kind) = Layouts[i];
'@
            if ($BlockReview) {
                $review=@'
if (!(rate == 1600 && i == 6 || rate == 16000 && i == 3)) continue;
                var (tracks, kind) = Layouts[i];
'@
            }
            if ($FinalStopReview) {
                # Control for first-use effects: always play the 32-track pair before the 50-track pair.
                $loop='foreach (int i in order)'
                if ($matrix.IndexOf($loop,[StringComparison]::Ordinal) -lt 0 -or
                    $matrix.IndexOf($loop,[StringComparison]::Ordinal) -ne $matrix.LastIndexOf($loop,[StringComparison]::Ordinal)) {
                    throw 'Final Stop review loop.'
                }
                $matrix=$matrix.Replace($loop,'foreach (int i in new[] { 1, 2, 5 })')
                $review=@'
if (!(rate == 1600 && i is 1 or 2 || rate == 16000 && i == 5)) continue;
                var (tracks, kind) = Layouts[i];
'@
            }
            if ($SupplyReview) {
                $review=@'
if (!(rate == 1600 && i == 2 || rate == 16000 && i == 7)) continue;
                var (tracks, kind) = Layouts[i];
'@
            }
            if ($matrix.IndexOf($anchor,[StringComparison]::Ordinal) -lt 0 -or
                $matrix.IndexOf($anchor,[StringComparison]::Ordinal) -ne $matrix.LastIndexOf($anchor,[StringComparison]::Ordinal)) {
                throw 'Review matrix instrumentation.'
            }
            $matrix=$matrix.Replace($anchor,$review)
        }
        else {
            # Same inputs as projection. Measure the two calls separately. Do
            # not edit the ordinary probe or let this contaminate M0 timing.
            $points = [ordered]@{
                'double t2 = Now;' = @'
var planAlloc0 = GC.GetAllocatedBytesForCurrentThread();
                    var planGc0 = GC.GetTotalPauseDuration();
                    var planJit0 = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
                    double t2 = Now;
'@
                'var plan = session.GetOrCreateRealtimeRenderPlan(result,' = @'
double viewMs = Ms(t2);
                    var viewBytes = GC.GetAllocatedBytesForCurrentThread() - planAlloc0;
                    var viewGc = (GC.GetTotalPauseDuration() - planGc0).TotalMilliseconds;
                    var viewJit = (System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - planJit0).TotalMilliseconds;
                    var make0 = Now;
                    var plan = session.GetOrCreateRealtimeRenderPlan(result,
'@
                'double prepare = Ms(t2);' = @'
double prepare = Ms(t2);
                    var makeMs = Ms(make0);
                    var makeBytes = GC.GetAllocatedBytesForCurrentThread() - planAlloc0 - viewBytes;
                    var makeGc = (GC.GetTotalPauseDuration() - planGc0).TotalMilliseconds - viewGc;
                    var makeJit = (System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - planJit0).TotalMilliseconds - viewJit;
'@
                'sessionGc,' = 'sessionGc, viewMs, viewBytes, viewGc, viewJit, makeMs, makeBytes, makeGc, makeJit,'
            }
            foreach ($pairItem in $points.GetEnumerator()) {
                $k=$pairItem.Key
                if ($matrix.IndexOf($k,[StringComparison]::Ordinal) -lt 0 -or
                    $matrix.IndexOf($k,[StringComparison]::Ordinal) -ne $matrix.LastIndexOf($k,[StringComparison]::Ordinal)) {
                    throw "Review projection timing anchor $k."
                }
                $matrix=$matrix.Replace($k,$pairItem.Value)
            }
        }
        if ($SupplyReview) {
            # Use the existing status reader; both instruments stay outside
            # the measured product assemblies and the ordinary M0 binary.
            foreach ($file in 'Measure','Trial') {
                $source=Get-Content -LiteralPath "$repo/eng/PlaybackProbe/$file.cs" -Raw
                $anchors=if ($file -ceq 'Measure') {
                    [ordered]@{
                        'public double MaxStall;'='$0 public readonly PlaybackSupplyWatch Supply = new();'
                        'double n = Now;'='$0 Supply.Observe(n, s);'
                    }
                } else {
                    [ordered]@{'test = "play",'='$0 supply = watch!.Supply.Result(),'}
                }
                foreach ($key in $anchors.Keys) {
                    if ($source.IndexOf($key,[StringComparison]::Ordinal) -lt 0 -or
                        $source.IndexOf($key,[StringComparison]::Ordinal) -ne $source.LastIndexOf($key,[StringComparison]::Ordinal)) {
                        throw "Review supply timing anchor: $key."
                    }
                    $source=$source.Replace($key,$anchors[$key].Replace('$0',$key))
                }
                $source | Set-Content -LiteralPath "$work/$file.cs" -Encoding utf8NoBOM
            }
            Copy-Item -LiteralPath "$PSScriptRoot/PlaybackSupplyWatch.cs" -Destination "$work/PlaybackSupplyWatch.cs"
        }
        $matrix | Set-Content -LiteralPath "$work/Matrix.cs" -Encoding utf8NoBOM
        @'
<Project>
  <PropertyGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
    <PathMap>$(MSBuildThisFileDirectory)=/_/probe-matrix/,$(PathMap)</PathMap>
  </PropertyGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
    <Compile Remove="Matrix.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Matrix.cs" />
  </ItemGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe' and Exists('$(MSBuildThisFileDirectory)PlaybackSupplyWatch.cs')">
    <Compile Remove="Measure.cs;Trial.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Measure.cs;$(MSBuildThisFileDirectory)Trial.cs;$(MSBuildThisFileDirectory)PlaybackSupplyWatch.cs" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath "$work/Matrix.targets" -Encoding utf8NoBOM
        $probeOptions+="-p:CustomAfterMicrosoftCommonTargets=$work/Matrix.targets"
    }
    if ($InterruptTimings) {
        # Extra timestamps on a copy of the probe only. Keep the standard
        # interrupt executable comparable with the original VI-0 report.
        $source=Get-Content -LiteralPath "$repo/eng/PlaybackProbe/Interruptions.cs" -Raw
        $patch=[ordered]@{
            'List<double> bumps = [];'="List<double> bumps = []; double[] restarts = new double[4 * 5];"
            'bumps.Add(Ms(clock));'=@'
double completed = Now;
            if (expect)
            {
                int index = (bumps.Count - 4) * 5;
                restarts[index] = backend.EnterStop - clock;
                restarts[index + 1] = backend.LeaveStop - backend.EnterStop;
                restarts[index + 2] = backend.EnterStart - backend.LeaveStop;
                restarts[index + 3] = backend.LeaveStart - backend.EnterStart;
                restarts[index + 4] = completed - backend.LeaveStart;
            }
            bumps.Add(Math.Round(completed - clock, 3));
'@
            'var exit = worker.WaitForExit(5000);'="double disposed = Now;`n        var exit = worker.WaitForExit(5000);`n        double exited = Now;"
            'shutdown = Ms(before)'=@'
shutdown = Ms(before),
            restarts,
            beforeStop = backend.EnterStop - before,
            inStop = backend.LeaveStop - backend.EnterStop,
            afterStop = disposed - backend.LeaveStop,
            waitExit = exited - disposed,
            releaseTime = exited - before,
            shutdownFrame = backend.LastFrame
'@
        }
        if ($StopExperiment) {
            # The first backend Stop is a mid-play seek (not a natural end).
            # Identify that interval even when a second host reuses generation ids.
            $patch['Restart(() => c.Seek(1250), true);']=@'
long seekGeneration = Field<long>(Field<object>(backend.Device, "_session"), "_generation");
        Restart(() => c.Seek(1250), true);
        double seekStop = backend.EnterStop;
'@
            $patch['backend.Allocation,']="seekStop, seekGeneration, backend.Allocation,"
            # This isolated diagnostic must not strand a latched underrun by
            # withholding the only controller that can supply its recovery.
            # Keep the wrap itself outside this wait, and still fail health
            # on any starvation. Do not change the original A/B executable.
            $patch['double limit = Now + 10000;']=@'
double limit = Now + 10000;
        long recoveryRequested = -1;
'@
            $patch['Check(!backend.Device.IsFaulted && Now < limit, "ring not drained");']=@'
if (backend.Device.IsFaulted || backend.OutputDeviceSelectionRequired || Now >= limit)
                throw new InvalidOperationException($"Wait for completion: position={backend.PositionFrames}/{backend.Plan.TotalFrameCount}, rendered={backend.RenderPositionFrames}, recovery={backend.CurrentRecovery}, underruns={backend.Device.UnderrunCount}, lost={backend.OutputDeviceSelectionRequired}, fault={backend.FaultDescription}.");
            if (backend.CurrentRecovery is { } latch && latch.UnderrunCount != recoveryRequested)
            {
                Console.Error.WriteLine($"Unexpected interruption recovery: {latch}");
                recoveryRequested = latch.UnderrunCount;
                buffering++;
                waiting++;
                c.Update();
                if (c.State is PlaybackState.Error or PlaybackState.Stopped)
                    throw new InvalidOperationException("Failed interruption recovery", c.LastError);
            }
'@
        }
        foreach ($item in $patch.GetEnumerator()) {
            $at=$source.IndexOf($item.Key, [StringComparison]::Ordinal)
            if ($at -lt 0 -or $at -ne $source.LastIndexOf($item.Key, [StringComparison]::Ordinal)) {
                throw 'Review interruption timing anchors.'
            }
            $source=$source.Replace($item.Key, $item.Value)
        }
        $source | Set-Content -LiteralPath "$work/Interruptions.cs" -Encoding utf8NoBOM
        @'
<Project>
  <PropertyGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
    <PathMap>$(MSBuildThisFileDirectory)=/_/probe-shutdown/,$(PathMap)</PathMap>
  </PropertyGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
    <Compile Remove="Interruptions.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Interruptions.cs" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath "$work/Interruptions.targets" -Encoding utf8NoBOM
        $probeOptions+="-p:CustomAfterMicrosoftCommonTargets=$work/Interruptions.targets"
    }
    if($window -and !$startup){
        # SetFollowPlaybackEnabled saves a new desktop preference revision.
        # A subsequent shared-settings poll can replace a private controller-only
        # override. Use the isolated store and the real window refresh path.
        # This is only compiled for interactive window suites; keep the other
        # VI-0 probes byte-identical for A/B comparisons.
        $cases=Get-Content -LiteralPath "$repo/eng/PlaybackProbe/WindowCases.cs" -Raw
        $anchor='pb.ConfigurePlaybackPreferences(new(-90, true), mode.Contains("stay") ? StopCursorBehavior.StayAtStoppedTick : StopCursorBehavior.ReturnToPlaybackStart);'
        if($cases.IndexOf($anchor,[StringComparison]::Ordinal) -lt 0 -or
            $cases.IndexOf($anchor,[StringComparison]::Ordinal) -ne $cases.LastIndexOf($anchor,[StringComparison]::Ordinal)){
            throw 'Review the window preference adapter.'
        }
        $configure=@'
var desired = mode.Contains("stay") ? StopCursorBehavior.StayAtStoppedTick : StopCursorBehavior.ReturnToPlaybackStart;
                var preferences = new ApplicationPreferencesStore();
                var snapshot = preferences.Load();
                var expected = new PlaybackPreferences(-90, true, desired);
                if (snapshot.Preferences.Playback != expected)
                    Require(preferences.Save(snapshot.Preferences with { Playback = expected }, snapshot).Succeeded, "Isolated preferences failed");
                var refresh = typeof(MainWindow).GetMethod("ApplyLatestSettingsAsync", flags)!;
                Require(await (Task<bool>)refresh.Invoke(w, [true])!, "Window settings refresh failed");
                Require(Field<StopCursorBehavior>(pb, "_stopCursorBehavior") == desired, "Window stop mode was not applied");
'@
        if ($WindowTransport) {
            # Use the actual stop handler in both subjects, not a synchronous
            # non-UI adapter. During a wrap the count advances at Stopping, so
            # submit the manual stop only once the restart has actually landed.
            $stop='s.StopPlayback();'
            if ($cases.Split($stop,[StringSplitOptions]::None).Length -ne 3) { throw 'Review manual stops.' }
            $invoke=@'
async Task StopFromWindow()
        {
            double deadline = Now + 40000;
            while (s.PlaybackState == PlaybackState.Stopping || s.PlaybackState == PlaybackState.Preparing)
            {
                if (Now > deadline) throw new TimeoutException("Wrap did not complete");
                await Task.Delay(1);
            }
            Require(s.IsPlaybackActive, "Manual stop lost its playback");
            typeof(MainWindow).GetMethod("OnStopClick", flags)!.Invoke(w, [w, new RoutedEventArgs()]);
            while (s.IsPlaybackActive)
            {
                if (Now > deadline) throw new TimeoutException("Stop did not complete");
                await Task.Delay(4);
            }
            if (s.PlaybackFailure is Exception failure) throw failure;
        }
        int command = 0;
'@
            if ($cases.Split('int command = 0;',[StringSplitOptions]::None).Length -ne 2) { throw 'Review transport fixture.' }
            $cases=$cases.Replace('int command = 0;',$invoke).Replace($stop,'await StopFromWindow();')
        }
        if ($MonitorTimings) {
            # Diagnostic client only. Ordinary pair and product binaries stay unchanged.
            $before='double t = Now;'
            $after='double took = Ms(t); Verify(i);'
            $batch='Log(new { test = "batch", name, i, took,'
            $stop=$cases.IndexOf($after,[StringComparison]::Ordinal)
            if ($stop -lt 0 -or $stop -ne $cases.LastIndexOf($after,[StringComparison]::Ordinal) -or
                $cases.Split($batch,[StringSplitOptions]::None).Length -ne 2) { throw 'Review monitor timing anchors.' }
            $start=$cases.LastIndexOf($before,$stop,[StringComparison]::Ordinal)
            if ($start -lt 0 -or !$cases.Substring($start,$stop-$start).Contains('case 8: s.ResetAllTrackMonitoringStates();')) {
                throw 'Review monitor batch sequence.'
            }
            $begin=@'
var firstJit = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
                        long firstCount = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
                        long firstGc = GC.GetTotalPauseDuration().Ticks;
                        long firstAlloc = GC.GetAllocatedBytesForCurrentThread();
'@
            $finish=@'
double took = Ms(t);
                        long alloc = GC.GetAllocatedBytesForCurrentThread() - firstAlloc;
                        double gc = TimeSpan.FromTicks(GC.GetTotalPauseDuration().Ticks - firstGc).TotalMilliseconds;
                        long methods = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) - firstCount;
                        double jit = (System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - firstJit).TotalMilliseconds;
                        Verify(i);
'@
            $cases=$cases.Insert($start,$begin.TrimEnd()+"`n                        ").Replace($after,$finish).Replace(
                $batch, $batch + ' jit, methods, alloc, gc,')
        }
        if ($StopCommands) {
            Copy-Item -LiteralPath "$PSScriptRoot/PlaybackStopCommands.cs" -Destination "$work/WindowCases.cs"
        } elseif ($FrameBoundary) {
            Copy-Item -LiteralPath "$PSScriptRoot/PlaybackFrameBoundary.cs" -Destination "$work/WindowCases.cs"
        } elseif ($TipLifecycle) {
            Copy-Item -LiteralPath "$PSScriptRoot/PlaybackTipLifecycle.cs" -Destination "$work/WindowCases.cs"
        } elseif ($PagedSeek) {
            Copy-Item -LiteralPath "$PSScriptRoot/PlaybackPagedSeek.cs" -Destination "$work/WindowCases.cs"
        } else {
            $cases.Replace($anchor,$configure) | Set-Content -LiteralPath "$work/WindowCases.cs" -Encoding utf8NoBOM
        }
    # An additional diagnostic only. Do not use this switch for the paired
    # elapsed time comparison. It records GC and UI handlers during stop.
    $instrumentDispatch=$StopExperiment -and $WindowTransport
    $dispatchItems=''
    if ($instrumentDispatch) {
        $adapter=(Get-Content -Raw -LiteralPath "$repo/eng/PlaybackProbe/Timing.cs").Replace([string][char]13,'')
        $replacements=[ordered]@{
            'sealed class Timing :'='sealed partial class Timing :'
            'trans.Add((Now, pb.State));'='trans.Add((Now, pb.State)); Enter(pb.State);'
            '!compilation.EditsLocked) FirstInput = t;'='!compilation.EditsLocked) { FirstInput = t; EndWatch(); }'
            'MaxUnder = Math.Max(MaxUnder, status.UnderrunCount);'='ObserveSupply(t, status); MaxUnder = Math.Max(MaxUnder, status.UnderrunCount);'
            'test = "ui",'='test = "ui", dispatch = DescribeStop(),'
            'disposed = true; done = true;'='EndWatch(); disposed = true; done = true;'
        }
        foreach ($item in $replacements.GetEnumerator()) {
            if ($adapter.Split($item.Key,[StringSplitOptions]::None).Length -ne 2) { throw 'Review stop clock.' }
            $adapter=$adapter.Replace($item.Key,$item.Value)
        }
        $adapter | Set-Content -LiteralPath "$work/Timing.cs" -Encoding utf8NoBOM
        Copy-Item -LiteralPath "$PSScriptRoot/PlaybackStopDispatch.cs" -Destination "$work/Dispatch.cs"
        $dispatchItems=@'
    <Compile Remove="Timing.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Timing.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Dispatch.cs" />
'@
    }
    if ($StopCommands -and $StopBarriers) {
        # Exactly one peer may join a live, already isolated screen probe. The
        # memory job and the foreground host keep ownership of both workers.
        $program=Get-Content -Raw -LiteralPath "$repo/eng/PlaybackProbe/Program.cs"
        $lab=Get-Content -Raw -LiteralPath "$repo/eng/PlaybackProbe/WindowLab.cs"
        $guard='Require(Environment.Is64BitProcess && OperatingSystem.IsWindows(), "Windows x64 required");'
        $write='var saved = store.Save(pref, store.Load());'
        $end='MusicSlot.Current.EnsureStorageReady();'
        foreach($entry in @(@($program,$guard),@($lab,$write),@($lab,$end))){
            if(([regex]::Matches($entry[0],[regex]::Escape($entry[1]))).Count -ne 1){ throw 'Peer probe hook changed.' }
        }
        $program.Replace($guard,($guard + "`nif (!guard && WindowCases.IsPeer) return WindowCases.RunPeer(args);")) |
            Set-Content -LiteralPath "$work/Program.cs" -Encoding utf8NoBOM
        $lab.Replace($write,('if (!WindowCases.IsPeer) { ' + $write)).Replace($end,(
            '} else { Require(store.Load().Preferences.Playback.MasterVolumeDecibels == -90, "Peer volume"); } ' + $end)) |
            Set-Content -LiteralPath "$work/WindowLab.cs" -Encoding utf8NoBOM
        $dispatchItems=@'
    <Compile Remove="Program.cs;WindowLab.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Program.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)WindowLab.cs" />
'@
    }
    if($measureTips) {
        # Keep non-window baselines comparable. The original VI-0 popup and
        # controls stay in Tips.cs; only the observed auto presenter varies.
        $tips=(Get-Content -Raw -LiteralPath "$repo/eng/PlaybackProbe/Tips.cs").Replace([string][char]13,'')
        $hooks=[ordered]@{
            'var button = anchor;'='var button = anchor; var observation = new TipObservation(w, button, k);'
            'var stamp = proc.TotalProcessorTime;'='observation.Enter(); var stamp = proc.TotalProcessorTime;'
            'await Task.Delay(270);'='observation.OnReturn(pop); await Task.Delay(270);'
            'int layouts = timing.LayoutCount - lay;'='observation.View(pop, ref open, ref real, ref dx, ref pos); int layouts = timing.LayoutCount - lay;'
            'if (k == "auto") dismiss.Invoke(current, []);'='if (k == "auto") { dismiss.Invoke(current, []); observation.Leave(); }'
            'test = "tip",'='test = "tip", presenter = observation.Finish(pop),'
        }
        foreach($hook in $hooks.GetEnumerator()){
            if ($tips.Split($hook.Key,[StringSplitOptions]::None).Length -ne 2) { throw 'Review the tip adapter.' }
            $tips=$tips.Replace($hook.Key,$hook.Value)
        }
        $tips | Set-Content -LiteralPath "$work/Tips.cs" -Encoding utf8NoBOM
        Copy-Item -LiteralPath "$PSScriptRoot/PlaybackWindowTips.cs" -Destination "$work/Observation.cs"
        $dispatchItems+=@'
    <Compile Remove="Tips.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Tips.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Observation.cs" />
'@
    }
    $windowTargets=@'
<Project>
  <PropertyGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
    <PathMap>$(MSBuildThisFileDirectory)=/_/probe-window/,$(PathMap)</PathMap>
  </PropertyGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'PlaybackProbe'">
    <Compile Remove="WindowCases.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)WindowCases.cs" />
  </ItemGroup>
</Project>
'@
    if ($dispatchItems) { $windowTargets=$windowTargets.Replace('</ItemGroup>',"$dispatchItems`n  </ItemGroup>") }
    $windowTargets | Set-Content -LiteralPath "$work/WindowSettings.targets" -Encoding utf8NoBOM
        $probeOptions+="-p:CustomAfterMicrosoftCommonTargets=$work/WindowSettings.targets"
    }
    if($Suite -eq 'cache'){
        # ReadSlices alone uses a private constructor whose signature changed
        # in VI-a1 and VI-e. Build the *same* adapter on both sides and leave all other
        # suites' frozen test assemblies byte-identical to VI-0.
        $reader=Get-Content -LiteralPath "$repo/eng/PlaybackProbe/CacheCases/CacheBench.cs" -Raw
        $anchor='using var reader = (IDisposable)Activator.CreateInstance(type, lease.Entries)!;'
        if($reader.IndexOf($anchor,[StringComparison]::Ordinal) -lt 0 -or
            $reader.IndexOf($anchor,[StringComparison]::Ordinal) -ne $reader.LastIndexOf($anchor,[StringComparison]::Ordinal)){
            throw 'Cache reader binding changed; review the compatibility adapter.'
        }
        $compatibility=@'
object[] args = type.GetConstructors().Single().GetParameters().Length switch
        {
            1 => [lease.Entries],
            2 => [lease.Entries, Path.Combine(directory, "slices.marm")],
            4 => [lease.Entries, Path.Combine(directory, "slices.marm"),
                new AudioFormat(48000, 2, AudioSampleFormat.Float32), channels],
            _ => throw new MissingMethodException(type.FullName, ".ctor")
        };
        using var reader = (IDisposable)Activator.CreateInstance(type, args)!;
'@
        # Preserve this historical microbenchmark: it controls retention
        # itself. No reflection or argument array allocation per slice. The
        # live block suite measures the production bridge with real cursors.
        $bind='var load = type.GetMethod("ReadExactly", BindingFlags.Instance | BindingFlags.Public)!.CreateDelegate<Read>(reader);'
        $bindAdapter=@'
var method = type.GetMethod("ReadExactly", BindingFlags.Instance | BindingFlags.Public)!;
        Read load = method.GetParameters().Length == 3 ? method.CreateDelegate<Read>(reader)
            : (Read)typeof(CacheBench).GetMethod(nameof(BindSlice), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(method.GetParameters()[3].ParameterType.GetElementType()!)
                .Invoke(null, [reader, method])!;
'@
        $delegate='private delegate void Read(string key, long position, Span<byte> dest);'
        $adapter=@'
private delegate void Read(string key, long position, Span<byte> dest);
    private delegate void ReadStream<T>(string key, long position, Span<byte> dest, ref T? slot) where T : class;
    private delegate void Release<T>(ref T? slot) where T : class;
    private static Read BindSlice<T>(IDisposable reader, MethodInfo method) where T : class
    {
        var read = method.CreateDelegate<ReadStream<T>>(reader);
        var release = reader.GetType().GetMethod("ReturnBlock")!.CreateDelegate<Release<T>>(reader);
        return (string key, long position, Span<byte> dest) =>
        {
            T? slot = null;
            try { read(key, position, dest, ref slot); }
            finally { release(ref slot); }
        };
    }
'@
        if(!$reader.Contains($bind) -or !$reader.Contains($delegate)){ throw 'Cache read method binding changed.' }
        $reader.Replace($anchor,$compatibility).Replace($bind,$bindAdapter).Replace($delegate,$adapter) |
            Set-Content -LiteralPath "$work/CacheBench.cs" -Encoding utf8NoBOM
        @'
<Project>
  <PropertyGroup Condition="'$(MSBuildProjectName)' == 'CacheCases'">
    <PathMap>$(MSBuildThisFileDirectory)=/_/probe-adapter/,$(PathMap)</PathMap>
  </PropertyGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'CacheCases'">
    <Compile Remove="CacheBench.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)CacheBench.cs" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath "$work/CacheReader.targets" -Encoding utf8NoBOM
        $probeOptions+="-p:CustomAfterMicrosoftCommonTargets=$work/CacheReader.targets"
    }
    dotnet build eng/PlaybackProbe -c Release -m:1 -nr:false -v:q -p:NuGetAudit=false -p:RestoreLockedMode=true "-p:PlaybackSubject=$reference" @probeOptions -o $bin
    if ($LASTEXITCODE) { throw 'Probe build failed' }
    $files=foreach ($leaf in 'Midora.Desktop.Tests.dll','Midora.Desktop.Tests.deps.json',
        'Midora.Desktop.Tests.runtimeconfig.json','Midora.Audio.Bass.Tests.dll') {
        Get-Item -LiteralPath "$bin/$leaf"
    }
    $runs=[Collections.Generic.List[object]]::new()
    $report=[ordered]@{
        Schema=1; Suite=$Suite; Subject=$stamp; Complete=$false; Passed=$false; Violations=0; First=$First; Repeat=$Repeat; Ahead=$Ahead; Request=$Request
        Audio=$audio; Window=$window; Started=[DateTime]::UtcNow.ToString('O'); Processor=$env:PROCESSOR_IDENTIFIER
        LogicalCores=[Environment]::ProcessorCount; OS=[Environment]::OSVersion.VersionString
        CacheProbeSha256=(Get-FileHash -LiteralPath "$bin/Midora.Audio.Bass.Tests.dll").Hash
        ProbeSha256=(Get-FileHash -LiteralPath "$bin/Midora.Desktop.Tests.dll").Hash; Runs=$runs
    }
    if($startup){
        $report.Startup='startup-1'
        $report.Case=$StartupCase
        if ($RotateStarts) { $report.StartRotation='ticks-1' }
        if ($ObserveGesture) { $report.GestureWatch='short-key-1' }
        $report.Preparation=$Preparation
        if($Suite -eq 'startwarm'){ $report.EditOnlyProof=1; $report.HeldWaveProof=1; $report.PitchCostProof=1 }
        $report.StartupDevice=$StartupDevice
        $report.Minimal=$MinimalStartup.IsPresent
        if ($StartupWork) {
            $report.WorkPoints=if ($releaseMax) { 'desktop-release-max-1' } elseif ($StartupRelease) { 'desktop-release-1' } else { 'desktop-jit-1' }
            $report.WorkTier=if ($env:DOTNET_TieredCompilation -ceq '0') { 'off' } else { 'normal' }
        }
        $report.LegacyPitch=$LegacyPitch.IsPresent
    }
    if($ProbeReference){ $report.ProbeReferenceSha256=(Get-FileHash -LiteralPath "$reference/subject.json").Hash }
    if($InterruptTimings){ $report.InterruptTimings='restart-2' }
    if($WorkerCost){ $report.WorkerCost='process-threads-1' }
    if($MatrixReview){ $report.MatrixReview=if ($FinalStopReview) { 'final-stop-review-1' } elseif ($SupplyReview) { 'supply-review-1' } elseif ($BlockReview) { 'block-stop-review-1' } else { 'stop-review-1' } }
    if($ProjectionTimings){ $report.ProjectionTimings='project-view-1' }
    if($QueryTiming){ $report.QueryTier=if ($env:DOTNET_TieredCompilation -ceq '0') { 'off' } else { 'normal' } }
    if($MonitorTimings){
        $report.MonitorTimings='monitor-batch-1'
        $report.MonitorTier=if ($env:DOTNET_TieredCompilation -ceq '0') { 'off' } else { 'normal' }
    }
    if($WindowTransport){ $report.WindowTransport='stop-handler-1' }
    if($window -and $instrumentDispatch){ $report.StopDispatch='stopping-ui-2' }
    if($StopCommands){ $report.StopCommands='stop-commands-1' }
    if($StopBarriers){ $report.StopBarriers='stop-barriers-2' }
    if($Drain){ $report.Drain='worker-endpoint-1' }
    if($TailRebuild){ $report.TailRebuild='monitor-tail-2' }
    if($DrainFaults){ $report.DrainFaults='drain-faults-2' }
    if($PagedSeek){ $report.PagedSeek='paged-ruler-1' }
    if($FrameBoundary){ $report.FrameBoundary='frame-boundary-1' }
    if($measureTips){ $report.TipMeasurement='window-tips-1' }
    if($TipLifecycle){ $report.TipLifecycle='tip-lifecycle-1' }
    function Save-Report {
        $report | ConvertTo-Json -Depth 22 | Set-Content -LiteralPath "$work/results.new" -Encoding utf8NoBOM
        [IO.File]::Move("$work/results.new","$work/results.json",$true)
    }
    Save-Report
    for ($index=$First;$index -lt $First+$Repeat;$index++) {
        $dir="$work/$index"
        $programDir="$dir/host"
        if ([IO.DriveInfo]::new($work).AvailableFreeSpace -lt 8GB) { throw 'Insufficient remaining disk space.' }
        Write-Host "Starting $Suite [$index]"
        foreach ($file in $stamp.Files.Keys) {
            $target="$programDir/$file"
            $null=[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
            [IO.File]::Copy("$pair/$file",$target)
            if ((Get-FileHash -LiteralPath $target).Hash -cne $stamp.Files[$file]) { throw "Copy mismatch: $file" }
        }
        foreach($file in $files){ [IO.File]::Copy($file.FullName,"$programDir/$($file.Name)") }
        [IO.File]::Copy("$pair/subject.json","$programDir/probe-subject.json")
        Invoke-Guard $dir $index
        $guard=Get-Content -Raw -LiteralPath "$dir/guard-result.json" | ConvertFrom-Json
        $rows=@(Get-Content -LiteralPath "$dir/child.stdout.log" -Encoding utf8 | ForEach-Object { $_ | ConvertFrom-Json -Depth 20 })
        if ($guard.exitCode -or $guard.stopReason -or $rows[-1].data.test -ne 'complete') { throw "Incomplete case: $dir" }
        $report.Violations+=$rows[-1].data.failures
        # Do not remove evidence of a leak. Record after the entire Job has exited.
        $remaining=@()
        if(Test-Path -LiteralPath "$programDir/.tmp"){
            $remaining=@(Get-ChildItem -LiteralPath "$programDir/.tmp" -Recurse -File -Force)
        }
        $left=0L
        foreach($f in $remaining){ $left+=$f.Length }
        $part=[ordered]@{Index=$index; Guard=$guard; Rows=$rows; ResidualFiles=$remaining.Count; ResidualBytes=$left}
        if ($DrainExperiment -and !$DrainFaults) {
            $part.DrainTrace=@(Get-Content -LiteralPath "$programDir/audio-worker/drain.csv" | ForEach-Object {
                $numbers=[long[]]$_.Split(',')
                if($numbers.Count -ne 9){throw 'Malformed output trace.'}
                ,$numbers
            })
        }
        if ($Suite -eq 'block') {
            $part.BlockTrace=@(Get-Content -LiteralPath "$programDir/audio-worker/block-trace.csv" | ForEach-Object {
                $values=[long[]]$_.Split(',')
                if ($values.Count -ne 23) { throw 'Malformed Worker Pack trace.' }
                ,$values
            })
        }
        if($RangeExperiment){
            $samples=@(Get-Content -Encoding utf8 -LiteralPath "$programDir/compile.csv" | ForEach-Object {
                $numbers=$_.Split(',')
                if($numbers.Count -ne 5){throw 'Invalid range counters.'}
                [ordered]@{
                    Start=[long]$numbers[0]; End=[long]$numbers[1]; Tick=[long]$numbers[2]
                    JitTicks=[long]$numbers[3]; Methods=[long]$numbers[4]
                }
            })
            if(!$samples.Count){throw 'Missing range counters.'}
            $part.Compiles=$samples
        }
        if($StopExperiment){
            foreach($trace in 'worker','main'){
                $traceDir=if($trace -eq 'worker'){"$programDir/audio-worker"}else{$programDir}
                $part[$trace+'Stops']=@(Get-Content -LiteralPath "$traceDir/$trace-stop.csv" | ForEach-Object {
                    $numbers=[long[]]$_.Split(',')
                    if($numbers.Count -ne 34){throw "Invalid $trace stop counters."}
                    [ordered]@{ Generation=$numbers[0]; Frequency=$numbers[1]; Values=$numbers[2..33] }
                })
            }
        }
        $runs.Add($part)
        Save-Report
    }
    $report.Passed=$report.Violations -eq 0
    $report.Complete=$true
    $report.Finished=[DateTime]::UtcNow.ToString('O')
    if ($Suite -eq 'startup') {
        . "$PSScriptRoot/PlaybackStartupReport.ps1"
        Write-Host "Result: $work/results.json"
        Complete-StartupReport $report $work |
            Format-Table Round,Name,Tracks,Density,Hot,Submit,Delta,CorrectPrefix,t42,Underruns,CallbackBytes,RenderBytes -Auto | Out-Host
    } else {
        Save-Report
        Write-Host "Result: $work/results.json"
        if (!$startup) {
            $null=& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Candidate "$work/results.json" -SummaryOnly
        }
    }
    if (!$report.Passed) { throw "Collected $($report.Violations) violations. The gate did not pass." }
} finally { Pop-Location }
