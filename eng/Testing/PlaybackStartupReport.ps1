#requires -Version 7.2
# The sampler's exit status is not the startup correctness verdict. Use only
# inside one measurement's fresh, isolated output directory.
function Complete-StartupReport([System.Collections.IDictionary] $Report, [string]$Directory) {
    $candidate=Join-Path $Directory 'results.new'
    $final=Join-Path $Directory 'results.json'
    if (!$Report.Complete -or $Report.Suite -cne 'startup') { throw 'Expected a complete startup run.' }
    $Report | ConvertTo-Json -Depth 22 | Set-Content -LiteralPath $candidate -Encoding utf8NoBOM
    try {
        # Never make Passed=true visible to a reader of results.json until
        # the cross-process evidence has passed, including the prefix check.
        $rows=& "$PSScriptRoot/Compare-PlaybackStartup.ps1" -Candidate $candidate -AsData
    } catch {
        $Report.Passed=$false
        $Report['EvidenceRejected']=$true
        # Preserve the original samples and their violation count. Log the
        # exception to the caller, never put paths or error text in the archive.
        $Report | ConvertTo-Json -Depth 22 | Set-Content -LiteralPath $candidate -Encoding utf8NoBOM
        [IO.File]::Move($candidate,$final,$true)
        throw
    }
    [IO.File]::Move($candidate,$final,$true)
    $rows
}
