// Order task ("drink the cues") for the Harp Behavior board. Same hardware as SequenceTask/TwoAfcTask.
//
// Idea: the mouse drinks a drop on one port, then (optionally) a drop on the other port. The spout
// goes away for a delay and comes back. The right answer is the port it drank from FIRST (or, with
// TargetRule = 1, LAST). Both spouts are dry at the choice, so a wet spout gives nothing away:
// only the memory of the order does. With Drop2Ms = 0 this is the familiar 2AFC (one drink, return to it).
//
// Trial:
//   PreTrial : spout retracted, PreTrialSeconds.
//   Drink 1  : drop 1 on the first port (Drop1Ms), Drop1LeadSeconds later the spout extends. The mouse
//              must lick that port DrinkLicks times (within DrinkWindowSeconds of the extend).
//   Drink 2  : (Drop2Ms > 0) GapSeconds after drink 1 is done, drop 2 on the other port; the mouse must
//              lick it DrinkLicks times within DrinkWindowSeconds.
//              OneDropFraction of new trials skip drop 2 (mixed in at random; a repeat keeps its kind).
//              A drop not drunk in time = "DrinkMiss": retract, timeout, and the same trial is repeated.
//              DrinkLicks = 0: no licks needed, the spout just stays out with the drop (like the 2AFC sample).
//   Delay    : AfterDrinkSeconds after the last drink, the spout retracts for DelaySeconds.
//   Choice   : spout extends. LicksToChoose licks in a row on one port choose it.
//              target -> RewardMs there ("Correct"), ConsumeSeconds, next trial.
//                 With ReportBoth (and two drinks) the other port must then be chosen within
//                 Item2WindowSeconds -> Reward2Ms ("Correct"); otherwise "FirstOnly".
//              other port -> no water ("Wrong"), retract, TimeoutSeconds. With CorrectionMs > 0 the spout
//                 stays out and the target still pays CorrectionMs if licked within CorrectionWindowSeconds
//                 (still logged "Wrong", Corrected = 1).
//              nothing in ChoiceWindowSeconds -> "Miss", same as wrong.
//   The target port is picked like the 2AFC sample side (Random with max repeats / Blocks / Anti-bias).
//   AntiBiasMaxP caps how lopsided anti-bias can get (its stuck-side rule included).
//
// Safety rules (act at once, no one needs to be watching): RescueAfterSameSide first choices in a row on one
// port -> target the other port until RescueCorrect right there (at most RescueMaxTrials); StopAfterMisses
// misses / drink misses in a row -> finish the session. Every lick and task event is written to
// order_events_<ID>_<time>.csv (PcTime, HarpSeconds, Trial, Event, Port, Phase, Target) for live watching.
//
// Automatic steps: StepParam names one numeric setting (e.g. Drop2Ms) and StepValues a comma list
// ("2,4,6,10,14,20"). StepIndex is the current value. After StepTrials answered trials at a step,
// if accuracy >= StepUpAt and each side >= StepMinSide, the next value is used; below StepDownAt
// (0 = off) the previous one. Each change is saved to the mouse file and noted in the control log.
//
// Remote control: ControlFile (default control\order_control.txt) is read every second and deleted.
// One command per line:
//   mouse A4440 | start | stop | finish (stop after this trial) | set Key=Value | water L [ms] |
//   weights 24.1 23.5 (use - for blank) | status
// Results go to <ControlFile>_log.txt; a status summary is rewritten to control\order_status.txt.
// Write the command file under another name and rename it, so a half-written file is never read.
// The mouse's settings file (mice\<ID>_order.txt) is also re-read at the start of each trial if it
// was changed from outside.
//
// Per-mouse settings: mice\<ID>_order.txt (a mouse without one starts from its 2AFC spout and Y
// positions in mice\<ID>.txt). Weights share mice\<ID>_weights.csv.
//
// Hardware mapping: Left/Right = the MOUSE's left/right (ports per side in RigSides.cs),
//   spout servo = DO2, Y servo = DO3.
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
[Description("Order task: drink one or two drops, then go back to the port drunk first. Input: timestamped digital input state. Output: commands for the Behavior board.")]
public class OrderTask
{
    public OrderTask()
    {
        RetractedPosition = 1650;
        ExtendedPosition = 1900;
        YPosition = 1070;
        PreTrialSeconds = 1.6;
        // Defaults (2026-12-04): the two-drop sequence. Drop 1 lands as the spout arrives, drop 2 on the
        // other port shortly after the first lick, retract, then lick both in the same order.
        Drop1Ms = 20;
        Drop2Ms = 20;
        OneDropFraction = 0.33;
        Drop1LeadSeconds = 0.6;
        DrinkLicks = 1;
        DrinkWindowSeconds = 15;
        GapSeconds = 0.5;
        AfterDrinkSeconds = 1.5;
        DelaySeconds = 0.3;
        ChoiceWindowSeconds = 15;
        LicksToChoose = 1;
        TargetRule = 0;
        RewardMs = 80;
        ReportBoth = true;
        Reward2Ms = 40;
        Licks2ToChoose = 1;
        Item2WindowSeconds = 2;
        ConsumeSeconds = 2;
        TimeoutSeconds = 2;
        MaxRepeats = 3;
        SideSequence = TwoAfcTask.SideSequenceMode.AntiBias;
        StepParam = "";
        StepValues = "";
        StepIndex = 0;
        StepTrials = 30;
        StepUpAt = 0.75;
        StepMinSide = 0.6;
        StepDownAt = 0;
        CorrectionMs = 0;   // off: it paid the reversed sequence (user, 2026-12-04)
        RescueAfterSameSide = 6;
        RescueCorrect = 2;
        RescueMaxTrials = 10;
        StopAfterMisses = 5;
        CorrectionWindowSeconds = 5;
        AntiBiasMaxP = 0.67;
        ControlFile = @"control\order_control.txt";
        SaveVideo = true;
        TrialLogFile = "order_trials.csv";
    }

    [Category("Spout")] [Description("Servo pulse (us) for the retracted / far spout position.")]
    public int RetractedPosition { get; set; }
    [Category("Spout")] [Description("Servo pulse (us) for the extended / close spout position.")]
    public int ExtendedPosition { get; set; }
    [Category("Spout")] [Description("Servo pulse (us) for the Y (medial-lateral) motor on DO3.")]
    public int YPosition { get; set; }

    [Category("Timing")] [Description("Seconds retracted before drop 1.")]
    public double PreTrialSeconds { get; set; }

    [Category("Drinks")] [Description("Valve open time (ms) for drop 1 (first port).")]
    public int Drop1Ms { get; set; }
    [Category("Drinks")] [Description("Valve open time (ms) for drop 2 (other port). 0 = one drink only (2AFC).")]
    public int Drop2Ms { get; set; }
    [Category("Drinks")] [Description("Share of new trials (0-1) that get drop 1 only, mixed in at random, to check the mouse uses the sample. 0 = every trial has both drops (when Drop2Ms > 0).")]
    public double OneDropFraction { get; set; }
    [Category("Drinks")] [Description("Seconds from drop 1 to the spout extending for drink 1.")]
    public double Drop1LeadSeconds { get; set; }
    [Category("Drinks")] [Description("Licks on the port after its drop that count as having drunk it.")]
    public int DrinkLicks { get; set; }
    [Category("Drinks")] [Description("Seconds allowed for each drink; longer = DrinkMiss (trial repeated).")]
    public double DrinkWindowSeconds { get; set; }
    [Category("Drinks")] [Description("Seconds from drink 1 done to drop 2.")]
    public double GapSeconds { get; set; }
    [Category("Drinks")] [Description("Seconds from the last drink done to the spout retracting.")]
    public double AfterDrinkSeconds { get; set; }

    [Category("Choice")] [Description("Seconds the spout stays retracted between the last drink and the choice.")]
    public double DelaySeconds { get; set; }
    [Category("Choice")] [Description("Seconds to choose once the spout extends.")]
    public double ChoiceWindowSeconds { get; set; }
    [Category("Choice")] [Description("Licks in a row on one port that choose it.")]
    public int LicksToChoose { get; set; }
    [Category("Choice")] [Description("0 = the port drunk FIRST is right, 1 = the port drunk LAST.")]
    public int TargetRule { get; set; }
    [Category("Choice")] [Description("Valve open time (ms) for the reward on the right port.")]
    public int RewardMs { get; set; }
    [Category("Choice")] [Description("After a right choice (two drinks), the other port must also be chosen for Reward2Ms.")]
    public bool ReportBoth { get; set; }
    [Category("Choice")] [Description("Valve open time (ms) for the second reward (ReportBoth).")]
    public int Reward2Ms { get; set; }
    [Category("Choice")] [Description("Licks in a row on the other port that pay reward 2.")]
    public int Licks2ToChoose { get; set; }
    [Category("Choice")] [Description("Seconds after reward 1 to choose the other port (ReportBoth).")]
    public double Item2WindowSeconds { get; set; }

    [Category("Timing")] [Description("Seconds to drink after the reward.")]
    public double ConsumeSeconds { get; set; }
    [Category("Timing")] [Description("Seconds of timeout after a wrong choice, a miss or a drink miss.")]
    public double TimeoutSeconds { get; set; }

    [Category("Trials")] [Description("Most trials in a row with the same target port.")]
    public int MaxRepeats { get; set; }
    [Category("Trials")] [Description("How the target port is picked.")]
    public TwoAfcTask.SideSequenceMode SideSequence { get; set; }
    [Category("Trials")] [Description("Anti-bias never makes one side more likely than this (also caps its stuck-side rule). 1 = no cap.")]
    public double AntiBiasMaxP { get; set; }
    [Category("Safety")] [Description("If this many first choices in a row are on one port, the next trials target the other port (see RescueCorrect). 0 = off.")]
    public int RescueAfterSameSide { get; set; }
    [Category("Safety")] [Description("Right answers on the rescue port that end a rescue.")]
    public int RescueCorrect { get; set; }
    [Category("Safety")] [Description("Longest rescue (answered trials).")]
    public int RescueMaxTrials { get; set; }
    [Category("Safety")] [Description("Misses / drink misses in a row that finish the session. 0 = off.")]
    public int StopAfterMisses { get; set; }

    [Category("Choice")] [Description("After a wrong choice the spout stays out and the target pays this (ms) if licked within CorrectionWindowSeconds. 0 = off.")]
    public int CorrectionMs { get; set; }
    [Category("Choice")] [Description("Seconds after a wrong choice to collect the correction drop.")]
    public double CorrectionWindowSeconds { get; set; }

