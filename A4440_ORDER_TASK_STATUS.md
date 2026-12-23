# A4440 order-task training: status (2026-11-25)

Handoff for a new session. Everything here is on git branch **`order-task`** in `harp\`, which is the
branch currently checked out on the rig PC. Nothing has been pushed.

## Goal

Train A4440 on a simple but non-trivial sequence task with the current hardware: the mouse gets
water on one port, then on the other, the spout goes away and comes back, and the right answer is
**the port that got water first**. Both spouts are dry at the choice, so only memory of the order can
solve it.

Why this design: A4438's sequence task (cue drops left on the spouts) showed the mouse learns "go to
the wet spout". Once both spouts were wet at the choice it fell back on side bias, and moving drop 2
earlier gave a cliff (drop 2 more than ~0.1 s before the first lick -> RL accuracy dropped from ~60% to ~6%),
not a gradual transition.

## Planned curriculum

| Stage | What | Move on when |
|---|---|---|
| 1 | One drop (2AFC-like), 0.3 s delay | ≥ 75% for 2 sessions, each side ≥ 65% |
| 2 | Add the drink step back, then a second drop on the other port (small) | ≥ 75% |
| 3 | Grow drop 2 to equal size (auto-steps on `Drop2Ms`) | ≥ 75% at equal size |
| 4 | Longer delays, mixed gaps | ≥ 75% at each |
| 5 | `ReportBoth`: lick first port then second | ≥ 70% both sides |

## What is built (branch `order-task`)

| Commit | What |
|---|---|
| d1e2bac | `Extensions/OrderTask.cs`, `task_order.bonsai`, auto-steps, control file, live settings reload |
| 5082506 | `DrinkLicks = 0` option, correction drop after wrong, anti-bias cap |
| 8586de4 | Per-lick event log, in-task safety rules (rescue, auto-stop) |
| d2b501c | `tools/order_watch/watch_order.ps1` (per-second watcher) |

Full usage notes: `HANDOFF.md` §11 and the header comment of `Extensions/OrderTask.cs`.

**Trial:** drop 1 on the first port → spout extends (`Drop1LeadSeconds` later) → optional drink
(`DrinkLicks` licks) → optional drop 2 on the other port (+ drink) → spout retracts for `DelaySeconds`
→ spout extends → first `LicksToChoose` licks on one port = choice. Right = `RewardMs`. Wrong = nothing,
or with `CorrectionMs` > 0 the spout stays out and the target pays a small drop if licked within
`CorrectionWindowSeconds` (logged Wrong, `Corrected = 1`).

**Remote control** (so Claude can run it without clicking): write commands to
`harp\control\order_control.txt` (write a .tmp file, then rename). Read every second, then deleted.
`mouse A4440`, `start`, `stop`, `finish`, `set Key=Value`, `water L 20`, `weights 24.1 23.5`, `status`.
Results: `control\order_control_log.txt`. Live summary: `control\order_status.txt`.
Editing `mice\A4440_order.txt` while running is picked up at the next trial.

**Safety rules in the task:** `RescueAfterSameSide` (6) choices in a row on one port → target the other
port until `RescueCorrect` (2) right there, at most `RescueMaxTrials` (10). `StopAfterMisses` (5) misses
in a row → finish. `AntiBiasMaxP` (0.67) caps anti-bias, including its stuck-side rule.

**Logs:** `order_trials_<ID>_<time>.csv` (one row per trial), `order_events_<ID>_<time>.csv` (one row per
lick and task event, flushed live), `order_licks*.csv`, `order_video*`.

**Watcher:** run `tools\order_watch\watch_order.ps1` in the background for every session and restart it
each time it exits. It exits (waking Claude) on: 10 licks on the wrong spout with none on the target,
3 wrong in a row, 5 same-side choices, < 4/10 right, a drink miss, a safety rule firing, 30 s without
licks, the session stopping, or every 2 minutes with a summary.

## Testing

- Offline simulations (fake licks, control-file commands): all paths checked row by row, including
  repeats, rules, report-both, auto-steps, settings reload, correction, anti-bias cap, rescue and
  auto-stop. Scripts are in the old session's scratchpad (not kept).
- Rig dry run, no mouse (before the correction/safety commits): the board, servo, valves, window,
  control file and `finish` all worked. The choice path was not exercised on hardware.
- The correction, cap, event log, rescue and watcher have **not** run on the rig yet.

## A4440 history

- 2AFC (sample → delay → choice), 0.3 s delay: 11-18 53%, 11-19 66% (heavy L bias), 11-21 78%,
  11-23 50% (81/141 choices L). So not solid on the 2AFC either.
- **2026-11-25 order task, two runs, both failed:**
  - Settings then: `DrinkLicks = 2`, no correction, uncapped anti-bias.
  - Run 1 (17:02, 14 trials) and run 2 (17:09, 12 trials): she chose **right on every choice**. Right
    targets ~6/7 correct; left targets 0/13. On left trials she hammered the right spout 7-32 times before
    the 2 left licks (2-15 s), then went right at the choice.
  - Anti-bias's stuck-side rule then served mostly left trials (9 of 12), so nearly every trial failed.
  - Left lick detection was suspected but is fine: the user checked on the 2AFC.
  - The user then ran her on the 2AFC (17:06, 3 trials, 2/3) and the sequence task (17:14, 74 trials).
    On the sequence task she was also right-biased: L-first trials 7/42 right, R-first 25/32. Even with a
    single cue drop on L (`Drop2Ms=0`) she went R first on 7/7 early L trials (later 5/12).
  - Her 2AFC bias was the other way (11-18/11-19: L ~95%, R ~30%; 11-23: L 36/61, R 35/80), so the
    right bias looks specific to today's order/seq sessions, not a fixed preference.
- Diagnosis: the drink step trained her toward the right (unrewarded right licking on every left trial),
  a wrong trial just ended so left never paid at the choice, and anti-bias piled on left trials.

## Data review of all sequence-task sessions (2026-11-25 evening)

**Labels:** this review and everything above uses the OLD experimenter's-view labels (L = mouse's right).
Since 2026-12-03 (commit 84e4349) L/R mean the mouse's left/right. So "left weaker" below = the mouse's
RIGHT weaker, and A4440's "chose R ~80%" = she chose her LEFT.

Pooled A4438 (11-23/24/25, 426 answered) and A4440 (11-25, 73). Scripts: scratchpad `seqsum.ps1`,
`seqpool.ps1` (temp). Video stills: `tools\FrameStrip` (new; pulls frames at given PC times into a PNG grid).

- **Two drops out of reach = sensory choice, not memory.** A4438 one drop 74%; two drops 45%. When drop 2
  had been out < 0.1 s at the first lick she went to port 1 70% of the time (drop 2 not yet sensed); after
  ≥ 0.1 s she went to the *newer* drop ~60%. That is the "cliff". More training on this design won't
  give order memory.
- **Outcome barely steers choice.** A4438 lose-stay 74% > win-stay 66%; the previous lick shifts P(R) by
  ~40 points, the target by ~10. Both ports pay every trial (cue drops collected even after wrong), so
  "any lick pays". A4440 chose R ~80% whatever the target.
- **Left weaker in the sequence task for both mice** (one-drop L 58% / 26% vs R 92% / 85%), unlike their
  2AFC. In video stills A4440 went to the same (bottom, nearest) needle on an L-only and an R-only trial.
  Needle-to-port mapping and Y position need checking. Choose-R vs Y position is not clean (task-confounded).
- **Method:** A4438 11-23 had ~50 setting changes in 190 trials; most conditions have < 10 trials. Next
  sessions: one question per session, conditions interleaved, ≥ 40 trials per cell.

## 2026-12-04: two-drop sequence is now the default (user's choice)

Replaces stage 1 as the starting point. Drop 1 as the spout arrives, drop 2 on the other port 0.5 s after
the first lick, retract, then lick both in order (`ReportBoth`). A third of new trials are drop-1-only
(`OneDropFraction` 0.33). Details: HANDOFF §11. Compile-checked offline only; not yet run on the rig.
Watch for: (1) going to port 2 first (recency: her last lick before retraction was there), (2) drink
misses on drop 2. The step 0 bench check below still applies.

## Plan agreed 2026-11-30: one question per session

### Step 0: bench check (no mouse, ~10 min, before any session)

Question: which needle is L and which is R, and is each drop on its own needle tip when the spout arrives?
Video can't answer this: from this camera the snout hides the tips at the lick.
1. With the order Bonsai running (or `lickport_test.bonsai`), touch each needle with a wet wire and read
   which lick channel fires. Write down: top / middle / bottom needle in the camera view = L / R / none.
2. Spout retracted: `water L 20`, extend, look (camera + eye) for the drop on the L tip. Same for R.
3. Check both tips are the same distance from where the mouth sits; set `YPosition` so they are.
Pass: each valve's drop is on its own lick needle, and both tips are equally reachable. If not, fix that first.

### Step 1: stage 1 session (A4440, and A4438 too: `mice\A4438_order.txt` made, Y 1110 to be set by step 0)

Question: after drinking at one port and a 0.3 s retraction, does she go back to that port when a wrong
choice pays nothing (except the small correction drop for switching)?
- Settings are fixed for the whole session (stage 1 as below). In-session changes only for welfare or the
  safety rules. No tuning on the fly: it makes the session unreadable.
- Aim for ≥ 80 answered trials. Watcher running throughout.
- Afterwards: `tools\order_watch\order_report.ps1 <order_trials csvs>` prints per-side accuracy, win-stay /
  lose-stay, the target × previous-choice table, the effects of target and previous choice, and a verdict:
  - PASS (≥ 75%, each side ≥ 65%, ≥ 60 non-repeat trials): next session adds `DrinkLicks=1`.
  - SIDE BIAS (> 75% one side, or one side < 40%): back to step 0 geometry, not task settings.
  - NOT USING THE DROP (target effect < 0.2): next session interleaves drink-1 size / spout-out time.
  - LEARNING (target used, below criterion): repeat stage 1 unchanged.
- Tested on the 11-25 order runs: 20/21 choices R, target L 0/11; too few trials for a verdict.

### Later steps

Once stage 1 passes: bring the drink step back, then one session that interleaves `Drop2Ms` 0 / small /
equal (instead of auto-stepping), so the whole curve comes from one day.

## Current A4440 settings (`mice\A4440_order.txt`) = new stage 1

2AFC-like: `Drop1Ms=20`, `Drop2Ms=0`, `DrinkLicks=0` (spout just stays out 2 s with the drop),
`AfterDrinkSeconds=2`, `DelaySeconds=0.3`, `RewardMs=80`, `CorrectionMs=20`,
`CorrectionWindowSeconds=5`, `TimeoutSeconds=2`, `SideSequence=2` (anti-bias), `AntiBiasMaxP=0.67`,
`MaxRepeats=3`, `RescueAfterSameSide=6`, `RescueCorrect=2`, `RescueMaxTrials=10`, `StopAfterMisses=5`,
auto-steps **off** (`StepParam` empty). Positions: retracted 1650, extended 1900, Y 1120.

## How to run a session

1. Close any other Bonsai that is running a workflow (COM4 and the camera can only be used by one).
2. Launch: `Start-Process "$env:LOCALAPPDATA\Bonsai\Bonsai.exe" -ArgumentList '"<harp>\task_order.bonsai"','--start' -WorkingDirectory <harp>`.
3. Check the camera preview came up (no "Unable to acquire camera frame").
4. `mouse A4440`, then `start` only after the user says the mouse is in and weighed.
5. Start the watcher at once; watch every trial; stop quickly if she struggles.
6. End with `finish`; the user closes Bonsai.

## Next steps

1. Run the new stage 1 on A4440 with the watcher. Stop it fast if she is still going right every time.
2. If stage 1 reaches criterion: bring back the drink step (`DrinkLicks=1`, then 2), then auto-steps on
   `Drop2Ms` (e.g. `0,4,6,8,12,16,20`).
3. Check small drops actually come out (4 ms; R valve scale 0.8 → ~3 ms); calibration only covers 20 ms.
4. If she stays stuck: the wider question is the 2AFC baseline itself (50% on 11-23). Consider getting her solid on the
   2AFC first.

## Gotchas learned

- **Never Stop-Process a running Bonsai.** It left the Arducam unusable ("Unable to acquire camera
  frame") until the user replugged its USB cable. Stop via the control file and let the user close it.
- Camera check without Bonsai (close every Bonsai first): `tools\CameraCheck\CameraCheck.exe` grabs 3 s of
  frames the way CameraCapture does. "opened but no frames" = the stuck state; replug the camera USB.
  2026-12-04 19:44: in that state after the 19:14 odor session; the seq launches at 19:42/19:43 got no frames.
- The open `task_sequence.bonsai` editor (A4438) and the order task can't both run; the 2AFC needs the
  order-task Bonsai closed first.
- The camera shows **three** needles on the spout block; the task uses board ports 0 (L) and 1 (R) like
  the other tasks. In the dry run the cue drop for L appeared on the bottom needle.
- **The user wants continuous monitoring.** A 10-minute check let her struggle unseen; the user said
  "you can lose the mouse completely".
- Settings changes mid-trial apply from the next use; the trial log records the rule, gap and delay
  each trial actually used.
