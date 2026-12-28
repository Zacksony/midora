#requires -Version 7.2
# Offline reconciliation of the VI-e evidence set. No build, UI, audio device or external media.
[CmdletBinding()]
param(
    [string] $Archive="$PSScriptRoot/Baselines/Playback-VIe",
    [switch] $IncludeControls
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$base=(Get-Item -LiteralPath $Archive).FullName
$check=@(& "$PSScriptRoot/Export-PlaybackBaseline.ps1" -Check $base)
$missing=@($check | Where-Object Missing)
if (!$check.Count -or @($check | Where-Object Violations).Count) {
    throw 'Unresolved violations or empty inventory in the ordinary collection.'
}

# Assign product identities from the separately captured level checks. Unlike
# arbitrary archives, this series has three cumulative changes on one revision.
. "$PSScriptRoot/PlaybackReport.ps1"
$inventory=(Read-PlaybackReport "$base/index.json").Reports

# The fixed historical archive has gaps in stop-window observations. Do
# not allow a different missing metric to hide behind the same total.
function Get-StopObservationGaps([string]$name, $entry) {
    if ($name -ceq 'eend3') {
        foreach ($metric in 'ack','reply','postReply') { "end-60-960/full-hot/$metric" }
        return
    }
    $cases=switch -CaseSensitive ($entry.Suite) {
        'monitor' { 1..4 }
        'restore' { 1..7 }
        'windowend' { 1..3 }
        'windowcontrol' { 1,4,5,6 }
    }
    if (!$cases) { return }
    for ($round=$entry.First; $round -lt $entry.First+$entry.Repeat; ++$round) {
        foreach ($i in $cases) { "$($entry.Suite)-$round-$i/end/audio" }
        if ($entry.Suite -ceq 'windowend') { "windowend-$round-2/end/cursor" }
    }
}
$unobserved=[ordered]@{ LastAudioChange=0; StayCursor=0; StopReplyFields=0 }
foreach ($item in $check) {
    $wanted=@(Get-StopObservationGaps $item.Name ($inventory[$item.Name]))
    if ($wanted.Count -ne $item.Missing) { throw "Unexpected measurement count: $($item.Name)" }
    if (!$wanted.Count) { continue }
    $sample=& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Candidate "$base/$($item.Name).json.gz" -SummaryOnly |
        ConvertFrom-Json -AsHashtable
    if (@(Compare-Object $wanted $sample.Missing -CaseSensitive).Count) {
        throw "Unexpected missing measurement: $($item.Name)"
    }
    foreach ($field in $sample.Missing) {
        if ($field.EndsWith('/end/audio')) { $unobserved.LastAudioChange++ }
        elseif ($field.EndsWith('/end/cursor')) { $unobserved.StayCursor++ }
        else { $unobserved.StopReplyFields++ }
    }
}
if ($check.Count -ne 1246 -or $missing.Count -ne 73 -or $unobserved.LastAudioChange -ne 456 -or
    $unobserved.StayCursor -ne 5 -or $unobserved.StopReplyFields -ne 3) {
    throw 'Incomplete VI-e report inventory or changed measurement coverage.'
}

$revision=$inventory.el0.Revision
$inputs=@{}
$bound=@{}
function Assert-Arm([string]$witness,[string]$name) {
    $left=$inventory[$witness]
    $item=$inventory[$name]
    if (!$item -or !$left -or $item.Revision -cne $revision -or
        $item.Desktop -cne $left.Desktop -or $item.Worker -cne $left.Worker) {
        throw "Unexpected product in $name (expected $witness)."
    }
}
foreach ($n in 'el0','el3','glr','zlev','elw0','elw3','glw','zlw','eb','zb') {
    $s=Read-PlaybackReport "$base/$n.json.gz"
    $kind=if ($n -in 'eb','zb') {'readblocks-2'} elseif ($n -match 'w') {'startup-qpc-1'} else {''}
    $expected=if ($kind -ceq 'readblocks-2') {'block'} else {'startlevel'}
    if ($s.Suite -cne $expected -or $s.Subject.Source.Commit -cne $revision -or
        [string]$s.Subject['Experiment'] -cne $kind -or $bound.ContainsKey($inventory[$n].Worker)) {
        throw "Invalid build witness: $n"
    }
    $bound.Add($inventory[$n].Worker,$n)
    $product=@{}
    foreach ($change in $s.Subject.Source.Changes) {
        if ($change.Path -cmatch '^src/' -and $change.Path -cnotmatch '\.Tests/') {
            if ($change.Sha256 -cnotmatch '^[A-F0-9]{64}$') { throw "Bad source digest: $n" }
            $product.Add($change.Path,$change.Sha256)
        }
    }
    $inputs[$n]=$product
}
foreach ($pair in @(@('el0','elw0',0),@('el3','elw3',3),@('glr','glw',8),@('zlev','zlw',10),
                    @('el3','eb',3),@('zlev','zb',10))) {
    foreach ($n in $pair[0],$pair[1]) {
        if ($inputs[$n].Count -ne $pair[2]) { throw "Wrong production file count: $n" }
        foreach ($p in $inputs[$n].Keys) {
            if ($inputs[$pair[0]][$p] -cne $inputs[$n][$p] -or $inputs.zlev[$p] -cne $inputs[$n][$p]) {
                throw "Inconsistent source across $n and its parent builds: $p"
            }
        }
    }
}
foreach ($path in $inputs.el3.Keys) {
    if ($inputs.el3[$path] -cne $inputs.glr[$path]) { throw "Unexpected PCM change after release guard: $path" }
}
foreach ($name in $inventory.Keys) {
    # Extra diagnostic builds have their own checks; ordinary measurements
    # cannot substitute those witnesses or cross a repair boundary.
    if ($name -cmatch '^(?:em|ebr|xo(?:max|mon|sf)|v(?:qr|rol)n|vrolx)([03])[0-7]$') {
        Assert-Arm "el$($Matches[1])" $name
    } elseif ($name -cmatch '^e(?:[34]wc|2?(?:ls|h|c|pj|z|sim|sli|rol|qr|mid|max|sf|intr|mon|page|zero|sc|rest|rs|we|end|wc))([03])$') {
        Assert-Arm "el$($Matches[1])" $name
    } elseif ($name -cmatch '^costsf([03z])[0-5]$') {
        $expected=if ($Matches[1] -eq 'z') {'zlev'} else {"el$($Matches[1])"}
        Assert-Arm $expected $name
    } elseif ($name -cmatch '^xowake([03])[0-7]$') {
        $expected=if ($Matches[1] -eq '0') {'glr'} else {'zlev'}
        Assert-Arm $expected $name
    } elseif ($name -cmatch '^xoz(?:sf|mid|max|intr|mon|rs|rest)([03])[0-7]$') {
        $expected=if ($Matches[1] -eq '0') {'el0'} else {'zlev'}
        Assert-Arm $expected $name
    } elseif ($name -cmatch '^z(?:handoff|ui|preview|gestures|auditions|renew|quick|cross|2(?:handoff|ui|preview|renew|quick|cross))([03])$') {
        $expected=if ($Matches[1] -eq '0') {'glw'} else {'zlw'}
        Assert-Arm $expected $name
    } elseif ($name -cmatch '^zjui[ab]([03])(?:[6-9]|1[01])$') {
        $expected=if ($Matches[1] -eq '0') {'glw'} else {'zlw'}
        Assert-Arm $expected $name
    } elseif ($name -cmatch '^zu(?:main|cancel)(?:hot)?$|^zlws$|^zq3$') {
        Assert-Arm 'zlw' $name
    } elseif ($name -cmatch '^zsupply([03])$') {
        $expected=if ($Matches[1] -eq '0') {'el0'} else {'zlev'}
        Assert-Arm $expected $name
    } elseif ($name -cmatch '^z(?:m|br)[03][0-5]$|^zoh[03]$') {
        $expected=if ($name -cmatch '^z(?:m0|br0|oh0)') {'el0'} else {'zlev'}
        Assert-Arm $expected $name
    } elseif ($name -cmatch '^z(?:min|mid|max|sf|sim|intr|mon|page|zero|sc|rest|rs|we|end|wc)3$|^zls$') {
        Assert-Arm 'zlev' $name
    }
}

# Journal-only probes are not Worker sessions. Bind their actual input
# assemblies and fixture modes to the final build, not just the git revision.
Assert-Arm 'zlev' 'ejournal'
$finalFiles=(Read-PlaybackReport "$base/zlev.json.gz").Subject.Files
$fixtures=[ordered]@{ejr0='paired-journal'; ejr1='coordinated-journal'; ejr2='rollback-journal'
    estem='stem-journal'; estemsf='stem-journal'}
foreach ($name in $fixtures.Keys) {
    $doc=Read-PlaybackReport "$base/$name.json.gz"
    if ($doc.Suite -cne $fixtures[$name] -or $doc.Commit -cne $revision -or
        $doc.Audio -cne $finalFiles['Midora.Audio.dll']) {
        throw "Wrong journal input: $name"
    }
    if ($doc.Suite -ceq 'stem-journal') {
        $fixture=if ($name -ceq 'estem') { 'sfz-long' } else { 'sf2-short' }
        if ($doc.Bass -cne $finalFiles['Midora.Audio.Bass.dll'] -or $doc.Fixture -cne $fixture) {
            throw "Wrong stem input: $name"
        }
    }
}

# Rejected cases are a required part of this historical measurement, never timing samples.
$expect=[ordered]@{
    'Rejected'='clock-cold-underrun'
    'Handoff-Rejected'='stopped-during-held-command'
    'Gate-Underrun'='held-replacement-underrun'
    'Short-Rejected'='held-short-wait-timeout'
}
foreach ($tag in $expect.Keys) {
    $reports=& "$PSScriptRoot/Export-PlaybackStartupRejections.ps1" -Check "$base-$tag"
    if ($reports.Count -ne 1 -or @($reports.Values)[0].Reason -cne $expect[$tag]) {
        throw "Wrong rejection evidence for $tag."
    }
}

$opening=& "$PSScriptRoot/Export-PlaybackOpeningFailures.ps1" -Check "$base-Opening"
if ($opening.Count -ne 7) { throw 'Incomplete opening failure history.' }

$overheadArchive="$base-Overhead-Rejected"
$excluded=@(& "$PSScriptRoot/Export-PlaybackBaseline.ps1" -Check $overheadArchive)
$prior=Read-PlaybackReport "$overheadArchive/before.json.gz"
$miss=@($prior.Runs | ForEach-Object Rows | ForEach-Object data | Where-Object { $_.test -ceq 'play' -and $_.Under })
if ($excluded.Count -ne 1 -or $excluded[0].Violations -ne 1 -or $excluded[0].Missing -or
    $prior.Suite -cne 'overhead' -or $prior.Passed -or $prior.First -ne 0 -or $prior.Repeat -ne 3 -or
    $prior.Subject.Files['audio-worker/Midora.Audio.Bass.Worker.exe'] -cne $inventory.el0.Worker -or
    $prior.Subject.Files['Midora.dll'] -cne $inventory.el0.Desktop -or
    $prior.ProbeSha256 -cne $inventory.zoh0.Probe -or $miss.Count -ne 1 -or
    $miss[0].name -cne '2-16000-400-active-minimal-H' -or $miss[0].Under -ne 1 -or $miss[0].observe) {
    throw 'Incorrect reference calibration failure ledger.'
}

# Keep the partial ledger outside the primary inventory: it contains two real
# underruns and no process return. A clean repeat cannot change its status.
$interrupted=@(& "$PSScriptRoot/Export-PlaybackInterruptedMatrix.ps1" -Check "$base-Matrix-Interrupted.json.gz" -Witness "$base/zm30.json.gz")
$rejectedMatrix="$base-Matrix-Rejected"
$ledgers=@(& "$PSScriptRoot/Export-PlaybackBaseline.ps1" -Check $rejectedMatrix)
$incident=Read-PlaybackReport "$rejectedMatrix/after.json.gz"
$trace=@(& "$PSScriptRoot/Export-PlaybackGuardSeries.ps1" -Check "$rejectedMatrix-Guard.json.gz" -Archive $rejectedMatrix)
$failure=@($trace | Where-Object Under)
if ($ledgers.Count -ne 1 -or $ledgers[0].Missing -or $ledgers[0].Violations -ne 1 -or
    $incident.First -ne 1 -or $incident.Repeat -ne 1 -or $incident.Passed -or
    $incident.Subject.Files['audio-worker/Midora.Audio.Bass.Worker.exe'] -cne $inventory.zlev.Worker -or
    $incident.Subject.Files['Midora.dll'] -cne $inventory.zlev.Desktop -or
    $incident.ProbeSha256 -cne $inventory.zm30.Probe -or $trace.Count -ne 32 -or
    $failure.Count -ne 1 -or $failure[0].Name -cne '1-16000-400-segments-full-C' -or
    $failure[0].Under -ne 1 -or $failure[0].BufferMs -le 0) {
    throw 'Incorrect final matrix failure ledger.'
}
$supply=& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Baseline "$base/zsupply0.json.gz" `
    -Candidate "$base/zsupply3.json.gz" -SummaryOnly | ConvertFrom-Json -AsHashtable
if (!$supply.Passed -or !$supply.Baseline.Passed -or $supply.Missing.Count -or
    $supply.Baseline.Missing.Count -or $supply.Probe -ceq $inventory.zm30.Probe) {
    throw 'Missing independent 50-track check.'
}
foreach ($tag in 'zsupply0','zsupply3') {
    $test=Read-PlaybackReport "$base/$tag.json.gz"
    if ($test.MatrixReview -cne 'supply-review-1') { throw "Wrong workload: $tag" }
}
$intervals=@(& "$PSScriptRoot/Export-PlaybackGuardSeries.ps1" -Archive $base -Check "$base-GuardSeries.json.gz")
$coverage=@($intervals | Group-Object Sample)
if ($coverage.Count -ne 14 -or @($coverage | Where-Object {
        if ($_.Name.StartsWith('zsupply')) { $_.Count -ne 12 } else { $_.Count -ne 32 }
    }).Count -or @($intervals | Where-Object Under).Count) {
    throw 'Incomplete matched guard histories.'
}

# Read both orders, the supplemental Stop runs, and every matched startup trial.
# Review signals, including low-valued timings, are NOT correctness failures.
$perf=& "$PSScriptRoot/Read-PlaybackBlockPairs.ps1" -Archive $base -IncludeStopReview -AsData
$final=& "$PSScriptRoot/Read-PlaybackBlockPairs.ps1" -Archive $base -Cumulative -IncludeStopReview -AsData
$short=foreach ($kind in 'max','sf','zsf','mon','zmid','zmax','wake','zmon','zintr','zrs','zrest') {
    & "$PSScriptRoot/Read-PlaybackBufferPairs.ps1" -Archive $base -Group $kind -AsData |
        Where-Object Metric -cin 'sessionMs','C/uiLive/bytes','C/uiTotal/bytes','C/stopMs',
            'C/afterComplete','C/readyToReturn','C/liveWorkerRate','H/stopMs','H/totalRead',
            '1056-1600-normal-0-arr/mainCPU','1056-1600-normal-1-vfail/input',
            '1056-1600-normal-0-arr/stopMs','1056-1600-normal-1-vfail/stopMs',
            '1056-1600-normal-1-vfail/toReply','1056-1600-normal-1-vfail/stopToInput',
            '1056-1600-normal-1-vfail/fromReply','1056-1600-normal-1-vfail/afterBoth',
            '1056-1600-normal-1-vfail/afterStopped','1056-1600-normal-1-vfail/lastToInput',
            'listen/peak/ms','listen/peak/jit','listen/peak/gc','listen/unmute/ms',
            'batch/unmuteAndReset/took','batch/unmuteAndReset/jit','batch/all/took',
            'listen/commands/ms','listen/unsolo/ms','listen/unsolo4/ms','listen/unsolo4/jit',
            'interrupt/16/shutdown','interrupt/16/inStop','interrupt/64/shutdown','interrupt/64/inStop',
            'listen/median/LastValid/Stopping','listen/median/LastValid/Terminal','listen/median/Terminal/Reply',
            'listen/median/Stopping/Stopped','listen/median/Stopping/FirstInput',
            'listen/median/LastValid/FirstInput','listen/median/Stopped/FirstInput',
            '400-16000-normal-4-listen/startMs','400-16000-normal-5-listen/stopMs',
            '400-16000-normal-5-listen/stopToInput','one/33/update','odd/33/update','long/33/update' |
        Select-Object Group,Metric,Baseline,Candidate,MedianOfDifferences
}
$breakdown=@(& "$PSScriptRoot/Read-PlaybackWorkerCost.ps1" -Archive $base -AsData)
if (@($breakdown | Where-Object Role -ceq process).Count -ne 36) { throw 'Missing Worker observations' }
$queries=foreach ($kind in 'qrn','roln','rolx') {
    $suite=if ($kind -ceq 'qrn') { 'query' } else { 'rolling' }
    $left=@(0..7 | ForEach-Object { "$base/v${kind}0$_.json.gz" })
    $right=@(0..7 | ForEach-Object { "$base/v${kind}3$_.json.gz" })
    $tier=if ($kind -ceq 'rolx') {'off'} else {'normal'}
    if ((Read-PlaybackReport $left[0]).QueryTier -cne $tier) { throw "Unexpected query tier: $kind" }
    $result=(& "$PSScriptRoot/Compare-PlaybackQueryPairs.ps1" -Suite $suite -RequireSameAccounting `
        -Baseline $left -Candidate $right) | ConvertFrom-Json -AsHashtable
    [pscustomobject]@{ Suite=$result.Suite; Tier=$tier; Pairs=$result.Pairs; Review=$result.Investigate }
}
$pairs=@(& "$PSScriptRoot/Read-PlaybackHotStartup.ps1" -Archive $base -AsData)
$groups=@($pairs.Group | Sort-Object -Unique)
# Notification-only screens. Compare matched tasks (not position in the
# playlist); for "cross" the internal layout order alternates each trial.
$firstWake=@{}
foreach ($r in $pairs) {
    if ($r.Group -cmatch '^z(?:handoff|ui|preview|gestures|auditions|renew|quick|cross)$') {
        $firstWake.Add("$($r.Group):$($r.Test):$($r.Metric)",$r)
    }
}
function Increased($row) {
    $old=$row.Before.Median
    return $old -gt 0 -and ($row.After.Median-$old) -gt [math]::Max(0.1,0.1*$old)
}
function MiddleSix([double[]]$values) {
    if ($values.Length -ne 6) { throw 'Incomplete wake comparison' }
    [array]::Sort($values)
    return [math]::Round(($values[2]+$values[3])/2,4)
}
$wakeSignals=foreach ($r in $pairs) {
    if (!$r.Group.StartsWith('z2')) { continue }
    $tag=$r.Group.Replace('z2','z')
    $a=$firstWake["${tag}:$($r.Test):$($r.Metric)"]
    if (!$a) { throw "Unmatched wake comparison: $($r.Test) / $($r.Metric)" }
    if ($r.N -ne 3 -or $a.N -ne 3) { continue }
    $x=Increased $a
    $y=Increased $r
    if (!$x -and !$y) { continue }
    $abs=foreach ($side in 'Before','After') {
        foreach ($i in 0..2) { [math]::Abs($a.$side.Raw[$i]-$r.$side.Raw[$i]) }
    }
    $delta=MiddleSix (@($a.Delta.Raw)+@($r.Delta.Raw))
    $same=MiddleSix $abs
    [pscustomobject]@{
        Test=$a.Test; Metric=$a.Metric; First=$x; Reverse=$y
        Paired=$delta; Same=$same; Review=($x -and $y -and $delta -gt $same)
    }
}
# When did the next Dispatcher input arrive relative to device probing
# and the start of the producer? Retain outliers as well as medians.
$samples=foreach ($name in 'zcross0','zcross3','z2cross0','z2cross3') {
    $doc=Read-PlaybackReport "$base/$name.json.gz"
    foreach ($run in $doc.Runs) {
        $scale=$run.Rows[0].data.frequency/1000
        foreach ($p in $run.Rows.data | Where-Object { $_.test -ceq 'startup' -and $_.name -ceq 'hot' }) {
            $stamp=@{}
            foreach ($m in $p.marks) {
                if ($m[3] -in 2,18,19,33) { $stamp.Add([int]$m[3],[long]$m[1]) }
            }
            if ($stamp.Count -ne 4 -or $p.input -le $stamp[2]) { throw "Missing input witness: $name" }
            [pscustomobject]@{
                Name=$name; Round=$run.Index; Serial=$p.serial; Arm=$name[-1]
                InputMs=($p.input-$stamp[2])/$scale
                ReturnedMs=($p.returned-$stamp[2])/$scale
                InProbe=($stamp[18] -lt $p.input -and $p.input -lt $stamp[19])
                BeforeProducer=($p.input -lt $stamp[33])
            }
        }
    }
}
if ($samples.Count -ne 48) { throw 'Incomplete input interval review' }
$overlap=foreach ($build in 'e','z') {
    foreach ($suffix in '','hot') {
        $trial=& "$PSScriptRoot/Test-PlaybackStartupOverlap.ps1" -Main "$base/${build}umain$suffix.json.gz" -Cancel "$base/${build}ucancel$suffix.json.gz"
        $trial | Add-Member -NotePropertyName Build -NotePropertyValue $build -PassThru
    }
}
if ($perf.Passes.Count -ne 2 -or !$groups.Count -or ($overlap.Main -join ',') -cne 'cold,hot,cold,hot') {
    throw 'Missing block, startup or concurrent playback evidence.'
}

