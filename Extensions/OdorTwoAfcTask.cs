// Odor-cued 2AFC lick task for the Harp Behavior board (copied from TwoAfcTask, 2026-12-02).
// No water sample: the cue is odor from the left or right needle while the spouts are out of reach.
// Optional training aid (AutoWaterMs > 0, added 2026-12-04): a free drop on the CORRECT spout when the
// odor starts; the normal reward after a correct choice still follows. Logged per trial (AutoWaterMs).
//
// Trial timeline. Time 0 = the moment the spouts start moving in (the response starts).
//   PreTrial : spouts fully retracted, both odor valves on blank, wait PreTrialSeconds.
//   Odor     : the cue side's valve switches to odor for exactly OdorSeconds (fixed duration),
//              then the spouts are told to move in SpoutDelaySeconds after the odor ENDS:
//                0        = odor, then the motor command right as the odor ends (no gap);
//                positive = that many seconds with no odor (a delay) before the motor command;
//                negative = the motor command that many seconds BEFORE the odor ends (odor overlaps
//                           the response); below -OdorSeconds the spouts move before the odor starts.
//              Spouts wait out of reach at WaitPosition (0 = fully retracted) until the command.
//              Internally onset = -(OdorSeconds + SpoutDelaySeconds) relative to time 0 (logged as
//              OdorOnsetSec). The odor always runs its full duration, even if the mouse has already
//              chosen (it is only cut short if the next trial starts first).
//              (2026-12-06: SpoutDelaySeconds replaced OdorOnsetSeconds, which the user found confusing;
//              old mouse files are converted on load: delay = -onset - OdorSeconds.)
//   Response : spouts extend at time 0; first lick (L or R) AFTER the odor has started is the choice
//              (licks before the odor starts are counted but ignored).
//     correct (same side as the odor) -> reward drop on that side, ConsumeSeconds, next trial
//     wrong -> no reward, retract at once, TimeoutSeconds, next trial
//     no choice within ResponseWindowSeconds (counted from time 0) -> "Miss", same as wrong
//   Odor is forced back to blank when the next trial starts, on Stop, and when the workflow ends.
//
// "Lick for water" mode: no odor - spouts extend and any lick is rewarded (to teach licking).
// (Replaced DelaySeconds, 2026-12-03: the user wanted a fixed odor duration placed freely relative to the spouts.)
//
// Sides: Random (max repeats) / Blocks / Anti-bias (Autocage), same rules as TwoAfcTask.
//
// Hardware mapping:
//   L / R are the MOUSE's sides (since 2026-12-03; the mapping lives in RigSides.cs):
//   Mouse's left  (L): lick Port1 (DIPort1), water SupplyPort1, odor DO1 = output terminal block terminal 3.
//   Mouse's right (R): lick Port0 (DIPort0), water SupplyPort0, odor Port2 pin 3 = DOPort2.
//   Both odor valves via MOSFET boards. NOT Port2 pin 2: the firmware ignores PortDIO output writes.
//   Spout servo = DO2 (ServoMotor2), Y / medial-lateral servo = DO3 (ServoMotor3).
//   Needle and spout on each side checked to match by the user, 2026-12-03.
//
// Input: ALL Behavior board messages (not just the digital inputs), so the task also sees the board's
//   replies to its odor valve writes. Those carry Harp hardware timestamps and are logged to
//   odor_events_<mouse>_<time>.csv (HarpSeconds, Trial, Valve, State) - the exact odor on/off times.
//
// Logs: odor_trials_<mouse>_<time>.csv (one row per trial) and odor_events_... (above).
// Per-mouse settings: mice\<ID>_odor.txt. Body weights: mice\<ID>_weights.csv (shared with the other tasks).
// "Save video" box drives the same VideoGate nodes as the 2AFC task (TwoAfcTask.SaveVideoNow).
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
[Description("Odor-cued 2AFC lick task with a control window. Input: all Behavior board messages. Output: commands for the Behavior board.")]
public class OdorTwoAfcTask
{
    // Odor valve lines (see header).
    // Mouse's left = DO1, mouse's right = Port2 pin 3 (DOPort2); see RigSides.cs.
    internal static readonly DigitalOutputs OdorLeft = RigSides.Odor(RigSides.Left);
    internal static readonly DigitalOutputs OdorRight = RigSides.Odor(RigSides.Right);

    public OdorTwoAfcTask()
    {
        RetractedPosition = 1650;
        ExtendedPosition = 1900;
        WaitPosition = 0;
        YPosition = 1070;
        PreTrialSeconds = 2.0;
        OdorSeconds = 2.0;
        SpoutDelaySeconds = -0.5;
        ResponseWindowSeconds = 15;
        ConsumeSeconds = 2.0;
        TimeoutSeconds = 2.0;
        RewardDropMs = 40;
        AutoWaterMs = 0;
        MaxRepeats = 3;
        SideSequence = TwoAfcTask.SideSequenceMode.AntiBias;
        CorrectToSwitch = 0;
        SaveVideo = true;
        TrialLogFile = "odor_trials.csv";
    }

    [Category("Spout")]
    [Description("Servo pulse (us) for the retracted / far spout position.")]
    public int RetractedPosition { get; set; }

    [Category("Spout")]
    [Description("Servo pulse (us) for the extended / close spout position.")]
    public int ExtendedPosition { get; set; }

    [Category("Spout")]
    [Description("Servo pulse (us) where the spouts wait during the odor and the delay. Must be out of reach. 0 = fully retracted.")]
    public int WaitPosition { get; set; }

    [Category("Spout")]
    [Description("Servo pulse (us) for the Y (medial-lateral) motor on DO3. Fixed during trials.")]
    public int YPosition { get; set; }

