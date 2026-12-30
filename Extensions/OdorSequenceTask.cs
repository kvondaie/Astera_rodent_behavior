// Odor sequence task for the Harp Behavior board (built from OdorTwoAfcTask, 2026-12-11).
// Two odors in a row, each from the left or right needle, while the spouts are out of reach;
// the mouse is rewarded for licking the ports in the same order as the odors.
//
// Trial timeline (design settled with the user, 2026-12-10/11):
//   PreTrial : spouts fully retracted, both odor valves on blank, wait PreTrialSeconds.
//   Odor 1   : odor from side 1's needle for Odor1Seconds.
//   Gap      : GapSeconds with no odor (measured from the END of odor 1 to the START of odor 2).
//   Odor 2   : odor from side 2's needle for Odor2Seconds (set apart from odor 1 since 2026-12-21, so odor 2
//              can be cut short to end before the spouts arrive; a mouse file with only the old
//              OdorSeconds gives both odors that value).
//   Spouts   : since 2026-12-21 (user) told to move in SpoutAfterOdor2StartSeconds after odor 2 STARTS
//              (negative = before odor 2 starts), so changing odor 2's length does not move the spouts.
//              Before that the setting was SpoutDelaySeconds, timed from odor 2's END; a mouse file with
//              only that key is converted on load (start-based = end-based + Odor2Seconds), and the log
//              still has SpoutDelaySec (= the value used, from odor 2's end) plus SpoutFromOdor2StartSec.
//              Old wording, still true of SpoutDelaySec: after odor 2 ENDS (0 = right after it, positive =
//              a delay with no odor, negative = before odor 2 ends). Below -Odor2Seconds the spouts come
//              in before odor 2 starts (training: odor 2 seems to follow the first response, but it is
//              on a fixed timer; user, 2026-12-11). Earliest = odor 1 start: anything below
//              -(Odor1Seconds + GapSeconds + Odor2Seconds) is used as that (the log's SpoutDelaySec is the value used).
//              First choices count as soon as the spouts move, even before odor 2. Odors are never cut
//              short by the trial ending; they stop when the next trial starts.
//              Spouts wait out of reach at WaitPosition (0 = fully retracted) until the command.
//              Odor 2 always runs its full duration, even if the mouse has already chosen.
//   Response : time 0 = spouts start moving in. A port is "chosen" after LicksToChoose licks in a
//              row on it (a lick on the other port restarts the count).
//     Hard trials (LR, RL), the old sequence-task rule:
//       first choice = side 1 -> Reward1Ms there. Then ItemTwoWindowSeconds to choose side 2
//                     (Licks2ToChoose licks in a row) -> Reward2Ms, ConsumeSeconds, next trial ("Correct").
//                     Window runs out -> "FirstOnly", retract, next trial.
//       first choice = side 2 -> no water, retract, TimeoutSeconds ("Wrong").
//     Easy trials (LL, RR): first choice = side 1 -> Reward1Ms there. Then (2026-12-17, user) the
//       [only with EasyReward2 on; off (default since 2026-12-19) = one drop, Correct, as before 12-17]
//       first lick on the SAME port at least EasyDrop2Seconds (default 1.5/7 s) after the rewarded lick ->
//       Reward2Ms, ConsumeSeconds ("Correct"). Other-port licks are ignored. No such lick within
//       ItemTwoWindowSeconds -> "FirstOnly". First choice = the other side -> no water, timeout ("Wrong").
//       (Before 2026-12-17 easy trials paid one drop and ended there.)
//     No first choice within ResponseWindowSeconds (from time 0) -> "Miss", same as wrong.
//   Odor is forced back to blank when the next trial starts, on Stop, and when the workflow ends.
//
// Picking a trial: the side rule (Random with max repeats / Blocks / Anti-bias, as in the odor 2AFC
//   task) picks side 1; then EasyFraction is the chance that odor 2 is on the same side (easy,
//   LL/RR) instead of the other side (hard, LR/RL). Anti-bias and blocks use the first choice
//   (side 1 right = correct, including FirstOnly).
//   Exception (2026-12-17, user): Blocks with EasyFraction > 0 runs blocks of one trial TYPE, cycling
//   LR/RL/LL/RR in a fresh random order each round (no type twice in a row), MaxRepeats trials per
//   block (CorrectToSwitch still applies). EasyFraction's value is then ignored: half the blocks are easy.
//   Blocks with EasyFraction = 0 is unchanged (side blocks, all hard). Blocks with EasyFraction = 1
//   (2026-12-21, user: A4667 starting on all-easy) = side blocks, all easy, so no hard trials.
// Auto water (AutoWaterMs > 0, training aid): a free drop on side 1's port when odor 1 starts, and on
//   hard trials a free drop on side 2's port right after Reward 1. The normal rewards still follow.
// "Lick for water" mode: no odor - spouts extend and any lick is rewarded with Reward1Ms.
//
// Hardware mapping: as OdorTwoAfcTask (L / R = the MOUSE's sides; see RigSides.cs).
//   Spout servo = DO2 (ServoMotor2), Y servo = DO3 (ServoMotor3).
// Input: ALL Behavior board messages, so the odor valve confirmations (Harp timestamps) can be logged.
// Logs: odorseq_trials_<mouse>_<time>.csv (one row per trial) and odorseq_events_... (odor on/off).
// Per-mouse settings: mice\<ID>_odorseq.txt. A mouse with no _odorseq file takes only its spout and
//   Y positions from mice\<ID>_odor.txt; everything else starts from the workflow's values.
// Body weights: mice\<ID>_weights.csv (shared with the other tasks).
//
// Written for C# 5 (Bonsai compiles this with the .NET Framework compiler).

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Windows.Forms;
using Bonsai;
using Bonsai.Harp;
using Harp.Behavior;

[Combinator]
[WorkflowElementCategory(ElementCategory.Transform)]
[Description("Odor sequence lick task (two odors, lick the ports in the same order) with a control window. Input: all Behavior board messages. Output: commands for the Behavior board.")]
public class OdorSequenceTask
{
    internal static readonly DigitalOutputs OdorLeft = RigSides.Odor(RigSides.Left);
    internal static readonly DigitalOutputs OdorRight = RigSides.Odor(RigSides.Right);

    public OdorSequenceTask()
    {
        RetractedPosition = 1650;
        ExtendedPosition = 1900;
        WaitPosition = 0;
        YPosition = 1070;
        PreTrialSeconds = 2.0;
        Odor1Seconds = 2.0;
        Odor2Seconds = 2.0;
        GapSeconds = 1.0;
        SpoutReachSeconds = 0.55;
        SpoutAfterOdor2StartSeconds = 1.5;
        ResponseWindowSeconds = 15;
        ItemTwoWindowSeconds = 5;
        ConsumeSeconds = 2.0;
        TimeoutSeconds = 2.0;
        LicksToChoose = 1;
        Licks2ToChoose = 1;
        EasyDrop2Seconds = 1.5 / 7.0;
        EasyReward2 = false;
        Reward1Ms = 80;
        Reward2Ms = 80;
        AutoWaterMs = 0;
        EasyFraction = 0.5;
        MaxRepeats = 3;
        SideSequence = TwoAfcTask.SideSequenceMode.AntiBias;
        CorrectToSwitch = 0;
        SaveVideo = true;
        TrialLogFile = "odorseq_trials.csv";
    }

    [Category("Spout")]
    [Description("Servo pulse (us) for the retracted / far spout position.")]
    public int RetractedPosition { get; set; }

    [Category("Spout")]
    [Description("Servo pulse (us) for the extended / close spout position.")]
    public int ExtendedPosition { get; set; }

    [Category("Spout")]
    [Description("Servo pulse (us) where the spouts wait during the odors. Must be out of reach. 0 = fully retracted.")]
    public int WaitPosition { get; set; }

    [Category("Spout")]
    [Description("Servo pulse (us) for the Y (medial-lateral) motor on DO3. Fixed during trials.")]
    public int YPosition { get; set; }

    [Category("Timing")]
    [Description("Seconds with the spouts retracted and no odor before odor 1.")]
    public double PreTrialSeconds { get; set; }

    [Category("Timing")]
    [Description("Seconds odor 1 is on.")]
    public double Odor1Seconds { get; set; }

    [Category("Timing")]
    [Description("Seconds odor 2 is on.")]
    public double Odor2Seconds { get; set; }

    [Category("Timing")]
    [Description("Display only (timing diagram): estimated seconds from the spout command until the spouts are in reach. Default 0.55 s = about the earliest first licks of A4438/A4439, 2026-12-20.")]
    public double SpoutReachSeconds { get; set; }

    [Category("Timing")]
    [Description("Seconds with no odor from the END of odor 1 to the START of odor 2.")]
    public double GapSeconds { get; set; }

    [Category("Timing")]
    [Description("Seconds from the START of odor 2 to the command that moves the spouts in. Negative = before odor 2 starts (never earlier than odor 1's start). Changing odor 2's length does not move the spouts.")]
    public double SpoutAfterOdor2StartSeconds { get; set; }

    [Category("Timing")]
    [Description("Seconds the mouse has to make the first choice once the spouts start coming in.")]
    public double ResponseWindowSeconds { get; set; }

    [Category("Timing")]
    [Description("Hard trials: seconds after Reward 1 to choose the second port.")]
    public double ItemTwoWindowSeconds { get; set; }

    [Category("Timing")]
    [Description("Seconds to drink after a correct trial.")]
    public double ConsumeSeconds { get; set; }

    [Category("Timing")]
    [Description("Seconds of timeout after a wrong first choice or a miss.")]
    public double TimeoutSeconds { get; set; }

    [Category("Choice")]
    [Description("Licks in a row on one port that make the first choice.")]
    public int LicksToChoose { get; set; }

    [Category("Choice")]
    [Description("Hard trials: licks in a row on the second port that pay Reward 2.")]
    public int Licks2ToChoose { get; set; }

    [Category("Choice")]
    [Description("Easy trials: the first lick on the same port at least this long (s) after the drop-1 lick pays Reward 2. Licks come about 1/7 s apart; default 1.5/7 s.")]
    public double EasyDrop2Seconds { get; set; }

    [Category("Choice")]
    [Description("Easy trials: pay a second drop (see EasyDrop2Seconds). Off = one drop and the trial ends Correct (the rule before 2026-12-17).")]
    public bool EasyReward2 { get; set; }

    [Category("Reward")]
    [Description("Valve open time (ms) after a correct first choice (scaled per port by rig_valves.txt).")]
    public int Reward1Ms { get; set; }

    [Category("Reward")]
    [Description("Valve open time (ms) after a correct second choice on hard trials.")]
    public int Reward2Ms { get; set; }

    [Category("Reward")]
    [Description("Auto water (ms, 0 = off): a free drop on side 1's port at odor 1 start, and on hard trials on side 2's port right after Reward 1.")]
    public int AutoWaterMs { get; set; }

    [Category("Trials")]
    [Description("Share of easy trials (0..1): odor 2 on the same side as odor 1 (LL/RR). The rest are hard (LR/RL).")]
    public double EasyFraction { get; set; }

    [Category("Trials")]
    [Description("Most trials in a row with the same odor 1 side.")]
    public int MaxRepeats { get; set; }

    [Category("Trials")]
    [Description("Picks odor 1's side. Random: coin flip, max MaxRepeats in a row. Blocks: blocks of MaxRepeats. AntiBias: Autocage-style, see TwoAfcTask.")]
    public TwoAfcTask.SideSequenceMode SideSequence { get; set; }

    [Category("Trials")]
    [Description("Blocks mode only. 0 = blocks of exactly MaxRepeats trials. N > 0 = a block lasts at least MaxRepeats trials AND until N correct first choices.")]
    public int CorrectToSwitch { get; set; }

    [Category("Logging")]
    [Description("Starting state of the 'Save video' box (per rig).")]
    public bool SaveVideo { get; set; }

    [Category("Logging")]
    [Description("Trial log file. Mouse ID and a timestamp are added to the name. The odor event log goes next to it.")]
    public string TrialLogFile { get; set; }

    public IObservable<HarpMessage> Process(IObservable<HarpMessage> source)
    {
        return Observable.Create<HarpMessage>(observer =>
        {
            var session = new Session(this, observer);
            var subscription = source.Subscribe(session.OnMessage, observer.OnError);
            session.OpenWindow();
            return new CompositeDisposable(subscription, session);
        });
    }

    internal const int OutcomeCorrect = 0, OutcomeWrong = 1, OutcomeMiss = 2, OutcomeFirstOnly = 3;

    internal struct TrialResult
    {
        public int Trial;
        public int Side;      // side 1 (0 = L, 1 = R), or the licked side in lick-for-water; -1 = none
        public int Outcome;   // OutcomeCorrect / Wrong / Miss / FirstOnly
        public bool Easy;
        public int Seq;       // trial type: 0 = LR, 1 = RL, 2 = LL, 3 = RR; -1 = lick-for-water
    }

    internal class Session : IDisposable
    {
        const int Left = 0;
        const int Right = 1;
        static readonly string[] SideNames = { "L", "R" };

        readonly OdorSequenceTask p;
        readonly IObserver<HarpMessage> output;
        readonly object gate = new object();
        readonly SerialDisposable timer = new SerialDisposable();
        readonly Random random = new Random();
        StreamWriter log, eventLog;
        string logMouse;
        string mouseId = "";
        readonly List<TrialResult> results = new List<TrialResult>();
        readonly List<int> histSides = new List<int>(), histOutcomes = new List<int>();
        double sidePLeft = double.NaN;
        string sideReason = "";
        TaskWindow window;

