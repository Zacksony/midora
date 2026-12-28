#requires -Version 7.2
# Only the dedicated, isolated VI-e correctness build, never a timing subject.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$dir=(Resolve-Path -LiteralPath "$Destination/startup").Path
function Hook([string]$file,[string]$at,[string]$next) {
    $path=Join-Path $dir "$file.cs"
    $src=[IO.File]::ReadAllText($path).Replace("`r","")
    $at=$at.Replace("`r","")
    $i=$src.IndexOf($at,[StringComparison]::Ordinal)
    if ($i -lt 0 -or $i -ne $src.LastIndexOf($at,[StringComparison]::Ordinal)) {
        throw "Check held handoff anchor in $file"
    }
    [IO.File]::WriteAllText($path,$src.Replace($at,$next.Replace("`r","")),[Text.UTF8Encoding]::new($false))
}
Hook PlaybackStartupTrace '    public const int Capacity = 16384, Stride = 8, Header = 64;' @'
    [ThreadStatic] public static Action? StopBeforeAck;
    public const int Capacity = 16384, Stride = 8, Header = 64;
'@
Hook MainWindow.xaml '        try { await _session.EndKeyboardPreviewAsync(inputLength); }' @'
        // Preview schedule 1=short, 2=P2, 3=P2-again (normal), 4=sub.
        if (StartupTrace.Read(1) is 1 or 2 or 4)
        {
            StartupTrace.StopBeforeAck = () =>
            {
                StartupTrace.Write(91, inputLength);
                OnWindowDeactivated(this, EventArgs.Empty);
                StartupTrace.Write(92, (int)_session.PlaybackState, _session.CanEditProject ? 1 : 0);
            };
        }
        try { await _session.EndKeyboardPreviewAsync(inputLength); }
'@
Hook MainWindow.xaml '        catch (Exception ex) { ShowError("End Held Preview", ex.Message); }' @'
        catch (Exception ex) { ShowError("End Held Preview", ex.Message); }
        finally { StartupTrace.StopBeforeAck = null; }
'@
Hook PersistentBassMidiAudioWorkerSession '        _ = WaitForHeldPreviewStatus(
            value => value.HeldPreviewPlanGeneration == generation' @'
        // ApplyPlan is already in the actual Worker command ring. Re-enter on
        // the same STA, without any additional waiting or touching its PCM.
        StartupTrace.StopBeforeAck?.Invoke();
        _ = WaitForHeldPreviewStatus(
            value => value.HeldPreviewPlanGeneration == generation
'@