    [Category("Timing")]
    [Description("Seconds with the spouts retracted and no odor before the odor starts.")]
    public double PreTrialSeconds { get; set; }

    [Category("Timing")]
    [Description("Seconds the odor is on (fixed duration, every trial).")]
    public double OdorSeconds { get; set; }

    [Category("Timing")]
    [Description("Seconds from the END of the odor to the command that moves the spouts in. 0 = right after the odor; positive = a delay with no odor; negative = spouts start moving that long before the odor ends.")]
    public double SpoutDelaySeconds { get; set; }

    [Category("Timing")]
    [Description("Seconds the mouse has to make a choice once the spouts start coming in.")]
    public double ResponseWindowSeconds { get; set; }

    [Category("Timing")]
    [Description("Seconds to drink the reward after a correct choice.")]
    public double ConsumeSeconds { get; set; }

    [Category("Timing")]
    [Description("Seconds of timeout after a wrong choice or a miss.")]
    public double TimeoutSeconds { get; set; }

    [Category("Reward")]
    [Description("Valve open time (ms) for the reward after a correct choice (scaled per port by rig_valves.txt).")]
    public int RewardDropMs { get; set; }

    [Category("Reward")]
    [Description("Auto water: a free drop (valve ms, scaled by rig_valves.txt) on the CORRECT side's spout when the odor starts, so the mouse finds water where the odor came from. 0 = off. The normal reward after a correct choice still follows.")]
    public int AutoWaterMs { get; set; }

    [Category("Trials")]
    [Description("Most trials in a row that can have the same odor side.")]
    public int MaxRepeats { get; set; }

    [Category("Trials")]
    [Description("Random: coin flip, never more than MaxRepeats in a row. Blocks: LLL RRR in blocks of MaxRepeats. AntiBias: Autocage-style, see TwoAfcTask.")]
    public TwoAfcTask.SideSequenceMode SideSequence { get; set; }

    [Category("Trials")]
    [Description("Blocks mode only. 0 = blocks of exactly MaxRepeats trials. N > 0 = a block lasts at least MaxRepeats trials AND until N correct trials on that side.")]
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

    internal struct TrialResult
    {
        public int Trial;
        public int Side;      // 0 = L, 1 = R, -1 = none
        public int Outcome;   // 0 = correct, 1 = wrong, 2 = miss
    }

    internal class Session : IDisposable
    {
        const int Left = 0;
        const int Right = 1;
        static readonly string[] SideNames = { "L", "R" };

        readonly OdorTwoAfcTask p;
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
        int odorSide = -1;
        DateTime responseStart;
        DigitalInputs previous;
        bool havePrevious;
        int nCorrect, nWrong, nMiss;
        int licksL, licksR;
        bool spoutExtended;
        int lastSide = -1, runLength, blockCorrect;
        int odorLicksL, odorLicksR, delayLicksL, delayLicksR;
        string lastTrialLicks = "";

        // Odor valves: what we last commanded, and what the board last confirmed (for the event log).
        bool odorOnL, odorOnR;
        bool confirmedL, confirmedR;
        DateTime odorOnPc;            // PC time the trial's odor was switched on
        double odorActual = double.NaN;
        bool trialOdorOn;             // this trial's odor is on and its duration not yet measured
        bool trialOdorStarted;        // this trial's odor has come on (choices count only after this)
        double trialOdorSec, trialOnsetSec, trialDelaySec;
        int trialAutoWaterMs;   // auto water given this trial (ms, 0 = none)   // odor duration / onset this trial actually used (for the log)
        int preOdorLicksL, preOdorLicksR;     // response licks before the odor started (positive onset only)
        // The odor runs on its own timer, separate from the trial state machine, so it can start
        // before or after the spouts move and end independently of the choice.
        readonly SerialDisposable odorTimer = new SerialDisposable();
        int odorToken;
        int odorEventTrial;   // trial the current odor belongs to, for the event log

        public const int ModeOdor2Afc = 0;
        public const int ModeLickForWater = 1;
        public static readonly string[] ModeNames = { "Odor2AFC", "LickForWater" };
        int mode = ModeOdor2Afc;
        int trialMode = ModeOdor2Afc;

        // PhaseWait = spouts out of reach before time 0 (licks there are counted as odor or delay licks).
        const int PhaseOther = 0, PhaseWait = 1, PhaseResponse = 3;
        int phase = PhaseOther;

        // Workflow values at startup = defaults for new mice and for settings a mouse file lacks.
        readonly int dRetracted, dExtended, dWait, dY, dDrop, dAuto, dMaxRepeats, dCorrectToSwitch;
        readonly double dPreTrial, dOdor, dDelay, dResponse, dConsume, dTimeout;
        readonly TwoAfcTask.SideSequenceMode dSideSequence;

        public Session(OdorTwoAfcTask parameters, IObserver<HarpMessage> observer)
        {
            p = parameters;
            output = observer;
            dRetracted = p.RetractedPosition; dExtended = p.ExtendedPosition; dWait = p.WaitPosition; dY = p.YPosition;
            dDrop = p.RewardDropMs; dAuto = p.AutoWaterMs; dMaxRepeats = p.MaxRepeats; dCorrectToSwitch = p.CorrectToSwitch;
            dPreTrial = p.PreTrialSeconds; dOdor = p.OdorSeconds; dDelay = p.SpoutDelaySeconds;
            dResponse = p.ResponseWindowSeconds; dConsume = p.ConsumeSeconds; dTimeout = p.TimeoutSeconds;
            dSideSequence = p.SideSequence;
            TwoAfcTask.SaveVideoNow = p.SaveVideo;
        }

