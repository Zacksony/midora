#requires -Version 7.2
# Only alter the isolated copy of the lab, not the product, Worker or paired timing fixture.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Work)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$file=Get-Item -LiteralPath "$Work/PlaybackStartupCases.cs"
$root=(Resolve-Path -LiteralPath "$PSScriptRoot/../../.tmp").Path
if ($file.Directory.Parent.FullName -ine $root -or $file.Directory.Name -cnotmatch '^VI-startup-[0-9a-f]{10}' -or
    $file.Directory.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
    $file.Directory.Parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
    $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Expected a temporary startup probe.' }
$src=[IO.File]::ReadAllText($file.FullName).Replace("`r","")
function Replace-Once([string]$at,[string]$value) {
    $i=$script:src.IndexOf($at,[StringComparison]::Ordinal)
    if ($i -lt 0 -or $i -ne $script:src.LastIndexOf($at,[StringComparison]::Ordinal)) {
        throw 'Check short-key witness anchor.'
    }
    $script:src=$script:src.Replace($at,$value.Replace("`r",""))
}
Replace-Once '                var instrumentWorkspace = s.OpenInstrument(def.Id);' @'
                int losses = 0;
                long lastLoss = 0;
                void OnLost(object? sender, EventArgs e)
                {
                    ++losses;
                    lastLoss = Stopwatch.GetTimestamp();
                }
                w.Deactivated += OnLost;
                try
                {
                var instrumentWorkspace = s.OpenInstrument(def.Id);
                var held = typeof(MainWindow).GetField("_keyboardGesture", BindingFlags.NonPublic | BindingFlags.Instance)!;
'@
Replace-Once "                await selector.CloseAsync();`n            }" @'
                await selector.CloseAsync();
                }
                finally { w.Deactivated -= OnLost; }
            }
'@
Replace-Once '                    if (name.StartsWith("P2")) down.Invoke(w, [keys, args]);' @'
                    void Observe(string step)
                    {
                        if (name != "P2-short") return;
                        Log(new { test = "shortInput", name, serial, step, at = Stopwatch.GetTimestamp(),
                            losses, lastLoss, active = w.IsActive, workspace = ReferenceEquals(s.ActiveWorkspace, instrumentWorkspace),
                            owned = held.GetValue(w) != null, keyboard = s.IsInstrumentKeyboardPreview, canStart = s.CanPreview,
                            gateOpen = pb.IsHeldPreviewGateOpen, state = s.PlaybackState.ToString(), fault = s.PlaybackFailure != null,
                            stages = new[] {3, 14, 20, 29, 40, 47, 52, 53, 65, 70, 71}.Where(code => page.Has(start, code)).ToArray() });
                    }
                    Observe("before");
                    if (name.StartsWith("P2")) down.Invoke(w, [keys, args]);
                    Observe("down");
'@
Replace-Once '                    if (shortKey && !corrected) await Task.Delay(1000);' @'
                    Observe("up");
                    if (shortKey && !corrected) await Task.Delay(1000);
'@
Replace-Once '                        while (!page.Has(start, 40)) { Require(Now < timeout && failure == null, failure ?? "missing short gesture: " + name); await Task.Delay(4); }' @'
                        while (!page.Has(start, 40))
                        {
                            if (Now >= timeout || failure != null)
                            {
                                Observe("timeout");
                                throw new System.IO.InvalidDataException(failure ?? "missing short gesture: " + name);
                            }
                            await Task.Delay(4);
                        }
                    Observe("delivered");
'@
[IO.File]::WriteAllText($file.FullName,$src,[Text.UTF8Encoding]::new($false))
