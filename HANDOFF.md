# Project Handoff — Harp Behavior + Actuonix L12-R linear servo

**Status: ✅ Working.** The actuator moves under manual control from Bonsai.
Handing this project off (personal → Astera account). This file is self-contained
so nothing depends on the prior account's Claude Code memory or chat history.

---

## 1. What this project is

Drive an **Actuonix L12-R** micro linear servo (linear actuator) from a
**Harp Behavior board** (Open Ephys OEPS-1216) using **Bonsai**, with live manual
position control. Foundation for later work (scripted motion, syncing to Harp
events, position readback).

## 2. Hardware

| Item | Detail |
|------|--------|
| Controller | Harp Behavior board (Open Ephys OEPS-1216). WhoAmI 1216, HW 2.1, **FW 3.3**, Core 1.15 |
| Actuator | Actuonix **L12-R**, 30 mm stroke, **100:1** gear, 6 VDC, RC-servo control. No-load speed 13 mm/s, max force 42 N |
| Board power | Board's **~12 V barrel supply** (its own adapter) — REQUIRED, see §3 |
| Actuator power | Separate **6 V supply** (motor power only) |
| PC link | USB → shows up as a COM port (was **COM3** here); needs a **data** USB cable, not charge-only |

## 3. ⚡ POWER — the thing that cost us a day (read this)

The board needs **THREE power connections**, and all must be present:

1. **USB** — data + the board's 3.3 V logic (this is what creates the COM port).
2. **Board 12 V barrel** — the board's own adapter. This 12 V feeds the on-board
   DC-DC that makes the **+5 V rail**, and *that rail powers every digital output
   (DO0–DO3) and the servo outputs.*
3. **Actuator 6 V** — powers the L12-R motor only (separate circuit).

**If the 12 V barrel is unplugged, the board still enumerates and comms/registers/ADC
all work — but every output pin is dead (0 V), so the servo silently won't move.**
Verified in the board netlist: `JACK +12V → L1 → IC2 (DC-DC) → +5.45V → IC5 → +5V →
output drivers`; USB VBUS only feeds the FT232 + the 3.3 V logic regulator, never +5 V.

> A long red herring: early on it looked like "the barrel jack breaks USB
> enumeration." It didn't — that was a **charge-only USB-C cable**. Barrel 12 V and
> USB coexist fine (COM3 stayed stable with both connected). Use a known data cable.

## 4. Wiring

**Output terminal block** (6 screw terminals), left → right, from the board file:

```
[1 GND] [2 DO0] [3 DO1] [4 GND] [5 DO2] [6 DO3]
```
Servo PWM is available only on **DO2 (pin 5)** and **DO3 (pin 6)**.

**Input block** (3 terminals), left → right: `[1 DI3] [2 GND] [3 ADC1_IN]`.

Actuator (L12-R wire colors: **white = signal, red = +6 V, black = ground**):

