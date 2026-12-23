#requires -Version 7.2
# Optional companion for table 6: instrument a private build of the main process
# only. Do not change the timing probe's reference assemblies or use in releases.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
function Replace-Once([string]$text,[string]$anchor,[string]$replacement) {
    $anchor=$anchor.Replace([string][char]13,'')
    if($text.IndexOf($anchor,[StringComparison]::Ordinal) -lt 0 -or
       $text.IndexOf($anchor,[StringComparison]::Ordinal) -ne $text.LastIndexOf($anchor,[StringComparison]::Ordinal)){
        throw "Playback compilation experiment does not match this source: $anchor"
    }
    $text.Replace($anchor,$replacement.Replace([string][char]13,''))
}
$path=(Resolve-Path 'src/midora-core/Midora.Playback/ProjectCompilationSession.cs').Path
$file=[IO.File]::ReadAllText($path).Replace([string][char]13,'')
$start='            CanonicalCompiledResult result = _compiler.CompileIncremental('
$stop=@'
            lock (_sync)
            {
                _playbackRangeCompilationCount++;
'@
$begin=@'
            long methods=System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
            var cost=System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
            long entered=System.Diagnostics.Stopwatch.GetTimestamp();

'@
$finish=@'
            long finished=System.Diagnostics.Stopwatch.GetTimestamp();
            var spent=System.Runtime.JitInfo.GetCompilationTime(currentThread: true)-cost;
            long count=System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true)-methods;
            if (_traceCount == _trace.Length) throw new InvalidOperationException("Test range buffer full.");
            _trace[_traceCount++] = (entered, finished, startTick, spent.Ticks, count);

'@
$file=Replace-Once $file $start ($begin+$start)
$file=Replace-Once $file $stop ($finish+$stop)
$drop="    public void Dispose()`n    {"
$storage=@'
    private readonly (long start,long end,long tick,long jit,long methods)[] _trace = new (long,long,long,long,long)[256];
    private int _traceCount;

'@
$file=Replace-Once $file $drop ($storage+$drop)
$marker='        if (failures is { Count: 1 }) ExceptionDispatchInfo.Capture(failures[0]).Throw();'
$flush=@'
        if (_traceCount != 0)
        {
            var directory = System.AppContext.BaseDirectory;
            if (System.Environment.GetEnvironmentVariable("MIDORA_VI_RANGE_TRACE") != "1" ||
                !System.IO.File.Exists(System.IO.Path.Combine(directory, "probe-subject.json")))
                throw new InvalidOperationException("Expected a test range probe.");
            using var file = new System.IO.StreamWriter(System.IO.Path.Combine(directory,"compile.csv"), true);
            for (int i = 0; i < _traceCount; i++) {
                var t = _trace[i];
                file.WriteLine(FormattableString.Invariant($"{t.start},{t.end},{t.tick},{t.jit},{t.methods}"));
            }
        }

'@
$file=Replace-Once $file $marker ($flush+$marker)
$targets=@'
<Project>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Playback'">
    <Compile Remove="ProjectCompilationSession.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)ProjectCompilationSession.cs" />
  </ItemGroup>
</Project>
'@
$copy=New-Item -ItemType Directory -Path "$Destination/range"
[IO.File]::WriteAllText("$($copy.FullName)/ProjectCompilationSession.cs",$file,[Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText("$($copy.FullName)/Range.targets",$targets,[Text.UTF8Encoding]::new($false))