        void ApplyDefaults()
        {
            p.RetractedPosition = dRetracted; p.ExtendedPosition = dExtended; p.WaitPosition = dWait; p.YPosition = dY;
            p.RewardDropMs = dDrop; p.AutoWaterMs = dAuto; p.MaxRepeats = dMaxRepeats; p.CorrectToSwitch = dCorrectToSwitch;
            p.PreTrialSeconds = dPreTrial; p.OdorSeconds = dOdor; p.SpoutDelaySeconds = dDelay;
            p.ResponseWindowSeconds = dResponse; p.ConsumeSeconds = dConsume; p.TimeoutSeconds = dTimeout;
            p.SideSequence = dSideSequence;
            mode = ModeOdor2Afc;
        }

        // ---- Properties for the window ----

        public int Mode { get { lock (gate) return mode; } }
        public bool IsRunning { get { lock (gate) return running; } }
        public bool SaveVideo { get { return TwoAfcTask.SaveVideoNow; } }
        public int RetractedPosition { get { return p.RetractedPosition; } }
        public int ExtendedPosition { get { return p.ExtendedPosition; } }
        public int WaitPositionSetting { get { return p.WaitPosition; } }
        public int YPosition { get { return p.YPosition; } }
        public int RewardDropMs { get { return p.RewardDropMs; } }
        public int AutoWaterMs { get { return p.AutoWaterMs; } }
        public double PreTrialSeconds { get { return p.PreTrialSeconds; } }
        public double OdorSeconds { get { return p.OdorSeconds; } }
        public double SpoutDelaySeconds { get { return p.SpoutDelaySeconds; } }
        public double ResponseSeconds { get { return p.ResponseWindowSeconds; } }
        public double ConsumeSeconds { get { return p.ConsumeSeconds; } }
        public double TimeoutSeconds { get { return p.TimeoutSeconds; } }
        public int MaxRepeats { get { return p.MaxRepeats; } }
        public int SideSequenceIndex { get { return (int)p.SideSequence; } }
        public int CorrectToSwitch { get { return p.CorrectToSwitch; } }
        public bool OdorOnL { get { lock (gate) return odorOnL; } }
        public bool OdorOnR { get { lock (gate) return odorOnR; } }

        // Where the spouts wait during odor + delay.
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

