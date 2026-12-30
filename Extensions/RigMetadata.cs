// Weekly rig readings: air pressure, steady-state flow, and when the filters were last changed.
// Asked for on the first Start of each week (weeks start Monday) and appended to
// rig_metadata.json next to the workflow. One file per rig (not in git):
//   {
//     "rig": "<PC name>",
//     "records": [
//       {"recorded": "2026-12-30T09:12:00-08:00", "pressure_psi": 3, "flow_L_per_min": 0.45, "filters_changed": "2026-12-29"}
//     ]
//   }
// "Skip" starts the session without saving, and Start asks again next time.
//
// Written for C# 5.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

public static class RigMetadata
{
    public const string FileName = "rig_metadata.json";

    public class Record
    {
        public DateTime Recorded;
        public double PressurePsi;
        public double FlowLPerMin;
        public DateTime FiltersChanged;
        public string Line;   // the record as it is in the file
    }

    static readonly Regex recordRx = new Regex(
        "\\{\\s*\"recorded\"\\s*:\\s*\"(?<t>\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2})[^\"]*\"\\s*,\\s*" +
        "\"pressure_psi\"\\s*:\\s*(?<p>[-+0-9.eE]+)\\s*,\\s*" +
        "\"flow_L_per_min\"\\s*:\\s*(?<f>[-+0-9.eE]+)\\s*,\\s*" +
        "\"filters_changed\"\\s*:\\s*\"(?<d>\\d{4}-\\d{2}-\\d{2})\"[^{}]*\\}");

    public static string FilePath { get { return Path.GetFullPath(FileName); } }

    public static DateTime WeekStart(DateTime day)
    {
        return day.Date.AddDays(-(((int)day.DayOfWeek + 6) % 7));   // Monday
    }

