#requires -Version 7.2
# Negative controls: this directory never contains the manifest of an executable test subject.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$runner=Join-Path $PSScriptRoot 'Test-PlaybackBaseline.ps1'
$parent=[IO.Directory]::CreateDirectory("$PSScriptRoot/../../.tmp")
if($parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)){throw 'Unsafe temporary root'}
$stub=(New-Item -ItemType Directory -Path "$($parent.FullName)/VI-deny-$([guid]::NewGuid().ToString('N'))").FullName

function Expect-Refusal([hashtable]$request,[string]$why) {
    try { $null=& $runner -Subject $stub @request }
    catch {
        if($_.Exception.Message -notlike "$why*"){throw}
        return
    }
    throw "Missing rejection: $why"
}

# No permission switches: every live case must be denied before checking for binaries.
$windows='screen','window','windowend','windowcontrol','windowloop','tooltip','monitor','restore'
$devices='prefetch','block','solo','interrupt','buffers','restart','prototype','endpoint','smoke','calibrate','matrix','end','overhead'
foreach($name in ($devices+$windows)){
    Expect-Refusal @{Suite=$name} 'Missing -AllowRealtimeAudio'
}
Expect-Refusal @{Suite='projection';Ahead=101} 'Only buffers'
Expect-Refusal @{Suite='journal';First=2;Repeat=2} 'journal: indices'
Expect-Refusal @{Suite='loops';SoundFont='unused.sf2'} 'Extra SF2'
Expect-Refusal @{Suite='boundary';RangeExperiment=$true} 'Range instrumentation'
Write-Host "Rejected $($devices.Count+$windows.Count) live groups without permissions, and 4 invalid requests; no executable invoked."