        // Odor duration and onset are fixed when a trial's timeline starts, so they apply from the next
        // trial; the others apply from the next phase that uses them.
        public void SetEpochs(double preTrial, double odor, double spoutDelay, double response, double consume, double timeout)
        {
            lock (gate)
            {
                if (disposed) return;
                p.PreTrialSeconds = preTrial;
                p.OdorSeconds = odor;
                p.SpoutDelaySeconds = spoutDelay;
                p.ResponseWindowSeconds = response;
                p.ConsumeSeconds = consume;
                p.TimeoutSeconds = timeout;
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

        public void SetAutoWater(int ms)
        {
            lock (gate)
            {
                if (disposed) return;
                p.AutoWaterMs = Math.Max(0, ms);
                SaveSettings();
            }
        }

        public void SetDrop(int ms)
        {
            lock (gate)
            {
                if (disposed) return;
                p.RewardDropMs = ms;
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

        // ---- Mouse and per-mouse settings (mice\<id>_odor.txt) ----

        static string SafeId(string id)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) id = id.Replace(c, '_');
            return id;
        }

        static string SettingsPath(string id)
        {
            return Path.Combine(Path.GetFullPath("mice"), SafeId(id) + "_odor.txt");
        }

        public bool SetMouse(string id)
        {
            lock (gate)
            {
                if (disposed || running) return false;
                id = (id ?? "").Trim();
                if (id == mouseId) return true;
                mouseId = id;
                trial = 0; nCorrect = nWrong = nMiss = 0; licksL = licksR = 0;
                lastSide = -1; runLength = 0; blockCorrect = 0; lastTrialLicks = "";
                results.Clear();
                histSides.Clear(); histOutcomes.Clear();
                if (id.Length > 0)
                {
                    ApplyDefaults();
                    var path = SettingsPath(id);
                    if (File.Exists(path)) LoadSettings(path);
                    SaveSettings();
                }
                LoadWeights();
                if (boardReady) { Retract(); MoveY(); }
                UpdateWindow();
                return true;
            }
        }

        void LoadSettings(string path)
        {
            bool haveDelay = false;
            double oldOnset = double.NaN;
            foreach (var line in File.ReadAllLines(path))
            {
                var hash = line.IndexOf('#');
                var text = hash >= 0 ? line.Substring(0, hash) : line;
                var kv = text.Split(new[] { '=' }, 2);
                double d;
                if (kv.Length != 2 || !double.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) continue;
                int v = (int)Math.Round(d);
                switch (kv[0].Trim())
                {
                    case "RetractedPosition": p.RetractedPosition = v; break;
                    case "ExtendedPosition": p.ExtendedPosition = v; break;
                    case "WaitPosition": if (v == 0 || (v >= 1000 && v <= 2000)) p.WaitPosition = v; break;
                    case "YPosition": if (v >= 1000 && v <= 2000) p.YPosition = v; break;
                    case "RewardDropMs": if (v >= 0) p.RewardDropMs = v; break;
                    case "AutoWaterMs": if (v >= 0) p.AutoWaterMs = v; break;
                    case "Mode": if (v >= 0 && v < ModeNames.Length) mode = v; break;
                    case "PreTrialSeconds": if (d >= 0) p.PreTrialSeconds = d; break;
                    case "OdorSeconds": if (d >= 0) p.OdorSeconds = d; break;
                    case "SpoutDelaySeconds": p.SpoutDelaySeconds = d; haveDelay = true; break;
                    case "OdorOnsetSeconds": oldOnset = d; break;   // pre-2026-12-06 files; converted below
                    case "ResponseWindowSeconds": if (d >= 0) p.ResponseWindowSeconds = d; break;
                    case "ConsumeSeconds": if (d >= 0) p.ConsumeSeconds = d; break;
                    case "TimeoutSeconds": if (d >= 0) p.TimeoutSeconds = d; break;
                    case "MaxRepeats": if (v >= 1) p.MaxRepeats = v; break;
                    case "SideSequence": if (v >= 0 && v <= 2) p.SideSequence = (TwoAfcTask.SideSequenceMode)v; break;
                    case "CorrectToSwitch": if (v >= 0) p.CorrectToSwitch = v; break;
                }
            }
            // Old file: same timing as before, expressed as the gap from odor end to the spout command.
            if (!haveDelay && !double.IsNaN(oldOnset)) p.SpoutDelaySeconds = Math.Round(-oldOnset - p.OdorSeconds, 3);
        }

        void SaveSettings()
        {
            if (mouseId.Length == 0) return;
            var ci = CultureInfo.InvariantCulture;
            try
            {
                var path = SettingsPath(mouseId);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllLines(path, new[]
                {
                    "# odor 2AFC settings (task_odor_2afc.bonsai)",
                    "RetractedPosition=" + p.RetractedPosition.ToString(ci),
                    "ExtendedPosition=" + p.ExtendedPosition.ToString(ci),
                    "WaitPosition=" + p.WaitPosition.ToString(ci) + "   # spouts during odor + delay; 0 = fully retracted",
                    "YPosition=" + p.YPosition.ToString(ci) + "   # medial-lateral motor (DO3)",
                    "RewardDropMs=" + p.RewardDropMs.ToString(ci),
                    "AutoWaterMs=" + p.AutoWaterMs.ToString(ci) + "   # free drop on the correct spout at odor start; 0 = off",
                    "Mode=" + mode.ToString(ci) + "   # 0 = odor 2AFC, 1 = lick for water",
                    "PreTrialSeconds=" + p.PreTrialSeconds.ToString(ci),
                    "OdorSeconds=" + p.OdorSeconds.ToString(ci),
                    "SpoutDelaySeconds=" + p.SpoutDelaySeconds.ToString(ci) + "   # odor end -> spouts told to move in; 0 = right after odor, + = delay, - = overlap",
                    "ResponseWindowSeconds=" + p.ResponseWindowSeconds.ToString(ci),
                    "ConsumeSeconds=" + p.ConsumeSeconds.ToString(ci),
                    "TimeoutSeconds=" + p.TimeoutSeconds.ToString(ci),
                    "MaxRepeats=" + p.MaxRepeats.ToString(ci),
                    "SideSequence=" + ((int)p.SideSequence).ToString(ci) + "   # 0 = random, 1 = blocks, 2 = anti-bias",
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
            var name = string.IsNullOrEmpty(p.TrialLogFile) ? "odor_trials.csv" : p.TrialLogFile;
            var full = Path.GetFullPath(name);
            var dir = Path.GetDirectoryName(full);
            var stamp = "_" + SafeId(id) + DateTime.Now.ToString("_yyyy-MM-dd_HH-mm-ss");
            log = new StreamWriter(Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + stamp + Path.GetExtension(name)));
            log.WriteLine("Trial,MouseID,Mode,OdorSide,Choice,Outcome,ResponseTimeSec,ChoiceHarpSeconds,TrialEnd,"
                + "PreTrialSec,OdorSec,OdorOnsetSec,OdorEndSec,ChoiceFromOdorOnSec,ResponseSec,ConsumeSec,TimeoutSec,OdorOnPc,"
                + "RewardDropMs,RetractedPos,ExtendedPos,WaitPos,YPos,SideSequence,MaxRepeats,CorrectToSwitch,AntiBiasPLeft,SideRule,"
                + "OdorLicksL,OdorLicksR,DelayLicksL,DelayLicksR,PreOdorLicksL,PreOdorLicksR,SaveVideo,ValveScaleL,ValveScaleR,AutoWaterMs,Sides,SpoutDelaySec");
            // Times (s) are relative to the spouts starting to move in (= response start), except
            // ChoiceFromOdorOnSec. Exact odor on/off times (Harp clock) are in odor_events_*.csv.
            log.Flush();
            eventLog = new StreamWriter(Path.Combine(dir, "odor_events" + stamp + ".csv"));
            eventLog.WriteLine("HarpSeconds,Trial,Valve,State,PcTime");
            eventLog.Flush();
            logMouse = id;
        }

        void WriteTrial(int choice, string outcome, double rt, double harpSeconds)
        {
            if (log == null) return;
            var ci = CultureInfo.InvariantCulture;
            bool odorTrial = trialMode == ModeOdor2Afc;
            log.WriteLine(string.Join(",", new[]
            {
                trial.ToString(ci),
                logMouse,
                ModeNames[trialMode],
                odorSide < 0 ? "" : SideNames[odorSide],
                choice < 0 ? "None" : SideNames[choice],
                outcome,
                choice < 0 ? "" : rt.ToString("0.000", ci),
                double.IsNaN(harpSeconds) ? "" : harpSeconds.ToString("0.000000", ci),
                DateTime.Now.ToString("HH:mm:ss.fff", ci),
                p.PreTrialSeconds.ToString("0.###", ci),
                odorTrial ? trialOdorSec.ToString("0.###", ci) : "",
                odorTrial ? trialOnsetSec.ToString("0.###", ci) : "",
                odorTrial ? (trialOnsetSec + trialOdorSec).ToString("0.###", ci) : "",
                odorTrial && choice >= 0 ? (rt - trialOnsetSec).ToString("0.000", ci) : "",
                p.ResponseWindowSeconds.ToString("0.###", ci),
                p.ConsumeSeconds.ToString("0.###", ci),
                p.TimeoutSeconds.ToString("0.###", ci),
                odorTrial && trialOdorStarted ? odorOnPc.ToString("HH:mm:ss.fff", ci) : "",
                p.RewardDropMs.ToString(ci),
                p.RetractedPosition.ToString(ci),
                p.ExtendedPosition.ToString(ci),
                EffectiveWaitPosition.ToString(ci),
                p.YPosition.ToString(ci),
                p.SideSequence.ToString(),
                p.MaxRepeats.ToString(ci),
                p.CorrectToSwitch.ToString(ci),
                double.IsNaN(sidePLeft) ? "" : sidePLeft.ToString("0.000", ci),
                sideReason,
                odorTrial ? odorLicksL.ToString(ci) : "",
                odorTrial ? odorLicksR.ToString(ci) : "",
                odorTrial ? delayLicksL.ToString(ci) : "",
                odorTrial ? delayLicksR.ToString(ci) : "",
                odorTrial ? preOdorLicksL.ToString(ci) : "",
                odorTrial ? preOdorLicksR.ToString(ci) : "",
                TwoAfcTask.SaveVideoNow ? "1" : "0",
                RigValves.Scale(0).ToString("0.###", ci),
                RigValves.Scale(1).ToString("0.###", ci),
                odorTrial ? trialAutoWaterMs.ToString(ci) : "",
                RigSides.Convention,
                odorTrial ? trialDelaySec.ToString("0.###", ci) : ""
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

        // Every Behavior board message. Licks come from DigitalInputState; odor confirmations come from
        // the board's replies to our OutputSet / OutputClear writes.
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
            if (running && phase == PhaseWait)
            {
                // spouts out of reach: odor licks while the odor is on, delay licks after it
                if (odorOnL || odorOnR) { if (lickL) odorLicksL++; if (lickR) odorLicksR++; }
                else { if (lickL) delayLicksL++; if (lickR) delayLicksR++; }
            }
            UpdateWindow();
            if (!running || phase != PhaseResponse) return;
            if (trialMode == ModeOdor2Afc && !trialOdorStarted)
            {
                // spouts moving in but the odor has not started yet (positive onset): not a choice
                if (lickL) preOdorLicksL++;
                if (lickR) preOdorLicksR++;
                return;
            }
            EndResponse(lickL ? Left : Right, input.Seconds);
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
                state = "Stopped";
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
                Valve(side, p.RewardDropMs);
            }
        }

        // Test buttons: toggle one odor valve while trials are stopped.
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
            CancelOdorTimer();   // a previous odor still running is cut here
            OdorOff(false);
            odorLicksL = odorLicksR = delayLicksL = delayLicksR = preOdorLicksL = preOdorLicksR = 0;
            odorActual = double.NaN;
            trialAutoWaterMs = 0;
            trialOdorOn = false;
            trialOdorStarted = false;
            trialMode = mode;
            odorSide = trialMode == ModeLickForWater ? -1 : ChooseSide();
            if (trialMode != ModeOdor2Afc) { sidePLeft = double.NaN; sideReason = ""; }
            state = "PreTrial";
            Retract();
            UpdateWindow();
            if (trialMode == ModeLickForWater) After(p.PreTrialSeconds, GoResponse);
            else After(p.PreTrialSeconds, GoTimeline);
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
                     : blockCorrect >= p.CorrectToSwitch && runLength >= max ? 1 - lastSide : lastSide;   // at least MaxRepeats trials AND CorrectToSwitch correct
            else if (runLength >= max) side = 1 - lastSide;
            else if (p.SideSequence == TwoAfcTask.SideSequenceMode.Blocks && runLength > 0) side = lastSide;
            else side = random.Next(2);
            if (side == lastSide) runLength++;
            else { lastSide = side; runLength = 1; blockCorrect = 0; }
            return side;
        }

        // Start of the odor trial timeline. Onset and duration are fixed here for this trial.
        // Negative onset: odor now, spouts wait out of reach, spouts move in -onset seconds later.
        // Onset >= 0: spouts move in now (time 0), odor starts onset seconds later.
        void GoTimeline()
        {
            trialOdorSec = Math.Max(0, p.OdorSeconds);
            trialDelaySec = p.SpoutDelaySeconds;
            trialOnsetSec = -(trialOdorSec + trialDelaySec);   // odor start relative to the spout command
            if (trialOnsetSec < 0)
            {
                phase = PhaseWait;
                ToWait();
                StartOdor();
                state = string.Format(CultureInfo.InvariantCulture, "Odor {0} on, spouts move in {1:0.##} s after odor start",
                    SideNames[odorSide], -trialOnsetSec);
                UpdateWindow();
                After(-trialOnsetSec, GoResponse);
            }
            else
            {
                GoResponse();
                OdorAfter(trialOnsetSec, StartOdor);
            }
        }

        void StartOdor()
        {
            odorOnPc = DateTime.Now;
            odorEventTrial = trial;
            trialOdorOn = true;
            trialOdorStarted = true;
            SetOdor(odorSide, true);
            if (p.AutoWaterMs > 0 && trialMode == ModeOdor2Afc)
            {
                trialAutoWaterMs = p.AutoWaterMs;
                Valve(odorSide, p.AutoWaterMs);   // auto water: free drop on the correct spout
            }
            OdorAfter(trialOdorSec, EndOdor);
            UpdateWindow();
        }

        // Fixed duration over: back to blank, whatever the trial is doing.
        void EndOdor()
        {
            OdorOff(false);
            if (phase == PhaseWait) state = "Delay (no odor, spouts out of reach)";
            UpdateWindow();
        }

        // Odor timer: independent of the trial timer; cancelled when the next trial starts or on Stop.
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
            phase = PhaseResponse;
            state = trialMode == ModeLickForWater ? "Response (any lick)"
                  : (odorOnL || odorOnR) ? "Response (odor " + SideNames[odorSide] + " on)"
                  : trialOdorStarted ? "Response (odor over)"
                  : string.Format(CultureInfo.InvariantCulture, "Response (odor {0} starts in {1:0.##} s)", SideNames[odorSide], trialOnsetSec);
            responseStart = DateTime.Now;
            Extend();
            UpdateWindow();
            After(p.ResponseWindowSeconds, () => EndResponse(-1, double.NaN));
        }

        void EndResponse(int choice, double harpSeconds)
        {
            phase = PhaseOther;
            var rt = (DateTime.Now - responseStart).TotalSeconds;
            // The odor keeps its fixed duration; only an odor that has not started yet is cancelled.
            if (trialMode == ModeOdor2Afc && !trialOdorStarted) CancelOdorTimer();
            int outcome;
            bool rewarded = trialMode == ModeLickForWater ? choice >= 0 : choice == odorSide;
            if (rewarded)
            {
                outcome = 0;
                nCorrect++;
                if (trialMode == ModeOdor2Afc) blockCorrect++;
                state = "Consume";
                Valve(choice, p.RewardDropMs);
                After(p.ConsumeSeconds, GoPreTrial);
            }
            else
            {
                outcome = choice < 0 ? 2 : 1;
                if (choice < 0) nMiss++; else nWrong++;
                state = "Timeout";
                Retract();
                After(p.TimeoutSeconds, GoPreTrial);
            }
            int plotSide = trialMode == ModeLickForWater ? choice : odorSide;
            results.Add(new TrialResult { Trial = trial, Side = plotSide, Outcome = outcome });
            if (trialMode == ModeOdor2Afc) { histSides.Add(odorSide); histOutcomes.Add(outcome); }
            string name = outcome == 0 ? (trialMode == ModeLickForWater ? "Rewarded" : "Correct") : outcome == 1 ? "Wrong" : "Miss";
            WriteTrial(choice, name, rt, harpSeconds);
            if (trialMode == ModeOdor2Afc)
                lastTrialLicks = string.Format(CultureInfo.InvariantCulture,
                    "Last trial: odor {0} {1:+0.##;-0.##;0} to {2:+0.##;-0.##;0} s vs spouts moving   |   licks with spouts out of reach: odor L {3} R {4}, delay L {5} R {6} (should be 0)",
                    SideNames[odorSide], trialOnsetSec, trialOnsetSec + trialOdorSec, odorLicksL, odorLicksR, delayLicksL, delayLicksR);
            UpdateWindow();
        }

        void UpdateWindow()
        {
            if (window == null) return;
            int answered = nCorrect + nWrong;
            string pct = answered > 0 ? (100.0 * nCorrect / answered).ToString("0") + "%" : "-";
            int recentN = 0, recentC = 0;
            for (int i = results.Count - 1; i >= 0 && recentN < 20; i--)
            {
                if (results[i].Outcome == 2) continue;
                recentN++;
                if (results[i].Outcome == 0) recentC++;
            }
            string recent = recentN > 0 ? (100.0 * recentC / recentN).ToString("0") + "%" : "-";
            string block = "";
            if (p.SideSequence == TwoAfcTask.SideSequenceMode.Blocks && p.CorrectToSwitch > 0 && lastSide >= 0)
                block = string.Format("   |   Block {0}: trial {1} (min {2}), {3}/{4} correct", SideNames[lastSide], runLength, Math.Max(1, p.MaxRepeats), blockCorrect, p.CorrectToSwitch);
            else if (p.SideSequence == TwoAfcTask.SideSequenceMode.AntiBias && !double.IsNaN(sidePLeft))
                block = string.Format(CultureInfo.InvariantCulture, "   |   Anti-bias P(L) {0:0.00}, side by {1}", sidePLeft, sideReason);
            string odorNow = odorOnL || odorOnR ? "   |   ODOR ON: " + (odorOnL ? "L" : "") + (odorOnR ? "R" : "") : "";
            string status = string.Format(
                "Mouse {9}   |   Trial {0}   |   {1}{10}{12}\nCorrect {2}   Wrong {3}   Miss {4}   |   % correct {5} (last 20: {6})   |   Licks  L {7}  R {8}\n{11}",
                trial, running ? state : (boardReady ? "Stopped - press Start" : "Waiting for board (press Start)"),
                nCorrect, nWrong, nMiss, pct, recent, licksL, licksR, mouseId.Length > 0 ? mouseId : "(none)", block, lastTrialLicks, odorNow);
            window.Post(status, running, results.ToArray(), odorOnL, odorOnR);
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

        // Both odor valves back to blank. force = send even if we think they are already off.
        void OdorOff(bool force)
        {
            bool wasOn = odorOnL || odorOnR;
            if (force || wasOn) Send(OutputClear.FromPayload(MessageType.Write, OdorLeft | OdorRight));
            odorOnL = odorOnR = false;
            // First switch-off after this trial's odor came on = how long the odor was on (PC clock).
            if (trialOdorOn) { trialOdorOn = false; odorActual = (DateTime.Now - odorOnPc).TotalSeconds; }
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
            yHold.Move(p.YPosition);   // pulses switch off after YServoHold.HoldSeconds
        }

        void Valve(int side, int ms)
        {
            ms = RigValves.Ms(side, ms);
            if (ms <= 0) return;
            Send(RigSides.WaterPulse(side, (ushort)ms));   // side -> port: see RigSides.cs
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
                // Leave the odor lines on blank before the workflow lets go of the board.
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
        readonly NumericUpDown dropBox, autoWaterBox;
        readonly ComboBox modeBox, sideBox;
        readonly NumericUpDown preTrialBox, odorBox, onsetBox, responseBox, consumeBox, timeoutBox;
        readonly NumericUpDown repeatsBox, switchBox;
        readonly TrialPlot plot;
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
            Text = "Odor 2AFC task";
            ClientSize = new Size(960, 700);
            StartPosition = FormStartPosition.Manual;
            Location = new Point(80, 80);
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
            modeBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140, Margin = new Padding(4, 6, 4, 0) };
            modeBox.Items.AddRange(new object[] { "Odor 2AFC", "Lick for water" });
            modeBox.SelectedIndex = session.Mode;
            modeBox.SelectedIndexChanged += delegate { if (!loading) session.SetMode(modeBox.SelectedIndex); };
            var saveVideoBox = new CheckBox { Text = "Save video", AutoSize = true, Checked = session.SaveVideo, Margin = new Padding(16, 9, 4, 0) };
            saveVideoBox.CheckedChanged += delegate { session.SetSaveVideo(saveVideoBox.Checked); };
            top.Controls.AddRange(new Control[] { startButton, stopButton, waterL, waterR, MakeLabel("   Mode"), modeBox, saveVideoBox });

            // Odor test (only while stopped).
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

            // Spout positions.
            var pos = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 76, Padding = new Padding(8, 6, 8, 0) };
            retractedBox = MakePositionBox(session.RetractedPosition, 1000);
            extendedBox = MakePositionBox(session.ExtendedPosition, 1000);
            waitBox = MakePositionBox(session.WaitPositionSetting, 0);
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
            yBox = MakePositionBox(session.YPosition, 1000);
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
                MakeLabel("   Wait pos, odor+delay (0 = retracted)"), waitBox, goWait,
                MakeLabel("Y (ML)"), yDown, yBox, yUp, goY
            });
            pos.SetFlowBreak(goWait, true);

            // Mouse and reward.
            var mouseRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 6, 8, 0) };
            mouseBox = new TextBox { Width = 110, Margin = new Padding(4, 4, 4, 0) };
            mouseBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitMouse(); } };
            mouseBox.Leave += delegate { CommitMouse(); };
            dropBox = new NumericUpDown { Minimum = 0, Maximum = 1000, Width = 65, Margin = new Padding(4, 4, 4, 0), Value = Math.Max(0, Math.Min(1000, session.RewardDropMs)) };
            dropBox.ValueChanged += delegate { if (!loading) session.SetDrop((int)dropBox.Value); };
            autoWaterBox = new NumericUpDown { Minimum = 0, Maximum = 1000, Width = 65, Margin = new Padding(4, 4, 4, 0), Value = Math.Max(0, Math.Min(1000, session.AutoWaterMs)) };
            autoWaterBox.ValueChanged += delegate { if (!loading) session.SetAutoWater((int)autoWaterBox.Value); };
            mouseRow.Controls.AddRange(new Control[] { MakeLabel("Mouse ID"), mouseBox, MakeLabel("     Reward drop (ms)"), dropBox, MakeLabel("     Auto water (ms, 0 = off)"), autoWaterBox });

            // Weights.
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

            // Epochs.
            var epochRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 6, 8, 0) };
            preTrialBox = MakeSecondsBox(session.PreTrialSeconds);
            odorBox = MakeSecondsBox(session.OdorSeconds);
            onsetBox = MakeSecondsBox(session.SpoutDelaySeconds);
            onsetBox.Minimum = -120;   // negative = spouts start moving before the odor ends
            onsetBox.Value = (decimal)Math.Max(-120, Math.Min(120, session.SpoutDelaySeconds));
            responseBox = MakeSecondsBox(session.ResponseSeconds);
            consumeBox = MakeSecondsBox(session.ConsumeSeconds);
            timeoutBox = MakeSecondsBox(session.TimeoutSeconds);
            EventHandler applyEpochs = delegate
            {
                ShowTimingInfo();
                if (!loading) session.SetEpochs((double)preTrialBox.Value, (double)odorBox.Value, (double)onsetBox.Value,
                                                (double)responseBox.Value, (double)consumeBox.Value, (double)timeoutBox.Value);
            };
            foreach (var b in new[] { preTrialBox, odorBox, onsetBox, responseBox, consumeBox, timeoutBox })
                b.ValueChanged += applyEpochs;
            epochRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Pre-trial (s)"), preTrialBox,
                MakeLabel("     Odor (s)"), odorBox,
                MakeLabel("     Spouts move after odor ends (s)"), onsetBox,
                MakeLabel("     Response window (s)"), responseBox
            });

            var timingRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 30, Padding = new Padding(8, 2, 8, 0) };
            timingInfo = new Label { AutoSize = true, Margin = new Padding(4, 4, 0, 0), ForeColor = Color.FromArgb(9, 105, 218) };
            timingRow.Controls.Add(timingInfo);

            var outcomeRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 6, 8, 0) };
            outcomeRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Drink time after correct (s)"), consumeBox,
                MakeLabel("     Timeout after wrong / miss (s)"), timeoutBox
            });

            var sideRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 6, 8, 0) };
            sideBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, Margin = new Padding(4, 4, 4, 0) };
            sideBox.Items.AddRange(new object[] { "Random (max repeats)", "Blocks (LLL RRR ...)", "Anti-bias (Autocage)" });
            sideBox.SelectedIndex = session.SideSequenceIndex;
            repeatsBox = new NumericUpDown { Minimum = 1, Maximum = 50, Width = 55, Margin = new Padding(4, 4, 4, 0), Value = Math.Max(1, Math.Min(50, session.MaxRepeats)) };
            switchBox = new NumericUpDown { Minimum = 0, Maximum = 50, Width = 55, Margin = new Padding(4, 4, 4, 0), Value = Math.Max(0, Math.Min(50, session.CorrectToSwitch)) };
            EventHandler applySides = delegate { if (!loading) session.SetSideRules(sideBox.SelectedIndex, (int)repeatsBox.Value, (int)switchBox.Value); };
            sideBox.SelectedIndexChanged += applySides;
            repeatsBox.ValueChanged += applySides;
            switchBox.ValueChanged += applySides;
            sideRow.Controls.AddRange(new Control[]
            {
                MakeLabel("Odor side"), sideBox,
                MakeLabel("   Max repeats"), repeatsBox,
                MakeLabel("   Blocks: correct to switch (0=off)"), switchBox
            });

            status = new Label { Dock = DockStyle.Top, Height = 70, Padding = new Padding(12, 4, 8, 0), Font = new Font("Segoe UI", 11f) };
            plot = new TrialPlot { Dock = DockStyle.Fill };

            Controls.Add(plot);
            Controls.Add(status);
            Controls.Add(sideRow);
            Controls.Add(outcomeRow);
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
            // Plain-language timeline, in the order things happen.
            decimal odor = odorBox.Value, delay = onsetBox.Value;
            var ci = CultureInfo.InvariantCulture;
            string text;
            if (delay > 0)
                text = string.Format(ci, "Odor {0:0.##} s, then {1:0.##} s with no odor, then the spouts move in.", odor, delay);
            else if (delay == 0)
                text = string.Format(ci, "Odor {0:0.##} s, then the spouts move in right away (no delay).", odor);
            else if (-delay < odor)
                text = string.Format(ci, "Odor starts, spouts move in {0:0.##} s later; odor stays on {1:0.##} s more while they come in.", odor + delay, -delay);
            else if (-delay == odor)
                text = string.Format(ci, "Odor and spouts start together; odor lasts {0:0.##} s.", odor);
            else
                text = string.Format(ci, "Spouts move in first; odor starts {0:0.##} s later and lasts {1:0.##} s (licks before it don't count).", -delay - odor, odor);
            timingInfo.Text = text + " Odor length is fixed, even if the mouse chooses first.";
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
                MessageBox.Show(this, "Stop trials before changing the mouse.", "Odor 2AFC task");
                return;
            }
            currentMouse = id;
            loading = true;
            retractedBox.Value = Math.Max(1000, Math.Min(2000, session.RetractedPosition));
            extendedBox.Value = Math.Max(1000, Math.Min(2000, session.ExtendedPosition));
            waitBox.Value = Math.Max(0, Math.Min(2000, session.WaitPositionSetting));
            yBox.Value = Math.Max(1000, Math.Min(2000, session.YPosition));
            dropBox.Value = Math.Max(0, Math.Min(1000, session.RewardDropMs));
            autoWaterBox.Value = Math.Max(0, Math.Min(1000, session.AutoWaterMs));
            modeBox.SelectedIndex = session.Mode;
            preTrialBox.Value = (decimal)Math.Max(0, Math.Min(120, session.PreTrialSeconds));
            odorBox.Value = (decimal)Math.Max(0, Math.Min(120, session.OdorSeconds));
            onsetBox.Value = (decimal)Math.Max(-120, Math.Min(120, session.SpoutDelaySeconds));
            responseBox.Value = (decimal)Math.Max(0, Math.Min(120, session.ResponseSeconds));
            consumeBox.Value = (decimal)Math.Max(0, Math.Min(120, session.ConsumeSeconds));
            timeoutBox.Value = (decimal)Math.Max(0, Math.Min(120, session.TimeoutSeconds));
            sideBox.SelectedIndex = session.SideSequenceIndex;
            repeatsBox.Value = Math.Max(1, Math.Min(50, session.MaxRepeats));
            switchBox.Value = Math.Max(0, Math.Min(50, session.CorrectToSwitch));
            loading = false;
            ShowTimingInfo();
            ShowWeights();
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
                Value = (decimal)Math.Max(0, Math.Min(120, value)),
                Margin = new Padding(4, 4, 4, 0)
            };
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

        public void Post(string text, bool running, TrialResult[] results, bool odorL, bool odorR)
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

    // Last 50 trials: row = odor side, O = correct, X = wrong, dot = miss.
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
                g.DrawString("R", label, text, 22, yR - 9);
                g.DrawString("L", label, text, 22, yL - 9);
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
                g.DrawString("O correct     X wrong     • miss          row = odor side (or licked side in lick for water)", small, text, area.Left, 6);
            }
            using (var green = new Pen(Color.FromArgb(46, 160, 67), 2.5f))
            using (var red = new Pen(Color.FromArgb(207, 34, 46), 2.5f))
            using (var grey = new SolidBrush(Color.FromArgb(150, 150, 150)))
            {
                float r = Math.Min(7f, area.Width / (float)Window * 0.4f);
                foreach (var res in results)
                {
                    if (res.Trial < xMin) continue;
                    float x = X(res.Trial);
                    float y = res.Side == 1 ? yR : res.Side == 0 ? yL : (yL + yR) / 2;
                    if (res.Outcome == 0) g.DrawEllipse(green, x - r, y - r, 2 * r, 2 * r);
                    else if (res.Outcome == 1) { g.DrawLine(red, x - r, y - r, x + r, y + r); g.DrawLine(red, x - r, y + r, x + r, y - r); }
                    else g.FillEllipse(grey, x - 3, y - 3, 6, 6);
                }
            }
        }
    }
}