    public static List<Record> Load(string path)
    {
        var list = new List<Record>();
        if (!File.Exists(path)) return list;
        foreach (Match m in recordRx.Matches(File.ReadAllText(path)))
        {
            var r = new Record { Line = m.Value };
            if (!DateTime.TryParseExact(m.Groups["t"].Value, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out r.Recorded)) continue;
            if (!DateTime.TryParseExact(m.Groups["d"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out r.FiltersChanged)) continue;
            if (!double.TryParse(m.Groups["p"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out r.PressurePsi)) continue;
            if (!double.TryParse(m.Groups["f"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out r.FlowLPerMin)) continue;
            list.Add(r);
        }
        return list;
    }

    static Record Latest(List<Record> list)
    {
        Record last = null;
        foreach (var r in list) if (last == null || r.Recorded >= last.Recorded) last = r;
        return last;
    }

    public static bool IsDue(string path, DateTime now)
    {
        var last = Latest(Load(path));
        return last == null || last.Recorded < WeekStart(now);
    }

    public static void Append(string path, DateTimeOffset now, double psi, double flow, DateTime filters)
    {
        var lines = new List<string>();
        foreach (var r in Load(path)) lines.Add(r.Line);
        // A hand edit this code can't fully read would lose entries on rewrite: keep a copy first.
        if (File.Exists(path) && Regex.Matches(File.ReadAllText(path), "\"recorded\"").Count != lines.Count)
            File.Copy(path, path + now.ToString("'.backup_'yyyyMMdd_HHmmss", CultureInfo.InvariantCulture), true);
        lines.Add(string.Format(CultureInfo.InvariantCulture,
            "{{\"recorded\": \"{0:yyyy-MM-ddTHH:mm:sszzz}\", \"pressure_psi\": {1:0.###}, \"flow_L_per_min\": {2:0.####}, \"filters_changed\": \"{3:yyyy-MM-dd}\"}}",
            now, psi, flow, filters));
        var sb = new StringBuilder();
        sb.Append("{\r\n  \"rig\": \"").Append(Environment.MachineName.Replace("\\", "").Replace("\"", "")).Append("\",\r\n  \"records\": [\r\n");
        for (int i = 0; i < lines.Count; i++) sb.Append("    ").Append(lines[i]).Append(i + 1 < lines.Count ? ",\r\n" : "\r\n");
        sb.Append("  ]\r\n}\r\n");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
    }

    // Call when Start is pressed. False = the window was closed: don't start.
    public static bool PromptIfDue(IWin32Window owner)
    {
        Record last = null;
        try
        {
            if (!IsDue(FilePath, DateTime.Now)) return true;
            last = Latest(Load(FilePath));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        using (var d = new RigMetadataDialog(last))
        {
            var result = d.ShowDialog(owner);
            if (result == DialogResult.Cancel) return false;
            if (result == DialogResult.OK)
            {
                try { Append(FilePath, DateTimeOffset.Now, d.PressurePsi, d.FlowLPerMin, d.FiltersChanged); }
                catch (Exception ex)
                {
                    MessageBox.Show(owner, "Could not save " + FilePath + ":\n" + ex.Message + "\n\nThe session will start; you will be asked again next time.", "Rig readings");
                }
            }
            return true;
        }
    }
}

internal class RigMetadataDialog : Form
{
    readonly TextBox pressureBox, flowBox;
    readonly DateTimePicker filterBox;
    readonly Label error;

    public double PressurePsi { get; private set; }
    public double FlowLPerMin { get; private set; }
    public DateTime FiltersChanged { get; private set; }

    public RigMetadataDialog(RigMetadata.Record last)
    {
        Text = "Weekly rig readings";
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.White;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(470, 232);

        Controls.Add(new Label { Text = "First session this week: record all three.", Location = new Point(16, 14), AutoSize = true });
        pressureBox = new TextBox { Location = new Point(190, 46), Width = 80 };
        flowBox = new TextBox { Location = new Point(190, 80), Width = 80 };
        // unticked until a date is chosen, so today's date can't be saved by accident
        filterBox = new DateTimePicker { Location = new Point(190, 114), Width = 130, Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", ShowCheckBox = true, MaxDate = DateTime.Today.AddDays(1).AddSeconds(-1) };
        if (last != null && last.FiltersChanged <= DateTime.Today && last.FiltersChanged >= filterBox.MinDate) filterBox.Value = last.FiltersChanged;
        filterBox.Checked = false;
        AddRow("Pressure (psi)", 46, pressureBox, last == null ? "" : "last: " + last.PressurePsi.ToString("0.###", CultureInfo.InvariantCulture), 280);
        AddRow("Steady-state flow (L/min)", 80, flowBox, last == null ? "" : "last: " + last.FlowLPerMin.ToString("0.####", CultureInfo.InvariantCulture), 280);
        AddRow("Filters last changed", 114, filterBox, last == null ? "" : "last: " + last.FiltersChanged.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), 330);
        error = new Label { Location = new Point(16, 150), Size = new Size(440, 22), ForeColor = Color.FromArgb(207, 34, 46) };
        Controls.Add(error);
        var save = new Button { Text = "Save and start", Location = new Point(190, 184), Size = new Size(120, 32) };
        var skip = new Button { Text = "Skip, ask next time", Location = new Point(318, 184), Size = new Size(138, 32), DialogResult = DialogResult.Ignore };
        save.Click += delegate { if (ReadValues()) DialogResult = DialogResult.OK; };
        Controls.Add(save);
        Controls.Add(skip);
        AcceptButton = save;
    }

    void AddRow(string text, int y, Control box, string hint, int hintX)
    {
        Controls.Add(new Label { Text = text, Location = new Point(16, y + 3), AutoSize = true });
        Controls.Add(box);
        Controls.Add(new Label { Text = hint, Location = new Point(hintX, y + 3), AutoSize = true, ForeColor = Color.Gray });
    }

    bool ReadValues()
    {
        double psi, flow;
        if (!Positive(pressureBox.Text, out psi)) { error.Text = "Enter the pressure as a number above 0."; pressureBox.Focus(); return false; }
        if (!Positive(flowBox.Text, out flow)) { error.Text = "Enter the flow as a number above 0."; flowBox.Focus(); return false; }
        if (!filterBox.Checked) { error.Text = "Tick and set the date the filters were last changed."; filterBox.Focus(); return false; }
        PressurePsi = psi; FlowLPerMin = flow; FiltersChanged = filterBox.Value.Date;
        return true;
    }

    static bool Positive(string s, out double v)
    {
        return double.TryParse(s.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v) && v > 0;
    }
}
