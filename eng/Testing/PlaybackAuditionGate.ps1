#requires -Version 7.2
# Keyboard tests pass scripted tick lengths. Preset-key tests instead use
# the consumed device frame: at 120 BPM and TPQN 1000 there are 2000 ticks/s.
# Validate the inverse with the two adjacent rounded boundaries, including
# the controller's one-tick floor. No requirement that two takes release
# on the same callback, nor that the device runs at 48 kHz.
function Assert-PreviewGate($trial,[string]$key) {
    $rates=@($trial.Rows.data | Where-Object test -ceq 'device' |
        ForEach-Object { $_.SampleRate } | Select-Object -Unique)
    if ($rates.Count -ne 1 -or $rates[0] -le 0) { throw "Ambiguous preview sample rate: $key" }
    $rate=$rates[0]
    foreach ($item in $trial.Rows.data | Where-Object test -ceq 'audition') {
        $target=switch -CaseSensitive ($item.name) {
            'P2-short' { 100 }
            'P2-renew' { 10800 }
            { $_ -cin 'P2','P2-again','P2-brief','P2-closed','P2-high','P2-miss','P2-sub' } { 1000 }
            { $_ -cin 'P4-key','P4-short' } { 0 }
        }
        if ($null -eq $target) { continue }
        $failure="Unexpected held gate: $key / $($item.name)"
        if ($null -eq $item.gate -or $item.released -le 0) { throw $failure }
        $ticks=$item.gate.FinalGateLengthTicks
        if (($ticks -isnot [long] -and $ticks -isnot [int]) -or $ticks -lt 1) { throw $failure }
        if ($target -gt 0) {
            if ($ticks -ne $target) { throw $failure }
            continue
        }
        $consumed=$item.gate.ConsumedFrameAtGateEnd
        if (($consumed -isnot [long] -and $consumed -isnot [int]) -or $consumed -lt 0) { throw $failure }
        $lo=[math]::Round(([decimal]$ticks*$rate)/2000,0,[MidpointRounding]::AwayFromZero)
        $hi=[math]::Round((([decimal]$ticks+1)*$rate)/2000,0,[MidpointRounding]::AwayFromZero)
        if (($ticks -gt 1 -and $lo -gt $consumed) -or $hi -le $consumed) { throw $failure }
    }
}
