#requires -Version 7.2
# Pack explicitly chosen complete reports only. Failed cases are evidence too.
[CmdletBinding(DefaultParameterSetName='Export')]
param(
    [Parameter(Mandatory,ParameterSetName='Export')][hashtable]$Reports,
    [Parameter(Mandatory,ParameterSetName='Export')][string]$Destination,
    [Parameter(Mandatory,ParameterSetName='Check')][string]$Check,
    [Parameter(Mandatory,ParameterSetName='Inspect')][string]$Inspect
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/PlaybackReport.ps1"
. "$PSScriptRoot/PlaybackJournalReport.ps1"

function Describe([string]$file) {
    $report=Read-PlaybackReport $file
    # Intrusive machine paths do not belong in the checked-in reference.
    if(($report | ConvertTo-Json -Compress -Depth 32) -match '(?i)\b[a-z]:[\\/]|\\\\\\\\[^\\]'){
        throw "Possible absolute path in $file. Audit before archiving."
    }
    if ($report.Suite -cin 'startup','startlevel','startwarm') {
        if(!$report.Complete -or !$report.Passed -or $report.Violations -or $report.Repeat -lt 1 -or
            $report.Startup -cne 'startup-1' -or $report.Runs.Count -ne $report.Repeat){throw 'Invalid startup report'}
        $desktop=$report.Subject.Files['Midora.dll']
        $worker=$report.Subject.Files['audio-worker/Midora.Audio.Bass.Worker.exe']
        if ($report.Suite -ceq 'startup') {
            if ($report.Subject.Contains('SupplyScript')) {
                $null=& "$PSScriptRoot/Read-PlaybackSupply.ps1" -Report $file
            } else {
                $null=& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $file -AsData
            }
        } else {
            $round=$report.First
            foreach($run in $report.Runs) {
                $seq=0
                foreach($row in $run.Rows){ if($row.seq -ne (++$seq)){throw 'Row mismatch'} }
                $header=$run.Rows[0].data
                $pair=$run.Rows[1].data
                $end=$run.Rows[-1].data
                if ($run.Index -ne $round++ -or $run.Guard.exitCode -or $run.Guard.stopReason -or
                    $report.Audio -or $report.Window -or $header.audio -or $header.test -cne 'start' -or
                    $header.repeat -ne $run.Index -or $header.suite -cne $report.Suite -or
                    $pair.desktop -cne $desktop -or $pair.worker -cne $worker -or $pair.probe -cne $report.ProbeSha256 -or
                    $pair.test -cne 'subject' -or $pair.cacheProbe -cne $report.CacheProbeSha256 -or
                    $end.test -cne 'complete' -or $end.suite -cne $header.suite -or $end.repeat -ne $run.Index -or $end.failures) {
                    throw 'Invalid offline startup evidence'
                }
                $data=@($run.Rows | ForEach-Object data)
                if($report.Suite -eq 'startwarm'){
                    $keys=@($data | Where-Object { $_.test -eq 'keys' -and $_.tests -eq 384 })
                    if ($keys.Count -ne 2 -or $keys[0].one -eq $keys[1].one -or
                    !($data | Where-Object { $_.test -eq 'key-expansion' -and $_.checkedCases -eq 216 }) -or
                    !($data | Where-Object { $_.test -eq 'revision-and-cursor' -and $_.checks -eq 8 }) -or
                    !($data | Where-Object { $_.test -eq 'font-eligibility' -and $_.transitions -eq 105 -and
                        $_.nativeCalls -eq 0 -and $_.blocked -eq 35 -and $_.outstanding -eq 42 }) -or
                        !($data | Where-Object { $_.test -eq 'font-proxy' -and $_.delayed })) { throw 'Missing warm proof' }
                    $pcm=@($data | Where-Object { $_.test -eq 'held-pcm' })
                    if ($pcm.Count -or $report.Contains('HeldWaveProof')) {
                        if ($pcm.Count -ne 16 -or $report.HeldWaveProof -ne 1) { throw 'Missing warm PCM proof' }
                        $i=0
                        $seen=@{}
                        foreach ($one in $false,$true) { foreach ($mode in 'PW1','PW2') {
                            foreach ($rate in 44100,48000) { foreach ($prefix in 512,3840) {
                                $entry=$pcm[$i++]
                                $id="$one/$rate/$prefix"
                                if ($entry.mode -cne $mode -or $entry.one -ne $one -or $entry.hz -ne $rate -or
                                    $entry.prefix -ne $prefix -or $entry.Frontier -lt $prefix -or $entry.held -ne 100 -or
                                    $entry.frames -lt $entry.Frontier -or $entry.frames -gt 5*$rate -or
                                    $entry.Tick -le 0 -or ($prefix -eq 512 -and $entry.Tick -ge 100) -or
                                    ($prefix -eq 3840 -and $entry.Tick -le 100) -or $entry.digest -cnotmatch '^[A-F0-9]{64}$') {
                                    throw "Invalid warm PCM: $id"
                                }
                                $sig=@($entry.Frontier,$entry.Tick,$entry.frames,$entry.digest) -join ':'
                                if ($mode -eq 'PW1') { $seen[$id]=$sig }
                                elseif ($sig -cne $seen[$id]) { throw "Mismatched warm PCM: $id" }
                            }}
                        }}
                    }
                    $cost=@($data | Where-Object { $_.test -eq 'pitch-cost' })
                    if ($cost.Count -or $report.Contains('PitchCostProof')) {
                        if ($cost.Count -ne 2 -or $report.PitchCostProof -ne 1 -or
                            $cost[0].limiter -or !$cost[1].limiter) { throw 'Missing pitch cost measurement' }
                        foreach ($measurement in $cost) {
                            if ($measurement.hz -ne 48000 -or $measurement.deviceFrames -ne 2400 -or
                                $measurement.repeats -ne 128 -or $measurement.allocation -or $measurement.shortReads -or
                                !($measurement.peak -gt 0 -and $measurement.peak -lt .0001) -or
                                $measurement.prepareUs.Count -ne 128 -or $measurement.pullUs.Count -ne 128) {
                                throw 'Invalid pitch measurement'
                            }
                            foreach ($value in ($measurement.prepareUs + $measurement.pullUs)) {
                                if ($null -eq $value -or ![double]::IsFinite($value) -or $value -lt 0) {
                                    throw 'Invalid pitch measurement clock'
                                }
                            }
                        }
                    }
                    $edits=@($data | Where-Object { $_.test -eq 'edit-only' })
                    if ($edits.Count -or $report.Contains('EditOnlyProof')) {
                        if ($edits.Count -ne 45) { throw 'Missing edit-only proof' }
                        $ix=0
                        foreach ($kind in 'Original','Landing','PW1','PW2','Both') {
                            $expected=if($kind -eq 'Original'){0}else{8}
                            for($roundIndex=0;$roundIndex -lt 9;++$roundIndex) {
                                $e=$edits[$ix++]
                                if ($e.mode -cne $kind -or $e.i -ne $roundIndex -or $e.revision -ne $roundIndex+1 -or
                                    $e.count -ne $expected -or $e.hits -ne 0 -or $e.completed -gt $e.began -or
                                    $e.began -gt $e.count -or $e.allocated -lt $e.captures -or $e.cpu -lt 0 -or
                                    $e.captures -lt 0 -or $e.settle -lt 0 -or $e.freeze -lt 0 -or
                                    ($expected -and $roundIndex%3 -eq 2 -and !$e.completed)) {
                                    throw 'Invalid edit-only evidence'
                                }
                            }
                        }
                    }
                }else{
                    $levels=@($data | Where-Object { $_.test -eq 'level' -and $_.frames -eq 192000 -and $_.maximum -gt 0 -and $_.maximum -lt .002 })
                    if ($levels.Count -ne 2 -or $levels[0].density -ne 1600 -or $levels[1].density -ne 16000) {throw 'Missing startup levels'}
                    if ($header.volumeDb -ne -90 -or !$header.limiter -or $header.voices -ne 500) {
                        throw 'Unexpected offline playback protection settings'
                    }
                    $pitch=@($data | Where-Object { $_.test -in 'protected-pitch','legacy-pitch' })
                    if ($report.LegacyPitch) {
                        if ($header.bank -or $pitch.Count -ne 2) { throw 'Missing legacy synthetic measurements' }
                        foreach($i in 0,1) {
                            $key=$pitch[$i]
                            if ($key.test -cne 'legacy-pitch' -or $key.hz -ne @(44100,48000)[$i] -or
                                $key.voices -ne 500 -or !($key.peak -gt 0 -and [double]::IsFinite($key.peak)) -or
                                $key.output -cnotmatch '^[0-9A-F]{64}$') { throw 'Invalid legacy pitch level' }
                        }
                    } elseif ($header.bank) {
                        if ($pitch.Count) { throw 'External bank used for the synthetic pitch group' }
                    } elseif ($header.protocol -ge 10 -or $pitch.Count) {
                        if ($pitch.Count -ne 8) { throw 'Missing pitch measurements' }
                        $i=0
                        foreach ($rate in 44100,48000) { foreach ($note in 60,64,66,68) {
                            $key=$pitch[$i++]
                            if ($key.test -cne 'protected-pitch' -or $key.hz -ne $rate -or $key.key -ne $note -or
                                $key.voices -ne 37 -or !($key.peak -gt 0 -and $key.peak -lt .0001)) {
                                throw 'Invalid protected pitch level'
                            }
                        }}
                    }
                }
            }
        }
        return [ordered]@{
            Suite=$report.Suite; First=$report.First; Repeat=$report.Repeat; Revision=$report.Subject.Source.Commit
            Desktop=$desktop; Worker=$worker; Probe=$report.ProbeSha256; Companion=$report.CacheProbeSha256
            Violations=0; Missing=0
            Rows=($report.Runs | ForEach-Object { $_.Rows.Count } | Measure-Object -Sum).Sum
            Bytes=(Get-Item -LiteralPath $file).Length
            Sha256=(Get-FileHash -LiteralPath $file).Hash
        }
    }
    if ($report.Suite -cin 'paired-journal','coordinated-journal','stem-journal','rollback-journal') {
        Assert-JournalEvidence $report
        return [ordered]@{
            Suite=$report.Suite; First=0; Repeat=1; Revision=$report.Commit
            Audio=$report.Audio; Probe=$report.Probe; Violations=0; Missing=0
            Rows=$report.Rows.Count; Bytes=(Get-Item -LiteralPath $file).Length
            Sha256=(Get-FileHash -LiteralPath $file).Hash
        }
    }
    $summary=(& "$PSScriptRoot/Compare-PlaybackBaseline.ps1" -Candidate $file -SummaryOnly) | ConvertFrom-Json
    [ordered]@{
        Suite=$summary.Suite
        First=$report.First
        Repeat=$report.Repeat
        Revision=$summary.Commit
        Desktop=$summary.Desktop
        Worker=$summary.Worker
        Probe=$summary.Probe
        Companion=$report.CacheProbeSha256
        Violations=$summary.Failures.Count
        Missing=$summary.Missing.Count
        Rows=($report.Runs | ForEach-Object { $_.Rows.Count } | Measure-Object -Sum).Sum
        Bytes=(Get-Item -LiteralPath $file).Length
        Sha256=(Get-FileHash -LiteralPath $file).Hash
    }
}
if ($PSCmdlet.ParameterSetName -eq 'Inspect') {
    Describe (Resolve-Path -LiteralPath $Inspect).Path
    return
}
function Valid([string]$name){
    if($name -cnotmatch '^[a-z][a-z0-9-]{0,48}$' -or $name -match '^(con|prn|aux|nul|com[1-9]|lpt[1-9])$'){
        throw "Invalid case label: $name"
    }
}
$index=[ordered]@{Schema=1;Reports=[ordered]@{}}
if($PSCmdlet.ParameterSetName -eq 'Check'){
    $root=(Resolve-Path -LiteralPath $Check).Path
    $index=Read-PlaybackReport "$root/index.json"
    if($index.Schema -ne 1 -or !$index.Reports.Count){throw 'Empty or incompatible archive'}
    foreach($case in $index.Reports.Keys){
        Valid $case
        $file="$root/$case.json.gz"
        $entry=$index.Reports[$case]
        if((Get-Item -LiteralPath $file).Length -ne $entry.Bytes -or
            (Get-FileHash -LiteralPath $file).Hash -cne $entry.Sha256) {throw "Damaged archive: $case"}
        $measured=Describe $file
        foreach($k in $measured.Keys){
            if($entry[$k] -cne $measured[$k]){throw "Changed summary $case/$k"}
        }
    }
    if((Get-ChildItem -LiteralPath $root -File -Filter '*.json.gz' | Measure-Object).Count -ne $index.Reports.Count){
        throw 'Archive has unindexed files.'
    }
}else{
    if(!$Reports.Count){throw 'No reports'}
    $root=(New-Item -ItemType Directory -Path $Destination -ErrorAction Stop).FullName
    foreach($case in $Reports.Keys | Sort-Object){
        Valid $case
        $path=(Resolve-Path -LiteralPath $Reports[$case]).Path
        if(!$path.EndsWith('.json',[StringComparison]::OrdinalIgnoreCase) -or (Get-Item -LiteralPath $path).Length -gt 64MB){
            throw "Expected uncompressed report: $case"
        }
        $file="$root/$case.json.gz"
        $source=[IO.File]::OpenRead($path)
        try{
            $null=Describe $path
            $target=[IO.FileStream]::new($file,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
            try{
                $gzip=[IO.Compression.GZipStream]::new($target,[IO.Compression.CompressionLevel]::Optimal,$true)
                try{$source.CopyTo($gzip)}finally{$gzip.Dispose()}
                $target.Flush($true)
            }finally{$target.Dispose()}
        }finally{$source.Dispose()}
        $index.Reports[$case]=Describe $file
    }
    $index | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath "$root/index.json" -Encoding utf8NoBOM
}
foreach($case in $index.Reports.Keys){
    $item=$index.Reports[$case]
    [pscustomobject]@{Name=$case;Rows=$item.Rows;Runs=$item.Repeat;Violations=$item.Violations;Missing=$item.Missing;Bytes=$item.Bytes}
}