    [Category("Steps")] [Description("Setting changed by the automatic steps (e.g. Drop2Ms). Empty = off.")]
    public string StepParam { get; set; }
    [Category("Steps")] [Description("Comma-separated values for StepParam, in order.")]
    public string StepValues { get; set; }
    [Category("Steps")] [Description("Index (0-based) of the value in use.")]
    public int StepIndex { get; set; }
    [Category("Steps")] [Description("Answered trials at a step before it can change.")]
    public int StepTrials { get; set; }
    [Category("Steps")] [Description("Accuracy over the last StepTrials that moves to the next value.")]
    public double StepUpAt { get; set; }
    [Category("Steps")] [Description("Each side must also be at least this accurate to step up.")]
    public double StepMinSide { get; set; }
    [Category("Steps")] [Description("Accuracy below which the previous value is used again. 0 = never step down.")]
    public double StepDownAt { get; set; }

    [Category("Logging")] [Description("Command file read every second (see the top of OrderTask.cs).")]
    public string ControlFile { get; set; }
    [Category("Logging")] [Description("Starting state of the 'Save video' box. VideoGate nodes follow the box.")]
    public bool SaveVideo { get; set; }
    [Category("Logging")] [Description("Trial log file. Mouse ID and a timestamp are added to the name.")]
    public string TrialLogFile { get; set; }

    public IObservable<HarpMessage> Process(IObservable<Timestamped<DigitalInputs>> source)
    {
        return Observable.Create<HarpMessage>(observer =>
        {
            var session = new Session(this, observer);
            var subscription = source.Subscribe(session.OnInput, observer.OnError);
            session.OpenWindow();
            return new CompositeDisposable(subscription, session);
        });
    }

    internal struct TrialResult
    {
        public int Trial;
        public int Target;    // 0 = L, 1 = R
        public int Outcome;
    }

    internal const int OutcomeCorrect = 0, OutcomeWrong = 1, OutcomeMiss = 2, OutcomeFirstOnly = 3, OutcomeDrinkMiss = 4;

    internal class Session : IDisposable
    {
        const int Left = 0, Right = 1;
        static readonly string[] PortNames = { "L", "R" };
        const int PhaseOther = 0, PhaseDrink1 = 1, PhaseGap1 = 2, PhaseDrink2 = 3, PhaseGap2 = 4,
                  PhaseDelay = 5, PhaseChoice = 6, PhaseItem2 = 7, PhaseCorrection = 8;

        readonly OrderTask p;
        readonly OrderTask d;     // workflow values = defaults for settings a mouse file lacks
        readonly IObserver<HarpMessage> output;
        readonly object gate = new object();
        readonly SerialDisposable timer = new SerialDisposable();
        readonly Random random = new Random();
        System.Threading.Timer controlTimer;
        StreamWriter log;
        StreamWriter events;                    // one row per lick and per task event
        string eventsPath = "";
        readonly List<int> recentChoices = new List<int>();   // first choice of each answered trial
        int rescueSide = -1, rescueLeft, rescueTrials, missRun;
        string logMouse, logPath = "";
        string mouseId = "";
        readonly List<TrialResult> results = new List<TrialResult>();
        readonly List<int> histSides = new List<int>(), histOutcomes = new List<int>();
        readonly List<int> stepSides = new List<int>(), stepCorrect = new List<int>();
        double sidePLeft = double.NaN;
        string sideReason = "";
        TaskWindow window;

        string state = "Waiting for board";
        bool boardReady, yEnabled, running, disposed, finishRequested;
        int token, trial, phase = PhaseOther;
        DigitalInputs previous;
        int licksL, licksR;
        int nCorrect, nFirstOnly, nWrong, nMiss, nDrinkMiss;
        int lastSide = -1, runLength;
        DateTime settingsWritten = DateTime.MinValue;

        // This trial
        int first = -1, second = -1, target = -1;
        bool twoDrinks, repeatPending, isRepeat;
        int ruleUsed;                           // TargetRule at the start of this trial
        double gapUsed = double.NaN, delayUsed = double.NaN;
        int drop1Given, drop2Given, drinkCount;
        DateTime trialStart, drop1Time, drop2Time, choiceStart;
        double drink1Sec = double.NaN, drink2Sec = double.NaN, drink1Harp = double.NaN, drink2Harp = double.NaN;
        int runPort = -1, runCount;
        int choice = -1, item2 = -1, firstLick = -1;
        double choiceSec = double.NaN, choiceHarp = double.NaN, firstLickSec = double.NaN, firstLickHarp = double.NaN, item2Sec = double.NaN;
        DateTime rewardTime;
        DateTime wrongTime;
        bool corrected;                         // wrong, then collected the correction drop
        double correctionSec = double.NaN;
        readonly int[,] phaseLicks = new int[4, 2];   // drink 1, drink 2, delay, choice  x  L, R
        string lastTrialText = "";

        public Session(OrderTask parameters, IObserver<HarpMessage> observer)
        {
            p = parameters;
            output = observer;
            d = (OrderTask)p.MemberwiseClone();
            TwoAfcTask.SaveVideoNow = p.SaveVideo;
            controlTimer = new System.Threading.Timer(delegate { PollControl(); }, null, 1000, 1000);
        }

        public OrderTask P { get { return p; } }
        public bool SaveVideo { get { return TwoAfcTask.SaveVideoNow; } }
        public string MouseId { get { lock (gate) return mouseId; } }

        public void SetSaveVideo(bool on) { lock (gate) { if (!disposed) TwoAfcTask.SaveVideoNow = on; } }

        // ---- Settings (one place that knows every key) ----

        static readonly string[] PositionKeys = { "RetractedPosition", "ExtendedPosition", "YPosition" };

        // Applies one setting from text. Returns "" if fine, otherwise why not.
        string ApplySetting(string key, string text)
        {
            text = (text ?? "").Trim();
            if (key == "StepParam") { p.StepParam = text; return ""; }
            if (key == "StepValues") { p.StepValues = text; return ""; }
            double v;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return "not a number";
            int i = (int)Math.Round(v);
            bool ok = true;
            switch (key)
            {
                case "RetractedPosition": ok = i >= 1000 && i <= 2000; if (ok) p.RetractedPosition = i; break;
                case "ExtendedPosition": ok = i >= 1000 && i <= 2000; if (ok) p.ExtendedPosition = i; break;
                case "YPosition": ok = i >= 1000 && i <= 2000; if (ok) p.YPosition = i; break;
                case "PreTrialSeconds": ok = v >= 0; if (ok) p.PreTrialSeconds = v; break;
                case "Drop1Ms": ok = i >= 0 && i <= 1000; if (ok) p.Drop1Ms = i; break;
                case "Drop2Ms": ok = i >= 0 && i <= 1000; if (ok) p.Drop2Ms = i; break;
                case "OneDropFraction": ok = v >= 0 && v <= 1; if (ok) p.OneDropFraction = v; break;
                case "Drop1LeadSeconds": ok = v >= 0; if (ok) p.Drop1LeadSeconds = v; break;
                case "DrinkLicks": ok = i >= 0; if (ok) p.DrinkLicks = i; break;
                case "DrinkWindowSeconds": ok = v > 0; if (ok) p.DrinkWindowSeconds = v; break;
                case "GapSeconds": ok = v >= 0; if (ok) p.GapSeconds = v; break;
                case "AfterDrinkSeconds": ok = v >= 0; if (ok) p.AfterDrinkSeconds = v; break;
                case "DelaySeconds": ok = v >= 0; if (ok) p.DelaySeconds = v; break;
                case "ChoiceWindowSeconds": ok = v > 0; if (ok) p.ChoiceWindowSeconds = v; break;
                case "LicksToChoose": ok = i >= 1; if (ok) p.LicksToChoose = i; break;
                case "TargetRule": ok = i == 0 || i == 1; if (ok) p.TargetRule = i; break;
                case "RewardMs": ok = i >= 0 && i <= 1000; if (ok) p.RewardMs = i; break;
                case "ReportBoth": ok = i == 0 || i == 1; if (ok) p.ReportBoth = i == 1; break;
                case "Reward2Ms": ok = i >= 0 && i <= 1000; if (ok) p.Reward2Ms = i; break;
                case "Licks2ToChoose": ok = i >= 1; if (ok) p.Licks2ToChoose = i; break;
                case "Item2WindowSeconds": ok = v >= 0; if (ok) p.Item2WindowSeconds = v; break;
                case "ConsumeSeconds": ok = v >= 0; if (ok) p.ConsumeSeconds = v; break;
                case "TimeoutSeconds": ok = v >= 0; if (ok) p.TimeoutSeconds = v; break;
                case "MaxRepeats": ok = i >= 1; if (ok) p.MaxRepeats = i; break;
                case "SideSequence": ok = i >= 0 && i <= 2; if (ok) p.SideSequence = (TwoAfcTask.SideSequenceMode)i; break;
                case "AntiBiasMaxP": ok = v >= 0.5 && v <= 1; if (ok) p.AntiBiasMaxP = v; break;
                case "RescueAfterSameSide": ok = i >= 0; if (ok) p.RescueAfterSameSide = i; break;
                case "RescueCorrect": ok = i >= 1; if (ok) p.RescueCorrect = i; break;
                case "RescueMaxTrials": ok = i >= 1; if (ok) p.RescueMaxTrials = i; break;
                case "StopAfterMisses": ok = i >= 0; if (ok) p.StopAfterMisses = i; break;
                case "CorrectionMs": ok = i >= 0 && i <= 1000; if (ok) p.CorrectionMs = i; break;
                case "CorrectionWindowSeconds": ok = v >= 0; if (ok) p.CorrectionWindowSeconds = v; break;
                case "StepIndex": ok = i >= 0; if (ok) p.StepIndex = i; break;
                case "StepTrials": ok = i >= 4; if (ok) p.StepTrials = i; break;
                case "StepUpAt": ok = v >= 0 && v <= 1; if (ok) p.StepUpAt = v; break;
                case "StepMinSide": ok = v >= 0 && v <= 1; if (ok) p.StepMinSide = v; break;
                case "StepDownAt": ok = v >= 0 && v <= 1; if (ok) p.StepDownAt = v; break;
                default: return "unknown setting";
            }
            return ok ? "" : "out of range";
        }