        string state = "Waiting for board";
        bool boardReady;
        bool running;
        int token;
        bool disposed;
        int trial;
        int side1 = -1, side2 = -1;
        bool easy;
        DateTime responseStart, reward1Time;
        DigitalInputs previous;
        bool havePrevious;
        int nCorrect, nFirstOnly, nWrong, nMiss;
        int nEasy, nEasyCorrect, nHard, nHardCorrect, nHardFirstRight;
        int licksL, licksR;
        bool spoutExtended;
        int lastSide = -1, runLength, blockCorrect;
        int blockType = -1, typeRun;                       // trial-type blocks (Blocks with 0 < EasyFraction < 1)
        readonly List<int> typeBag = new List<int>();
        string lastTrialText = "";

        // Late first choices (user, 2026-12-11): first choice made LateLickSeconds or more after odor 2's
        // valve opened. On these trials odor 2 is probably at the nose, so they show whether the mouse
        // holds odor 1 in mind (A4438 at -2.5: 89% right before 0.2 s, 57% after).
        const double LateLickSeconds = 0.2;
        readonly List<bool> lateRight = new List<bool>();
        // Time to first switch (2026-12-21, user): from the first lick (on side 1) to the first lick on the
        // other spout, any time until the next trial starts; plotted as 1/time, 0 = no switch. Trials whose
        // first lick is on the wrong side, and misses, are left out. Index = trial type 0 LR, 1 RL, 2 LL, 3 RR.
        readonly List<double>[] switchRates = { new List<double>(), new List<double>(), new List<double>(), new List<double>() };
        bool swActive;
        int swSeq, swSide1, swFirstPort = -1;
        double swFirstHarp = double.NaN;
        double trialChoice1FromOdor2 = double.NaN;

        // Choice state.
        int runPort = -1, runCount;
        int choice1 = -1, choice2 = -1;
        double rt1 = double.NaN, rt2 = double.NaN, harp1 = double.NaN, harp2 = double.NaN;
        int respLicksL, respLicksR;

        // Licks with the spouts out of reach, per stage: 0 = odor 1, 1 = gap, 2 = odor 2, 3 = delay.
        const int StageNone = -1, StageOdor1 = 0, StageGap = 1, StageOdor2 = 2, StageDelay = 3;
        int stage = StageNone;
        readonly int[] waitLicksL = new int[4], waitLicksR = new int[4];

        // Odor valves: what we last commanded, and what the board last confirmed (for the event log).
        bool odorOnL, odorOnR;
        bool confirmedL, confirmedR;
        DateTime odor1OnPc, odor2OnPc;
        bool odor1Started, odor2Started;
        double trialOdor1Sec, trialOdor2Sec, trialGapSec, trialDelaySec, trialSpoutAfterOdor1Sec;
        int trialAuto1Ms, trialAuto2Ms;
        readonly SerialDisposable odorTimer = new SerialDisposable();
        int odorToken;
        int odorEventTrial;

        public const int ModeOdorSeq = 0;
        public const int ModeLickForWater = 1;
        public static readonly string[] ModeNames = { "OdorSequence", "LickForWater" };
        int mode = ModeOdorSeq;
        int trialMode = ModeOdorSeq;

        const int PhaseOther = 0, PhaseWait = 1, PhaseItem1 = 2, PhaseItem2 = 3;
        int phase = PhaseOther;

        // Workflow values at startup = defaults for new mice and for settings a mouse file lacks.
        readonly int dRetracted, dExtended, dWait, dY, dR1, dR2, dAuto, dLicks1, dLicks2, dMaxRepeats, dCorrectToSwitch;
        readonly double dPreTrial, dOdor1, dOdor2, dReach, dGap, dDelay, dResponse, dItem2, dConsume, dTimeout, dEasy, dEasyDrop2;
        readonly TwoAfcTask.SideSequenceMode dSideSequence;
        readonly bool dEasyReward2;

        public Session(OdorSequenceTask parameters, IObserver<HarpMessage> observer)
        {
            p = parameters;
            output = observer;
            dRetracted = p.RetractedPosition; dExtended = p.ExtendedPosition; dWait = p.WaitPosition; dY = p.YPosition;
            dR1 = p.Reward1Ms; dR2 = p.Reward2Ms; dAuto = p.AutoWaterMs; dLicks1 = p.LicksToChoose; dLicks2 = p.Licks2ToChoose;
            dMaxRepeats = p.MaxRepeats; dCorrectToSwitch = p.CorrectToSwitch;
            dPreTrial = p.PreTrialSeconds; dOdor1 = p.Odor1Seconds; dOdor2 = p.Odor2Seconds; dReach = p.SpoutReachSeconds; dGap = p.GapSeconds; dDelay = p.SpoutAfterOdor2StartSeconds;
            dResponse = p.ResponseWindowSeconds; dItem2 = p.ItemTwoWindowSeconds; dConsume = p.ConsumeSeconds; dTimeout = p.TimeoutSeconds;
            dEasy = p.EasyFraction; dEasyDrop2 = p.EasyDrop2Seconds; dEasyReward2 = p.EasyReward2;
            dSideSequence = p.SideSequence;
            TwoAfcTask.SaveVideoNow = p.SaveVideo;
        }

        void ApplyDefaults()
        {
            p.RetractedPosition = dRetracted; p.ExtendedPosition = dExtended; p.WaitPosition = dWait; p.YPosition = dY;
            p.Reward1Ms = dR1; p.Reward2Ms = dR2; p.AutoWaterMs = dAuto; p.LicksToChoose = dLicks1; p.Licks2ToChoose = dLicks2;
            p.EasyDrop2Seconds = dEasyDrop2; p.EasyReward2 = dEasyReward2;
            p.MaxRepeats = dMaxRepeats; p.CorrectToSwitch = dCorrectToSwitch;
            p.PreTrialSeconds = dPreTrial; p.Odor1Seconds = dOdor1; p.Odor2Seconds = dOdor2; p.SpoutReachSeconds = dReach; p.GapSeconds = dGap; p.SpoutAfterOdor2StartSeconds = dDelay;
            p.ResponseWindowSeconds = dResponse; p.ItemTwoWindowSeconds = dItem2; p.ConsumeSeconds = dConsume; p.TimeoutSeconds = dTimeout;
            p.EasyFraction = dEasy;
            p.SideSequence = dSideSequence;
            mode = ModeOdorSeq;
        }

        // ---- Properties for the window ----

        public int Mode { get { lock (gate) return mode; } }
        public bool IsRunning { get { lock (gate) return running; } }
        public bool SaveVideo { get { return TwoAfcTask.SaveVideoNow; } }
        public OdorSequenceTask P { get { return p; } }
        public bool OdorOnL { get { lock (gate) return odorOnL; } }
        public bool OdorOnR { get { lock (gate) return odorOnR; } }

        int EffectiveWaitPosition { get { return p.WaitPosition > 0 ? p.WaitPosition : p.RetractedPosition; } }

        // ---- Settings from the window ----

        public void SetMode(int m)
        {
            lock (gate)
            {
                if (disposed || m < 0 || m >= ModeNames.Length) return;
                mode = m;
                SaveSettings();
            }
        }

        public void SetSaveVideo(bool on)
        {
            lock (gate) { if (!disposed) TwoAfcTask.SaveVideoNow = on; }
        }

        // Odor, gap and spout timing are fixed when a trial's timeline starts, so they apply from the
        // next trial; the others apply from the next phase that uses them.
        public void SetTiming(double preTrial, double odor1, double odor2, double gap, double spoutAfterOdor2Start, double reach, double response,
                              double item2, double consume, double timeout)
        {
            lock (gate)
            {
                if (disposed) return;
                p.PreTrialSeconds = preTrial;
                p.Odor1Seconds = odor1;
                p.Odor2Seconds = odor2;
                p.SpoutReachSeconds = Math.Max(0, reach);
                p.GapSeconds = gap;
                p.SpoutAfterOdor2StartSeconds = spoutAfterOdor2Start;
                p.ResponseWindowSeconds = response;
                p.ItemTwoWindowSeconds = item2;
                p.ConsumeSeconds = consume;
                p.TimeoutSeconds = timeout;
                SaveSettings();
                UpdateWindow();
            }
        }

        public void SetChoice(int licks1, int licks2, double easyFraction, double easyDrop2Seconds, bool easyReward2)
        {
            lock (gate)
            {
                if (disposed) return;
                p.LicksToChoose = Math.Max(1, licks1);
                p.Licks2ToChoose = Math.Max(1, licks2);
                p.EasyFraction = Math.Max(0, Math.Min(1, easyFraction));
                p.EasyDrop2Seconds = Math.Max(0, easyDrop2Seconds);
                p.EasyReward2 = easyReward2;
                SaveSettings();
                UpdateWindow();
            }
        }

        public void SetSideRules(int sequence, int maxRepeats, int correctToSwitch)
        {
            lock (gate)
            {
                if (disposed) return;
                p.SideSequence = sequence == 1 ? TwoAfcTask.SideSequenceMode.Blocks
                               : sequence == 2 ? TwoAfcTask.SideSequenceMode.AntiBias
                               : TwoAfcTask.SideSequenceMode.Random;
                p.MaxRepeats = Math.Max(1, maxRepeats);
                p.CorrectToSwitch = Math.Max(0, correctToSwitch);
                SaveSettings();
                UpdateWindow();
            }
        }

        public void SetRewards(int reward1, int reward2, int auto)
        {
            lock (gate)
            {
                if (disposed) return;
                p.Reward1Ms = Math.Max(0, reward1);
                p.Reward2Ms = Math.Max(0, reward2);
                p.AutoWaterMs = Math.Max(0, auto);
                SaveSettings();
            }
        }

        public void SetPositions(int retracted, int extended, int wait)
        {
            lock (gate)
            {
                if (disposed) return;
                bool rChanged = retracted != p.RetractedPosition;
                bool eChanged = extended != p.ExtendedPosition;
                bool wChanged = wait != p.WaitPosition;
                p.RetractedPosition = retracted;
                p.ExtendedPosition = extended;
                p.WaitPosition = wait;
                SaveSettings();
                if (!boardReady) return;
                if (phase == PhaseWait) { if (wChanged || rChanged) ToWait(); }
                else if (spoutExtended && eChanged) Extend();
                else if (!spoutExtended && rChanged) Retract();
            }
        }

        public void SetY(int y)
        {
            lock (gate)
            {
                if (disposed) return;
                p.YPosition = y;
                SaveSettings();
                MoveYOnly();
            }
        }

        public void GoY()
        {
            lock (gate) { if (!disposed) MoveYOnly(); }
        }

        bool yEnabled;

        void MoveYOnly()
        {
            if (!boardReady && !yEnabled)
            {
                Send(EnableServos.FromPayload(MessageType.Write, ServoOutputs.ServoOutput3));
                Send(ServoMotor3Period.FromPayload(MessageType.Write, 20000));
                yEnabled = true;
            }
            MoveY();
        }

        // ---- Mouse and per-mouse settings (mice\<id>_odorseq.txt) ----