# The full-length capture is mandatory. Comparing abbreviated tail plays
# must not mask a target miss on the ten-minute, zero-hit cold start.
$longStops=foreach ($label in 'ewe','e2we','zwe') {
    $control=if ($label -ceq 'zwe') { 'ewe' } else { $label }
    $endpoints=@(& "$PSScriptRoot/Read-PlaybackStopPairs.ps1" -Before "$base/${control}0.json.gz" `
        -After "$base/${label}3.json.gz" -RequireTargets)
    if ($endpoints.Count -ne 2 -or !$endpoints[0].PlaybackPassed -or !$endpoints[1].PlaybackPassed) {
        throw "Incomplete full-length comparison: $label"
    }
    $endpoints[1] | Select-Object @{ Name='Label';Expression={"${label}3"} },AfterReplyMs,MaxInputQueueMs,
        StopToInputMs,StopToReplyMs,InputSamples,Underruns,Buffers,AudioAllocationBytes,InTarget
}

# The original 20/5 runs are required in the negative archive, not as timing samples.
$signals=foreach ($caseName in 'epj','ez','esim','esli','erol','eqr','emid','emax','esf','eintr','emon','epage','erest','ers','ewe','eend','ewc',
        'e2pj','e2rol','e2qr','e2mid','e2max','e2sf','e2mon','e2rest','e2we','e2end','e2wc','e3wc','e4wc') {
    $summary=& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Baseline "$base/${caseName}0.json.gz" `
        -Candidate "$base/${caseName}3.json.gz" -SummaryOnly | ConvertFrom-Json -AsHashtable
    if (!$summary.Passed -or !$summary.Baseline.Passed) { throw "Unsuccessful pair: $caseName" }
    if ($summary.Investigate.Count) { [pscustomobject]@{ Name=$caseName; Review=$summary.Investigate } }
}
# Apply the same comparison to the final version, without pretending the
# separate UI/client runs have a paired measurement or data from old minima
# are timings. Report all reviews, not just the ones crossing both controls.
$combined=foreach ($key in 'oh','sim','intr','mon','page','rest','rs','we','end','wc','mid','max','sf') {
    $arms=if ($key -ceq 'oh') { 'zoh0' } else { "e${key}0","e${key}3" }
    foreach ($arm in $arms) {
        $summary=& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Baseline "$base/$arm.json.gz" `
            -Candidate "$base/z${key}3.json.gz" -SummaryOnly | ConvertFrom-Json -AsHashtable
        if (!$summary.Passed -or !$summary.Baseline.Passed) { throw "Unsuccessful final pair: $key / $arm" }
        if ($summary.Investigate.Count) {
            [pscustomobject]@{ Reference=$arm; Candidate="z${key}3"; Review=$summary.Investigate }
        }
    }
}
# Require the independent controls as well as the pair matrix. Re-indexing
# without a safety calibration, long run or orphan is not a complete replay.
foreach ($name in 'el0','el3','els0','els3','eh0','eh3','ec0','ec3','elw0','elw3','elws0','elws3',
        'ewarm0','ewarm3','d0lw','d0l','xslots3','xlongclock0','xlongclock3','wclongclock0','wclongclock3',
        'wcclockpre010','orphangjhandoffa06','orphangjhandoffa36','orphangjhandoffb36',
        'holdlv','glr','glw','hslv','prlv','splv','uilv','keylv',
        'esc0','esc3','ezero0','ezero3','gmid3','ejournal','ejr0','ejr1','ejr2','estem','estemsf',
        'holdstop','hs6','hs9','watch0','watch3','keycombined6','ttcombined6','rotcombined6','ttcross0',
        'prseek0','prseek3','prquota0','prquota3','prcombined0','prcombined3','spcombined3',
        'opref','oplevel','opml','opmdl','opnl','opl','opfirst','opstress','opfinallev','opfinal',
        'zlev','zls','zlw','zlws','zmin3','zmid3','zmax3','zsf3','zq3','zoh0','zoh3',
        'zsim3','zintr3','zmon3','zpage3','zzero3','zsc3','zrest3','zrs3','zwe3','zend3','zwc3') {
    if ($name -cnotin $check.Name) { throw "Missing independent evidence: $name" }
}

$block=$null
$startup=$null
if ($IncludeControls) {
    $rejected=@(& "$PSScriptRoot/Test-PlaybackBlockRead.ps1" -Archive $base)
    $block=$rejected -join ' '
    $rejected=@(& "$PSScriptRoot/Test-PlaybackHotStartup.ps1" `
        -Archive "$base" `
        -UnderrunArchive "$base-Rejected" `
        -HandoffArchive "$base-Handoff-Rejected" `
        -ForcedHandoff "$base/holdstop.json.gz" `
        -GateUnderrunArchive "$base-Gate-Underrun" `
        -HeldStages "$base/hs6.json.gz" `
        -PreparationStages "$base/prquota0.json.gz" `
        -SpanStages "$base/spcombined3.json.gz" `
        -UiStages "$base/ttcombined6.json.gz" `
        -Rotated "$base/rotcombined6.json.gz" `
        -SpanWork "$base/keycombined6.json.gz" `
        -ShortArchive "$base-Short-Rejected" `
        -OpeningStages "$base/opfinal.json.gz" `
        -GestureWatch "$base/watch3.json.gz")
    $startup=$rejected.Count
    # This fixed replay must still exercise the direct vs. rolling distinction
    # and the two same-round UI families, even if the reader gains more cases.
    foreach ($required in 'producer without request','direct plan with unexpected request','overlapping UI mirror pairs') {
        if (@($rejected | Where-Object { $_ -ceq $required }).Count -ne 1) {
            throw "Missing or duplicated startup control: $required"
        }
    }
    if ($startup -lt 121) { throw 'Incomplete startup controls.' }
    if (@($rejected | Where-Object { $_ -clike 'wrong gate *' }).Count -ne 4) {
        throw 'Missing held audition gate controls.'
    }
    $guardTests=@(& "$PSScriptRoot/Test-PlaybackGuardIntervals.ps1" -Archive $base)
    if ($guardTests.Count -ne 5) { throw 'Missing guard negative controls.' }
    $observerTests=@(& "$PSScriptRoot/Test-PlaybackSupplyWatch.ps1" -Candidate "$base/zsupply3.json.gz")
    if ($observerTests.Count -ne 8) { throw 'Missing supply negative controls.' }
    $bufferTests=@(& "$PSScriptRoot/Test-PlaybackBufferPairs.ps1" -Archive "$base")
    if (!$block -or $bufferTests.Count -ne 27) { throw 'Missing negative controls' }
    & "$PSScriptRoot/Test-PlaybackJournalEvidence.ps1" -Dual "$base/ejr0.json.gz" -Coordination "$base/ejr1.json.gz" `
        -Stem "$base/estem.json.gz" -VolumeFault "$base/ejr2.json.gz" | Out-Host
}

[pscustomobject]@{
    Files=$check.Count
    Runs=($check | Measure-Object Runs -Sum).Sum
    Rows=($check | Measure-Object Rows -Sum).Sum
    Missing=@($missing | Select-Object Name,Missing)
    MissingByReason=$unobserved
    FailuresExcluded=@($expect.Values)
    OpeningExcluded=$opening
    CalibrationExcluded=$miss[0].name
    InterruptedExcluded=@($interrupted | Where-Object Under)
    MatrixExcluded=$failure
    IndependentCheck=$supply.Investigate
    GuardWindows=$intervals.Count
    Matrix=@(foreach ($pass in $perf.Passes) {
        [pscustomobject]@{ Target=$pass.Target; WorkerRatio=$pass.WorkerRatio; BlockRatio=$pass.BlockRatio }
    })
    MatrixReview=$perf.Repeated
    Cumulative=[pscustomobject]@{
        Primary=$final.Passes[0]
        Reverse=$final.Passes[1]
        Repeated=$final.Repeated
        StopReview=@($final.StopReview | ForEach-Object { ,$_.Review })
    }
    Buffers=$short
    LongStops=@($longStops)
    WorkerObservations=$breakdown.Count
    Queries=$queries
    StartupGroups=$groups.Count
    PairedMetrics=$pairs.Count
    PairedSubmit=@($pairs | Where-Object Metric -ceq Submit).Count
    WakeReview=@($wakeSignals)
    HotInputIntervals=@($samples)
    Overlap=$overlap
    OtherReview=@($signals)
    CombinedReview=@($combined)
    BlockControls=$block
    StartupControls=$startup
}
