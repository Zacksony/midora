#requires -Version 7.2
# Data only. Manifest of the VI-e paired startup runs. Guard against accidentally
# comparing two copies of one build, an alternative probe or a different layout.
[CmdletBinding()]
param(
    [string]$Archive = "$PSScriptRoot/Baselines/Playback-VIe",
    [string[]]$Group,
    [string[]]$Measure = @('Submit','InputMs','Stop','ToReadyMs','WorkerCpuRate','TotalCpuRate',
        'WorkerReadMiB','FirstWorkerReadMiB','RemainingWorkerReadMiB','EmittedRecords'),
    [switch]$AsData,
    [switch]$ClockDetail
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"

# A digit gives the version that ran first (0 = reference, 3 = candidate).
# A file either has three successive independent processes or one explicit index.
$matrix=[ordered]@{}
function Register($tag,[string]$caseName,$rounds,[string]$order,[int]$repeat=1) {
    $indices=@($rounds)
    if ($indices.Count -ne $order.Length -or $matrix.Contains($tag)) { throw "Bad schedule: $tag" }
    $matrix[$tag]=@{Case=$caseName;Rounds=$indices;Order=$order;Repeat=$repeat}
}
$oldFirst='mini','seek','fresh','change','logical','handoff','pitch','preview','settings',
          'invalid','cancel','main','silent','qmin','qs'
$newFirst='quick','edit','quota','auto','combined','ui','auditions','gestures','fault','barrier','lead','qmax'
$historical='mini','quick','seek','edit','quota','combined','handoff','ui','preview','gestures'
foreach ($tag in $oldFirst+$newFirst) {
    $initial=if ($tag -in $oldFirst) { 0 } else { 3 }
    Register "x$tag" $tag 0 $initial 3
    if ($tag -notin 'mini','quick','invalid') { Register "y$tag" $tag 3 (3-$initial) 3 }
    if ($tag -in $historical) { Register "d0x$tag" $tag 0 (3 * ($historical.IndexOf($tag) % 2)) 3 }
    if ($tag -in 'seek','quota','combined') { Register "d0y$tag" $tag 3 (3 - 3 * ($historical.IndexOf($tag) % 2)) 3 }
}
foreach ($tag in 'seek','fresh','quota','auditions','lead','barrier','cancel','silent','fault') {
    Register "v$tag" $tag (6..11) '030303'
}
foreach ($tag in 'edit','ui','gestures','qmax') { Register "v$tag" $tag (6..11) '303030' }
Register 'uqmax' 'qmax' (6..29) '030303303030030303303030'
Register 'xlng' 'long' (0..2) '030'
Register 'wcclock-even' 'clock' (6,8,10) '000'
Register 'wcclock-odd' 'clock' (7,9,11) '333'
Register 'jclocka' 'clock' (12..17) '030303'
Register 'jclockb' 'clock' (12..17) '303030'
# Distinct comparison: same verified block reader, before/after the independent
# preview fix. Never treat forced Stop as a timing subject.
$held='handoff','ui','preview','gestures','auditions','renew','quick'
foreach ($tag in $held) {
    $initial=3 * ($held.IndexOf($tag) % 2)
    Register "gx$tag" $tag 0 $initial 3
    Register "gy$tag" $tag 3 (3-$initial) 3
}
Register 'gcross' 'cross' (0..3) '0303'
# Independent notification check. The cache and the protected held command
# are identical here. Both sides use normal playback (no opening markers).
foreach ($tag in $held+'cross') {
    $initial=3 * (($held+'cross').IndexOf($tag) % 2)
    Register "z$tag" $tag 0 $initial 3
    if ($tag -cin 'handoff','ui','preview','renew','quick','cross') {
        Register "z2$tag" $tag 3 (3-$initial) 3
    }
}
# Recheck the short-action alerts for the preview change separately. Use
# disjoint processes per arm, and alternate ABBA/BAAB over six rounds.
function Register-Mirrors([string]$prefix,[string[]]$actions) {
    foreach ($tag in $actions) {
        $orders='030303','303030'
        $first=$actions.IndexOf($tag) % 2
        Register "$prefix${tag}a" $tag (6..11) $orders[$first]
        Register "$prefix${tag}b" $tag (6..11) $orders[1-$first]
    }
}
Register-Mirrors 'gj' @('handoff','ui','auditions','renew','preview')
Register-Mirrors 'zj' @('ui')
Register-Mirrors 'd0j' @('seek','quota','combined')
# One process per arm. In each round, the A pair is followed by its
# mirror image B. Keep them separate for the within-build controls.
foreach ($tag in 'barrier','cancel','silent') {
    Register "j${tag}a" $tag (12..19) '03030303'
    Register "j${tag}b" $tag (12..19) '30303030'
}
foreach ($prefix in 'x','ux','d0x') {
    Register ("{0}cross-even" -f $prefix) 'cross' (0,2,4) '000'
    Register ("{0}cross-odd" -f $prefix) 'cross' (1,3,5) '333'
}
Register 'uxcross-repeat' 'cross' (7,9,11) '000'

if ($ClockDetail -and !$Group) { $Group='wcclock-even','wcclock-odd' }
if (!$Group) { $Group=$matrix.Keys }
$identity=@{}
$witness=@{}
$journals=@{}
function Stable($name,$value) {
    if (!$value -or ($identity.Contains($name) -and $identity[$name] -cne $value)) {
        throw "Missing or changed $name"
    }
    $identity[$name]=$value
}

. "$PSScriptRoot/PlaybackAuditionGate.ps1"

# One row per observed command; independent peaks, not one common gap.
# Raw counters may be truncated to 256 witnesses, but longCounts is not.
function Read-ClockData($trial,$arm,$name) {
    $events=$trial.Rows.data
    $hz=$events[0].frequency
    foreach ($item in $events) {
        if ($item.test -cne 'startup') { continue }
        $c=@($events | Where-Object { $_.test -ceq 'clock' -and $_.serial -eq $item.serial })
        $copy=@($item.marks | Where-Object { $_[3] -eq 40 })
        $retired=@($item.marks | Where-Object { $_[3] -eq 53 })
        if ($c.Count -ne 1 -or $copy.Count -ne 1 -or $retired.Count -ne 1 -or !$c[0].Contains('peaks')) {
            throw "Missing clock or delivery markers: $name"
        }
        $c=$c[0]
        $peaks=foreach ($p in $c.peaks) {
            [pscustomobject]@{
                Source=@('Rendering','Input','Wake','Delay','Dispatcher')[$p[0]-1]
                TotalOver50=$c.longCounts[$p[0]-1]
                Milliseconds=1000.0*($p[2]-$p[1])/$hz
                StartFromFirstMs=1000.0*($p[1]-$copy[0][1])/$hz
                EndFromRetiredMs=1000.0*($p[2]-$retired[0][1])/$hz
                InputPauseMs=if ($p[0] -eq 2) { ($p[3]-$p[6])/10000.0 }
            }
        }
        [pscustomobject]@{
            Group=$name; Round=$trial.Index; Arm=$arm
            Test="$($item.spec.Tracks)/$($item.spec.Density)/$($item.name)"
            InputCount=$c.inputCount; PollMaxMs=$item.gap
            PauseMs=($c.pauseEnd-$c.pauseOrigin)/10000.0
            Peaks=@($peaks)
        }
    }
}

function Read-Group($name) {
    if (!$matrix.Contains($name)) { throw "Unknown group: $name" }
    $entry=$matrix[$name]
    $scenario=$entry.Case
    if ($ClockDetail -and $scenario -cne 'clock') { throw "Not a clock group: $name" }
    $details=[Collections.Generic.List[object]]::new()
    $caseName=switch ($scenario) {
        { $_ -in 'mini','qs','qmin','qmax' } { 'quick' }
        'ui' { 'ui-pitch' }
        'renew' { 'previews' }
        default { $scenario }
    }
    $prefix=$name.Split('-')[0]
    $work=switch ($prefix) {
        { $_ -in 'wcclock','jclocka','jclockb' } { 'desktop-jit-1' }
        'uqmax' { 'desktop-release-max-1' }
        'uxcross' { 'desktop-release-1' }
        default { '' }
    }
    $buffers=switch ($scenario) {
        'qmax' { 2000,200 }
        'qmin' { 20,5 }
        default { 100,50 }
    }
    $before=@()
    $after=@()
    for ($i=0;$i -lt $entry.Rounds.Count;$i++) {
        $idx=$entry.Rounds[$i]
        $suffix=if ($entry.Repeat -eq 1) { $idx } else { '' }
        $pair=@{}
        foreach ($arm in '0','3') {
            $key="$prefix$arm$suffix"
            $path=Join-Path $Archive "$key.json.gz"
            if ($arm -eq '0') { $before+=$path } else { $after+=$path }
            $d=Read-PlaybackReport $path
            $mode=if ($scenario -eq 'renew') { 'PW0' } else { 'A' }
            if ($d.Case -cne $caseName -or $d.First -ne $idx -or $d.Repeat -ne $entry.Repeat -or
                $d.Minimal -ne ($scenario -eq 'mini') -or [string]$d['WorkPoints'] -cne $work -or
                $d.StartupDevice -cne 'D1' -or $d.Preparation -cne $mode -or $d.Ahead -ne $buffers[0] -or
                $d.Request -ne $buffers[1] -or !$d.Started -or !$d.Finished -or
                [datetimeoffset]$d.Started -ge [datetimeoffset]$d.Finished) { throw "Unexpected run: $key" }
            $owner=if ($arm -eq '0' -and $name.StartsWith('d0')) { 'D0' } else { $arm }
            if ($name.StartsWith('g')) { $owner=if ($arm -eq '0') { '3' } else { 'held' } }
            if ($name.StartsWith('z')) { $owner=if ($arm -eq '0') { 'held' } else { 'wake' } }
            Stable "$owner desktop" $d.Subject.Files['Midora.dll']
            Stable "$owner worker" $d.Subject.Files['audio-worker/Midora.Audio.Bass.Worker.exe']
            Stable "$owner source" $d.Subject.Source.Commit
            Stable 'probe reference' $d['ProbeReferenceSha256']
            Stable 'cache probe' $d.CacheProbeSha256
            Stable "probe (diagnostic=$([bool]$work),clock=$($scenario -ceq 'clock'))" $d.ProbeSha256
            foreach ($trial in $d.Runs) {
                $header=$trial.Rows[0].data
                if ([bool]$header.bank -ne ($scenario -eq 'qs')) { throw "Wrong bank: $key" }
                if ($scenario -cin 'handoff','preview','auditions','renew') { Assert-PreviewGate $trial $key }
                $p=$trial.Rows.data | Where-Object test -eq 'adopted' | Select-Object -First 1
                $mark=@($p.initialization | Where-Object { $_[2] -eq $p.pid -and $_[3] -eq 1 })
                if ($mark.Count -ne 1) { throw "Bad startup witness: $key" }
                $stamp="$($p.pid):$($mark[0][1])"
                if ($witness.Contains($stamp)) { throw "Duplicate process: $key / $($witness[$stamp])" }
                $witness[$stamp]=$key
                if ($ClockDetail) {
                    foreach ($row in (Read-ClockData $trial $arm $name)) { $details.Add($row) }
                }
            }
            $pair[$arm]=$d
        }
        $first=$entry.Order[$i].ToString()
        $next=if ($first -eq '0') { '3' } else { '0' }
        if ([datetimeoffset]$pair[$first].Finished -ge [datetimeoffset]$pair[$next].Started) {
            throw "Reversed or concurrent pair: $name #$idx"
        }
        if ($name -cmatch '^(g|d0|z)?j') {
            # Each measurement family has its own A/B clock. In particular,
            # gjui and zjui use the same scenario and rounds on different
            # builds. Only strip the final a/b, never the experiment prefix.
            $roundKey=$prefix.Substring(0,$prefix.Length-1)+':'+$idx
            if (!$journals.Contains($roundKey)) { $journals[$roundKey]=@{} }
            $block=$journals[$roundKey]
            if ($name.EndsWith('a')) { $block.end=[datetimeoffset]$pair[$next].Finished }
            else { $block.start=[datetimeoffset]$pair[$first].Started }
            if ($block.Contains('start') -and $block.Contains('end') -and $block.start -le $block.end) {
                throw "Reversed or concurrent mirror pairs: $scenario #$idx"
            }
        }
        foreach ($image in 'Midora.dll','audio-worker/Midora.Audio.Bass.Worker.exe') {
            if ($pair['0'].Subject.Files[$image] -ceq $pair['3'].Subject.Files[$image]) {
                throw "Same $image on both sides: $name"
            }
        }
    }
    $pitch=$scenario -in 'pitch','ui','handoff'
    $metrics=$Measure
    if ($caseName -eq 'cross') {
        # Always check the 2 s / 6 s / end coverage on this fixed layout.
        $metrics=@(($metrics+'Publish2To6Ms'+'Publish6AfterCopyMs'+'PublishEndAfterCopyMs') | Select-Object -Unique)
    }
    $pairs=@(& "$PSScriptRoot/Read-PlaybackStartupPairs.ps1" -Before $before -After $after -Measure $metrics -IncludePitch:$pitch -AsData)
    if (!$pairs.Count) { throw "Empty pair group: $name" }
    if ($ClockDetail) {
        if ($details.Count -ne 16*$entry.Rounds.Count) { throw "Incomplete clocks: $name" }
        return $details
    }
    foreach ($row in $pairs) {
        $row | Add-Member -NotePropertyName Group -NotePropertyValue $name -PassThru
    }
}
$results=foreach ($name in $Group) { Read-Group $name }
if ($AsData) { $results } else { ConvertTo-Json -InputObject @($results) -Depth 7 }