        static string SafeId(string id)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) id = id.Replace(c, '_');
            return id;
        }

        static string SettingsPath(string id, string suffix)
        {
            return Path.Combine(Path.GetFullPath("mice"), SafeId(id) + suffix);
        }

        public bool SetMouse(string id)
        {
            lock (gate)
            {
                if (disposed || running) return false;
                id = (id ?? "").Trim();
                if (id == mouseId) return true;
                mouseId = id;
                trial = 0; nCorrect = nFirstOnly = nWrong = nMiss = 0; licksL = licksR = 0;
                nEasy = nEasyCorrect = nHard = nHardCorrect = nHardFirstRight = 0;
                lastSide = -1; runLength = 0; blockCorrect = 0; lastTrialText = "";
                blockType = -1; typeRun = 0; typeBag.Clear();
                results.Clear();
                histSides.Clear(); histOutcomes.Clear();
                lateRight.Clear();
                foreach (var l in switchRates) l.Clear();
                swActive = false;
                if (id.Length > 0)
                {
                    ApplyDefaults();
                    var path = SettingsPath(id, "_odorseq.txt");
                    if (File.Exists(path)) LoadSettings(path, false);
                    else
                    {
                        // New to this task: take only the spout and Y positions from the odor 2AFC file.
                        var odorPath = SettingsPath(id, "_odor.txt");
                        if (File.Exists(odorPath)) LoadSettings(odorPath, true);
                    }
                    SaveSettings();
                }
                LoadWeights();
                if (boardReady) { Retract(); MoveY(); }
                UpdateWindow();
                return true;
            }
        }

        void LoadSettings(string path, bool positionsOnly)
        {
            double legacyDelay = double.NaN;   // SpoutDelaySeconds (from odor 2's END), files before 2026-12-21
            bool haveStartBased = false;
            foreach (var line in File.ReadAllLines(path))
            {
                var hash = line.IndexOf('#');
                var text = hash >= 0 ? line.Substring(0, hash) : line;
                var kv = text.Split(new[] { '=' }, 2);
                double d;
                if (kv.Length != 2 || !double.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) continue;
                int v = (int)Math.Round(d);
                var key = kv[0].Trim();
                switch (key)
                {
                    case "RetractedPosition": p.RetractedPosition = v; continue;
                    case "ExtendedPosition": p.ExtendedPosition = v; continue;
                    case "WaitPosition": if (v == 0 || (v >= 1000 && v <= 2000)) p.WaitPosition = v; continue;
                    case "YPosition": if (v >= 1000 && v <= 2000) p.YPosition = v; continue;
                }
                if (positionsOnly) continue;
                switch (key)
                {
                    case "Reward1Ms": if (v >= 0) p.Reward1Ms = v; break;
                    case "Reward2Ms": if (v >= 0) p.Reward2Ms = v; break;
                    case "AutoWaterMs": if (v >= 0) p.AutoWaterMs = v; break;
                    case "LicksToChoose": if (v >= 1) p.LicksToChoose = v; break;
                    case "Licks2ToChoose": if (v >= 1) p.Licks2ToChoose = v; break;
                    case "EasyFraction": if (d >= 0 && d <= 1) p.EasyFraction = d; break;
                    case "EasyDrop2Seconds": if (d >= 0) p.EasyDrop2Seconds = d; break;
                    case "EasyReward2": if (v == 0 || v == 1) p.EasyReward2 = v == 1; break;
                    case "Mode": if (v >= 0 && v < ModeNames.Length) mode = v; break;
                    case "PreTrialSeconds": if (d >= 0) p.PreTrialSeconds = d; break;
                    case "OdorSeconds": if (d >= 0) p.Odor1Seconds = p.Odor2Seconds = d; break;   // before 2026-12-21: one value for both odors
                    case "Odor1Seconds": if (d >= 0) p.Odor1Seconds = d; break;
                    case "Odor2Seconds": if (d >= 0) p.Odor2Seconds = d; break;
                    case "SpoutReachSeconds": if (d >= 0) p.SpoutReachSeconds = d; break;
                    case "GapSeconds": if (d >= 0) p.GapSeconds = d; break;
                    case "SpoutDelaySeconds": legacyDelay = d; break;
                    case "SpoutAfterOdor2StartSeconds": p.SpoutAfterOdor2StartSeconds = d; haveStartBased = true; break;
                    case "ResponseWindowSeconds": if (d >= 0) p.ResponseWindowSeconds = d; break;
                    case "ItemTwoWindowSeconds": if (d >= 0) p.ItemTwoWindowSeconds = d; break;
                    case "ConsumeSeconds": if (d >= 0) p.ConsumeSeconds = d; break;
                    case "TimeoutSeconds": if (d >= 0) p.TimeoutSeconds = d; break;
                    case "MaxRepeats": if (v >= 1) p.MaxRepeats = v; break;
                    case "SideSequence": if (v >= 0 && v <= 2) p.SideSequence = (TwoAfcTask.SideSequenceMode)v; break;
                    case "CorrectToSwitch": if (v >= 0) p.CorrectToSwitch = v; break;
                }
            }
            // Same spout timing as before the change: from odor 2's end -> from its start.
            if (!positionsOnly && !haveStartBased && !double.IsNaN(legacyDelay))
                p.SpoutAfterOdor2StartSeconds = legacyDelay + p.Odor2Seconds;
        }

        void SaveSettings()
        {
            if (mouseId.Length == 0) return;
            var ci = CultureInfo.InvariantCulture;
            try
            {
                var path = SettingsPath(mouseId, "_odorseq.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllLines(path, new[]
                {
                    "# odor sequence settings (task_odor_seq.bonsai)",
                    "RetractedPosition=" + p.RetractedPosition.ToString(ci),
                    "ExtendedPosition=" + p.ExtendedPosition.ToString(ci),
                    "WaitPosition=" + p.WaitPosition.ToString(ci) + "   # spouts during the odors; 0 = fully retracted",
                    "YPosition=" + p.YPosition.ToString(ci) + "   # medial-lateral motor (DO3)",
                    "Reward1Ms=" + p.Reward1Ms.ToString(ci) + "   # correct first choice",
                    "Reward2Ms=" + p.Reward2Ms.ToString(ci) + "   # correct second choice (hard trials)",
                    "AutoWaterMs=" + p.AutoWaterMs.ToString(ci) + "   # free drops: side 1 at odor 1 start, side 2 after reward 1; 0 = off",
                    "LicksToChoose=" + p.LicksToChoose.ToString(ci) + "   # licks in a row that make the first choice",
                    "Licks2ToChoose=" + p.Licks2ToChoose.ToString(ci) + "   # licks in a row on the second port that pay reward 2",
                    "EasyFraction=" + p.EasyFraction.ToString(ci) + "   # share of easy trials (LL/RR); the rest are LR/RL",
                    "EasyDrop2Seconds=" + p.EasyDrop2Seconds.ToString(ci) + "   # easy trials: a same-port lick this long (s) after drop 1 pays drop 2",
                    "EasyReward2=" + (p.EasyReward2 ? "1" : "0") + "   # easy trials: 1 = second drop on, 0 = one drop only",
                    "Mode=" + mode.ToString(ci) + "   # 0 = odor sequence, 1 = lick for water",
                    "PreTrialSeconds=" + p.PreTrialSeconds.ToString(ci),
                    "Odor1Seconds=" + p.Odor1Seconds.ToString(ci),
                    "Odor2Seconds=" + p.Odor2Seconds.ToString(ci),
                    "GapSeconds=" + p.GapSeconds.ToString(ci) + "   # odor 1 end -> odor 2 start",
                    "SpoutAfterOdor2StartSeconds=" + p.SpoutAfterOdor2StartSeconds.ToString(ci) + "   # odor 2 START -> spouts told to move in; negative = before odor 2 starts",
                    "SpoutReachSeconds=" + p.SpoutReachSeconds.ToString(ci) + "   # timing diagram only: est. spout command -> in reach",
                    "ResponseWindowSeconds=" + p.ResponseWindowSeconds.ToString(ci),
                    "ItemTwoWindowSeconds=" + p.ItemTwoWindowSeconds.ToString(ci) + "   # after reward 1, time to choose the second port",
                    "ConsumeSeconds=" + p.ConsumeSeconds.ToString(ci),
                    "TimeoutSeconds=" + p.TimeoutSeconds.ToString(ci),
                    "MaxRepeats=" + p.MaxRepeats.ToString(ci),
                    "SideSequence=" + ((int)p.SideSequence).ToString(ci) + "   # odor 1 side: 0 = random, 1 = blocks, 2 = anti-bias",
                    "CorrectToSwitch=" + p.CorrectToSwitch.ToString(ci) + "   # blocks only; 0 = off"
                });
            }
            catch (IOException) { }
        }

        // ---- Body weights (mice\<id>_weights.csv, shared with the other tasks) ----

        double weightBefore = double.NaN, weightAfter = double.NaN;
        string lastWeightText = "";
        public double WeightBefore { get { lock (gate) return weightBefore; } }
        public double WeightAfter { get { lock (gate) return weightAfter; } }
        public string LastWeightText { get { lock (gate) return lastWeightText; } }
        const string WeightsHeader = "Date,BeforeG,AfterG,ChangeG,Updated";

        static string WeightsPath(string id)
        {
            return Path.Combine(Path.GetFullPath("mice"), SafeId(id) + "_weights.csv");
        }

        void LoadWeights()
        {
            weightBefore = weightAfter = double.NaN;
            lastWeightText = "";
            if (mouseId.Length == 0) return;
            var path = WeightsPath(mouseId);
            if (!File.Exists(path)) { lastWeightText = "no earlier weights"; return; }
            var today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            foreach (var line in File.ReadAllLines(path))
            {
                var f = line.Split(',');
                if (f.Length < 3 || f[0] == "Date") continue;
                if (f[0] == today) { weightBefore = ParseWeight(f[1]); weightAfter = ParseWeight(f[2]); }
                else if (string.CompareOrdinal(f[0], today) < 0)
                    lastWeightText = "last: " + f[0] + "  before " + (f[1].Length > 0 ? f[1] : "-") + " g, after " + (f[2].Length > 0 ? f[2] : "-") + " g";
            }
            if (lastWeightText.Length == 0) lastWeightText = "no earlier weights";
        }

        static double ParseWeight(string s)
        {
            double d;
            return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) && d > 0 ? d : double.NaN;
        }

        public void SetWeights(double before, double after)
        {
            lock (gate)
            {
                if (disposed || mouseId.Length == 0) return;
                weightBefore = before;
                weightAfter = after;
                try
                {
                    var ci = CultureInfo.InvariantCulture;
                    var path = WeightsPath(mouseId);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var lines = new List<string>(File.Exists(path) ? File.ReadAllLines(path) : new string[0]);
                    if (lines.Count == 0 || lines[0] != WeightsHeader) lines.Insert(0, WeightsHeader);
                    var today = DateTime.Now.ToString("yyyy-MM-dd", ci);
                    var row = string.Join(",", new[]
                    {
                        today,
                        double.IsNaN(before) ? "" : before.ToString("0.0#", ci),
                        double.IsNaN(after) ? "" : after.ToString("0.0#", ci),
                        double.IsNaN(before) || double.IsNaN(after) ? "" : (after - before).ToString("0.0#", ci),
                        DateTime.Now.ToString("HH:mm", ci)
                    });
                    int i = lines.FindIndex(l => l.StartsWith(today + ","));
                    if (i >= 0) lines[i] = row; else lines.Add(row);
                    File.WriteAllLines(path, lines);
                }
                catch (IOException) { }
            }
        }

        // ---- Logs ----

        void EnsureLog()
        {
            var id = mouseId.Length > 0 ? mouseId : "noID";
            if (log != null && logMouse == id) return;
            if (log != null) log.Dispose();
            if (eventLog != null) eventLog.Dispose();
            var name = string.IsNullOrEmpty(p.TrialLogFile) ? "odorseq_trials.csv" : p.TrialLogFile;
            var full = Path.GetFullPath(name);
            var dir = Path.GetDirectoryName(full);
            var stamp = "_" + SafeId(id) + DateTime.Now.ToString("_yyyy-MM-dd_HH-mm-ss");
            log = new StreamWriter(Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + stamp + Path.GetExtension(name)));
            // Times (s) are relative to the spouts starting to move in (= response start) unless named
            // otherwise. Exact odor on/off times (Harp clock) are in odorseq_events_*.csv.
            log.WriteLine("Trial,MouseID,Mode,Sequence,Odor1Side,Odor2Side,Easy,Choice1,Choice2,Outcome,"
                + "Choice1Sec,Choice2AfterReward1Sec,Choice1HarpSeconds,Choice2HarpSeconds,TrialEnd,"
                + "PreTrialSec,Odor1Sec,GapSec,SpoutDelaySec,Odor1OnsetSec,Odor2OnsetSec,Odor2EndSec,Odor1OnPc,"
                + "ResponseSec,ItemTwoWindowSec,ConsumeSec,TimeoutSec,Reward1Ms,Reward2Ms,AutoWater1Ms,AutoWater2Ms,"
                + "LicksToChoose,Licks2ToChoose,EasyFraction,RetractedPos,ExtendedPos,WaitPos,YPos,"
                + "SideSequence,MaxRepeats,CorrectToSwitch,AntiBiasPLeft,SideRule,"
                + "Odor1LicksL,Odor1LicksR,GapLicksL,GapLicksR,Odor2LicksL,Odor2LicksR,DelayLicksL,DelayLicksR,"
                + "ResponseLicksL,ResponseLicksR,SaveVideo,ValveScaleL,ValveScaleR,Sides,Choice1FromOdor2Sec,EasyDrop2Sec,EasyReward2,Odor2Sec,SpoutFromOdor2StartSec");
            log.Flush();
            eventLog = new StreamWriter(Path.Combine(dir, "odorseq_events" + stamp + ".csv"));
            eventLog.WriteLine("HarpSeconds,Trial,Valve,State,PcTime");
            eventLog.Flush();
            logMouse = id;
        }

        void WriteTrial(string outcome)
        {
            if (log == null) return;
            var ci = CultureInfo.InvariantCulture;
            bool o = trialMode == ModeOdorSeq;
            // Odor onsets relative to the spout command (negative = before it).
            double onset1 = -trialSpoutAfterOdor1Sec;
            double onset2 = onset1 + trialOdor1Sec + trialGapSec;
            Func<double, string, string> num = (x, f) => double.IsNaN(x) ? "" : x.ToString(f, ci);
            log.WriteLine(string.Join(",", new[]
            {
                trial.ToString(ci),
                logMouse,
                ModeNames[trialMode],
                o ? SideNames[side1] + SideNames[side2] : "",
                o ? SideNames[side1] : "",
                o ? SideNames[side2] : "",
                o ? (easy ? "1" : "0") : "",
                choice1 < 0 ? "None" : SideNames[choice1],
                choice2 < 0 ? "" : SideNames[choice2],
                outcome,
                num(rt1, "0.000"),
                num(rt2, "0.000"),
                num(harp1, "0.000000"),
                num(harp2, "0.000000"),
                DateTime.Now.ToString("HH:mm:ss.fff", ci),
                p.PreTrialSeconds.ToString("0.###", ci),
                o ? trialOdor1Sec.ToString("0.###", ci) : "",
                o ? trialGapSec.ToString("0.###", ci) : "",
                o ? trialDelaySec.ToString("0.###", ci) : "",
                o ? onset1.ToString("0.###", ci) : "",
                o ? onset2.ToString("0.###", ci) : "",
                o ? (onset2 + trialOdor2Sec).ToString("0.###", ci) : "",
                o && odor1Started ? odor1OnPc.ToString("HH:mm:ss.fff", ci) : "",
                p.ResponseWindowSeconds.ToString("0.###", ci),
                p.ItemTwoWindowSeconds.ToString("0.###", ci),
                p.ConsumeSeconds.ToString("0.###", ci),
                p.TimeoutSeconds.ToString("0.###", ci),
                p.Reward1Ms.ToString(ci),
                p.Reward2Ms.ToString(ci),
                trialAuto1Ms.ToString(ci),
                trialAuto2Ms.ToString(ci),
                p.LicksToChoose.ToString(ci),
                p.Licks2ToChoose.ToString(ci),
                p.EasyFraction.ToString("0.###", ci),
                p.RetractedPosition.ToString(ci),
                p.ExtendedPosition.ToString(ci),
                EffectiveWaitPosition.ToString(ci),
                p.YPosition.ToString(ci),
                p.SideSequence.ToString(),
                p.MaxRepeats.ToString(ci),
                p.CorrectToSwitch.ToString(ci),
                double.IsNaN(sidePLeft) ? "" : sidePLeft.ToString("0.000", ci),
                sideReason,
                o ? waitLicksL[StageOdor1].ToString(ci) : "",
                o ? waitLicksR[StageOdor1].ToString(ci) : "",
                o ? waitLicksL[StageGap].ToString(ci) : "",
                o ? waitLicksR[StageGap].ToString(ci) : "",
                o ? waitLicksL[StageOdor2].ToString(ci) : "",
                o ? waitLicksR[StageOdor2].ToString(ci) : "",
                o ? waitLicksL[StageDelay].ToString(ci) : "",
                o ? waitLicksR[StageDelay].ToString(ci) : "",
                respLicksL.ToString(ci),
                respLicksR.ToString(ci),
                TwoAfcTask.SaveVideoNow ? "1" : "0",
                RigValves.Scale(0).ToString("0.###", ci),
                RigValves.Scale(1).ToString("0.###", ci),
                RigSides.Convention,
                num(trialChoice1FromOdor2, "0.000"),   // PC clock, valve command to choice; blank if before odor 2
                p.EasyDrop2Seconds.ToString("0.###", ci),
                p.EasyReward2 ? "1" : "0",
                o ? trialOdor2Sec.ToString("0.###", ci) : "",
                o ? (trialDelaySec + trialOdor2Sec).ToString("0.###", ci) : ""
            }));
            log.Flush();
        }

        // ---- Board ----

        public void OpenWindow()
        {
            var w = TaskWindow.Open(this);
            lock (gate)
            {
                window = w;
                UpdateWindow();
            }
        }

        void InitBoard()
        {
            boardReady = true;
            Send(EnableServos.FromPayload(MessageType.Write, ServoOutputs.ServoOutput2 | ServoOutputs.ServoOutput3));
            Send(ServoMotor2Period.FromPayload(MessageType.Write, 20000));
            Send(ServoMotor3Period.FromPayload(MessageType.Write, 20000));
            // Only the water valves auto-shut; the odor lines stay as set until cleared.
            Send(OutputPulseEnable.FromPayload(MessageType.Write, DigitalOutputs.SupplyPort0 | DigitalOutputs.SupplyPort1));
            OdorOff(true);
            Retract();
            MoveY();
        }

        public void OnMessage(HarpMessage message)
        {
            int address = message.Address;
            if (address != DigitalInputState.Address && address != OutputSet.Address && address != OutputClear.Address)
            {
                if (!boardReady) lock (gate) { if (!disposed && !boardReady) { InitBoard(); UpdateWindow(); } }
                return;
            }
            if (message.Error) return;
            lock (gate)
            {
                if (disposed) return;
                if (address == DigitalInputState.Address)
                {
                    if (message.MessageType == MessageType.Write) return;
                    OnInput(DigitalInputState.GetTimestampedPayload(message));
                }
                else if (message.MessageType == MessageType.Write)
                {
                    var t = OutputSet.GetTimestampedPayload(message);   // same U16 layout for OutputClear
                    bool on = address == OutputSet.Address;
                    if ((t.Value & OdorLeft) != 0 && confirmedL != on) { confirmedL = on; LogOdorEvent(t.Seconds, "L", on); }
                    if ((t.Value & OdorRight) != 0 && confirmedR != on) { confirmedR = on; LogOdorEvent(t.Seconds, "R", on); }
                }
            }
        }

        void LogOdorEvent(double harpSeconds, string valve, bool on)
        {
            if (eventLog == null) return;
            var ci = CultureInfo.InvariantCulture;
            eventLog.WriteLine(string.Join(",", new[]
            {
                harpSeconds.ToString("0.000000", ci), odorEventTrial.ToString(ci), valve, on ? "odor" : "blank",
                DateTime.Now.ToString("HH:mm:ss.fff", ci)
            }));
            eventLog.Flush();
        }

        void OnInput(Timestamped<DigitalInputs> input)
        {
            var current = input.Value;
            if (!boardReady) { InitBoard(); }
            if (!havePrevious) { previous = current; havePrevious = true; UpdateWindow(); return; }
            var onsets = current & ~previous;
            previous = current;
            bool lickL = (onsets & RigSides.Lick(RigSides.Left)) != 0;
            bool lickR = (onsets & RigSides.Lick(RigSides.Right)) != 0;
            if (!lickL && !lickR) return;
            if (lickL) licksL++;
            if (lickR) licksR++;
            if (running && phase == PhaseWait && stage >= 0)
            {
                if (lickL) waitLicksL[stage]++;
                if (lickR) waitLicksR[stage]++;
            }
            if (swActive)
            {
                if (lickL) TrackSwitch(Left, input.Seconds);
                if (lickR) TrackSwitch(Right, input.Seconds);
            }
            UpdateWindow();
            if (!running || (phase != PhaseItem1 && phase != PhaseItem2)) return;
            if (lickL) { respLicksL++; Lick(Left, input.Seconds); }
            if (running && lickR && (phase == PhaseItem1 || phase == PhaseItem2)) { respLicksR++; Lick(Right, input.Seconds); }
        }

        // ---- Buttons ----

        public void StartTrials()
        {
            lock (gate)
            {
                if (disposed || running) return;
                running = true;
                EnsureLog();
                if (!boardReady) InitBoard();
                OdorOff(true);   // clears any manual test odor
                GoPreTrial();
            }
        }

        public void StopTrials()
        {
            lock (gate)
            {
                if (disposed || !running) return;
                running = false;
                token++;
                CancelOdorTimer();
                phase = PhaseOther;
                stage = StageNone;
                state = "Stopped";
                EndSwitch();
                if (boardReady) { OdorOff(true); Retract(); }
                UpdateWindow();
            }
        }

        public void MoveSpout(int where)   // 0 = retracted, 1 = extended, 2 = wait position
        {
            lock (gate)
            {
                if (disposed || running) return;
                if (!boardReady) InitBoard();
                if (where == 1) Extend(); else if (where == 2) ToWait(); else Retract();
            }
        }

        public void ManualWater(int side)
        {
            lock (gate)
            {
                if (disposed) return;
                if (!boardReady) InitBoard();
                Valve(side, p.Reward1Ms);
            }
        }

        public void ToggleTestOdor(int side)
        {
            lock (gate)
            {
                if (disposed || running) return;
                if (!boardReady) InitBoard();
                bool on = side == Left ? !odorOnL : !odorOnR;
                if (on) odorEventTrial = 0;   // test odor: logged as trial 0
                SetOdor(side, on);
                UpdateWindow();
            }
        }

        // ---- State machine ----

        void GoPreTrial()
        {
            trial++;
            phase = PhaseOther;
            stage = StageNone;
            CancelOdorTimer();   // a previous odor 2 still running is cut here
            OdorOff(false);
            for (int i = 0; i < 4; i++) waitLicksL[i] = waitLicksR[i] = 0;
            respLicksL = respLicksR = 0;
            trialAuto1Ms = trialAuto2Ms = 0;
            odor1Started = odor2Started = false;
            choice1 = choice2 = -1;
            rt1 = rt2 = harp1 = harp2 = double.NaN;
            trialChoice1FromOdor2 = double.NaN;
            runPort = -1; runCount = 0;
            trialMode = mode;
            if (trialMode == ModeOdorSeq)
            {
                if (p.SideSequence == TwoAfcTask.SideSequenceMode.Blocks && p.EasyFraction > 0 && p.EasyFraction < 1)
                {
                    // 2026-12-17 (user): Blocks with some easy trials = blocks of one trial type (all easy = side blocks),
                    // cycling through all four. EasyFraction's value is then not used (always 50% easy).
                    int type = ChooseTypeBlock();
                    side1 = type == 0 || type == 2 ? 0 : 1;
                    easy = type >= 2;
                    sidePLeft = double.NaN; sideReason = "";
                }
                else
                {
                    blockType = -1; typeBag.Clear();
                    side1 = ChooseSide();
                    easy = random.NextDouble() < Math.Max(0, Math.Min(1, p.EasyFraction));
                }
                side2 = easy ? side1 : 1 - side1;
            }
            else
            {
                side1 = side2 = -1; easy = false;
                sidePLeft = double.NaN; sideReason = "";
            }
            state = "PreTrial";
            Retract();
            UpdateWindow();
            if (trialMode == ModeLickForWater) After(p.PreTrialSeconds, GoResponse);
            else After(p.PreTrialSeconds, GoTimeline);
        }

        // Blocks of one trial type (0 = LR, 1 = RL, 2 = LL, 3 = RR), MaxRepeats trials each (or, with
        // CorrectToSwitch > 0, at least MaxRepeats and until that many correct first choices). The
        // four types come in a fresh random order each round, never the same type twice in a row.
        int ChooseTypeBlock()
        {
            int max = Math.Max(1, p.MaxRepeats);
            bool switchNow = blockType < 0 || typeRun >= max && (p.CorrectToSwitch <= 0 || blockCorrect >= p.CorrectToSwitch);
            if (switchNow)
            {
                if (typeBag.Count == 0)
                {
                    var order = new List<int> { 0, 1, 2, 3 };
                    for (int i = order.Count - 1; i > 0; i--) { int j = random.Next(i + 1); int t = order[i]; order[i] = order[j]; order[j] = t; }
                    if (order[0] == blockType) { int t = order[0]; order[0] = order[3]; order[3] = t; }
                    typeBag.AddRange(order);
                }
                blockType = typeBag[0];
                typeBag.RemoveAt(0);
                typeRun = 0;
                blockCorrect = 0;
            }
            typeRun++;
            // keep the side-block state fresh so switching back to side blocks starts a new block
            lastSide = -1; runLength = 0;
            return blockType;
        }

        int ChooseSide()
        {
            int max = Math.Max(1, p.MaxRepeats);
            int side;
            sidePLeft = double.NaN; sideReason = "";
            if (p.SideSequence == TwoAfcTask.SideSequenceMode.AntiBias)
            {
                double pl; string why;
                side = TwoAfcTask.AntiBiasSide(histSides, histOutcomes, lastSide, runLength, max, random.NextDouble(), out pl, out why);
                sidePLeft = pl; sideReason = why;
            }
            else if (p.SideSequence == TwoAfcTask.SideSequenceMode.Blocks && p.CorrectToSwitch > 0)
                side = lastSide < 0 ? random.Next(2)
                     : blockCorrect >= p.CorrectToSwitch && runLength >= max ? 1 - lastSide : lastSide;
            else if (runLength >= max) side = 1 - lastSide;
            else if (p.SideSequence == TwoAfcTask.SideSequenceMode.Blocks && runLength > 0) side = lastSide;
            else side = random.Next(2);
            if (side == lastSide) runLength++;
            else { lastSide = side; runLength = 1; blockCorrect = 0; }
            return side;
        }

        // Odor 1 starts now; the spout command comes odor1 + gap + odor2 + delay later, where the delay
        // is never below -(odor1 + gap + odor2) (never before odor 1 starts). Fixed here for this trial.
        void GoTimeline()
        {
            EndSwitch();
            trialOdor1Sec = Math.Max(0, p.Odor1Seconds);
            trialOdor2Sec = Math.Max(0, p.Odor2Seconds);
            trialGapSec = Math.Max(0, p.GapSeconds);
            // Earliest = spouts move as odor 1 starts. Since 2026-12-11 (user) the spouts may come in
            // before odor 2, so odor 2 seems to follow the first response (it is still on a fixed timer).
            // trialDelaySec stays measured from odor 2's END (log column SpoutDelaySec); the setting is from its start.
            trialDelaySec = Math.Max(p.SpoutAfterOdor2StartSeconds, -(trialOdor1Sec + trialGapSec)) - trialOdor2Sec;
            trialSpoutAfterOdor1Sec = trialOdor1Sec + trialGapSec + trialOdor2Sec + trialDelaySec;
            phase = PhaseWait;
            ToWait();
            StartOdor1();
            After(trialSpoutAfterOdor1Sec, GoResponse);
        }

        void StartOdor1()
        {
            odor1OnPc = DateTime.Now;
            odorEventTrial = trial;
            odor1Started = true;
            stage = StageOdor1;
            SetOdor(side1, true);
            if (p.AutoWaterMs > 0)
            {
                trialAuto1Ms = p.AutoWaterMs;
                Valve(side1, p.AutoWaterMs);   // auto water: free drop on the first port
            }
            state = string.Format(CultureInfo.InvariantCulture, "Odor 1 ({0}) on   |   trial {1}{2}", SideNames[side1],
                SideNames[side1] + SideNames[side2], easy ? " (easy)" : "");
            UpdateWindow();
            OdorAfter(trialOdor1Sec, EndOdor1);
        }

        void EndOdor1()
        {
            OdorOff(false);
            if (trialGapSec > 0)
            {
                stage = StageGap;
                if (phase == PhaseWait) state = "Gap (no odor)";
                UpdateWindow();
                OdorAfter(trialGapSec, StartOdor2);
            }
            else StartOdor2();
        }

        void StartOdor2()
        {
            if (odor2Started) return;
            odor2OnPc = DateTime.Now;
            odor2Started = true;
            if (phase == PhaseWait) stage = StageOdor2;
            SetOdor(side2, true);
            if (phase == PhaseWait) state = "Odor 2 (" + SideNames[side2] + ") on";
            UpdateWindow();
            OdorAfter(trialOdor2Sec, EndOdor2);
        }

        void EndOdor2()
        {
            OdorOff(false);
            if (phase == PhaseWait) { stage = StageDelay; state = "Delay (no odor, spouts out of reach)"; }
            UpdateWindow();
        }

        void OdorAfter(double seconds, Action action)
        {
            var t = ++odorToken;
            odorTimer.Disposable = Scheduler.Default.Schedule(TimeSpan.FromSeconds(Math.Max(0, seconds)), () =>
            {
                lock (gate)
                {
                    if (!disposed && running && t == odorToken) action();
                }
            });
        }

        void CancelOdorTimer()
        {
            odorToken++;
            odorTimer.Disposable = null;
        }

        void GoResponse()
        {
            // The odors keep their own timer: if the spouts come in early, odor 1 / odor 2 still
            // follow on schedule while the mouse responds.
            phase = PhaseItem1;
            stage = StageNone;
            runPort = -1; runCount = 0;
            state = trialMode == ModeLickForWater ? "Response (any lick)"
                  : !odor2Started ? "Response (odor 2 not started yet), waiting for " + SideNames[side1]
                  : (odorOnL || odorOnR) ? "Response (odor 2 on), waiting for " + SideNames[side1]
                  : "Response, waiting for " + SideNames[side1];
            responseStart = DateTime.Now;
            if (trialMode == ModeOdorSeq)
            {
                EndSwitch();
                swActive = true;
                swSeq = easy ? (side1 == 0 ? 2 : 3) : (side1 == 0 ? 0 : 1);
                swSide1 = side1; swFirstPort = -1; swFirstHarp = double.NaN;
            }
            Extend();
            UpdateWindow();
            After(p.ResponseWindowSeconds, ResponseTimeUp);
        }

        // One lick onset while the spouts are in.
        void Lick(int port, double harpSeconds)
        {
            // Easy trials, second drop (2026-12-17, user): the first lick on the SAME port at least
            // EasyDrop2Seconds (setting, default 1.5/7 s) after the rewarded lick (Harp time) gives Reward2Ms -> "Correct".
            // Other-port licks and earlier same-port licks are ignored; no such lick within
            // ItemTwoWindowSeconds -> "FirstOnly".
            if (phase == PhaseItem2 && easy)
            {
                if (port != side1 || harpSeconds - harp1 < p.EasyDrop2Seconds) return;
                choice2 = port;
                rt2 = (DateTime.Now - reward1Time).TotalSeconds;
                harp2 = harpSeconds;
                Valve(side1, p.Reward2Ms);
                Finish(OutcomeCorrect, "Correct", side1);
                state = "Consume";
                After(p.ConsumeSeconds, GoPreTrial);
                return;
            }

            if (port == runPort) runCount++;
            else { runPort = port; runCount = 1; }
            int needed = phase == PhaseItem2 ? p.Licks2ToChoose : (trialMode == ModeLickForWater ? 1 : p.LicksToChoose);
            if (runCount < Math.Max(1, needed)) return;

            if (phase == PhaseItem1)
            {
                choice1 = port;
                rt1 = (DateTime.Now - responseStart).TotalSeconds;
                harp1 = harpSeconds;
                trialChoice1FromOdor2 = trialMode == ModeOdorSeq && odor2Started ? (DateTime.Now - odor2OnPc).TotalSeconds : double.NaN;
                if (trialChoice1FromOdor2 >= LateLickSeconds) lateRight.Add(port == side1);
                if (trialMode == ModeLickForWater)
                {
                    Valve(port, p.Reward1Ms);
                    Finish(OutcomeCorrect, "Rewarded", port);
                    state = "Consume";
                    After(p.ConsumeSeconds, GoPreTrial);
                }
                else if (port == side1)
                {
                    Valve(side1, p.Reward1Ms);
                    blockCorrect++;
                    if (easy && !p.EasyReward2)
                    {
                        // second drop switched off (EasyReward2): one drop, Correct (the pre-2026-12-17 rule)
                        Finish(OutcomeCorrect, "Correct", side1);
                        state = "Consume";
                        After(p.ConsumeSeconds, GoPreTrial);
                    }
                    else if (easy)
                    {
                        // wait for the second drop's lick on the same port (see the top of Lick)
                        reward1Time = DateTime.Now;
                        phase = PhaseItem2;
                        runPort = -1; runCount = 0;
                        state = "First port right, waiting for another " + SideNames[side1] + " lick";
                        UpdateWindow();
                        After(p.ItemTwoWindowSeconds, ItemTwoTimeUp);
                    }
                    else
                    {
                        if (p.AutoWaterMs > 0)
                        {
                            trialAuto2Ms = p.AutoWaterMs;
                            Valve(side2, p.AutoWaterMs);   // auto water: free drop on the second port
                        }
                        reward1Time = DateTime.Now;
                        phase = PhaseItem2;
                        runPort = -1; runCount = 0;   // the second port needs its own run
                        state = "First port right, waiting for " + SideNames[side2];
                        UpdateWindow();
                        After(p.ItemTwoWindowSeconds, ItemTwoTimeUp);
                    }
                }
                else
                {
                    Retract();
                    Finish(OutcomeWrong, "Wrong", side1);
                    state = "Timeout (wrong first port)";
                    After(p.TimeoutSeconds, GoPreTrial);
                }
            }
            else if (phase == PhaseItem2 && port == side2)
            {
                choice2 = port;
                rt2 = (DateTime.Now - reward1Time).TotalSeconds;
                harp2 = harpSeconds;
                Valve(side2, p.Reward2Ms);
                Finish(OutcomeCorrect, "Correct", side1);
                state = "Consume";
                After(p.ConsumeSeconds, GoPreTrial);
            }
        }

        void ResponseTimeUp()
        {
            Retract();
            Finish(OutcomeMiss, "Miss", trialMode == ModeLickForWater ? -1 : side1);
            state = "Timeout (miss)";
            After(p.TimeoutSeconds, GoPreTrial);
        }

        void ItemTwoTimeUp()
        {
            Finish(OutcomeFirstOnly, "FirstOnly", side1);
            GoPreTrial();   // retracts
        }

        void TrackSwitch(int port, double harpSeconds)
        {
            if (swFirstPort < 0)
            {
                if (port != swSide1) { swActive = false; return; }   // wrong first lick: left out
                swFirstPort = port; swFirstHarp = harpSeconds;
                return;
            }
            if (port == swFirstPort) return;
            double dt = harpSeconds - swFirstHarp;
            switchRates[swSeq].Add(dt > 0 ? 1.0 / dt : 0);
            swActive = false;
        }

        // The tracked trial ends (next trial or Stop): a first lick with no switch counts as 1/time = 0.
        void EndSwitch()
        {
            if (swActive && swFirstPort >= 0) switchRates[swSeq].Add(0);
            swActive = false;
        }

        void Finish(int outcome, string name, int plotSide)
        {
            phase = PhaseOther;
            // Odors are not cut when the trial ends: they keep their schedule until the next trial starts.
            if (outcome == OutcomeCorrect) nCorrect++;
            else if (outcome == OutcomeFirstOnly) nFirstOnly++;
            else if (outcome == OutcomeWrong) nWrong++;
            else nMiss++;
            if (trialMode == ModeOdorSeq)
            {
                // easy: first port right = Correct or FirstOnly (since 2026-12-17 easy trials have a second drop)
                if (easy) { if (outcome != OutcomeMiss) { nEasy++; if (outcome != OutcomeWrong) nEasyCorrect++; } }
                else if (outcome != OutcomeMiss)
                {
                    nHard++;
                    if (outcome == OutcomeCorrect) nHardCorrect++;
                    if (outcome != OutcomeWrong) nHardFirstRight++;
                }
                // side rule history: first choice right (Correct or FirstOnly) = correct
                histSides.Add(side1);
                histOutcomes.Add(outcome == OutcomeMiss ? 2 : outcome == OutcomeWrong ? 1 : 0);
            }
            int seq = trialMode == ModeOdorSeq && side1 >= 0 ? (easy ? (side1 == 0 ? 2 : 3) : (side1 == 0 ? 0 : 1)) : -1;
            results.Add(new TrialResult { Trial = trial, Side = trialMode == ModeLickForWater ? choice1 : plotSide, Outcome = outcome, Easy = easy, Seq = seq });
            WriteTrial(name);
            if (trialMode == ModeOdorSeq)
                lastTrialText = string.Format(CultureInfo.InvariantCulture,
                    "Last trial: {0}{1} {2}, choices {3}{4}   |   licks with spouts out: odor1 L{5} R{6}, gap L{7} R{8}, odor2 L{9} R{10}, delay L{11} R{12}",
                    SideNames[side1] + SideNames[side2], easy ? " (easy)" : "", name,
                    choice1 < 0 ? "-" : SideNames[choice1], choice2 < 0 ? "" : SideNames[choice2],
                    waitLicksL[0], waitLicksR[0], waitLicksL[1], waitLicksR[1], waitLicksL[2], waitLicksR[2], waitLicksL[3], waitLicksR[3]);
            UpdateWindow();
        }

        void UpdateWindow()
        {
            if (window == null) return;
            Func<int, int, string> pct = (a, n) => n > 0 ? (100.0 * a / n).ToString("0") + "% (" + a + "/" + n + ")" : "-";
            string block = "";
            if (p.SideSequence == TwoAfcTask.SideSequenceMode.Blocks && blockType >= 0)
                block = string.Format("   |   Type block {0}: trial {1} of {2}{3}", new[] { "LR", "RL", "LL", "RR" }[blockType], typeRun, Math.Max(1, p.MaxRepeats),
                    p.CorrectToSwitch > 0 ? string.Format(" (min), {0}/{1} correct", blockCorrect, p.CorrectToSwitch) : "");
            else if (p.SideSequence == TwoAfcTask.SideSequenceMode.Blocks && p.CorrectToSwitch > 0 && lastSide >= 0)
                block = string.Format("   |   Block {0}: trial {1} (min {2}), {3}/{4} correct", SideNames[lastSide], runLength, Math.Max(1, p.MaxRepeats), blockCorrect, p.CorrectToSwitch);
            else if (p.SideSequence == TwoAfcTask.SideSequenceMode.AntiBias && !double.IsNaN(sidePLeft))
                block = string.Format(CultureInfo.InvariantCulture, "   |   Anti-bias P(L) {0:0.00}, side by {1}", sidePLeft, sideReason);
            string odorNow = odorOnL || odorOnR ? "   |   ODOR ON: " + (odorOnL ? "L" : "") + (odorOnR ? "R" : "") : "";
            int lateN = lateRight.Count, lateOk = 0, late20N = 0, late20Ok = 0;
            for (int i = 0; i < lateN; i++) if (lateRight[i]) lateOk++;
            for (int i = lateN - 1; i >= 0 && late20N < 20; i--) { late20N++; if (lateRight[i]) late20Ok++; }
            string late = string.Format(CultureInfo.InvariantCulture,
                "Late first licks (>= {0:0.0} s into odor 2), first port right: {1}   |   last 20 late: {2}",
                LateLickSeconds, pct(lateOk, lateN), pct(late20Ok, late20N));
            string status = string.Format(
                "Mouse {0}   |   Trial {1}   |   {2}{3}{4}\n" +
                "Correct {5}   FirstOnly {6}   Wrong {7}   Miss {8}   |   Easy first right {9}   |   Hard: both {10}, first right {11}\n{15}\n{14}   |   Licks L {12} R {13}",
                mouseId.Length > 0 ? mouseId : "(none)", trial,
                running ? state : (boardReady ? "Stopped - press Start" : "Waiting for board (press Start)"), block, odorNow,
                nCorrect, nFirstOnly, nWrong, nMiss,
                pct(nEasyCorrect, nEasy), pct(nHardCorrect, nHard), pct(nHardFirstRight, nHard),
                licksL, licksR, lastTrialText, late);
            window.Post(status, running, results.ToArray(), odorOnL, odorOnR,
                new[] { switchRates[0].ToArray(), switchRates[1].ToArray(), switchRates[2].ToArray(), switchRates[3].ToArray() });
        }

        void After(double seconds, Action action)
        {
            var t = ++token;
            timer.Disposable = Scheduler.Default.Schedule(TimeSpan.FromSeconds(Math.Max(0, seconds)), () =>
            {
                lock (gate)
                {
                    if (!disposed && running && t == token) action();
                }
            });
        }

        // ---- Outputs ----

        void SetOdor(int side, bool on)
        {
            var bit = side == Left ? OdorLeft : OdorRight;
            if (on) Send(OutputSet.FromPayload(MessageType.Write, bit));
            else Send(OutputClear.FromPayload(MessageType.Write, bit));
            if (side == Left) odorOnL = on; else odorOnR = on;
        }

        void OdorOff(bool force)
        {
            bool wasOn = odorOnL || odorOnR;
            if (force || wasOn) Send(OutputClear.FromPayload(MessageType.Write, OdorLeft | OdorRight));
            odorOnL = odorOnR = false;
        }

        void Retract() { spoutExtended = false; Servo(p.RetractedPosition); }
        void Extend() { spoutExtended = true; Servo(p.ExtendedPosition); }
        void ToWait() { spoutExtended = false; Servo(EffectiveWaitPosition); }

        void Servo(int pulse)
        {
            Send(ServoMotor2Pulse.FromPayload(MessageType.Write, (ushort)pulse));
        }

        YServoHold yHold;

        void MoveY()
        {
            if (yHold == null) yHold = new YServoHold(Send, gate);
            yHold.Move(p.YPosition);
        }

        void Valve(int side, int ms)
        {
            ms = RigValves.Ms(side, ms);
            if (ms <= 0) return;
            Send(RigSides.WaterPulse(side, (ushort)ms));
            Send(OutputSet.FromPayload(MessageType.Write, RigSides.Water(side)));
        }

        void Send(HarpMessage message)
        {
            if (!disposed) output.OnNext(message);
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                if (boardReady) { try { OdorOff(true); } catch { } }
                disposed = true;
                if (yHold != null) yHold.Dispose();
                timer.Dispose();
                odorTimer.Dispose();
                if (log != null) log.Dispose();
                if (eventLog != null) eventLog.Dispose();
            }
            if (window != null) window.CloseFromTask();
        }
    }

    // ---- Control window (runs on its own UI thread) ----

    internal class TaskWindow : Form
    {
        readonly Session session;
        readonly Label status;
        readonly Button startButton, stopButton, odorLButton, odorRButton;
        readonly NumericUpDown retractedBox, extendedBox, waitBox, yBox;
        readonly Button goRetracted, goExtended, goWait;
        readonly TextBox mouseBox, weightBeforeBox, weightAfterBox;
        readonly Label weightInfo, timingInfo;
        readonly TimingDiagram timingDiagram;
        readonly NumericUpDown reward1Box, reward2Box, autoWaterBox;
        readonly ComboBox modeBox, sideBox;
        readonly NumericUpDown preTrialBox, odor1Box, odor2Box, reachBox, gapBox, delayBox, responseBox, item2Box, consumeBox, timeoutBox;
        readonly NumericUpDown licks1Box, licks2Box, easyBox, easyDrop2Box;
        readonly CheckBox easyRew2Check;
        readonly NumericUpDown repeatsBox, switchBox;
        readonly TrialPlot plot;
        readonly SwitchPlot switchPlot;
        bool closingFromTask;
        bool loading;
        string currentMouse = "";

        public static TaskWindow Open(Session session)
        {
            TaskWindow form = null;
            var ready = new ManualResetEvent(false);
            var thread = new Thread(() =>
            {
                Application.EnableVisualStyles();
                form = new TaskWindow(session);
                form.Load += delegate { ready.Set(); };
                Application.Run(form);
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            ready.WaitOne(5000);
            return form;
        }

        TaskWindow(Session session)
        {
            this.session = session;
            var p = session.P;
            Text = "Odor sequence task";
            ClientSize = new Size(938, 944);   // width the user keeps it at on the rig (2026-12-30)
            StartPosition = FormStartPosition.Manual;
            Location = new Point(80, 60);
            Font = new Font("Segoe UI", 10f);
            BackColor = Color.White;

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(8, 8, 8, 0) };
            startButton = MakeButton("Start", Color.FromArgb(46, 160, 67));
            stopButton = MakeButton("Stop", Color.FromArgb(207, 34, 46));
            var waterL = MakeButton("Water L", Color.FromArgb(9, 105, 218));
            var waterR = MakeButton("Water R", Color.FromArgb(9, 105, 218));
            startButton.Click += delegate { if (RigMetadata.PromptIfDue(this)) session.StartTrials(); };   // weekly pressure / flow / filter readings
            stopButton.Click += delegate { session.StopTrials(); };
            waterL.Click += delegate { session.ManualWater(0); };
            waterR.Click += delegate { session.ManualWater(1); };
            modeBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, Margin = new Padding(4, 6, 4, 0) };
            modeBox.Items.AddRange(new object[] { "Odor sequence", "Lick for water" });
            modeBox.SelectedIndex = session.Mode;
            modeBox.SelectedIndexChanged += delegate { if (!loading) session.SetMode(modeBox.SelectedIndex); };
            var saveVideoBox = new CheckBox { Text = "Save video", AutoSize = true, Checked = session.SaveVideo, Margin = new Padding(16, 9, 4, 0) };
            saveVideoBox.CheckedChanged += delegate { session.SetSaveVideo(saveVideoBox.Checked); };
            top.Controls.AddRange(new Control[] { startButton, stopButton, waterL, waterR, MakeLabel("   Mode"), modeBox, saveVideoBox });

            var odorRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(8, 4, 8, 0) };
            odorLButton = new Button { Width = 150, Height = 32, Margin = new Padding(4, 2, 4, 0) };
            odorRButton = new Button { Width = 150, Height = 32, Margin = new Padding(4, 2, 4, 0) };
            odorLButton.Click += delegate { session.ToggleTestOdor(0); };
            odorRButton.Click += delegate { session.ToggleTestOdor(1); };
            odorRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Test odor (trials stopped):"), odorLButton, odorRButton,
                new Label { Text = "mouse's L = DO1, R = Port2 pin 3", AutoSize = true, Margin = new Padding(8, 9, 0, 0), ForeColor = Color.Gray }
            });
            ShowOdor(false, false);

            var pos = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 76, Padding = new Padding(8, 6, 8, 0) };
            retractedBox = MakePositionBox(p.RetractedPosition, 1000);
            extendedBox = MakePositionBox(p.ExtendedPosition, 1000);
            waitBox = MakePositionBox(p.WaitPosition, 0);
            EventHandler apply = delegate
            {
                if (!loading) session.SetPositions((int)retractedBox.Value, (int)extendedBox.Value, (int)waitBox.Value);
            };
            retractedBox.ValueChanged += apply;
            extendedBox.ValueChanged += apply;
            waitBox.ValueChanged += apply;
            goRetracted = MakeSmallButton("Go");
            goExtended = MakeSmallButton("Go");
            goWait = MakeSmallButton("Go");
            goRetracted.Click += delegate { session.MoveSpout(0); };
            goExtended.Click += delegate { session.MoveSpout(1); };
            goWait.Click += delegate { session.MoveSpout(2); };
            yBox = MakePositionBox(p.YPosition, 1000);
            yBox.Increment = 5;
            yBox.ValueChanged += delegate { if (!loading) session.SetY((int)yBox.Value); };
            var goY = MakeSmallButton("Go");
            goY.Click += delegate { session.GoY(); };
            var yDown = new Button { Text = "-5", Width = 38, Height = 28, Margin = new Padding(2, 2, 0, 0) };
            var yUp = new Button { Text = "+5", Width = 38, Height = 28, Margin = new Padding(2, 2, 4, 0) };
            yDown.Click += delegate { yBox.Value = Math.Max(yBox.Minimum, yBox.Value - 5); };
            yUp.Click += delegate { yBox.Value = Math.Min(yBox.Maximum, yBox.Value + 5); };
            pos.Controls.AddRange(new Control[]
            {
                MakeLabel("Retracted"), retractedBox, goRetracted,
                MakeLabel("   Extended"), extendedBox, goExtended,
                MakeLabel("   Wait pos during odors (0 = retracted)"), waitBox, goWait,
                MakeLabel("Y (ML)"), yDown, yBox, yUp, goY
            });
            pos.SetFlowBreak(goWait, true);

            var mouseRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 6, 8, 0) };
            mouseBox = new TextBox { Width = 110, Margin = new Padding(4, 4, 4, 0) };
            mouseBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitMouse(); } };
            mouseBox.Leave += delegate { CommitMouse(); };
            reward1Box = MakeMsBox(p.Reward1Ms);
            reward2Box = MakeMsBox(p.Reward2Ms);
            autoWaterBox = MakeMsBox(p.AutoWaterMs);
            EventHandler applyRewards = delegate { if (!loading) session.SetRewards((int)reward1Box.Value, (int)reward2Box.Value, (int)autoWaterBox.Value); };
            foreach (var b in new[] { reward1Box, reward2Box, autoWaterBox }) b.ValueChanged += applyRewards;
            mouseRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Mouse ID"), mouseBox,
                MakeLabel("     Reward 1st (ms)"), reward1Box, MakeLabel("  2nd (ms)"), reward2Box,
                MakeLabel("     Auto water (ms, 0 = off)"), autoWaterBox
            });

            var weightRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 6, 8, 0) };
            weightBeforeBox = new TextBox { Width = 60, Margin = new Padding(4, 4, 4, 0), Enabled = false };
            weightAfterBox = new TextBox { Width = 60, Margin = new Padding(4, 4, 4, 0), Enabled = false };
            weightInfo = new Label { Text = "(enter a mouse ID first)", AutoSize = true, Margin = new Padding(12, 7, 0, 0), ForeColor = Color.Gray };
            foreach (var tb in new[] { weightBeforeBox, weightAfterBox })
            {
                tb.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitWeights(); } };
                tb.Leave += delegate { CommitWeights(); };
            }
            weightRow.Controls.AddRange(new Control[] { MakeLabel("Weight before (g)"), weightBeforeBox, MakeLabel("     after (g)"), weightAfterBox, weightInfo });

            var epochRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 74, Padding = new Padding(8, 6, 8, 0) };
            preTrialBox = MakeSecondsBox(p.PreTrialSeconds);
            odor1Box = MakeSecondsBox(p.Odor1Seconds);
            odor2Box = MakeSecondsBox(p.Odor2Seconds);
            reachBox = MakeSecondsBox(p.SpoutReachSeconds);
            gapBox = MakeSecondsBox(p.GapSeconds);
            delayBox = MakeSecondsBox(0);
            delayBox.Minimum = -120;   // negative = spouts start moving before odor 2 starts
            delayBox.Value = (decimal)Math.Max(-120, Math.Min(120, p.SpoutAfterOdor2StartSeconds));
            responseBox = MakeSecondsBox(p.ResponseWindowSeconds);
            item2Box = MakeSecondsBox(p.ItemTwoWindowSeconds);
            consumeBox = MakeSecondsBox(p.ConsumeSeconds);
            timeoutBox = MakeSecondsBox(p.TimeoutSeconds);
            EventHandler applyTiming = delegate
            {
                ShowTimingInfo();
                if (!loading) session.SetTiming((double)preTrialBox.Value, (double)odor1Box.Value, (double)odor2Box.Value, (double)gapBox.Value, (double)delayBox.Value, (double)reachBox.Value,
                                                (double)responseBox.Value, (double)item2Box.Value, (double)consumeBox.Value, (double)timeoutBox.Value);
            };
            foreach (var b in new[] { preTrialBox, odor1Box, odor2Box, reachBox, gapBox, delayBox, responseBox, item2Box, consumeBox, timeoutBox })
                b.ValueChanged += applyTiming;
            epochRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Pre-trial (s)"), preTrialBox,
                MakeLabel("   Odor 1 (s)"), odor1Box,
                MakeLabel("  Gap (s)"), gapBox,
                MakeLabel("  Odor 2 (s)"), odor2Box,
                MakeLabel("   Spouts move after odor 2 STARTS (s)"), delayBox,
                MakeLabel("  reach (est., s)"), reachBox
            });
            epochRow.SetFlowBreak(odor2Box, true);

            var timingRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 104, Padding = new Padding(8, 2, 8, 0), FlowDirection = FlowDirection.TopDown, WrapContents = false };
            timingInfo = new Label { AutoSize = true, Margin = new Padding(4, 4, 0, 0), ForeColor = Color.FromArgb(9, 105, 218) };
            timingDiagram = new TimingDiagram { Width = 900, Height = 72, Margin = new Padding(4, 2, 0, 0) };
            timingRow.Controls.Add(timingInfo);
            timingRow.Controls.Add(timingDiagram);
            timingRow.Resize += (s, e) => { timingDiagram.Width = Math.Max(500, timingRow.ClientSize.Width - 24); timingDiagram.Invalidate(); };

            var choiceRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 6, 8, 0) };
            licks1Box = new NumericUpDown { Minimum = 1, Maximum = 20, Width = 55, Margin = new Padding(4, 4, 4, 0), Value = Math.Max(1, Math.Min(20, p.LicksToChoose)) };
            licks2Box = new NumericUpDown { Minimum = 1, Maximum = 20, Width = 55, Margin = new Padding(4, 4, 4, 0), Value = Math.Max(1, Math.Min(20, p.Licks2ToChoose)) };
            easyBox = new NumericUpDown { Minimum = 0, Maximum = 1, Increment = 0.05m, DecimalPlaces = 2, Width = 65, Margin = new Padding(4, 4, 4, 0), Value = (decimal)Math.Max(0, Math.Min(1, p.EasyFraction)) };
            easyDrop2Box = new NumericUpDown { Minimum = 0, Maximum = 5, Increment = 0.01m, DecimalPlaces = 3, Width = 65, Margin = new Padding(4, 4, 4, 0), Value = (decimal)Math.Max(0, Math.Min(5, p.EasyDrop2Seconds)) };
            easyRew2Check = new CheckBox { Text = "Easy 2nd drop", AutoSize = true, Checked = p.EasyReward2, Margin = new Padding(16, 9, 4, 0) };
            easyDrop2Box.Enabled = p.EasyReward2;
            EventHandler applyChoice = delegate { easyDrop2Box.Enabled = easyRew2Check.Checked; if (!loading) session.SetChoice((int)licks1Box.Value, (int)licks2Box.Value, (double)easyBox.Value, (double)easyDrop2Box.Value, easyRew2Check.Checked); };
            easyRew2Check.CheckedChanged += applyChoice;
            easyDrop2Box.ValueChanged += applyChoice;
            licks1Box.ValueChanged += applyChoice;
            licks2Box.ValueChanged += applyChoice;
            easyBox.ValueChanged += applyChoice;
            choiceRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Response window (s)"), responseBox,
                MakeLabel("   Licks to choose: 1st"), licks1Box, MakeLabel("2nd"), licks2Box,
                MakeLabel("   2nd port window (s)"), item2Box
            });

            // Trial mix on its own row (2026-12-11: in the choice row it was off the window's right edge).
            var mixRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 6, 8, 0) };
            var mixInfo = new Label { AutoSize = true, Margin = new Padding(8, 7, 0, 0), ForeColor = Color.Gray };
            EventHandler showMix = delegate
            {
                int e = (int)Math.Round(easyBox.Value * 100);
                if (sideBox != null && sideBox.SelectedIndex == (int)TwoAfcTask.SideSequenceMode.Blocks && e > 0 && e < 100)
                    mixInfo.Text = "Blocks: all 4 types cycle, so 50% easy";
                else
                    mixInfo.Text = string.Format("= {0}% easy (LL/RR), {1}% hard (LR/RL)", e, 100 - e);
            };
            easyBox.ValueChanged += showMix;
            showMix(null, EventArgs.Empty);
            mixRow.Controls.AddRange(new Control[] { MakeLabel("Easy share (0 = all hard, 1 = all easy)"), easyBox, easyRew2Check, MakeLabel("same-port lick after (s)"), easyDrop2Box, mixInfo });

            var outcomeRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 6, 8, 0) };
            outcomeRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Drink time after correct (s)"), consumeBox,
                MakeLabel("     Timeout after wrong / miss (s)"), timeoutBox
            });

            var sideRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 6, 8, 0) };
            sideBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, Margin = new Padding(4, 4, 4, 0) };
            sideBox.Items.AddRange(new object[] { "Random (max repeats)", "Blocks (LLL RRR ...)", "Anti-bias (Autocage)" });
            sideBox.SelectedIndex = (int)p.SideSequence;
            repeatsBox = new NumericUpDown { Minimum = 1, Maximum = 50, Width = 55, Margin = new Padding(4, 4, 4, 0), Value = Math.Max(1, Math.Min(50, p.MaxRepeats)) };
            switchBox = new NumericUpDown { Minimum = 0, Maximum = 50, Width = 55, Margin = new Padding(4, 4, 4, 0), Value = Math.Max(0, Math.Min(50, p.CorrectToSwitch)) };
            EventHandler applySides = delegate { if (!loading) session.SetSideRules(sideBox.SelectedIndex, (int)repeatsBox.Value, (int)switchBox.Value); };
            sideBox.SelectedIndexChanged += applySides;
            sideBox.SelectedIndexChanged += showMix;
            showMix(null, EventArgs.Empty);
            repeatsBox.ValueChanged += applySides;
            switchBox.ValueChanged += applySides;
            sideRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Odor 1 side"), sideBox,
                MakeLabel("   Max repeats"), repeatsBox,
                MakeLabel("   Blocks: correct to switch (0=off)"), switchBox
            });

            status = new Label { Dock = DockStyle.Top, Height = 96, Padding = new Padding(12, 4, 8, 0), Font = new Font("Segoe UI", 10.5f) };
            plot = new TrialPlot { Dock = DockStyle.Fill };
            switchPlot = new SwitchPlot { Dock = DockStyle.Right, Width = 340 };

            Controls.Add(plot);
            Controls.Add(switchPlot);
            Controls.Add(status);
            Controls.Add(sideRow);
            Controls.Add(outcomeRow);
            Controls.Add(mixRow);
            Controls.Add(choiceRow);
            Controls.Add(timingRow);
            Controls.Add(epochRow);
            Controls.Add(pos);
            Controls.Add(odorRow);
            Controls.Add(weightRow);
            Controls.Add(mouseRow);
            Controls.Add(top);
            ShowTimingInfo();
            SetRunning(false);
        }

        void ShowTimingInfo()
        {
            if (timingDiagram == null) return;
            double odor1 = (double)odor1Box.Value, odor2 = (double)odor2Box.Value, gap = (double)gapBox.Value;
            double delay = (double)delayBox.Value, reach = (double)reachBox.Value;
            var ci = CultureInfo.InvariantCulture;
            double start2 = odor1 + gap, end2 = start2 + odor2;
            double move = start2 + Math.Max(delay, -start2), inReach = move + reach;   // s from odor 1 onset; never before odor 1 starts
            string text = string.Format(ci, "Odor 1 {0:0.##} s, gap {1:0.##} s, odor 2 {2:0.##} s. Spouts move at {3:0.##} s{4}, in reach ~{5:0.##} s (from odor 1 onset). ",
                odor1, gap, odor2, move, delay < -start2 ? " (earliest = odor 1 start)" : "", inReach);
            double margin = inReach - end2;
            text += margin >= 0 ? string.Format(ci, "Odor 2 is off {0:0.##} s before the spouts reach.", margin)
                                : string.Format(ci, "Odor 2 is still on for {0:0.##} s after the spouts reach.", -margin);
            timingInfo.Text = text;
            timingDiagram.SetTimes(odor1, gap, odor2, move, inReach);
        }
        void ShowOdor(bool l, bool r)
        {
            StyleOdor(odorLButton, "Odor L", l);
            StyleOdor(odorRButton, "Odor R", r);
        }

        static void StyleOdor(Button b, string name, bool on)
        {
            b.Text = name + (on ? ": ON" : ": off");
            b.BackColor = on ? Color.FromArgb(232, 120, 70) : Color.FromArgb(235, 235, 235);
            b.ForeColor = on ? Color.White : Color.Black;
        }

        void CommitMouse()
        {
            var id = mouseBox.Text.Trim();
            if (id == currentMouse) return;
            if (!session.SetMouse(id))
            {
                mouseBox.Text = currentMouse;
                MessageBox.Show(this, "Stop trials before changing the mouse.", "Odor sequence task");
                return;
            }
            currentMouse = id;
            var p = session.P;
            loading = true;
            retractedBox.Value = Math.Max(1000, Math.Min(2000, p.RetractedPosition));
            extendedBox.Value = Math.Max(1000, Math.Min(2000, p.ExtendedPosition));
            waitBox.Value = Math.Max(0, Math.Min(2000, p.WaitPosition));
            yBox.Value = Math.Max(1000, Math.Min(2000, p.YPosition));
            reward1Box.Value = Math.Max(0, Math.Min(1000, p.Reward1Ms));
            reward2Box.Value = Math.Max(0, Math.Min(1000, p.Reward2Ms));
            autoWaterBox.Value = Math.Max(0, Math.Min(1000, p.AutoWaterMs));
            modeBox.SelectedIndex = session.Mode;
            preTrialBox.Value = Sec(p.PreTrialSeconds, 0);
            odor1Box.Value = Sec(p.Odor1Seconds, 0);
            odor2Box.Value = Sec(p.Odor2Seconds, 0);
            reachBox.Value = Sec(p.SpoutReachSeconds, 0);
            gapBox.Value = Sec(p.GapSeconds, 0);
            delayBox.Value = Sec(p.SpoutAfterOdor2StartSeconds, -120);
            responseBox.Value = Sec(p.ResponseWindowSeconds, 0);
            item2Box.Value = Sec(p.ItemTwoWindowSeconds, 0);
            consumeBox.Value = Sec(p.ConsumeSeconds, 0);
            timeoutBox.Value = Sec(p.TimeoutSeconds, 0);
            licks1Box.Value = Math.Max(1, Math.Min(20, p.LicksToChoose));
            licks2Box.Value = Math.Max(1, Math.Min(20, p.Licks2ToChoose));
            easyBox.Value = (decimal)Math.Max(0, Math.Min(1, p.EasyFraction));
            easyDrop2Box.Value = (decimal)Math.Max(0, Math.Min(5, p.EasyDrop2Seconds));
            easyRew2Check.Checked = p.EasyReward2;
            easyDrop2Box.Enabled = p.EasyReward2;
            sideBox.SelectedIndex = (int)p.SideSequence;
            repeatsBox.Value = Math.Max(1, Math.Min(50, p.MaxRepeats));
            switchBox.Value = Math.Max(0, Math.Min(50, p.CorrectToSwitch));
            loading = false;
            ShowTimingInfo();
            ShowWeights();
        }

        static decimal Sec(double v, double min)
        {
            return (decimal)Math.Round(Math.Max(min, Math.Min(120, v)), 2);
        }

        void ShowWeights()
        {
            bool hasMouse = currentMouse.Length > 0;
            weightBeforeBox.Enabled = weightAfterBox.Enabled = hasMouse;
            var b = session.WeightBefore;
            var a = session.WeightAfter;
            weightBeforeBox.Text = hasMouse && !double.IsNaN(b) ? b.ToString("0.0#", CultureInfo.InvariantCulture) : "";
            weightAfterBox.Text = hasMouse && !double.IsNaN(a) ? a.ToString("0.0#", CultureInfo.InvariantCulture) : "";
            weightInfo.ForeColor = Color.Gray;
            weightInfo.Text = hasMouse ? session.LastWeightText : "(enter a mouse ID first)";
        }

        void CommitWeights()
        {
            if (currentMouse.Length == 0) return;
            double before, after;
            if (!TryWeight(weightBeforeBox.Text, out before) || !TryWeight(weightAfterBox.Text, out after))
            {
                weightInfo.ForeColor = Color.FromArgb(207, 34, 46);
                weightInfo.Text = "weight must be a number in grams, e.g. 24.3";
                return;
            }
            if (Same(before, session.WeightBefore) && Same(after, session.WeightAfter)) return;
            session.SetWeights(before, after);
            weightInfo.ForeColor = Color.FromArgb(46, 160, 67);
            string change = !double.IsNaN(before) && !double.IsNaN(after)
                ? string.Format(CultureInfo.InvariantCulture, "   change {0:+0.0#;-0.0#;0} g", after - before) : "";
            weightInfo.Text = "saved " + DateTime.Now.ToString("HH:mm") + change + "   |   " + session.LastWeightText;
        }

        static bool Same(double a, double b) { return double.IsNaN(a) ? double.IsNaN(b) : a == b; }

        static bool TryWeight(string text, out double value)
        {
            value = double.NaN;
            text = text.Trim().Replace(',', '.');
            if (text.Length == 0) return true;
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0 && value < 100;
        }

        static NumericUpDown MakeSecondsBox(double value)
        {
            return new NumericUpDown
            {
                Minimum = 0, Maximum = 120, Increment = 0.1m, DecimalPlaces = 2, Width = 70,
                Value = Sec(value, 0),
                Margin = new Padding(4, 4, 4, 0)
            };
        }

        static NumericUpDown MakeMsBox(int value)
        {
            return new NumericUpDown { Minimum = 0, Maximum = 1000, Width = 65, Margin = new Padding(4, 4, 4, 0), Value = Math.Max(0, Math.Min(1000, value)) };
        }

        static NumericUpDown MakePositionBox(int value, int minimum)
        {
            return new NumericUpDown
            {
                Minimum = minimum, Maximum = 2000, Increment = 10, Width = 80,
                Value = Math.Max(minimum, Math.Min(2000, value)),
                Margin = new Padding(4, 4, 4, 0)
            };
        }

        static Label MakeLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, Margin = new Padding(4, 7, 0, 0) };
        }

        static Button MakeSmallButton(string text)
        {
            return new Button { Text = text, Width = 50, Height = 28, Margin = new Padding(2, 2, 4, 0) };
        }

        static Button MakeButton(string text, Color color)
        {
            var b = new Button { Text = text, Width = 110, Height = 34, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = color };
            b.FlatAppearance.BorderSize = 0;
            b.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            return b;
        }

        void SetRunning(bool running)
        {
            startButton.Enabled = !running;
            stopButton.Enabled = running;
            mouseBox.Enabled = !running;
            goRetracted.Enabled = goExtended.Enabled = goWait.Enabled = !running;
            odorLButton.Enabled = odorRButton.Enabled = !running;
            startButton.BackColor = running ? Color.Silver : Color.FromArgb(46, 160, 67);
            stopButton.BackColor = running ? Color.FromArgb(207, 34, 46) : Color.Silver;
        }

        public void Post(string text, bool running, TrialResult[] results, bool odorL, bool odorR, double[][] switchRates)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    status.Text = text;
                    SetRunning(running);
                    ShowOdor(odorL, odorR);
                    plot.SetResults(results);
                    switchPlot.SetRates(switchRates);
                });
            }
            catch (InvalidOperationException) { }
        }

        public void CloseFromTask()
        {
            if (!IsHandleCreated || IsDisposed) return;
            try { BeginInvoke((MethodInvoker)delegate { closingFromTask = true; Close(); }); }
            catch (InvalidOperationException) { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!closingFromTask) session.StopTrials();
            base.OnFormClosing(e);
        }
    }

    // Last 50 trials, one row per trial type (LR, RL, LL, RR) with that type's first-port-right %
    // (session and last 10) at the right. Circle = hard, square = easy.
    // Green = correct, orange = first only, red X = wrong, grey dot = miss.
    // Trial timeline sketch for the window (2026-12-21, user): odor 1, gap, odor 2, the spout
    // command and the estimated time the spouts are in reach, redrawn as the timing boxes change.
    internal class TimingDiagram : Control
    {
        double odor1, gap, odor2, move, reach;

        public TimingDiagram()
        {
            DoubleBuffered = true;
            BackColor = Color.White;
            Font = new Font("Segoe UI", 8.5f);
        }

        public void SetTimes(double odor1, double gap, double odor2, double move, double reach)
        {
            this.odor1 = odor1; this.gap = gap; this.odor2 = odor2; this.move = move; this.reach = reach;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            double end2 = odor1 + gap + odor2;
            double tMax = Math.Max(end2, reach) + 0.6, tMin = -0.3;
            float x0 = 150, x1 = Width - 12;
            Func<double, float> X = t => (float)(x0 + (t - tMin) / (tMax - tMin) * (x1 - x0));
            var grey = new SolidBrush(Color.FromArgb(110, 110, 110));
            const float yOdor = 4, yS = 26, hRow = 18, yAxis = 50;
            g.DrawString("Odors", Font, grey, 4, yOdor + 2);
            g.DrawString("Spouts", Font, grey, 4, yS + 2);

            // odors
            var c1 = Color.FromArgb(130, 90, 200); var c2 = Color.FromArgb(40, 150, 110);
            FillBar(g, X(0), X(odor1), yOdor, hRow, c1, string.Format(CultureInfo.InvariantCulture, "Odor 1  {0:0.##} s", odor1));
            FillBar(g, X(odor1 + gap), X(end2), yOdor, hRow, c2, string.Format(CultureInfo.InvariantCulture, "Odor 2  {0:0.##} s", odor2));

            // spouts: out of reach, moving (command -> est. reach), in reach
            using (var b = new SolidBrush(Color.FromArgb(225, 225, 225))) g.FillRectangle(b, X(tMin), yS, X(move) - X(tMin), hRow);
            using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(new PointF(X(move) - 1, 0), new PointF(X(reach) + 1, 0),
                Color.FromArgb(225, 225, 225), Color.FromArgb(240, 150, 40)))
                g.FillRectangle(b, X(move), yS, Math.Max(1, X(reach) - X(move)), hRow);
            using (var b = new SolidBrush(Color.FromArgb(240, 150, 40))) g.FillRectangle(b, X(reach), yS, X(tMax) - X(reach), hRow);
            g.DrawString("out of reach", Font, grey, X(tMin) + 3, yS + 2);
            using (var pen = new Pen(Color.Black, 1.5f)) g.DrawLine(pen, X(move), yS - 2, X(move), yS + hRow + 2);
            using (var pen = new Pen(Color.FromArgb(200, 60, 40), 1.5f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                g.DrawLine(pen, X(reach), yOdor - 2, X(reach), yS + hRow + 2);
            var lbl = "in reach (est.)";
            g.DrawString(lbl, Font, Brushes.White, X(reach) + 3, yS + 2);
            var mv = "move";
            var sz = g.MeasureString(mv, Font);
            if (X(move) - sz.Width - 2 > X(tMin) + 75) g.DrawString(mv, Font, Brushes.Black, X(move) - sz.Width - 2, yS + 2);

            // axis: s from odor 1 onset
            using (var pen = new Pen(Color.FromArgb(150, 150, 150))) g.DrawLine(pen, X(tMin), yAxis, X(tMax), yAxis);
            double step = tMax - tMin > 8 ? 1 : 0.5;
            for (double t = 0; t <= tMax + 1e-9; t += step)
            {
                g.DrawLine(Pens.Gray, X(t), yAxis, X(t), yAxis + 4);
                if (Math.Abs(t - Math.Round(t)) < 1e-9)
                {
                    var s = t.ToString("0", CultureInfo.InvariantCulture);
                    var w = g.MeasureString(s, Font).Width;
                    g.DrawString(s, Font, grey, X(t) - w / 2, yAxis + 4);
                }
            }
            g.DrawString("s from odor 1 onset", Font, grey, 4, yAxis + 2);
        }

        void FillBar(Graphics g, float xa, float xb, float y, float h, Color c, string label)
        {
            if (xb <= xa) return;
            using (var b = new SolidBrush(c)) g.FillRectangle(b, xa, y, xb - xa, h);
            var sz = g.MeasureString(label, Font);
            if (sz.Width + 6 < xb - xa) g.DrawString(label, Font, Brushes.White, xa + 3, y + 2);
        }
    }
    // 1 / time to first switch per trial type, as dot clouds, with rank-sum tests LR vs LL and RL vs RR
    // (2026-12-21, user). 0 = the mouse never licked the other spout before the next trial.
    internal class SwitchPlot : Control
    {
        double[][] rates = { new double[0], new double[0], new double[0], new double[0] };
        static readonly string[] Names = { "LR", "LL", "RL", "RR" };
        static readonly int[] TypeOf = { 0, 2, 1, 3 };   // column -> trial type index (0 LR, 1 RL, 2 LL, 3 RR)

        public SwitchPlot()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.White;
            Font = new Font("Segoe UI", 8.5f);
        }

        public void SetRates(double[][] r)
        {
            if (r == null || r.Length != 4) return;
            rates = r;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            var grey = new SolidBrush(Color.FromArgb(100, 100, 100));
            g.DrawString("1 / time to first switch (1/s), 0 = none", Font, Brushes.Black, 6, 4);
            int left = 44, right = 10, top = 58, bottom = 54;
            var area = new Rectangle(left, top, Width - left - right, Height - top - bottom);
            if (area.Width < 60 || area.Height < 40) return;

            double yMax = 4;
            foreach (var arr in rates) foreach (var v in arr) yMax = Math.Max(yMax, v);
            yMax = Math.Ceiling(yMax);
            Func<double, float> Y = v => (float)(area.Bottom - v / yMax * area.Height);
            double step = yMax > 10 ? 4 : yMax > 5 ? 2 : 1;
            for (double v = 0; v <= yMax + 1e-9; v += step)
            {
                using (var pen = new Pen(Color.FromArgb(230, 230, 230))) g.DrawLine(pen, area.Left, Y(v), area.Right, Y(v));
                var s = v.ToString("0", CultureInfo.InvariantCulture);
                g.DrawString(s, Font, grey, area.Left - 6 - g.MeasureString(s, Font).Width, Y(v) - 7);
            }
            g.DrawLine(Pens.Gray, area.Left, area.Bottom, area.Right, area.Bottom);

            float colW = area.Width / 4f;
            var hard = Color.FromArgb(110, 70, 190); var easyC = Color.FromArgb(230, 130, 30);
            for (int c = 0; c < 4; c++)
            {
                var data = rates[TypeOf[c]];
                float xc = area.Left + colW * (c + 0.5f);
                var col = c % 2 == 0 ? hard : easyC;
                using (var b = new SolidBrush(Color.FromArgb(150, col)))
                    for (int i = 0; i < data.Length; i++)
                    {
                        // fixed jitter from the trial's position, so dots don't jump on redraw
                        double j = ((i * 0.6180339887) % 1.0) - 0.5;
                        float x = xc + (float)(j * colW * 0.55);
                        g.FillEllipse(b, x - 2.5f, Y(data[i]) - 2.5f, 5, 5);
                    }
                if (data.Length > 0)
                {
                    double med = Median(data);
                    using (var pen = new Pen(Color.Black, 2f)) g.DrawLine(pen, xc - colW * 0.32f, Y(med), xc + colW * 0.32f, Y(med));
                }
                var lbl = Names[c];
                var w = g.MeasureString(lbl, Font).Width;
                using (var b = new SolidBrush(col)) g.DrawString(lbl, new Font(Font, FontStyle.Bold), b, xc - w / 2, area.Bottom + 4);
                var nTxt = "n " + data.Length;
                g.DrawString(nTxt, Font, grey, xc - g.MeasureString(nTxt, Font).Width / 2, area.Bottom + 19);
            }

            // pair tests: LR vs LL (columns 0-1), RL vs RR (columns 2-3)
            for (int pr = 0; pr < 2; pr++)
            {
                var a = rates[TypeOf[2 * pr]]; var b2 = rates[TypeOf[2 * pr + 1]];
                float xa = area.Left + colW * (2 * pr + 0.5f), xb = area.Left + colW * (2 * pr + 1.5f);
                float yb = top - 10;
                g.DrawLine(Pens.Gray, xa, yb, xb, yb);
                g.DrawLine(Pens.Gray, xa, yb, xa, yb + 4);
                g.DrawLine(Pens.Gray, xb, yb, xb, yb + 4);
                double pv = RankSumP(a, b2);
                string t = double.IsNaN(pv) ? "n too small" : "p = " + (pv < 0.001 ? pv.ToString("0.0e0", CultureInfo.InvariantCulture) : pv.ToString("0.000", CultureInfo.InvariantCulture));
                var w = g.MeasureString(t, Font).Width;
                g.DrawString(t, Font, pv < 0.05 ? Brushes.Black : grey, (xa + xb) / 2 - w / 2, yb - 16);
            }
            g.DrawString("bar = median; Mann-Whitney U, 2-sided", Font, grey, 6, Height - 16);
        }

        static double Median(double[] d)
        {
            var s = (double[])d.Clone();
            Array.Sort(s);
            int n = s.Length;
            return n % 2 == 1 ? s[n / 2] : 0.5 * (s[n / 2 - 1] + s[n / 2]);
        }

        // Mann-Whitney U (Wilcoxon rank-sum), normal approximation with tie correction; NaN if either n < 3.
        internal static double RankSumP(double[] a, double[] b)
        {
            int n1 = a.Length, n2 = b.Length, n = n1 + n2;
            if (n1 < 3 || n2 < 3) return double.NaN;
            var all = new double[n]; var grp = new int[n];
            for (int i = 0; i < n1; i++) { all[i] = a[i]; grp[i] = 0; }
            for (int i = 0; i < n2; i++) { all[n1 + i] = b[i]; grp[n1 + i] = 1; }
            var idx = new int[n];
            for (int i = 0; i < n; i++) idx[i] = i;
            Array.Sort((double[])all.Clone(), idx);
            double r1 = 0, tieSum = 0;
            int k = 0;
            while (k < n)
            {
                int m = k;
                while (m + 1 < n && all[idx[m + 1]] == all[idx[k]]) m++;
                double rank = (k + m) / 2.0 + 1;
                int t = m - k + 1;
                tieSum += (double)t * t * t - t;
                for (int q = k; q <= m; q++) if (grp[idx[q]] == 0) r1 += rank;
                k = m + 1;
            }
            double u = r1 - n1 * (n1 + 1) / 2.0;
            double mu = n1 * (double)n2 / 2;
            double sigma2 = n1 * (double)n2 / 12.0 * ((n + 1) - tieSum / ((double)n * (n - 1)));
            if (sigma2 <= 0) return 1;
            double z = (Math.Abs(u - mu) - 0.5) / Math.Sqrt(sigma2);
            if (z < 0) z = 0;
            return Math.Min(1, 2 * NormalUpper(z));
        }

        // upper tail of the standard normal (Abramowitz & Stegun 7.1.26 via erfc)
        static double NormalUpper(double z)
        {
            double x = z / Math.Sqrt(2);
            double t = 1 / (1 + 0.3275911 * x);
            double erfc = t * (0.254829592 + t * (-0.284496736 + t * (1.421413741 + t * (-1.453152027 + t * 1.061405429)))) * Math.Exp(-x * x);
            return 0.5 * erfc;
        }
    }
    internal class TrialPlot : Control
    {
        const int Window = 50;
        TrialResult[] results = new TrialResult[0];

        public TrialPlot()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.White;
        }

        public void SetResults(TrialResult[] r)
        {
            results = r;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            int left = 50, right = 200, top = 30, bottom = 40;
            var area = new Rectangle(left, top, Width - left - right, Height - top - bottom);
            if (area.Width < 50 || area.Height < 30) return;
            int lastTrial = results.Length > 0 ? results[results.Length - 1].Trial : 0;
            int xMax = Math.Max(Window, lastTrial);
            int xMin = xMax - Window + 1;
            Func<int, float> X = t => area.Left + (t - xMin + 0.5f) * area.Width / Window;
            // One row per trial type, top to bottom: LR, RL, LL, RR.
            // Lick-for-water trials (no trial type) go on the LL / RR row of the licked side.
            string[] rowNames = { "LR", "RL", "LL", "RR" };
            Func<int, float> RowY = i => area.Top + area.Height * (i + 0.5f) / 4f;
            Func<TrialResult, int> RowOf = res => res.Seq >= 0 ? res.Seq : res.Side == 0 ? 2 : res.Side == 1 ? 3 : -1;
            // First port right per type (Correct or FirstOnly), misses left out: whole session and last 10 of that type.
            var nAll = new int[4]; var kAll = new int[4];
            var recent = new List<bool>[4];
            for (int i = 0; i < 4; i++) recent[i] = new List<bool>();
            foreach (var res in results)
            {
                if (res.Seq < 0 || res.Outcome == OutcomeMiss) continue;
                bool ok = res.Outcome == OutcomeCorrect || res.Outcome == OutcomeFirstOnly;
                nAll[res.Seq]++; if (ok) kAll[res.Seq]++;
                recent[res.Seq].Add(ok);
            }
            using (var axis = new Pen(Color.FromArgb(200, 200, 200)))
            using (var text = new SolidBrush(Color.FromArgb(90, 90, 90)))
            using (var small = new Font("Segoe UI", 8.5f))
            using (var label = new Font("Segoe UI", 10f, FontStyle.Bold))
            {
                g.DrawRectangle(axis, area);
                for (int i = 0; i < 4; i++)
                {
                    float y = RowY(i);
                    g.DrawLine(axis, area.Left, y, area.Right, y);
                    g.DrawString(rowNames[i], label, text, 14, y - 9);
                    string stat = "-";
                    if (nAll[i] > 0)
                    {
                        int nLast = Math.Min(10, recent[i].Count), kLast = 0;
                        for (int j = recent[i].Count - nLast; j < recent[i].Count; j++) if (recent[i][j]) kLast++;
                        stat = string.Format(CultureInfo.InvariantCulture, "{0:0}% ({1}/{2})   last {3}: {4:0}%",
                            100.0 * kAll[i] / nAll[i], kAll[i], nAll[i], nLast, 100.0 * kLast / nLast);
                    }
                    g.DrawString(stat, small, text, area.Right + 10, y - 8);
                }
                g.DrawString("First port right", small, text, area.Right + 10, 6);
                for (int t = ((xMin + 9) / 10) * 10; t <= xMax; t += 10)
                {
                    if (t < 1) continue;
                    float x = X(t);
                    g.DrawLine(axis, x, area.Bottom, x, area.Bottom + 4);
                    var s = t.ToString(CultureInfo.InvariantCulture);
                    var sz = g.MeasureString(s, small);
                    g.DrawString(s, small, text, x - sz.Width / 2, area.Bottom + 6);
                }
                g.DrawString("Trial", small, text, area.Left + area.Width / 2 - 14, area.Bottom + 20);
                string legend = "row = trial type (odor 1, odor 2)     green correct, orange first only, X wrong, • miss";
                if (g.MeasureString(legend, small).Width > area.Width) legend = "green correct, orange first only, X wrong, • miss";   // narrow window
                g.DrawString(legend, small, text, area.Left, 6);
            }
            using (var green = new Pen(Color.FromArgb(46, 160, 67), 2.5f))
            using (var orange = new Pen(Color.FromArgb(230, 140, 20), 2.5f))
            using (var red = new Pen(Color.FromArgb(207, 34, 46), 2.5f))
            using (var grey = new SolidBrush(Color.FromArgb(150, 150, 150)))
            {
                float r = Math.Min(Math.Min(7f, area.Width / (float)Window * 0.4f), area.Height / 8f * 0.8f);
                foreach (var res in results)
                {
                    if (res.Trial < xMin) continue;
                    float x = X(res.Trial);
                    int row = RowOf(res);
                    float y = row >= 0 ? RowY(row) : area.Top + area.Height / 2f;
                    if (res.Outcome == OutcomeCorrect || res.Outcome == OutcomeFirstOnly)
                    {
                        var pen = res.Outcome == OutcomeCorrect ? green : orange;
                        if (res.Easy) g.DrawRectangle(pen, x - r, y - r, 2 * r, 2 * r);
                        else g.DrawEllipse(pen, x - r, y - r, 2 * r, 2 * r);
                    }
                    else if (res.Outcome == OutcomeWrong) { g.DrawLine(red, x - r, y - r, x + r, y + r); g.DrawLine(red, x - r, y + r, x + r, y - r); }
                    else g.FillEllipse(grey, x - 3, y - 3, 6, 6);
                }
            }
        }
    }
}