        void ApplyDefaults()
        {
            foreach (var prop in typeof(OrderTask).GetProperties())
                if (prop.CanWrite && prop.Name != "ControlFile" && prop.Name != "TrialLogFile" && prop.Name != "SaveVideo")
                    prop.SetValue(p, prop.GetValue(d, null), null);
        }

        static string MiceFile(string id, string suffix)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) id = id.Replace(c, '_');
            return Path.Combine(Path.GetFullPath("mice"), id + suffix);
        }

        string SettingsPath { get { return MiceFile(mouseId, "_order.txt"); } }

        void LoadSettings(string path, bool positionsOnly)
        {
            foreach (var line in File.ReadAllLines(path))
            {
                var hash = line.IndexOf('#');
                var text = hash >= 0 ? line.Substring(0, hash) : line;
                var kv = text.Split(new[] { '=' }, 2);
                if (kv.Length != 2) continue;
                var key = kv[0].Trim();
                if (positionsOnly && Array.IndexOf(PositionKeys, key) < 0) continue;
                ApplySetting(key, kv[1]);
            }
        }

        void SaveSettings()
        {
            if (mouseId.Length == 0) return;
            var ci = CultureInfo.InvariantCulture;
            try
            {
                var path = SettingsPath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllLines(path, new[]
                {
                    "RetractedPosition=" + p.RetractedPosition.ToString(ci),
                    "ExtendedPosition=" + p.ExtendedPosition.ToString(ci),
                    "YPosition=" + p.YPosition.ToString(ci) + "   # medial-lateral motor (DO3)",
                    "PreTrialSeconds=" + p.PreTrialSeconds.ToString(ci) + "   # retracted before drop 1",
                    "Drop1Ms=" + p.Drop1Ms.ToString(ci) + "   # drink 1 (first port)",
                    "Drop2Ms=" + p.Drop2Ms.ToString(ci) + "   # drink 2 (other port); 0 = one drink (2AFC)",
                    "OneDropFraction=" + p.OneDropFraction.ToString(ci) + "   # share of new trials with drop 1 only (mixed in); 0 = none",
                    "Drop1LeadSeconds=" + p.Drop1LeadSeconds.ToString(ci) + "   # drop 1 -> spout extends",
                    "DrinkLicks=" + p.DrinkLicks.ToString(ci) + "   # licks that count as drinking a drop; 0 = none needed (spout just stays out AfterDrinkSeconds)",
                    "DrinkWindowSeconds=" + p.DrinkWindowSeconds.ToString(ci) + "   # time to drink each drop; else DrinkMiss (repeated)",
                    "GapSeconds=" + p.GapSeconds.ToString(ci) + "   # drink 1 done -> drop 2",
                    "AfterDrinkSeconds=" + p.AfterDrinkSeconds.ToString(ci) + "   # last drink done -> spout retracts",
                    "DelaySeconds=" + p.DelaySeconds.ToString(ci) + "   # retracted before the choice",
                    "ChoiceWindowSeconds=" + p.ChoiceWindowSeconds.ToString(ci),
                    "LicksToChoose=" + p.LicksToChoose.ToString(ci),
                    "TargetRule=" + p.TargetRule.ToString(ci) + "   # 0 = port drunk first is right, 1 = port drunk last",
                    "RewardMs=" + p.RewardMs.ToString(ci),
                    "ReportBoth=" + (p.ReportBoth ? "1" : "0") + "   # 1 = after a right choice, the other port pays Reward2Ms",
                    "Reward2Ms=" + p.Reward2Ms.ToString(ci),
                    "Licks2ToChoose=" + p.Licks2ToChoose.ToString(ci),
                    "Item2WindowSeconds=" + p.Item2WindowSeconds.ToString(ci),
                    "ConsumeSeconds=" + p.ConsumeSeconds.ToString(ci) + "   # drink time after the reward",
                    "TimeoutSeconds=" + p.TimeoutSeconds.ToString(ci) + "   # after wrong / miss / drink miss",
                    "MaxRepeats=" + p.MaxRepeats.ToString(ci),
                    "SideSequence=" + ((int)p.SideSequence).ToString(ci) + "   # target port: 0 = random, 1 = blocks, 2 = anti-bias",
                    "AntiBiasMaxP=" + p.AntiBiasMaxP.ToString(ci) + "   # anti-bias never above this for one side; 1 = no cap",
                    "CorrectionMs=" + p.CorrectionMs.ToString(ci) + "   # after wrong: target still pays this if licked in time; 0 = off",
                    "CorrectionWindowSeconds=" + p.CorrectionWindowSeconds.ToString(ci),
                    "RescueAfterSameSide=" + p.RescueAfterSameSide.ToString(ci) + "   # this many choices in a row on one port -> trials on the other port; 0 = off",
                    "RescueCorrect=" + p.RescueCorrect.ToString(ci) + "   # right answers there that end the rescue",
                    "RescueMaxTrials=" + p.RescueMaxTrials.ToString(ci) + "   # longest rescue",
                    "StopAfterMisses=" + p.StopAfterMisses.ToString(ci) + "   # misses in a row that finish the session; 0 = off",
                    "StepParam=" + p.StepParam + "   # setting changed by the automatic steps; empty = off",
                    "StepValues=" + p.StepValues + "   # comma-separated values, in order",
                    "StepIndex=" + p.StepIndex.ToString(ci) + "   # value in use (0 = first)",
                    "StepTrials=" + p.StepTrials.ToString(ci) + "   # answered trials before a step can change",
                    "StepUpAt=" + p.StepUpAt.ToString(ci) + "   # accuracy to move up",
                    "StepMinSide=" + p.StepMinSide.ToString(ci) + "   # each side at least this to move up",
                    "StepDownAt=" + p.StepDownAt.ToString(ci) + "   # accuracy to move back down; 0 = never"
                });
                settingsWritten = File.GetLastWriteTimeUtc(path);
            }
            catch (IOException) { }
        }

        // The mouse file was edited from outside since we last wrote it: read it again.
        void ReloadIfChanged()
        {
            if (mouseId.Length == 0) return;
            try
            {
                var path = SettingsPath;
                if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) <= settingsWritten) return;
                int y = p.YPosition;
                LoadSettings(path, false);
                ApplyStepValue();
                SaveSettings();
                if (y != p.YPosition) MoveYOnly();
                ControlLog("settings file changed: reloaded");
                RefreshWindowSettings();
            }
            catch (IOException) { }
        }

        // ---- Automatic steps ----

        double[] StepList()
        {
            var list = new List<double>();
            foreach (var s in (p.StepValues ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                double v;
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) list.Add(v);
            }
            return list.ToArray();
        }

        bool StepsOn { get { return !string.IsNullOrEmpty(p.StepParam) && StepList().Length > 0; } }

        string StepValueText()
        {
            var list = StepList();
            if (!StepsOn) return "";
            return list[Math.Max(0, Math.Min(list.Length - 1, p.StepIndex))].ToString("0.###", CultureInfo.InvariantCulture);
        }

        // Makes StepParam equal to StepValues[StepIndex].
        void ApplyStepValue()
        {
            if (!StepsOn) return;
            var list = StepList();
            p.StepIndex = Math.Max(0, Math.Min(list.Length - 1, p.StepIndex));
            var why = ApplySetting(p.StepParam, StepValueText());
            if (why.Length > 0) ControlLog("step setting " + p.StepParam + " = " + StepValueText() + ": " + why);
        }

        void CheckStep()
        {
            if (!StepsOn) return;
            int n = stepCorrect.Count;
            if (n < Math.Max(4, p.StepTrials)) return;
            int from = n - p.StepTrials, c = 0;
            int[] sn = new int[2], sc = new int[2];
            for (int i = from; i < n; i++) { c += stepCorrect[i]; sn[stepSides[i]]++; sc[stepSides[i]] += stepCorrect[i]; }
            double acc = (double)c / p.StepTrials;
            bool sidesOk = sn[0] >= 3 && sn[1] >= 3 && (double)sc[0] / sn[0] >= p.StepMinSide && (double)sc[1] / sn[1] >= p.StepMinSide;
            var list = StepList();
            int old = p.StepIndex;
            if (acc >= p.StepUpAt && sidesOk && p.StepIndex < list.Length - 1) p.StepIndex++;
            else if (p.StepDownAt > 0 && acc < p.StepDownAt && p.StepIndex > 0) p.StepIndex--;
            if (p.StepIndex == old) return;
            ApplyStepValue();
            SaveSettings();
            ControlLog(string.Format(CultureInfo.InvariantCulture,
                "step {0}: {1} {2} -> {3} (last {4}: {5:0}% right, L {6}/{7}, R {8}/{9})",
                p.StepIndex > old ? "up" : "down", p.StepParam,
                list[old].ToString("0.###", CultureInfo.InvariantCulture), StepValueText(),
                p.StepTrials, 100 * acc, sc[0], sn[0], sc[1], sn[1]));
            stepSides.Clear(); stepCorrect.Clear();
            RefreshWindowSettings();
        }

        // ---- Window-side changes ----

        public void Change(Action<OrderTask> edit)
        {
            lock (gate)
            {
                if (disposed) return;
                int r = p.RetractedPosition, e = p.ExtendedPosition, y = p.YPosition;
                string sp = p.StepParam, sv = p.StepValues; int si = p.StepIndex;
                edit(p);
                p.MaxRepeats = Math.Max(1, p.MaxRepeats);
                p.LicksToChoose = Math.Max(1, p.LicksToChoose);
                p.Licks2ToChoose = Math.Max(1, p.Licks2ToChoose);
                p.DrinkLicks = Math.Max(0, p.DrinkLicks);
                if (sp != p.StepParam || sv != p.StepValues || si != p.StepIndex)
                {
                    ApplyStepValue();
                    stepSides.Clear(); stepCorrect.Clear();
                    RefreshWindowSettings();
                }
                SaveSettings();
                AfterPositionChange(r, e, y);
                UpdateWindow();
            }
        }

        void AfterPositionChange(int r, int e, int y)
        {
            if (y != p.YPosition) MoveYOnly();
            if (!boardReady) return;
            bool extended = phase == PhaseDrink1 || phase == PhaseGap1 || phase == PhaseDrink2 || phase == PhaseGap2 || phase == PhaseChoice || phase == PhaseItem2 || phase == PhaseCorrection;
            if (extended && e != p.ExtendedPosition) Extend();
            else if (!extended && r != p.RetractedPosition) Retract();
        }

        void RefreshWindowSettings()
        {
            if (window != null) window.RefreshSettings(mouseId);
        }

        // ---- Remote control file ----

        string ControlPath { get { return Path.GetFullPath(string.IsNullOrEmpty(p.ControlFile) ? @"control\order_control.txt" : p.ControlFile); } }

        void ControlLog(string text)
        {
            try
            {
                var path = Path.Combine(Path.GetDirectoryName(ControlPath), Path.GetFileNameWithoutExtension(ControlPath) + "_log.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + (mouseId.Length > 0 ? mouseId : "-") + "  " + text + Environment.NewLine);
            }
            catch (IOException) { }
        }

        int polling;

        void PollControl()
        {
            if (Interlocked.CompareExchange(ref polling, 1, 0) != 0) return;
            try { PollControlOnce(); }
            finally { Interlocked.Exchange(ref polling, 0); }
        }

        void PollControlOnce()
        {
            string[] lines;
            try
            {
                var path = ControlPath;
                if (!File.Exists(path)) return;
                if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalSeconds < 0.3) return;   // still being written
                lines = File.ReadAllLines(path);
                File.Delete(path);
            }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                string result;
                try { result = RunCommand(line); }
                catch (Exception ex) { result = "error: " + ex.Message; }
                lock (gate) { ControlLog("> " + line + "   -> " + result); WriteStatus(); }
            }
        }

        string RunCommand(string line)
        {
            var parts = line.Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries);
            var cmd = parts[0].ToLowerInvariant();
            var arg = parts.Length > 1 ? parts[1].Trim() : "";
            switch (cmd)
            {
                case "mouse":
                    if (!SetMouse(arg)) return "refused (stop trials first)";
                    if (window != null) window.RefreshSettings(arg);
                    return "mouse " + arg + ", settings " + SettingsPath;
                case "start":
                    lock (gate) { if (mouseId.Length == 0) return "refused (no mouse)"; if (running) return "already running"; }
                    StartTrials();
                    return "started";
                case "stop":
                    StopTrials();
                    return "stopped";
                case "finish":
                    lock (gate) { if (!running) return "not running"; finishRequested = true; }
                    return "will stop when this trial ends";
                case "set":
                    {
                        var kv = arg.Split(new[] { '=' }, 2);
                        if (kv.Length != 2) return "use: set Key=Value";
                        var key = kv[0].Trim();
                        string why = "";
                        Change(t => { why = ApplySetting(key, kv[1]); });
                        lock (gate) { if (why.Length == 0) RefreshWindowSettings(); }
                        return why.Length == 0 ? "ok" : why;
                    }
                case "water":
                    {
                        var a = arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        int port = a.Length > 0 && a[0].ToUpperInvariant() == "R" ? Right : Left;
                        int ms;
                        if (a.Length < 2 || !int.TryParse(a[1], out ms)) ms = p.RewardMs;
                        ms = Math.Max(0, Math.Min(500, ms));
                        lock (gate) { if (!boardReady) InitBoard(); Valve(port, ms); }
                        return "water " + PortNames[port] + " " + ms + " ms";
                    }
                case "weights":
                    {
                        var a = arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        double b = a.Length > 0 ? ParseWeight(a[0]) : double.NaN, af = a.Length > 1 ? ParseWeight(a[1]) : double.NaN;
                        SetWeights(b, af);
                        if (window != null) window.RefreshSettings(MouseId);
                        return "weights saved";
                    }
                case "status":
                    return "ok";
                default:
                    return "unknown command";
            }
        }

        void WriteStatus()
        {
            try
            {
                var path = Path.Combine(Path.GetDirectoryName(ControlPath), "order_status.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var ci = CultureInfo.InvariantCulture;
                File.WriteAllText(path, string.Join(Environment.NewLine, new[]
                {
                    "Updated=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", ci),
                    "Mouse=" + mouseId,
                    "Running=" + (running ? "1" : "0"),
                    "State=" + state,
                    "Trial=" + trial.ToString(ci),
                    string.Format(ci, "Correct={0} FirstOnly={1} Wrong={2} Miss={3} DrinkMiss={4}", nCorrect, nFirstOnly, nWrong, nMiss, nDrinkMiss),
                    "Last20=" + Recent20(),
                    "Step=" + (StepsOn ? string.Format(ci, "{0} index {1} = {2} ({3} answered at this step)", p.StepParam, p.StepIndex, StepValueText(), stepCorrect.Count) : "off"),
                    "Rescue=" + (rescueSide >= 0 ? PortNames[rescueSide] + " (" + rescueLeft + " right still needed)" : "none"),
                    "Events=" + eventsPath,
                    "TrialLog=" + logPath,
                    "Settings=" + (mouseId.Length > 0 ? SettingsPath : ""),
                    "LastTrial=" + lastTrialText
                }) + Environment.NewLine);
            }
            catch (IOException) { }
        }

        // ---- Log ----

        void EnsureLog()
        {
            var id = mouseId.Length > 0 ? mouseId : "noID";
            if (log != null && logMouse == id) return;
            if (log != null) log.Dispose();
            var name = string.IsNullOrEmpty(p.TrialLogFile) ? "order_trials.csv" : p.TrialLogFile;
            logPath = Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(name)),
                Path.GetFileNameWithoutExtension(name) + "_" + id + DateTime.Now.ToString("_yyyy-MM-dd_HH-mm-ss") + Path.GetExtension(name));
            log = new StreamWriter(logPath);
            logMouse = id;
            if (events != null) events.Dispose();
            eventsPath = Path.Combine(Path.GetDirectoryName(logPath), Path.GetFileName(logPath).Replace("trials", "events"));
            events = new StreamWriter(eventsPath);
            events.WriteLine("PcTime,HarpSeconds,Trial,Event,Port,Phase,Target");
            events.Flush();
            log.WriteLine("Trial,MouseID,Sequence,FirstPort,SecondPort,Target,TargetRule,Outcome,Choice,ChoiceSec,ChoiceHarpSeconds,FirstLick,FirstLickSec,FirstLickHarpSeconds,Item2,Item2Sec,TrialStart,Drop1Time,Drop1Ms,Drink1Sec,Drink1HarpSeconds,Drop2Time,Drop2Ms,Drink2Sec,Drink2HarpSeconds,ChoiceStart,Drop1LeadSec,DrinkLicks,DrinkWindowSec,GapSec,AfterDrinkSec,DelaySec,LicksToChoose,ChoiceWindowSec,RewardMs,ReportBoth,Reward2Ms,Licks2ToChoose,Item2WindowSec,PreTrialSec,ConsumeSec,TimeoutSec,Drink1LicksL,Drink1LicksR,Drink2LicksL,Drink2LicksR,DelayLicksL,DelayLicksR,ChoiceLicksL,ChoiceLicksR,RetractedPos,ExtendedPos,YPos,SideSequence,MaxRepeats,AntiBiasPLeft,SideRule,Repeat,StepParam,StepIndex,StepValue,SaveVideo,ValveScaleL,ValveScaleR,Corrected,CorrectionSec,CorrectionMs,AntiBiasMaxP,Sides,OneDropFraction");
            log.Flush();
        }

        public bool SetMouse(string id)
        {
            lock (gate)
            {
                if (disposed || running) return false;
                id = (id ?? "").Trim();
                if (id == mouseId) return true;
                mouseId = id;
                trial = 0; nCorrect = nFirstOnly = nWrong = nMiss = nDrinkMiss = 0; licksL = licksR = 0;
                lastSide = -1; runLength = 0; lastTrialText = ""; repeatPending = false;
                results.Clear(); histSides.Clear(); histOutcomes.Clear(); stepSides.Clear(); stepCorrect.Clear();
                recentChoices.Clear(); rescueSide = -1; rescueLeft = rescueTrials = missRun = 0;
                if (id.Length > 0)
                {
                    ApplyDefaults();
                    if (File.Exists(SettingsPath)) LoadSettings(SettingsPath, false);
                    else if (File.Exists(MiceFile(id, ".txt"))) LoadSettings(MiceFile(id, ".txt"), true);   // 2AFC file: positions only
                    ApplyStepValue();
                    SaveSettings();
                }
                LoadWeights();
                if (boardReady) { Retract(); MoveY(); }
                WriteStatus();
                UpdateWindow();
                return true;
            }
        }

        // ---- Body weights (shared with the other tasks: mice\<id>_weights.csv) ----

        double weightBefore = double.NaN, weightAfter = double.NaN;
        string lastWeightText = "";
        const string WeightsHeader = "Date,BeforeG,AfterG,ChangeG,Updated";

        public double WeightBefore { get { lock (gate) return weightBefore; } }
        public double WeightAfter { get { lock (gate) return weightAfter; } }
        public string LastWeightText { get { lock (gate) return lastWeightText; } }

        void LoadWeights()
        {
            weightBefore = weightAfter = double.NaN;
            lastWeightText = "";
            if (mouseId.Length == 0) return;
            var path = MiceFile(mouseId, "_weights.csv");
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
            double v;
            return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0 ? v : double.NaN;
        }

        public void SetWeights(double before, double after)
        {
            lock (gate)
            {
                if (disposed || mouseId.Length == 0) return;
                weightBefore = before; weightAfter = after;
                try
                {
                    var ci = CultureInfo.InvariantCulture;
                    var path = MiceFile(mouseId, "_weights.csv");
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

        // ---- Board ----

        public void OpenWindow()
        {
            var w = TaskWindow.Open(this);
            lock (gate) { window = w; UpdateWindow(); }
        }

        void InitBoard()
        {
            boardReady = true;
            Send(EnableServos.FromPayload(MessageType.Write, ServoOutputs.ServoOutput2 | ServoOutputs.ServoOutput3));
            Send(ServoMotor2Period.FromPayload(MessageType.Write, 20000));
            Send(ServoMotor3Period.FromPayload(MessageType.Write, 20000));
            Send(OutputPulseEnable.FromPayload(MessageType.Write, DigitalOutputs.SupplyPort0 | DigitalOutputs.SupplyPort1));
            Retract();
            MoveY();
        }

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

        public void GoY() { lock (gate) { if (!disposed) MoveYOnly(); } }

        public void StartTrials()
        {
            lock (gate)
            {
                if (disposed || running) return;
                running = true;
                finishRequested = false;
                EnsureLog();
                if (!boardReady) InitBoard();
                ControlLog("start (log " + Path.GetFileName(logPath) + ")");
                GoPreTrial();
            }
        }

        public void StopTrials()
        {
            lock (gate)
            {
                if (disposed || !running) return;
                running = false;
                finishRequested = false;
                token++;
                phase = PhaseOther;
                state = "Stopped";
                if (boardReady) Retract();
                ControlLog("stop after trial " + trial);
                Event("stop", -1, double.NaN);
                WriteStatus();
                UpdateWindow();
            }
        }

        // "Go" buttons, only while stopped. which: 0 = retracted, 1 = extended.
        public void MoveSpout(int which)
        {
            lock (gate)
            {
                if (disposed || running) return;
                if (!boardReady) InitBoard();
                if (which == 1) Extend(); else Retract();
            }
        }

        public void ManualWater(int port)
        {
            lock (gate)
            {
                if (disposed) return;
                if (!boardReady) InitBoard();
                Valve(port, p.RewardMs);
            }
        }

        public void OnInput(Timestamped<DigitalInputs> input)
        {
            lock (gate)
            {
                if (disposed) return;
                var current = input.Value;
                if (!boardReady)
                {
                    previous = current;
                    InitBoard();
                    UpdateWindow();
                    return;
                }
                var onsets = current & ~previous;
                previous = current;
                bool lickL = (onsets & RigSides.Lick(RigSides.Left)) != 0;
                bool lickR = (onsets & RigSides.Lick(RigSides.Right)) != 0;
                if (!lickL && !lickR) return;
                if (lickL) licksL++;
                if (lickR) licksR++;
                if (running)
                {
                    // both at once (rare): the left one counts first, like the 2AFC choice
                    if (lickL) Lick(Left, input.Seconds);
                    if (lickR) Lick(Right, input.Seconds);
                }
                UpdateWindow();
            }
        }

        static int LickBin(int ph)
        {
            switch (ph)
            {
                case PhaseDrink1: case PhaseGap1: return 0;
                case PhaseDrink2: case PhaseGap2: return 1;
                case PhaseDelay: return 2;
                case PhaseChoice: case PhaseItem2: case PhaseCorrection: return 3;
                default: return -1;
            }
        }

        void Lick(int port, double harpSeconds)
        {
            Event("lick", port, harpSeconds);
            int bin = LickBin(phase);
            if (bin >= 0) phaseLicks[bin, port]++;
            switch (phase)
            {
                case PhaseDrink1:
                    if (port != first) return;
                    if (++drinkCount < p.DrinkLicks) return;
                    drink1Sec = (DateTime.Now - drop1Time).TotalSeconds;
                    drink1Harp = harpSeconds;
                    phase = PhaseGap1;
                    if (twoDrinks)
                    {
                        state = "Drink 1 done - drop 2 on " + PortNames[second] + " next";
                        gapUsed = p.GapSeconds;
                        After(gapUsed, GoDrop2);
                    }
                    else
                    {
                        state = "Drink done";
                        After(p.AfterDrinkSeconds, GoDelay);
                    }
                    return;
                case PhaseDrink2:
                    if (port != second) return;
                    if (++drinkCount < p.DrinkLicks) return;
                    drink2Sec = (DateTime.Now - drop2Time).TotalSeconds;
                    drink2Harp = harpSeconds;
                    phase = PhaseGap2;
                    state = "Drink 2 done";
                    After(p.AfterDrinkSeconds, GoDelay);
                    return;
                case PhaseCorrection:
                    if (port != target) return;
                    Valve(target, p.CorrectionMs);
                    Event("correction-drop", target, double.NaN);
                    corrected = true;
                    correctionSec = (DateTime.Now - wrongTime).TotalSeconds;
                    phase = PhaseOther;
                    state = "Consume (correction)";
                    EndTrial(OutcomeWrong, "Wrong");
                    After(p.ConsumeSeconds, GoPreTrial);
                    return;
                case PhaseChoice:
                case PhaseItem2:
                    break;
                default:
                    return;
            }

            if (phase == PhaseChoice && firstLick < 0)
            {
                firstLick = port;
                firstLickSec = (DateTime.Now - choiceStart).TotalSeconds;
                firstLickHarp = harpSeconds;
            }
            if (port == runPort) runCount++;
            else { runPort = port; runCount = 1; }
            int needed = phase == PhaseItem2 ? p.Licks2ToChoose : p.LicksToChoose;
            if (runCount < Math.Max(1, needed)) return;

            if (phase == PhaseChoice)
            {
                choice = port;
                choiceSec = (DateTime.Now - choiceStart).TotalSeconds;
                choiceHarp = harpSeconds;
                if (port == target)
                {
                    Valve(target, p.RewardMs);
                    Event("reward", target, double.NaN);
                    if (p.ReportBoth && twoDrinks)
                    {
                        phase = PhaseItem2;
                        rewardTime = DateTime.Now;
                        runPort = -1; runCount = 0;
                        state = "Right - now waiting for " + PortNames[1 - target];
                        After(p.Item2WindowSeconds, Item2TimeUp);
                    }
                    else
                    {
                        phase = PhaseOther;
                        nCorrect++;
                        state = "Consume";
                        EndTrial(OutcomeCorrect, "Correct");
                        After(p.ConsumeSeconds, GoPreTrial);
                    }
                }
                else
                {
                    nWrong++;
                    if (p.CorrectionMs > 0)
                    {
                        // the target still pays a small drop if the mouse switches to it in time
                        phase = PhaseCorrection;
                        wrongTime = DateTime.Now;
                        state = "Wrong - " + PortNames[target] + " still pays " + p.CorrectionMs + " ms";
                        After(p.CorrectionWindowSeconds, CorrectionTimeUp);
                    }
                    else
                    {
                        phase = PhaseOther;
                        state = "Timeout (wrong)";
                        Retract();
                        EndTrial(OutcomeWrong, "Wrong");
                        After(p.TimeoutSeconds, GoPreTrial);
                    }
                }
            }
            else if (phase == PhaseItem2 && port == 1 - target)
            {
                item2 = port;
                item2Sec = (DateTime.Now - rewardTime).TotalSeconds;
                Valve(port, p.Reward2Ms);
                Event("reward2", port, double.NaN);
                phase = PhaseOther;
                nCorrect++;
                state = "Consume";
                EndTrial(OutcomeCorrect, "Correct");
                After(p.ConsumeSeconds, GoPreTrial);
            }
        }

        // ---- State machine ----

        void GoPreTrial()
        {
            if (finishRequested) { StopTrials(); return; }
            ReloadIfChanged();
            trial++;
            phase = PhaseOther;
            trialStart = DateTime.Now;
            ruleUsed = p.TargetRule;
            isRepeat = repeatPending && first >= 0;
            // a repeat keeps the repeated trial's one-/two-drop kind; a new trial draws it
            if (!isRepeat) twoDrinks = p.Drop2Ms > 0 && !(p.OneDropFraction > 0 && random.NextDouble() < p.OneDropFraction);
            else twoDrinks = twoDrinks && p.Drop2Ms > 0;
            if (!isRepeat)
            {
                target = ChooseTarget();
                first = twoDrinks && ruleUsed == 1 ? 1 - target : target;
            }
            else target = twoDrinks && ruleUsed == 1 ? 1 - first : first;
            repeatPending = false;
            second = 1 - first;
            drop1Given = drop2Given = drinkCount = 0;
            corrected = false; correctionSec = double.NaN;
            gapUsed = delayUsed = double.NaN;
            drink1Sec = drink2Sec = drink1Harp = drink2Harp = double.NaN;
            runPort = -1; runCount = 0;
            choice = item2 = firstLick = -1;
            choiceSec = choiceHarp = firstLickSec = firstLickHarp = item2Sec = double.NaN;
            drop1Time = drop2Time = choiceStart = DateTime.MinValue;
            Array.Clear(phaseLicks, 0, phaseLicks.Length);
            state = "PreTrial (next " + Sequence() + ", target " + PortNames[target] + (isRepeat ? ", repeat" : "") + ")";
            Retract();
            UpdateWindow();
            After(p.PreTrialSeconds, GoDrop1);
        }

        string Sequence() { return PortNames[first] + (twoDrinks ? PortNames[second] : ""); }

        int ChooseTarget()
        {
            int max = Math.Max(1, p.MaxRepeats);
            int side;
            sidePLeft = double.NaN; sideReason = "";
            if (rescueSide >= 0)
            {
                sideReason = "rescue";
                if (rescueSide == lastSide) runLength++; else { lastSide = rescueSide; runLength = 1; }
                return rescueSide;
            }
            if (p.SideSequence == TwoAfcTask.SideSequenceMode.AntiBias)
            {
                double pl; string why;
                side = TwoAfcTask.AntiBiasSide(histSides, histOutcomes, lastSide, runLength, max, random.NextDouble(), out pl, out why);
                double cap = Math.Max(0.5, Math.Min(1, p.AntiBiasMaxP));
                if (cap < 1 && why != "max-run")
                {
                    // capped: the stuck-side rule becomes "cap" odds, and the odds themselves are clipped
                    double pc = why == "stuck-L" ? cap : why == "stuck-R" ? 1 - cap : Math.Max(1 - cap, Math.Min(cap, pl));
                    if (pc != pl || why != "odds") why += "+cap";
                    pl = pc;
                    side = random.NextDouble() < pl ? 0 : 1;
                    if (lastSide >= 0 && side == lastSide && runLength >= max) { side = 1 - lastSide; why = "max-run"; }
                }
                sidePLeft = pl; sideReason = why;
            }
            else if (runLength >= max) side = 1 - lastSide;
            else if (p.SideSequence == TwoAfcTask.SideSequenceMode.Blocks && runLength > 0) side = lastSide;
            else side = random.Next(2);
            if (side == lastSide) runLength++;
            else { lastSide = side; runLength = 1; }
            return side;
        }

        void GoDrop1()
        {
            if (p.Drop1Ms > 0) { Valve(first, p.Drop1Ms); drop1Given = p.Drop1Ms; }
            drop1Time = DateTime.Now;
            Event("drop1", first, double.NaN);
            state = "Drop 1 on " + PortNames[first];
            UpdateWindow();
            After(p.Drop1LeadSeconds, ExtendForDrink1);
        }

        void ExtendForDrink1()
        {
            phase = PhaseDrink1;
            drinkCount = 0;
            Extend();
            Event("extend", -1, double.NaN);
            if (p.DrinkLicks <= 0)
            {
                // no licks needed: the spout just stays out with the drop (like the 2AFC sample)
                phase = PhaseGap1;
                if (twoDrinks) { state = "Drop 1 out - drop 2 on " + PortNames[second] + " next"; gapUsed = p.GapSeconds; After(gapUsed, GoDrop2); }
                else { state = "Sample out"; After(p.AfterDrinkSeconds, GoDelay); }
                UpdateWindow();
                return;
            }
            state = "Waiting for drink 1 on " + PortNames[first];
            UpdateWindow();
            After(p.DrinkWindowSeconds, DrinkMiss);
        }

        void GoDrop2()
        {
            if (p.Drop2Ms <= 0) { GoDelay(); return; }   // drop 2 turned off during this trial
            phase = PhaseDrink2;
            drinkCount = 0;
            Valve(second, p.Drop2Ms);
            drop2Given = p.Drop2Ms;
            drop2Time = DateTime.Now;
            Event("drop2", second, double.NaN);
            if (p.DrinkLicks <= 0)
            {
                phase = PhaseGap2;
                state = "Drop 2 out";
                UpdateWindow();
                After(p.AfterDrinkSeconds, GoDelay);
                return;
            }
            state = "Waiting for drink 2 on " + PortNames[second];
            UpdateWindow();
            After(p.DrinkWindowSeconds, DrinkMiss);
        }

        // Wrong choice, correction drop not collected in time.
        void CorrectionTimeUp()
        {
            phase = PhaseOther;
            state = "Timeout (wrong)";
            Retract();
            EndTrial(OutcomeWrong, "Wrong");
            After(p.TimeoutSeconds, GoPreTrial);
        }

        void DrinkMiss()
        {
            phase = PhaseOther;
            nDrinkMiss++;
            repeatPending = true;
            state = "Timeout (drop not drunk - trial will repeat)";
            Retract();
            EndTrial(OutcomeDrinkMiss, "DrinkMiss");
            After(p.TimeoutSeconds, GoPreTrial);
        }

        void GoDelay()
        {
            phase = PhaseDelay;
            Retract();
            Event("retract", -1, double.NaN);
            state = "Delay";
            UpdateWindow();
            delayUsed = p.DelaySeconds;
            After(delayUsed, GoChoice);
        }

        void GoChoice()
        {
            phase = PhaseChoice;
            runPort = -1; runCount = 0;
            choiceStart = DateTime.Now;
            Extend();
            Event("choice-extend", -1, double.NaN);
            state = "Choice - target " + PortNames[target];
            UpdateWindow();
            After(p.ChoiceWindowSeconds, ChoiceMiss);
        }

        void ChoiceMiss()
        {
            phase = PhaseOther;
            nMiss++;
            state = "Timeout (miss)";
            Retract();
            EndTrial(OutcomeMiss, "Miss");
            After(p.TimeoutSeconds, GoPreTrial);
        }

        void Item2TimeUp()
        {
            phase = PhaseOther;
            nFirstOnly++;
            EndTrial(OutcomeFirstOnly, "FirstOnly");
            GoPreTrial();   // retracts
        }

        // Safety rules that act at once, without waiting for anyone watching.
        void Guardrails(int outcome)
        {
            // Disengaged: StopAfterMisses misses / drink misses in a row -> finish the session.
            if (outcome == OutcomeMiss || outcome == OutcomeDrinkMiss) missRun++; else missRun = 0;
            if (p.StopAfterMisses > 0 && missRun >= p.StopAfterMisses && !finishRequested)
            {
                finishRequested = true;
                ControlLog("guard: " + missRun + " misses in a row - finishing the session");
            }
            bool answered = outcome == OutcomeCorrect || outcome == OutcomeFirstOnly || outcome == OutcomeWrong;
            if (!answered) return;
            recentChoices.Add(choice);
            // A rescue in progress: count right answers on the rescue side.
            if (rescueSide >= 0)
            {
                rescueTrials++;
                if (target == rescueSide && outcome != OutcomeWrong) rescueLeft--;
                if (rescueLeft <= 0 || rescueTrials >= Math.Max(1, p.RescueMaxTrials))
                {
                    ControlLog(string.Format(CultureInfo.InvariantCulture, "guard: rescue on {0} ended after {1} trials ({2})",
                        PortNames[rescueSide], rescueTrials, rescueLeft <= 0 ? "done" : "limit"));
                    rescueSide = -1;
                    recentChoices.Clear();
                }
                return;
            }
            // Stuck on one side: the last RescueAfterSameSide choices all on one port -> trials on the other port.
            int n = p.RescueAfterSameSide;
            if (n <= 0 || recentChoices.Count < n) return;
            int c = recentChoices[recentChoices.Count - 1];
            for (int i = recentChoices.Count - n; i < recentChoices.Count; i++) if (recentChoices[i] != c) return;
            rescueSide = 1 - c;
            rescueLeft = Math.Max(1, p.RescueCorrect);
            rescueTrials = 0;
            ControlLog(string.Format(CultureInfo.InvariantCulture, "guard: last {0} choices all {1} - rescue: {2} trials until {3} right there",
                n, PortNames[c], PortNames[rescueSide], rescueLeft));
        }

        void EndTrial(int outcome, string name)
        {
            results.Add(new TrialResult { Trial = trial, Target = target, Outcome = outcome });
            if (outcome != OutcomeDrinkMiss)
            {
                histSides.Add(target);
                histOutcomes.Add(outcome == OutcomeMiss ? 2 : outcome == OutcomeWrong ? 1 : 0);
            }
            WriteTrial(name);
            Event("end-" + name, choice, double.NaN);
            Guardrails(outcome);
            var ci = CultureInfo.InvariantCulture;
            lastTrialText = string.Format(ci, "Last trial {0} (target {1}): {2}   |   choice {3}   |   licks drink1 L{4} R{5}, drink2 L{6} R{7}, delay L{8} R{9}, choice L{10} R{11}",
                Sequence(), PortNames[target], name, choice < 0 ? "-" : PortNames[choice],
                phaseLicks[0, 0], phaseLicks[0, 1], phaseLicks[1, 0], phaseLicks[1, 1],
                phaseLicks[2, 0], phaseLicks[2, 1], phaseLicks[3, 0], phaseLicks[3, 1]);
            if (outcome == OutcomeCorrect || outcome == OutcomeFirstOnly || outcome == OutcomeWrong)
            {
                stepSides.Add(target);
                stepCorrect.Add(outcome == OutcomeWrong ? 0 : 1);
                CheckStep();
            }
            WriteStatus();
            UpdateWindow();
        }

        static readonly string[] PhaseNames = { "other", "drink1", "gap1", "drink2", "gap2", "delay", "choice", "item2", "correction" };

        void Event(string what, int port, double harpSeconds)
        {
            if (events == null) return;
            var ci = CultureInfo.InvariantCulture;
            events.WriteLine(string.Join(",", new[]
            {
                DateTime.Now.ToString("HH:mm:ss.fff", ci), Num(harpSeconds, "0.000000"), trial.ToString(ci), what,
                port < 0 ? "" : PortNames[port], PhaseNames[Math.Max(0, Math.Min(PhaseNames.Length - 1, phase))], target < 0 ? "" : PortNames[target]
            }));
            events.Flush();
        }

        static string Num(double v, string fmt)
        {
            return double.IsNaN(v) ? "" : v.ToString(fmt, CultureInfo.InvariantCulture);
        }

        static string Clock(DateTime t)
        {
            return t == DateTime.MinValue ? "" : t.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        }

        void WriteTrial(string outcome)
        {
            if (log == null) return;
            var ci = CultureInfo.InvariantCulture;
            log.WriteLine(string.Join(",", new[]
            {
                trial.ToString(ci),
                logMouse,
                Sequence(),
                PortNames[first],
                twoDrinks ? PortNames[second] : "None",
                PortNames[target],
                ruleUsed == 1 ? "Last" : "First",
                outcome,
                choice < 0 ? "None" : PortNames[choice],
                Num(choiceSec, "0.000"),
                Num(choiceHarp, "0.000000"),
                firstLick < 0 ? "None" : PortNames[firstLick],
                Num(firstLickSec, "0.000"),
                Num(firstLickHarp, "0.000000"),
                item2 < 0 ? "None" : PortNames[item2],
                Num(item2Sec, "0.000"),
                Clock(trialStart),
                Clock(drop1Time),
                drop1Given.ToString(ci),
                Num(drink1Sec, "0.000"),
                Num(drink1Harp, "0.000000"),
                Clock(drop2Time),
                drop2Given.ToString(ci),
                Num(drink2Sec, "0.000"),
                Num(drink2Harp, "0.000000"),
                Clock(choiceStart),
                p.Drop1LeadSeconds.ToString("0.###", ci),
                p.DrinkLicks.ToString(ci),
                p.DrinkWindowSeconds.ToString("0.###", ci),
                Num(gapUsed, "0.###"),
                p.AfterDrinkSeconds.ToString("0.###", ci),
                Num(delayUsed, "0.###"),
                p.LicksToChoose.ToString(ci),
                p.ChoiceWindowSeconds.ToString("0.###", ci),
                p.RewardMs.ToString(ci),
                p.ReportBoth ? "1" : "0",
                p.Reward2Ms.ToString(ci),
                p.Licks2ToChoose.ToString(ci),
                p.Item2WindowSeconds.ToString("0.###", ci),
                p.PreTrialSeconds.ToString("0.###", ci),
                p.ConsumeSeconds.ToString("0.###", ci),
                p.TimeoutSeconds.ToString("0.###", ci),
                phaseLicks[0, 0].ToString(ci), phaseLicks[0, 1].ToString(ci),
                phaseLicks[1, 0].ToString(ci), phaseLicks[1, 1].ToString(ci),
                phaseLicks[2, 0].ToString(ci), phaseLicks[2, 1].ToString(ci),
                phaseLicks[3, 0].ToString(ci), phaseLicks[3, 1].ToString(ci),
                p.RetractedPosition.ToString(ci),
                p.ExtendedPosition.ToString(ci),
                p.YPosition.ToString(ci),
                p.SideSequence.ToString(),
                p.MaxRepeats.ToString(ci),
                Num(sidePLeft, "0.000"),
                sideReason,
                isRepeat ? "1" : "0",
                StepsOn ? p.StepParam : "",
                StepsOn ? p.StepIndex.ToString(ci) : "",
                StepValueText(),
                TwoAfcTask.SaveVideoNow ? "1" : "0",
                RigValves.Scale(0).ToString("0.###", ci),
                RigValves.Scale(1).ToString("0.###", ci),
                corrected ? "1" : "0",
                Num(correctionSec, "0.000"),
                p.CorrectionMs.ToString(ci),
                p.AntiBiasMaxP.ToString("0.##", ci),
                RigSides.Convention,
                p.OneDropFraction.ToString("0.##", ci)
            }));
            log.Flush();
        }

        string Recent20()
        {
            int n = 0, c = 0;
            for (int i = results.Count - 1; i >= 0 && n < 20; i--)
            {
                var o = results[i].Outcome;
                if (o == OutcomeMiss || o == OutcomeDrinkMiss) continue;
                n++;
                if (o != OutcomeWrong) c++;
            }
            return n > 0 ? (100.0 * c / n).ToString("0", CultureInfo.InvariantCulture) + "% of " + n : "-";
        }

        void UpdateWindow()
        {
            if (window == null) return;
            int answered = nCorrect + nFirstOnly + nWrong;
            string pRight = answered > 0 ? (100.0 * (nCorrect + nFirstOnly) / answered).ToString("0") + "%" : "-";
            string ab = p.SideSequence == TwoAfcTask.SideSequenceMode.AntiBias && !double.IsNaN(sidePLeft)
                ? string.Format(CultureInfo.InvariantCulture, "   |   Anti-bias P(L target) {0:0.00}, by {1}", sidePLeft, sideReason) : "";
            string step = StepsOn
                ? string.Format(CultureInfo.InvariantCulture, "   |   Step: {0} = {1} ({2}/{3}, {4} answered here)", p.StepParam, StepValueText(), p.StepIndex + 1, StepList().Length, stepCorrect.Count)
                : "";
            string status = string.Format(
                "Mouse {0}   |   Trial {1}   |   {2}{3}\nRight {4}   First only {5}   Wrong {6}   Miss {7}   Drink miss {8}   |   right {9} (last 20: {10})   |   Licks L {11} R {12}{13}\n{14}",
                mouseId.Length > 0 ? mouseId : "(none)", trial,
                running ? state : (trial > 0 ? "Stopped" : "Ready - press Start"), ab,
                nCorrect, nFirstOnly, nWrong, nMiss, nDrinkMiss, pRight, Recent20(), licksL, licksR, step, lastTrialText);
            window.Post(status, running, results.ToArray());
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

        void Retract() { Servo(p.RetractedPosition); }
        void Extend() { Servo(p.ExtendedPosition); }
        void Servo(int pulse) { Send(ServoMotor2Pulse.FromPayload(MessageType.Write, (ushort)pulse)); }
        void MoveY()
        {
            if (yHold == null) yHold = new YServoHold(Send, gate);
            yHold.Move(p.YPosition);   // pulses switch off after YServoHold.HoldSeconds
        }
        YServoHold yHold;

        void Valve(int port, int ms)
        {
            ms = RigValves.Ms(port, ms);   // per-rig L/R valve scale (by side)
            if (ms <= 0) return;
            Send(RigSides.WaterPulse(port, (ushort)ms));   // side -> port: see RigSides.cs
            Send(OutputSet.FromPayload(MessageType.Write, RigSides.Water(port)));
        }

        void Send(HarpMessage message) { if (!disposed) output.OnNext(message); }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                if (yHold != null) yHold.Dispose();
                timer.Dispose();
                if (controlTimer != null) controlTimer.Dispose();
                if (events != null) events.Dispose();
                if (log != null) log.Dispose();
            }
            if (window != null) window.CloseFromTask();
        }
    }

    // ---- Control window (own UI thread) ----

    internal class TaskWindow : Form
    {
        readonly Session session;
        readonly Label status;
        readonly Button startButton, stopButton;
        readonly TextBox mouseBox, weightBeforeBox, weightAfterBox;
        readonly Label weightInfo;
        readonly TrialPlot plot;
        readonly List<Button> stoppedOnly = new List<Button>();
        readonly List<Action> refreshers = new List<Action>();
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

        NumericUpDown Box(decimal min, decimal max, decimal step, int decimals, int width,
            Func<OrderTask, double> get, Action<OrderTask, double> set)
        {
            var b = new NumericUpDown
            {
                Minimum = min, Maximum = max, Increment = step, DecimalPlaces = decimals, Width = width,
                Margin = new Padding(4, 4, 4, 0)
            };
            Action refresh = () => b.Value = Math.Max(min, Math.Min(max, (decimal)get(session.P)));
            refresh();
            refreshers.Add(refresh);
            b.ValueChanged += delegate
            {
                if (loading) return;
                double v = (double)b.Value;
                session.Change(t => set(t, v));
            };
            return b;
        }

        NumericUpDown Seconds(Func<OrderTask, double> get, Action<OrderTask, double> set) { return Box(0, 120, 0.1m, 2, 70, get, set); }
        NumericUpDown Ms(Func<OrderTask, double> get, Action<OrderTask, double> set) { return Box(0, 1000, 1, 0, 65, get, set); }
        NumericUpDown Count(Func<OrderTask, double> get, Action<OrderTask, double> set) { return Box(1, 50, 1, 0, 50, get, set); }
        NumericUpDown Fraction(Func<OrderTask, double> get, Action<OrderTask, double> set) { return Box(0, 1, 0.05m, 2, 60, get, set); }

        TextBox TextField(int width, Func<OrderTask, string> get, Action<OrderTask, string> set)
        {
            var b = new TextBox { Width = width, Margin = new Padding(4, 4, 4, 0) };
            Action refresh = () => b.Text = get(session.P) ?? "";
            refresh();
            refreshers.Add(refresh);
            Action commit = () =>
            {
                if (loading) return;
                var v = b.Text.Trim();
                if (v == (get(session.P) ?? "")) return;
                session.Change(t => set(t, v));
            };
            b.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; commit(); } };
            b.Leave += delegate { commit(); };
            return b;
        }

        static FlowLayoutPanel Row(int height)
        {
            return new FlowLayoutPanel { Dock = DockStyle.Top, Height = height, Padding = new Padding(8, 6, 8, 0) };
        }

        TaskWindow(Session session)
        {
            this.session = session;
            base.Text = "Order task";
            ClientSize = new Size(1040, 800);
            StartPosition = FormStartPosition.Manual;
            Location = new Point(60, 60);
            Font = new Font("Segoe UI", 10f);
            BackColor = Color.White;

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(8, 8, 8, 0) };
            startButton = MakeButton("Start", Color.FromArgb(46, 160, 67));
            stopButton = MakeButton("Stop", Color.FromArgb(207, 34, 46));
            var waterL = MakeButton("Water L", Color.FromArgb(9, 105, 218));
            var waterR = MakeButton("Water R", Color.FromArgb(9, 105, 218));
            startButton.Click += delegate { session.StartTrials(); };
            stopButton.Click += delegate { session.StopTrials(); };
            waterL.Click += delegate { session.ManualWater(0); };
            waterR.Click += delegate { session.ManualWater(1); };
            var saveVideoBox = new CheckBox { Text = "Save video", AutoSize = true, Checked = session.SaveVideo, Margin = new Padding(16, 9, 4, 0) };
            saveVideoBox.CheckedChanged += delegate { session.SetSaveVideo(saveVideoBox.Checked); };
            var controlInfo = new Label { Text = "remote: " + session.P.ControlFile, AutoSize = true, ForeColor = Color.Gray, Margin = new Padding(16, 10, 0, 0) };
            top.Controls.AddRange(new Control[] { startButton, stopButton, waterL, waterR, saveVideoBox, controlInfo });

            var mouseRow = Row(40);
            mouseBox = new TextBox { Width = 110, Margin = new Padding(4, 4, 4, 0) };
            mouseBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitMouse(); } };
            mouseBox.Leave += delegate { CommitMouse(); };
            weightBeforeBox = new TextBox { Width = 60, Margin = new Padding(4, 4, 4, 0), Enabled = false };
            weightAfterBox = new TextBox { Width = 60, Margin = new Padding(4, 4, 4, 0), Enabled = false };
            weightInfo = new Label { Text = "(enter a mouse ID first)", AutoSize = true, Margin = new Padding(12, 7, 0, 0), ForeColor = Color.Gray };
            foreach (var tb in new[] { weightBeforeBox, weightAfterBox })
            {
                tb.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitWeights(); } };
                tb.Leave += delegate { CommitWeights(); };
            }
            mouseRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Mouse ID"), mouseBox,
                MakeLabel("     Weight before (g)"), weightBeforeBox, MakeLabel("after (g)"), weightAfterBox, weightInfo
            });

            var pos = Row(40);
            var goY = MakeSmallButton("Go");
            goY.Click += delegate { session.GoY(); };
            pos.Controls.AddRange(new Control[]
            {
                MakeLabel("Retracted"), Box(1000, 2000, 10, 0, 80, t => t.RetractedPosition, (t, v) => t.RetractedPosition = (int)v), GoButton(0),
                MakeLabel("   Extended"), Box(1000, 2000, 10, 0, 80, t => t.ExtendedPosition, (t, v) => t.ExtendedPosition = (int)v), GoButton(1),
                MakeLabel("   Y (ML)"), Box(1000, 2000, 5, 0, 80, t => t.YPosition, (t, v) => t.YPosition = (int)v), goY
            });

            var drinkRow = Row(40);
            drinkRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Drop 1 (ms)"), Ms(t => t.Drop1Ms, (t, v) => t.Drop1Ms = (int)v),
                MakeLabel("  Drop 2 (ms, 0 = none)"), Ms(t => t.Drop2Ms, (t, v) => t.Drop2Ms = (int)v),
                MakeLabel("  One-drop share"), Box(0, 1, 0.05m, 2, 60, t => t.OneDropFraction, (t, v) => t.OneDropFraction = v),
                MakeLabel("  Drop 1 -> spout (s)"), Seconds(t => t.Drop1LeadSeconds, (t, v) => t.Drop1LeadSeconds = v),
                MakeLabel("  Licks to drink"), Box(0, 50, 1, 0, 50, t => t.DrinkLicks, (t, v) => t.DrinkLicks = (int)v),
                MakeLabel("  Drink window (s)"), Seconds(t => t.DrinkWindowSeconds, (t, v) => t.DrinkWindowSeconds = v)
            });

            var timeRow = Row(40);
            timeRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Drink 1 -> drop 2 (s)"), Seconds(t => t.GapSeconds, (t, v) => t.GapSeconds = v),
                MakeLabel("  Last drink -> retract (s)"), Seconds(t => t.AfterDrinkSeconds, (t, v) => t.AfterDrinkSeconds = v),
                MakeLabel("  Delay (s)"), Seconds(t => t.DelaySeconds, (t, v) => t.DelaySeconds = v),
                MakeLabel("  Pre-trial (s)"), Seconds(t => t.PreTrialSeconds, (t, v) => t.PreTrialSeconds = v)
            });

            var ruleBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Margin = new Padding(4, 4, 4, 0) };
            ruleBox.Items.AddRange(new object[] { "Right = port drunk FIRST", "Right = port drunk LAST" });
            Action refreshRule = () => ruleBox.SelectedIndex = Math.Max(0, Math.Min(1, session.P.TargetRule));
            refreshRule(); refreshers.Add(refreshRule);
            ruleBox.SelectedIndexChanged += delegate { if (loading) return; int i = ruleBox.SelectedIndex; session.Change(t => t.TargetRule = i); };
            var choiceRow = Row(40);
            choiceRow.Controls.AddRange(new Control[]
            {
                ruleBox,
                MakeLabel("  Licks to choose"), Count(t => t.LicksToChoose, (t, v) => t.LicksToChoose = (int)v),
                MakeLabel("  Choice window (s)"), Seconds(t => t.ChoiceWindowSeconds, (t, v) => t.ChoiceWindowSeconds = v),
                MakeLabel("  Reward (ms)"), Ms(t => t.RewardMs, (t, v) => t.RewardMs = (int)v),
                MakeLabel("  Drink time (s)"), Seconds(t => t.ConsumeSeconds, (t, v) => t.ConsumeSeconds = v)
            });

            var bothBox = new CheckBox { Text = "Report both (then the other port)", AutoSize = true, Margin = new Padding(4, 6, 0, 0) };
            Action refreshBoth = () => bothBox.Checked = session.P.ReportBoth;
            refreshBoth(); refreshers.Add(refreshBoth);
            bothBox.CheckedChanged += delegate { if (loading) return; bool on = bothBox.Checked; session.Change(t => t.ReportBoth = on); };
            var bothRow = Row(40);
            bothRow.Controls.AddRange(new Control[]
            {
                bothBox,
                MakeLabel("  Reward 2 (ms)"), Ms(t => t.Reward2Ms, (t, v) => t.Reward2Ms = (int)v),
                MakeLabel("  Licks"), Count(t => t.Licks2ToChoose, (t, v) => t.Licks2ToChoose = (int)v),
                MakeLabel("  Window (s)"), Seconds(t => t.Item2WindowSeconds, (t, v) => t.Item2WindowSeconds = v),
                MakeLabel("  Timeout (s)"), Seconds(t => t.TimeoutSeconds, (t, v) => t.TimeoutSeconds = v),
                MakeLabel("  Correction (ms)"), Ms(t => t.CorrectionMs, (t, v) => t.CorrectionMs = (int)v),
                MakeLabel("within (s)"), Seconds(t => t.CorrectionWindowSeconds, (t, v) => t.CorrectionWindowSeconds = v)
            });

            var sideBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, Margin = new Padding(4, 4, 4, 0) };
            sideBox.Items.AddRange(new object[] { "Random (max repeats)", "Blocks (LLL RRR ...)", "Anti-bias (Autocage)" });
            Action refreshSide = () => sideBox.SelectedIndex = (int)session.P.SideSequence;
            refreshSide(); refreshers.Add(refreshSide);
            sideBox.SelectedIndexChanged += delegate
            {
                if (loading) return;
                int i = sideBox.SelectedIndex;
                session.Change(t => t.SideSequence = (TwoAfcTask.SideSequenceMode)i);
            };
            var sideRow = Row(40);
            sideRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Target port"), sideBox,
                MakeLabel("   Max repeats"), Box(1, 50, 1, 0, 55, t => t.MaxRepeats, (t, v) => t.MaxRepeats = (int)v),
                MakeLabel("   Anti-bias cap"), Box(0.5m, 1, 0.05m, 2, 60, t => t.AntiBiasMaxP, (t, v) => t.AntiBiasMaxP = v)
            });

            var stepRow = Row(40);
            stepRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Auto step: setting"), TextField(110, t => t.StepParam, (t, v) => t.StepParam = v),
                MakeLabel("values"), TextField(170, t => t.StepValues, (t, v) => t.StepValues = v),
                MakeLabel("index"), Box(0, 100, 1, 0, 50, t => t.StepIndex, (t, v) => t.StepIndex = (int)v),
                MakeLabel("after"), Box(4, 500, 1, 0, 55, t => t.StepTrials, (t, v) => t.StepTrials = (int)v),
                MakeLabel("up at"), Fraction(t => t.StepUpAt, (t, v) => t.StepUpAt = v),
                MakeLabel("side min"), Fraction(t => t.StepMinSide, (t, v) => t.StepMinSide = v),
                MakeLabel("down below"), Fraction(t => t.StepDownAt, (t, v) => t.StepDownAt = v)
            });

            status = new Label { Dock = DockStyle.Top, Height = 92, Padding = new Padding(12, 4, 8, 0), Font = new Font("Segoe UI", 10.5f) };
            plot = new TrialPlot { Dock = DockStyle.Fill };

            Controls.Add(plot);
            Controls.Add(status);
            Controls.Add(stepRow);
            Controls.Add(sideRow);
            Controls.Add(bothRow);
            Controls.Add(choiceRow);
            Controls.Add(timeRow);
            Controls.Add(drinkRow);
            Controls.Add(pos);
            Controls.Add(mouseRow);
            Controls.Add(top);
            SetRunning(false);
        }

        Button GoButton(int which)
        {
            var b = MakeSmallButton("Go");
            b.Click += delegate { session.MoveSpout(which); };
            stoppedOnly.Add(b);
            return b;
        }

        void CommitMouse()
        {
            var id = mouseBox.Text.Trim();
            if (id == currentMouse) return;
            if (!session.SetMouse(id))
            {
                mouseBox.Text = currentMouse;
                MessageBox.Show(this, "Stop trials before changing the mouse.", "Order task");
                return;
            }
            currentMouse = id;
            loading = true;
            foreach (var r in refreshers) r();
            loading = false;
            ShowWeights();
        }

        // Settings changed outside the window (control file, file reload, automatic step).
        public void RefreshSettings(string mouse)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    loading = true;
                    if (mouse != null && mouse != currentMouse) { currentMouse = mouse; mouseBox.Text = mouse; }
                    foreach (var r in refreshers) r();
                    loading = false;
                    ShowWeights();
                });
            }
            catch (InvalidOperationException) { }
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

        static Label MakeLabel(string text) { return new Label { Text = text, AutoSize = true, Margin = new Padding(4, 7, 0, 0) }; }

        static Button MakeSmallButton(string text) { return new Button { Text = text, Width = 50, Height = 28, Margin = new Padding(2, 2, 4, 0) }; }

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
            foreach (var b in stoppedOnly) b.Enabled = !running;
            startButton.BackColor = running ? Color.Silver : Color.FromArgb(46, 160, 67);
            stopButton.BackColor = running ? Color.FromArgb(207, 34, 46) : Color.Silver;
        }

        public void Post(string text, bool running, TrialResult[] results)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    status.Text = text;
                    SetRunning(running);
                    plot.SetResults(results);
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

    // Last 50 trials: row = target port. Filled green = right, open green = first only,
    // red X = wrong, grey dot = miss, grey ring = drop not drunk.
    internal class TrialPlot : Control
    {
        const int Window = 50;
        TrialResult[] results = new TrialResult[0];

        public TrialPlot() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Color.White; }

        public void SetResults(TrialResult[] r) { results = r; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            int left = 50, right = 20, top = 30, bottom = 40;
            var area = new Rectangle(left, top, Width - left - right, Height - top - bottom);
            if (area.Width < 50 || area.Height < 30) return;

            int lastTrial = results.Length > 0 ? results[results.Length - 1].Trial : 0;
            int xMax = Math.Max(Window, lastTrial);
            int xMin = xMax - Window + 1;
            Func<int, float> X = t => area.Left + (t - xMin + 0.5f) * area.Width / Window;
            float yR = area.Top + area.Height * 0.3f;
            float yL = area.Top + area.Height * 0.7f;

            using (var axis = new Pen(Color.FromArgb(200, 200, 200)))
            using (var text = new SolidBrush(Color.FromArgb(90, 90, 90)))
            using (var small = new Font("Segoe UI", 8.5f))
            using (var label = new Font("Segoe UI", 10f, FontStyle.Bold))
            {
                g.DrawRectangle(axis, area);
                g.DrawLine(axis, area.Left, yR, area.Right, yR);
                g.DrawLine(axis, area.Left, yL, area.Right, yL);
                g.DrawString("R", label, text, 20, yR - 9);
                g.DrawString("L", label, text, 20, yL - 9);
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
                g.DrawString("● right     O first only     X wrong     • miss     ○ drop not drunk          row = target port", small, text, area.Left, 6);
            }

            using (var green = new Pen(Color.FromArgb(46, 160, 67), 2.5f))
            using (var greenFill = new SolidBrush(Color.FromArgb(46, 160, 67)))
            using (var red = new Pen(Color.FromArgb(207, 34, 46), 2.5f))
            using (var greyPen = new Pen(Color.FromArgb(150, 150, 150), 1.5f))
            using (var grey = new SolidBrush(Color.FromArgb(150, 150, 150)))
            {
                float r = Math.Min(7f, area.Width / (float)Window * 0.4f);
                foreach (var res in results)
                {
                    if (res.Trial < xMin) continue;
                    float x = X(res.Trial);
                    float y = res.Target == 1 ? yR : yL;
                    if (res.Outcome == OutcomeCorrect) g.FillEllipse(greenFill, x - r, y - r, 2 * r, 2 * r);
                    else if (res.Outcome == OutcomeFirstOnly) g.DrawEllipse(green, x - r, y - r, 2 * r, 2 * r);
                    else if (res.Outcome == OutcomeWrong)
                    {
                        g.DrawLine(red, x - r, y - r, x + r, y + r);
                        g.DrawLine(red, x - r, y + r, x + r, y - r);
                    }
                    else if (res.Outcome == OutcomeDrinkMiss) g.DrawEllipse(greyPen, x - r * 0.7f, y - r * 0.7f, 1.4f * r, 1.4f * r);
                    else g.FillEllipse(grey, x - 3, y - 3, 6, 6);
                }
            }
        }
    }
}
