#requires -Version 7.2
# Pack explicitly chosen complete reports only. Failed cases are evidence too.
[CmdletBinding(DefaultParameterSetName='Export')]
param(
    [Parameter(Mandatory,ParameterSetName='Export')][hashtable]$Reports,
    [Parameter(Mandatory,ParameterSetName='Export')][string]$Destination,
    [Parameter(Mandatory,ParameterSetName='Check')][string]$Check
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
