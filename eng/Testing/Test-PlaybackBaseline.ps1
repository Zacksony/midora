#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Subject,
    [ValidateSet('projection','slices','prefetch','block','solo','simulated','range','index','cache','journal','interrupt','screen','window','tooltip','windowend','windowcontrol','windowloop','monitor','restore','boundary','loops','restart','prototype','endpoint','query','smoke','calibrate','matrix','end','buffers','overhead')][string] $Suite='projection',
    [ValidateRange(0,99)][int] $First=0,
    [ValidateRange(1,100)][int] $Repeat=1,
    [ValidateRange(20,2000)][int] $Ahead=100,
    [ValidateRange(5,200)][int] $Request=50,
    [string] $SoundFont,
    [string] $ProbeReference,
    [switch] $RangeExperiment,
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
$audio=$Suite -in 'block','prefetch','solo','smoke','calibrate','matrix','end','buffers','overhead','restart','prototype','endpoint','screen','window','tooltip','windowend','windowcontrol','windowloop','monitor','restore','interrupt'
$window=$Suite -in 'screen','window','tooltip','windowend','windowcontrol','windowloop','monitor','restore'
if ($audio -and !$AllowRealtimeAudio) { throw 'Missing -AllowRealtimeAudio. Current user permission is required.' }
if ($window -and !$AllowWindow) { throw 'Missing -AllowWindow. Current user permission is required.' }
if ($Suite -eq 'end' -and $First+$Repeat -gt 6) { throw 'end: indices 0..5' }
if ($Suite -eq 'journal' -and $First+$Repeat -gt 3) { throw 'journal: indices 0..2' }
if ($Suite -ne 'buffers' -and ($Ahead -ne 100 -or $Request -ne 50)) { throw 'Only buffers accepts other settings.' }

if ($RangeExperiment -and $Suite -notin 'restore','range'){throw 'Range instrumentation requires range or restore.'}
$bank=''
if($SoundFont){
    if ($Suite -ne 'buffers') { throw 'Extra SF2 allowed only with buffers.' }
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
    if($stamp.Contains('Experiment') -ne ($Suite -eq 'block' -or $RangeExperiment) -or
        ($RangeExperiment -and ($stamp.Experiment -cne 'range-jit-1' -or
        $stamp.ExperimentScript -cne (Get-FileHash "$PSScriptRoot/New-PlaybackRangeExperiment.ps1").Hash)) -or
        ($Suite -eq 'block' -and ($stamp.Experiment -cne 'readblocks-1' -or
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
    $psi.Environment['MIDORA_VI_RANGE_TRACE']=[string][int]$RangeExperiment.IsPresent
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
    dotnet build eng/PlaybackProbe -c Release -m:1 -nr:false -v:q -p:NuGetAudit=false -p:RestoreLockedMode=true "-p:PlaybackSubject=$reference" -o $bin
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
    if($ProbeReference){ $report.ProbeReferenceSha256=(Get-FileHash -LiteralPath "$reference/subject.json").Hash }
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
        $runs.Add($part)
        Save-Report
    }
    $report.Passed=$report.Violations -eq 0
    $report.Complete=$true
    $report.Finished=[DateTime]::UtcNow.ToString('O')
    Save-Report
    Write-Host "Result: $work/results.json"
    $null=& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Candidate "$work/results.json" -SummaryOnly
    if (!$report.Passed) { throw "Collected $($report.Violations) violations. The gate did not pass." }
} finally { Pop-Location }
