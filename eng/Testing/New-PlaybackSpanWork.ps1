#requires -Version 7.2
# This separate diagnostic keeps the unmodified span trace as a control.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$path=(Resolve-Path -LiteralPath "$Destination/startup/PlaybackSpanCacheStaging.cs").Path
$text=[IO.File]::ReadAllText($path)
foreach ($id in 123,124) {
    $anchor="StartupTrace.Write($id);"
    $i=$text.IndexOf($anchor,[StringComparison]::Ordinal)
    if ($i -lt 0 -or $i -ne $text.LastIndexOf($anchor,[StringComparison]::Ordinal)) {
        throw "Missing unique key work stamp: $id"
    }
    # The entire call is synchronous on the preparing thread. The first
    # snapshot warms these counter getters before timing the key operation.
    $text=$text.Replace($anchor,@"
StartupTrace.Write($id,
            System.Runtime.JitInfo.GetCompilationTime(currentThread: true).Ticks,
            System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true),
            System.GC.GetTotalPauseDuration().Ticks);
"@)
}
[IO.File]::WriteAllText($path,$text,[Text.UTF8Encoding]::new($false))
