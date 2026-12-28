#requires -Version 7.2
# Instrument only the startup copy. One Dispatcher per isolated desktop process.
# No labels, callbacks, user content or native handles enter the report.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$dir=(Resolve-Path -LiteralPath "$Destination/startup").Path
function Edit([string]$file,[string]$match,[string]$replace) {
    $path=Join-Path $dir $file
    $src=[IO.File]::ReadAllText($path)
    $i=$src.IndexOf($match,[StringComparison]::Ordinal)
    if ($i -lt 0 -or $i -ne $src.LastIndexOf($match,[StringComparison]::Ordinal)) {
        throw "Expected a single anchor: $match"
    }
    [IO.File]::WriteAllText($path,$src.Replace($match,$replace),[Text.UTF8Encoding]::new($false))
}
Edit 'PlaybackStartupTrace.cs' 'public static long Read(int n)' @'
public static Action? CompleteUi;
    public static long Read(int n)
'@
Edit 'PlaybackController.Preparation.cs' 'StartupTrace.Write(14);' @'
StartupTrace.Write(14, GC.GetTotalPauseDuration().Ticks, Environment.CurrentManagedThreadId);
'@
Edit 'PlaybackController.Preparation.cs' 'StartupTrace.Write(102);' @'
StartupTrace.Write(102, GC.GetTotalPauseDuration().Ticks, Environment.CurrentManagedThreadId);
            StartupTrace.CompleteUi!.Invoke();
'@
Edit 'MainWindow.xaml.cs' 'StartupTrace.Write(3);' @'
StartupTrace.Write(3, Environment.CurrentManagedThreadId);
            StartUiStudy();
'@
$file="$dir/MainWindow.xaml.cs"
[IO.File]::AppendAllText($file,@'

public partial class MainWindow
{
    private void StartUiStudy()
    {
        // Posted can run on any thread. Keep only a numeric stamp and the
        // operation priority; compare operation identity on the owning Dispatcher.
        var hooks = Dispatcher.Hooks;
        var arrivals = new System.Collections.Concurrent.ConcurrentDictionary<DispatcherOperation, long>();
        var active = new System.Collections.Generic.Stack<(DispatcherOperation op, long when, long posted, int priority)>();
        const int maxOperations = 1024;
        int count = 0, published = 0;
        bool invalid = false;
        void Posted(object? sender, DispatcherHookEventArgs e)
        {
            if (System.Threading.Interlocked.Increment(ref published) > maxOperations) return;
            arrivals.TryAdd(e.Operation, System.Diagnostics.Stopwatch.GetTimestamp());
        }
        void Started(object? sender, DispatcherHookEventArgs e)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (invalid || active.Count == 16 || count >= maxOperations)
            {
                invalid = true;
                return;
            }
            arrivals.TryRemove(e.Operation, out long arrival);
            active.Push((e.Operation, now, arrival, (int)e.Operation.Priority));
        }
        void Completed(object? sender, DispatcherHookEventArgs e)
        {
            if (invalid || !active.TryPeek(out var item)) return; // The Play click itself can predate the hook.
            if (!ReferenceEquals(item.op, e.Operation)) { invalid = true; return; }
            active.Pop();
            if (active.Count == 0)
            {
                StartupTrace.Write(131, item.when, item.posted, item.priority);
                ++count;
            }
        }
        StartupTrace.CompleteUi = () =>
        {
            // Freeze before detaching. A synchronous continuation has no operation.
            var top = active.TryPeek(out var item) ? item : default;
            StartupTrace.Write(132, top.when, top.posted, top.priority);
            invalid |= System.Threading.Volatile.Read(ref published) > maxOperations;
            StartupTrace.Write(133, invalid ? -1 : count, active.Count, Environment.CurrentManagedThreadId);
            hooks.OperationStarted -= Started;
            hooks.OperationCompleted -= Completed;
            hooks.OperationPosted -= Posted;
            StartupTrace.CompleteUi = null;
        };
        hooks.OperationPosted += Posted;
        hooks.OperationStarted += Started;
        hooks.OperationCompleted += Completed;
    }
}
'@,[Text.UTF8Encoding]::new($false))