| Wire | Connect to |
|------|-----------|
| white (signal) | Output **pin 5 (DO2)** |
| red | 6 V supply **+** |
| black | 6 V supply **–** |
| jumper: board **GND (pin 4)** | 6 V supply **–**  ← common ground, REQUIRED (or DO2's pulse has no reference) |

Plus board **12 V barrel** in, and **USB** in.

**Left/right = the mouse's left/right** (since 2026-12-03; the mapping is in `Extensions/RigSides.cs`):

| Side | Lick input | Water valve | Odor valve |
|------|-----------|-------------|------------|
| L (mouse's left) | Port1 (DIPort1) | SupplyPort1 | DO1 (output terminal 3) |
| R (mouse's right) | Port0 (DIPort0) | SupplyPort0 | Port2 pin 3 (DOPort2) |

Logs written before 2026-12-03 used the experimenter's view, so in them "L" is the mouse's
RIGHT. New trial logs have a last column `Sides` = `mouse`; a file without it uses the old labels.
`rig_valves.txt` and `valve_calibration.csv` were relabeled to the mouse's view the same day.

## 5. Software

- **Bonsai 2.9.1** (portable) installed at `%LOCALAPPDATA%\Bonsai` (Start-menu shortcut "Bonsai").
- Packages via Bonsai → Tools → Manage Packages (nuget.org source):
  **Bonsai.Harp 3.5.0**, **Harp.Behavior 0.2.0** (pulls in dependencies).
- Requires .NET Framework 4.x (present on the original Win11 machine).

> **Same machine, re-homing under the Astera account:** Bonsai, the packages, the
> COM port (**COM3**) and all wiring are already set up on this PC — nothing to
> reinstall or rewire. Just open the `.bonsai` files.

## 6. Files in this folder

| File | Purpose |
|------|---------|
| `servo_manual_control.bonsai` | **Main workflow.** Live manual control via a top-level `Position` property. |
| `servo_sweep_test.bonsai` | Auto-strokes the actuator fully in/out (quick "is it alive" test). |
| `loopback_test.bonsai` | Diagnostic: toggles outputs, reads them back on an input. |
| `README.md` | Operating instructions (wiring, power, how to run). |
| `HANDOFF.md` | This file. |

## 7. How to run

1. Confirm all power connected (USB + board 12 V + actuator 6 V), actuator wired per §4.
2. Open `servo_manual_control.bonsai` in Bonsai; check the **Device** node `PortName`
   matches the actual COM port.
3. Press **Start (F5)**. Click empty canvas → Properties → set **`Position`**.

**Position = servo pulse width in microseconds. Usable range 1000–2000:**
- 1000 = fully retracted (0 mm), 1500 = mid (15 mm), 2000 = fully extended (30 mm)
- Linear: `mm = (Position − 1000) / 1000 × 30`  (≈ 0.03 mm/unit)
- Stay within 1000–2000; the actuator clamps at its ends outside that.

Under the hood the workflow sends `EnableServos = ServoOutput2`,
`ServoMotor2Period = 20000` µs (50 Hz), and a 20 Hz-refreshed `ServoMotor2Pulse`
(the refresh is what makes `Position` live-editable — writing the value *inside* a
node instead does NOT update live, because Bonsai bakes node values at Start).

## 8. Gotchas already solved (don't re-derive these)

- **No movement but no errors** → check the **12 V barrel** is connected (§3).
- **COM port missing** → charge-only USB cable; use a data cable. A USB-C-to-A cable
  into a normal USB-A port is the most reliable.
- **Editing a value live does nothing** → only **externalized** properties update at
  runtime; that's why `Position` is externalized at the top level.
- **Servo registers accept writes but nothing happens** → almost always power (§3),
  not firmware — FW 3.3 supports servos (EnableServos reads back correctly).

## 9. Open items / possible next steps

- Actuator seems slower than 13 mm/s spec → likely **voltage droop** under load
  through the dupont jumpers/6 V supply; check voltage at the actuator *while moving*,
  use thicker/shorter leads or a stiffer supply if it's well under 6 V.
- Nice-to-have: a `Position_mm` (0–30) input that converts to pulse internally,
  with per-unit calibration constants.
- Not yet explored: scripted motion sequences, syncing the actuator to other Harp
  events, reading actuator position back.

## 10. Account-switch checklist (same machine, re-homing under Astera)

- [ ] Nothing to reinstall or rewire — Bonsai, packages, wiring, and **COM3** all
      stay as-is on this PC.
- [ ] The only real gap: the prior Claude Code **memory** lives under the personal
      account and does **not** transfer to the Astera account. **This file + `README.md`
      are the carryover** — start the new account's context by pointing it here.
- [ ] If you relocate the project folder, keep the files together (`.bonsai` ×3,
      `README.md`, `HANDOFF.md`) and update any absolute paths you may add later.
- [ ] Re-point any personal-account-specific settings/integrations to Astera as needed.

## 11. Order task (`task_order.bonsai`, `Extensions/OrderTask.cs`; branch `order-task`)

A sequence task built so that only the ORDER of two drops can solve it. The mouse drinks drop 1
on one port, then (if `Drop2Ms` > 0) drop 2 on the other port; the spout retracts for
`DelaySeconds` and comes back; the right answer is the port drunk first (`TargetRule` 0) or last (1).
Both spouts are dry at the choice. With `Drop2Ms` = 0 it is the 2AFC (one drink, go back to it).

- Settings per mouse: `mice/<ID>_order.txt`. Logs: `order_trials_<ID>_<time>.csv`, `order_licks*.csv`, `order_video*`.
- **Automatic steps:** `StepParam` + `StepValues` (e.g. `Drop2Ms`, `0,4,6,8,12,16,20`). After `StepTrials`
  answered trials at ≥ `StepUpAt` (and each side ≥ `StepMinSide`) the next value is used; below
  `StepDownAt` the previous one. Changes are saved to the mouse file and written to the control log.
- **Remote control** (so Claude can run it without clicking the window): write commands to
  `control/order_control.txt` (write a temp file, then rename). Read every second, then deleted.
  `mouse A4440`, `start`, `stop`, `finish` (stop after this trial), `set Key=Value`, `water L 20`,
  `weights 24.1 23.5`, `status`. Results: `control/order_control_log.txt`; live summary:
  `control/order_status.txt`. Editing `mice/<ID>_order.txt` while running is also picked up at the
  next trial.
- Outcomes: Correct, Wrong, Miss, FirstOnly (ReportBoth), DrinkMiss (a drop not drunk in
  `DrinkWindowSeconds`; the same trial is repeated so the leftover drop stays on the right port).
- **Defaults since 2026-12-04 = the two-drop sequence, for all mice:** drop 1 (20 ms) 0.6 s before the spout
  extends, 1 lick drinks it, drop 2 (20 ms) on the other port 0.5 s after that lick, 1 lick drinks it, retract
  1.5 s later, 0.3 s delay, then `ReportBoth` (first port pays 80 ms, then the other 40 ms; starting on the
  wrong port pays nothing; `CorrectionMs` is 0 since 2026-12-04 evening, because the correction drop paid
  the reversed sequence). `OneDropFraction` (0.33) mixes in drop-1-only trials at
  random to show whether the mouse uses the sample. Safety defaults on: rescue 6, stop after 5 misses,
  anti-bias cap 0.67. `mice\A4440_order.txt` and `A4438_order.txt` updated to match.
  `tools\order_watch\order_report.ps1` splits one-drop / two-drop trials.
- A4440 curriculum (2026-11-25): first try (drink step required, uncapped anti-bias) failed: she went right on every choice. Stage 1 is now 2AFC-like: DrinkLicks 0, CorrectionMs 20 (target still pays a small drop after a wrong choice), AntiBiasMaxP 0.67, steps off. Once she is above 75% on both sides, bring back DrinkLicks, then raise Drop2Ms in steps.
- Safety rules in the task (2026-11-25): `RescueAfterSameSide` (A4440: 6) choices in a row on one port switch
  the target to the other port until `RescueCorrect` (2) right there, at most `RescueMaxTrials` (10);
  `StopAfterMisses` (5) misses in a row finish the session. Per-lick event log `order_events_<ID>_<time>.csv`;
  Claude watches it with a per-second watcher that wakes it on 10 licks on the wrong spout, 3 wrong in a row,
  5 same-side choices, < 4/10 right, a drink miss, a guard firing, 30 s without licks, or every 2 min.

## 12. Odor sequence task (`task_odor_seq.bonsai`, `Extensions/OdorSequenceTask.cs`; branch `odor-sequence`)

Built 2026-12-11 from the odor 2AFC task. Two odors in a row from the needles; the mouse licks the
ports in the same order. Design settled with the user on 2026-12-10/11; the header of `OdorSequenceTask.cs` has the full rules.

- Timeline: odor 1 (side 1) for `OdorSeconds`, then `GapSeconds` with no odor (odor 1 end to odor 2 start),
  then odor 2 (side 2) for the same `OdorSeconds`. The spouts move in `SpoutDelaySeconds` after odor 2 ENDS
  (negative = before odor 2 ends). Since 2026-12-11 (user) they may come in BEFORE odor 2 (below `-OdorSeconds`), so for training odor 2 seems to follow the first response. It is still on a fixed timer. The earliest is odor 1 start. First choices count as soon as the spouts move. Odors are not cut when a trial ends. The easy share now has its own row in the window, because in the crowded row it was off the right edge.
- Trials: the side rule (Random / Blocks / Anti-bias) picks side 1. `EasyFraction` is the chance that
  odor 2 is on the same side (easy, LL/RR); otherwise it is on the other side (hard, LR/RL).
- Hard trials use the old sequence-task rule:
  - Side 1 first → `Reward1Ms`, then side 2 within `ItemTwoWindowSeconds` → `Reward2Ms` (Correct).
  - No side 2 in that window → FirstOnly.
  - Side 2 first → Wrong: no water, then a timeout.
- **Odor 1 / odor 2 durations apart (since 2026-12-21):** `Odor1Seconds` and `Odor2Seconds` replace `OdorSeconds` (window boxes "Odor 1 (s)" / "Odor 2 (s)"; log column `OdorSec` renamed `Odor1Sec`, new last column `Odor2Sec`). A mouse file with only the old `OdorSeconds` gives both odors that value. Why (user): shorten odor 2 so it ends before the first lick, so a fast switch can't be a reaction to odor 2 during the lick. **Spout command timed from odor 2's START (since 2026-12-21, user):** setting `SpoutAfterOdor2StartSeconds` (box "Spouts move after odor 2 STARTS (s)", negative = before odor 2 starts, never before odor 1 starts), so changing odor 2's length doesn't move the spouts. It replaces `SpoutDelaySeconds` (from odor 2's END); a mouse file with only the old key is converted on load (start-based = old + Odor2Seconds, e.g. A4438 -1.6 with 2 s odor 2 -> 0.4) and saved back in the new form. The trial log keeps `SpoutDelaySec` with its old meaning (value used, from odor 2's end) and adds `SpoutFromOdor2StartSec` (last column).
- **Timing diagram (since 2026-12-21):** under the timing boxes the window draws odor 1, gap, odor 2, the spout command and the estimated time the spouts are in reach, and the text above says how long odor 2 is off before (or still on after) the spouts reach. `SpoutReachSeconds` (box "reach (est., s)", default 0.55 s = about the earliest first licks after the spout command, A4438/A4439 2026-12-20; median first lick 0.68 s) is display only.
- **Switch-time plot (since 2026-12-21, user):** right of the trial plot, dot clouds of 1 / time to first switch per trial type (LR, LL, RL, RR; bar = median) with two-sided Mann-Whitney U (normal approx., tie-corrected) p-values for LR vs LL and RL vs RR. Time to first switch = first lick (must be on side 1) to the first lick on the other spout, any time before the next trial starts (or Stop); no switch = 0. Wrong-first trials and misses are left out. Session only (reset with the mouse ID); not written to the trial log (recompute from the licks csv). A4438 2026-12-20 offline with the same rule: median 1/t LR 1.66, LL 0 (26/47 no switch), RL 7.5, RR 2.9 /s; p 1.5e-15 and 3.5e-14.
- **Blocks at 100% easy (since 2026-12-21, user):** Blocks with EasyFraction = 1 runs plain L/R side blocks, all easy (before, any easy share cycled all four types, so 50% hard). Type cycling now only for 0 < EasyFraction < 1.
- **A4667 / A4668 moved to this task (2026-12-21):** mice\A4667_odorseq.txt / A4668_odorseq.txt made from their odor 2AFC files: same spout/Y positions, 80 ms reward, auto water (A4667 33 ms), timeout, side rule (A4667 Blocks 5/5, A4668 anti-bias 3); 100% easy, easy 2nd drop off; odor 1 + odor 2 = 1 s + 1 s same side, no gap (= their one 2 s odor), spouts at the same time after odor onset as in the 2AFC task (A4667 odor 2 start -0.5 s = 0.5 s after onset; A4668 +0.2 s = 1.2 s after onset).
- **Weekly rig readings (since 2026-12-30, user):** the first Start of each week (Monday on) asks for pressure (psi), steady-state flow (L/min, one reading) and the date the filters were last changed, and appends them to `rig_metadata.json` next to the workflow (Extensions/RigMetadata.cs; one file per rig, not in git, not copied to Drive). Skip = start without saving, asked again next Start; closing the box = don't start. Odor sequence task only.
- **Window width (2026-12-30, user):** opens at 938 px (was 1340); the timing diagram follows the window and the trial-plot legend shortens when narrow.
- **Easy second drop on/off (since 2026-12-19):** setting `EasyReward2` (window checkbox "Easy 2nd drop" on the mix row, mouse file `EasyReward2=0/1`, last log column `EasyReward2`). Default OFF (user: the second drop complicated training) → easy trials pay `Reward1Ms` once and end Correct, the pre-12-17 rule; the delay box is greyed out. ON → the two-drop rule below.
- Easy trials: side 1 → `Reward1Ms`; then (since 2026-12-17, user: one drop paid half of a hard trial) the first lick on the SAME port at least `EasyDrop2Seconds` after the rewarded lick (Harp time) → `Reward2Ms` (Correct). `EasyDrop2Seconds` is a setting (window box "Easy 2nd drop: same-port lick after (s)", mouse file, log column `EasyDrop2Sec`); default 1.5/7 s = 0.214 s (user: licks come about 1/7 s apart, so this pays the 3rd lick, not the 2nd, which on hard trials is often still on side 1). Other-port licks are ignored; no such lick within `ItemTwoWindowSeconds` → FirstOnly. First lick on the other side → Wrong; no first choice → Miss. Before 2026-12-17 easy trials paid one drop (Correct) and ended. The status line's easy stat is now "Easy first right" (Correct or FirstOnly). Auto water gives no free second drop on easy trials.
  `LicksToChoose` and `Licks2ToChoose` are licks in a row (default 1).
- `AutoWaterMs`: a free drop on side 1 at odor 1 start, and on hard trials a free drop on side 2 right after Reward 1.
  The normal rewards are still paid.
- Lick-for-water mode, `WaitPosition` and the side rules work as in the odor 2AFC task.
- Settings: `mice/<ID>_odorseq.txt`. A mouse with no file takes only its spout and Y positions from `<ID>_odor.txt`.
- Logs: `odorseq_trials_*` (sequence, both choices, odor onsets relative to the spout command, and licks per stage:
  odor 1 / gap / odor 2 / delay), `odorseq_events_*` (Harp-timed odor on/off), `odorseq_licks*`, `odorseq_video*`.
- Checked offline 2026-12-11: compiles as C# 5, and a simulated session gave the right outcome for Correct
  (hard and easy), Wrong, FirstOnly and Miss trials. Also checked in the simulation:
  - the delay clamp (first version; since 12-11, -5 s becomes the odor 1 start);
  - gap 0;
  - both auto-water drops.
- Status line, third row (2026-12-11, user): % first port right on LATE first licks, i.e. first choices made 0.2 s or more after odor 2's valve opened (`LateLickSeconds` constant). This is the readout for stepping the spout delay: A4438 at -2.5 was 89% right before 0.2 s and 57% after, and she collapsed at -2.2. Step in 0.05 s increments once late licks are at least 70% over 20 or more trials. The log column `Choice1FromOdor2Sec` is blank when the choice came before odor 2.
- Trial plot (2026-12-17, user): one row per trial type (LR, RL, LL, RR), with that type's first-port-right % at the right (whole session and its last 10; misses left out). Easy trials are the check that the mouse uses odor 1: on hard trials "lick away from odor 2" also scores, and A4438 on 2026-12-16 was about 80% on hard trials but 2/9 on easy ones (RR 0/6).
- Blocks with easy share > 0 (2026-12-17, user): blocks of one trial TYPE, MaxRepeats trials each, cycling LR/RL/LL/RR in a fresh random order every round of four (never the same type twice in a row); CorrectToSwitch still applies. The easy share value is then ignored (half the blocks are easy); the window note next to the box says so. Blocks with easy share 0 is unchanged (LR/RL side blocks). Random and Anti-bias are unchanged (side rule + per-trial easy coin flip). Status line shows "Type block XX: trial n of MaxRepeats".
- First rig sessions: A4438, 2026-12-11.

## 13. Automatic copy to Google Drive (since 2026-12-20)

`tools\SyncToDrive.ps1` copies each finished session to `G:\My Drive\behavior data\<mouse>\`: trials + events → `trials\`, the run's licks csv → `licks\`, the run's video_frames csv → `video\`, `mice\<ID>_<task>.txt` → `settings\`. No .avi. A session counts as finished once Bonsai has closed its trials, licks and video_frames files (i.e. after Stop). The licks/frames file is the same-task one with the latest start before the trials file, so a Bonsai run shared by several mice is copied to each of them. Sessions without an A#### mouse ID (noID, test) are skipped. A file is recopied only if Drive's copy is missing, a different size or older. Only sessions started on/after 2026-12-20 (`-Since`) are considered.
- Runs as the Windows scheduled task **"Harp behavior data to Google Drive"** (at logon, hidden, a pass every 2 min). Copies and problems are logged to `tools\drive_sync.log`.
- One-off pass by hand: `powershell -File tools\SyncToDrive.ps1` (add `-Since 2026-12-01` to catch older sessions). Stop it: `Stop-ScheduledTask` / `Disable-ScheduledTask "Harp behavior data to Google Drive"`.
- Drive (rig account) has ~1 GB free; the script skips a file that would leave < 50 MB.