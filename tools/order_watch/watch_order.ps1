param([string]$Root = "C:\Users\admin\Documents\claude code\harp", [int]$PeriodSeconds = 120, [int]$QuietSeconds = 30)
# Per-lick watcher for the order task. Reads the task's event log (one row per lick / task event) every
# second and exits - which wakes Claude - as soon as something looks wrong, or every PeriodSeconds with a
# summary. Only events written after it starts count, so restarting it does not re-fire old problems.
$ErrorActionPreference = 'Stop'
$status = Join-Path $Root 'control\order_status.txt'; $clog = Join-Path $Root 'control\order_control_log.txt'
function Get-Status { $h = @{}; foreach ($l in (Get-Content $status)) { $i = $l.IndexOf('='); if ($i -gt 0) { $h[$l.Substring(0, $i)] = $l.Substring($i + 1) } }; $h }
$st = Get-Status
$evPath = $st['Events']
if (-not $evPath -or -not (Test-Path $evPath)) { "REASON: no event log yet (task not started?)"; Get-Content $status; exit }
$clogLines = @(Get-Content $clog).Count
$fs = [IO.File]::Open($evPath, 'Open', 'Read', 'ReadWrite'); $fs.Seek(0, 'End') | Out-Null; $sr = New-Object IO.StreamReader $fs
$start = Get-Date; $lastLick = Get-Date; $seen = New-Object System.Collections.ArrayList   # events seen since start
$trials = New-Object System.Collections.ArrayList   # ended trials since start: @{Target; Choice; Outcome}
$cur = @{ Trial = ''; Target = ''; L = 0; R = 0; Out = $false }
$reason = $null
while (-not $reason) {
    Start-Sleep -Milliseconds 1000
    while ($null -ne ($line = $sr.ReadLine())) {
        if ($line -eq '' -or $line.StartsWith('PcTime')) { continue }
        $f = $line.Split(','); $e = @{ Time = $f[0]; Trial = $f[2]; Event = $f[3]; Port = $f[4]; Phase = $f[5]; Target = $f[6] }
        [void]$seen.Add($e)
        if ($e.Trial -ne $cur.Trial) { $cur = @{ Trial = $e.Trial; Target = $e.Target; L = 0; R = 0; Out = $false } }
        switch -regex ($e.Event) {
            '^(extend|choice-extend)$' { $cur.Out = $true; $cur.L = 0; $cur.R = 0 }
            '^retract$' { $cur.Out = $false }
            '^lick$' {
                $lastLick = Get-Date
                if ($cur.Out -and $e.Phase -ne 'correction') { $cur[$e.Port]++ }
                # hammering the wrong spout: 10+ licks on the non-target, none on the target, this spout visit
                $other = if ($cur.Target -eq 'L') { 'R' } else { 'L' }
                if ($cur.Target -and $cur[$other] -ge 10 -and $cur[$cur.Target] -eq 0 -and -not $reason) { $reason = "trial $($e.Trial): $($cur[$other]) licks on $other, none on the target $($cur.Target) (phase $($e.Phase))" }
            }
            '^end-(.*)$' {
                [void]$trials.Add(@{ Trial = $e.Trial; Target = $e.Target; Choice = $e.Port; Outcome = $Matches[1] })
                $ans = @($trials | Where-Object { $_.Outcome -in 'Correct', 'Wrong', 'FirstOnly' })
                if ($Matches[1] -eq 'DrinkMiss' -and -not $reason) { $reason = "trial $($e.Trial): drop not drunk" }
                if ($ans.Count -ge 3 -and -not $reason) { $l3 = $ans[-3..-1]; if (@($l3 | Where-Object { $_.Outcome -eq 'Wrong' }).Count -eq 3) { $reason = '3 wrong in a row' } }
                if ($ans.Count -ge 5 -and -not $reason) { $l5 = $ans[-5..-1]; if (@($l5 | Where-Object { $_.Choice -eq $l5[0].Choice }).Count -eq 5) { $reason = "5 choices in a row on $($l5[0].Choice)" } }
                if ($ans.Count -ge 10 -and -not $reason) { $l10 = $ans[-10..-1]; $c = @($l10 | Where-Object { $_.Outcome -ne 'Wrong' }).Count; if ($c -lt 4) { $reason = "only $c of the last 10 right" } }
            }
            '^stop$' { if (-not $reason) { $reason = 'session stopped' } }
        }
    }
    if ($reason) { break }
    $newLog = @(Get-Content $clog | Select-Object -Skip $clogLines | Where-Object { $_ -match ' guard: ' })
    if ($newLog.Count) { $reason = 'task guard fired: ' + ($newLog -join ' | ') }
    elseif ((Get-Status)['Running'] -eq '0') { $reason = 'session not running' }
    elseif (((Get-Date) - $lastLick).TotalSeconds -ge $QuietSeconds) { $reason = "no licks for $QuietSeconds s" }
    elseif (((Get-Date) - $start).TotalSeconds -ge $PeriodSeconds) { $reason = "periodic ($PeriodSeconds s)" }
}
$sr.Close()
"REASON: $reason"
$st = Get-Status; "status: trial $($st['Trial']) | $($st['Correct']) | last20 $($st['Last20']) | rescue $($st['Rescue']) | $($st['State'])"
$ans = @($trials | Where-Object { $_.Outcome -in 'Correct', 'Wrong', 'FirstOnly' })
"since watch start: $($trials.Count) trials; " + (($trials | ForEach-Object { "$($_.Trial)$($_.Target)>$($_.Choice):$($_.Outcome.Substring(0, [Math]::Min(4, $_.Outcome.Length)))" }) -join ' ')
foreach ($s in 'L', 'R') { $x = @($ans | Where-Object { $_.Target -eq $s }); if ($x.Count) { "target $s : $(@($x | Where-Object { $_.Outcome -ne 'Wrong' }).Count)/$($x.Count) right" } }
$lk = @($seen | Where-Object { $_.Event -eq 'lick' }); "licks since start: L $(@($lk | Where-Object { $_.Port -eq 'L' }).Count), R $(@($lk | Where-Object { $_.Port -eq 'R' }).Count)"
"last events: " + ((@($seen | Select-Object -Last 12) | ForEach-Object { "$($_.Time.Substring(3)) $($_.Event)$(if ($_.Port) { ':' + $_.Port })[$($_.Phase)]" }) -join '  ')
