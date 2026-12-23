// FrameStrip: pulls still frames from a session video at chosen moments and saves them as one PNG grid,
// so a trial's key moments (spout out, first lick, ...) can be looked at without scrubbing the video.
//
//   FrameStrip.exe <video.avi> <video_frames.csv> <requests.txt> <out.png> [scale]
//
// requests.txt: one row of the grid per line:  label|HH:mm:ss.fff|offset1,offset2,...
//   The time is PC wall-clock time (as in the trial logs' TrialStart/SampleStart columns and the
//   frames csv's PcTime column); offsets are seconds added to it. Each cell is the frame whose PcTime
//   is nearest. scale (default 1) shrinks each frame. Lines starting with # are skipped.
//
// Build with build.cmd. Uses Bonsai's OpenCV.Net (from %LOCALAPPDATA%\Bonsai\Packages).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using OpenCV.Net;
using Font = System.Drawing.Font;

static class FrameStrip
{
    static readonly CultureInfo IC = CultureInfo.InvariantCulture;

    static int Main(string[] args)
    {
        string pk = Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Bonsai\Packages");
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            var name = new AssemblyName(e.Name).Name;
            var path = Path.Combine(pk, @"OpenCV.Net.3.4.2\lib\net462\" + name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Environment.SetEnvironmentVariable("PATH", Path.Combine(pk, @"OpenCV.Net.runtime.win-x64.2.4.13\runtimes\win-x64\native\vc14\bin") + ";" + Environment.GetEnvironmentVariable("PATH"));
        if (args.Length < 4)
        {
            Console.WriteLine("usage: FrameStrip.exe <video.avi> <video_frames.csv> <requests.txt> <out.png> [scale]");
            return 1;
        }
        try { return Run(args); }
        catch (Exception ex) { Console.WriteLine("Error: " + ex.Message); return 2; }
    }

    class Row { public string Label; public double[] Times; public double[] Offsets; public Bitmap[] Cells; }

    static double Sec(string hms) { return TimeSpan.ParseExact(hms.Trim(), @"hh\:mm\:ss\.fff", IC).TotalSeconds; }

    static int Run(string[] args)
    {
        double scale = args.Length > 4 ? double.Parse(args[4], IC) : 1.0;
        // frame PC times
        var pc = new List<double>();
        foreach (var line in File.ReadLines(args[1]).Skip(1))
        {
            var p = line.Split(','); if (p.Length < 4) continue;
            pc.Add(Sec(p[3]));
        }
        var rows = new List<Row>();
        foreach (var line in File.ReadLines(args[2]))
        {
            if (line.Trim().Length == 0 || line.StartsWith("#")) continue;
            var p = line.Split('|');
            double t0 = Sec(p[1]);
            var offs = p[2].Split(',').Select(x => double.Parse(x, IC)).ToArray();
            rows.Add(new Row { Label = p[0], Offsets = offs, Times = offs.Select(o => t0 + o).ToArray(), Cells = new Bitmap[offs.Length] });
        }
        // wanted frame index -> list of (row, col)
        var want = new Dictionary<int, List<int[]>>();
        for (int r = 0; r < rows.Count; r++)
            for (int c = 0; c < rows[r].Times.Length; c++)
            {
                double t = rows[r].Times[c]; int best = 0; double bd = double.MaxValue;
                for (int i = 0; i < pc.Count; i++) { double d = Math.Abs(pc[i] - t); if (d < bd) { bd = d; best = i; } }
                if (bd > 0.2) { Console.WriteLine("warning: no frame within 0.2 s for " + rows[r].Label + " +" + rows[r].Offsets[c]); continue; }
                List<int[]> l; if (!want.TryGetValue(best, out l)) want[best] = l = new List<int[]>();
                l.Add(new[] { r, c });
            }
        int last = want.Count > 0 ? want.Keys.Max() : -1;
        int fw = 0, fh = 0;
        using (var cap = Capture.CreateFileCapture(args[0]))
        {
            for (int i = 0; i <= last; i++)
            {
                var img = cap.QueryFrame();   // sequential read: seeking compressed AVI is not frame-exact
                if (img == null) { Console.WriteLine("video ended at frame " + i); break; }
                List<int[]> l; if (!want.TryGetValue(i, out l)) continue;
                fw = (int)(img.Width * scale); fh = (int)(img.Height * scale);
                var full = new Bitmap(img.Width, img.Height, PixelFormat.Format24bppRgb);
                CopyToBitmap(img, full);
                var small = new Bitmap(fw, fh, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(small)) g.DrawImage(full, 0, 0, fw, fh);
                full.Dispose();
                foreach (var rc in l) rows[rc[0]].Cells[rc[1]] = small;
            }
        }
        if (fw == 0) throw new Exception("no frames found");
        int labelW = 150, cols = rows.Max(r => r.Offsets.Length), head = 18;
        using (var outBmp = new Bitmap(labelW + cols * (fw + 2), head + rows.Count * (fh + 2), PixelFormat.Format24bppRgb))
        using (var g = Graphics.FromImage(outBmp))
        using (var font = new Font("Segoe UI", 9))
        {
            g.Clear(Color.Black);
            for (int c = 0; c < cols; c++)
                g.DrawString("+" + rows[0].Offsets[Math.Min(c, rows[0].Offsets.Length - 1)].ToString("0.00", IC) + " s", font, Brushes.White, labelW + c * (fw + 2) + 2, 1);
            for (int r = 0; r < rows.Count; r++)
            {
                int y = head + r * (fh + 2);
                g.DrawString(rows[r].Label.Replace("\\n", "\n"), font, Brushes.White, new RectangleF(2, y + 2, labelW - 4, fh));
                for (int c = 0; c < rows[r].Cells.Length; c++)
                    if (rows[r].Cells[c] != null) g.DrawImage(rows[r].Cells[c], labelW + c * (fw + 2), y);
            }
            outBmp.Save(args[3], ImageFormat.Png);
        }
        Console.WriteLine("saved " + args[3] + " (" + rows.Count + " rows)");
        return 0;
    }

    static void CopyToBitmap(IplImage img, Bitmap bmp)
    {
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        int n = img.Width * 3; var buf = new byte[n];
        for (int y = 0; y < img.Height; y++)
        {
            Marshal.Copy(img.ImageData + y * img.WidthStep, buf, 0, n);
            Marshal.Copy(buf, 0, data.Scan0 + y * data.Stride, n);
        }
        bmp.UnlockBits(data);
    }
}
