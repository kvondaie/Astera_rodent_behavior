# Order-task session report: accuracy per side, what drives the choice, and the stage-1 verdict.
#   powershell -File order_report.ps1 <order_trials_*.csv> [more csvs...]
# Several files from one day are pooled. Repeat trials (after wrong) are reported separately because
# their target is not random.
param([Parameter(ValueFromRemainingArguments = $true)][string[]]$Files)
function Pct($a, $b) { if ($b) { "{0}/{1} ({2:P0})" -f $a, $b, ($a / $b) } else { "0/0" } }
$rows = @(); foreach ($f in $Files) { $rows += @(Import-Csv $f) }
$ans = @($rows | Where-Object { $_.Choice -in 'L', 'R' })
"trials {0}   answered {1}   outcomes: {2}" -f $rows.Count, $ans.Count, (($rows | Group-Object Outcome | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ' ')
$fresh = @($ans | Where-Object { $_.Repeat -ne '1' })
foreach ($set in @(@('all answered', $ans), @('non-repeat', $fresh))) {
  $g = $set[1]; $L = @($g | ? Target -eq 'L'); $R = @($g | ? Target -eq 'R')
  "{0,-13} acc {1}   target L {2}   target R {3}   chose R {4}" -f $set[0], (Pct @($g | ? { $_.Choice -eq $_.Target }).Count $g.Count), (Pct @($L | ? Choice -eq 'L').Count $L.Count), (Pct @($R | ? Choice -eq 'R').Count $R.Count), (Pct @($g | ? Choice -eq 'R').Count $g.Count)
}
# one-drop vs two-drop trials (OneDropFraction mixes them; SecondPort = None on one-drop trials)
foreach ($k in @(@('one drop', { $_.SecondPort -eq 'None' }), @('two drops', { $_.SecondPort -ne 'None' }))) {
  $g = @($fresh | Where-Object $k[1]); if (-not $g.Count) { continue }
  $L = @($g | ? Target -eq 'L'); $R = @($g | ? Target -eq 'R')
  $line = "{0,-13} first port right {1}   target L {2}   target R {3}" -f $k[0], (Pct @($g | ? { $_.Choice -eq $_.Target }).Count $g.Count), (Pct @($L | ? Choice -eq 'L').Count $L.Count), (Pct @($R | ? Choice -eq 'R').Count $R.Count)
  if ($k[0] -eq 'two drops') {
    $ok = @($g | ? { $_.Choice -eq $_.Target })
    $line += "   whole sequence {0}   went to port 2 first {1}" -f (Pct @($ok | ? Outcome -eq 'Correct').Count $ok.Count), (Pct @($g | ? { $_.Choice -eq $_.SecondPort }).Count $g.Count)
  }
  $line
}
# history: previous answered trial
$prev = $null; $h = @()
foreach ($r in $ans) { if ($prev) { $h += [pscustomobject]@{ T = $r.Target; C = $r.Choice; PC = $prev.Choice; PW = ($prev.Choice -eq $prev.Target) } }; $prev = $r }
"win-stay {0}   lose-stay {1}" -f (Pct @($h | ? { $_.PW -and $_.C -eq $_.PC }).Count @($h | ? PW).Count), (Pct @($h | ? { -not $_.PW -and $_.C -eq $_.PC }).Count @($h | ? { -not $_.PW }).Count)
"chose R by target x previous choice:"
foreach ($t in 'L', 'R') { foreach ($p in 'L', 'R') { $g = @($h | ? { $_.T -eq $t -and $_.PC -eq $p }); "   target {0}, prev {1}: {2}" -f $t, $p, (Pct @($g | ? C -eq 'R').Count $g.Count) } }
# effect sizes (difference in P(chose R)), averaged over the other factor
function PR($g) { if ($g.Count) { @($g | ? C -eq 'R').Count / $g.Count } else { [double]::NaN } }
$tEff = 0.5 * ((PR @($h | ? { $_.T -eq 'R' -and $_.PC -eq 'L' })) - (PR @($h | ? { $_.T -eq 'L' -and $_.PC -eq 'L' })) + (PR @($h | ? { $_.T -eq 'R' -and $_.PC -eq 'R' })) - (PR @($h | ? { $_.T -eq 'L' -and $_.PC -eq 'R' })))
$pEff = 0.5 * ((PR @($h | ? { $_.PC -eq 'R' -and $_.T -eq 'L' })) - (PR @($h | ? { $_.PC -eq 'L' -and $_.T -eq 'L' })) + (PR @($h | ? { $_.PC -eq 'R' -and $_.T -eq 'R' })) - (PR @($h | ? { $_.PC -eq 'L' -and $_.T -eq 'R' })))
"effect on P(chose R): target {0:+0.00;-0.00}   previous choice {1:+0.00;-0.00}   (1 = fully driven)" -f $tEff, $pEff
# stage-1 verdict (see A4440_ORDER_TASK_STATUS.md, "Stage 1 protocol")
$g = $fresh; $acc = if ($g.Count) { @($g | ? { $_.Choice -eq $_.Target }).Count / $g.Count } else { 0 }
$L =@($g | ? Target -eq 'L'); $R = @($g | ? Target -eq 'R')
$accL = if ($L.Count) { @($L | ? Choice -eq 'L').Count / $L.Count } else { 0 }; $accR = if ($R.Count) { @($R | ? Choice -eq 'R').Count / $R.Count } else { 0 }
$chR = if ($g.Count) { @($g | ? Choice -eq 'R').Count / $g.Count } else { 0 }
$v = if ($g.Count -lt 60) { "TOO FEW non-repeat answered trials ($($g.Count) < 60): no decision" }
     elseif ($acc -ge 0.75 -and $accL -ge 0.65 -and $accR -ge 0.65) { "PASS: next session adds DrinkLicks=1" }
     elseif ($chR -gt 0.75 -or $chR -lt 0.25 -or [math]::Min($accL, $accR) -lt 0.4) { "SIDE BIAS: check spout geometry / Y before changing task settings" }
     elseif ($tEff -lt 0.2) { "NOT USING THE DROP (target effect < 0.2): next session tests a bigger/longer drink 1, interleaved" }
     else { "LEARNING (target used, below criterion): repeat stage 1 unchanged" }
"VERDICT: $v"
