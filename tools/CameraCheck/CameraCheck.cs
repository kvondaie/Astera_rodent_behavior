// CameraCheck: opens the rig camera the way Bonsai's CameraCapture does (OpenCV, index 0, 640x480)
// and grabs frames for a few seconds, then reports what came back. Use it when a task workflow fails
// with camera errors, to tell "camera stuck / busy" from "workflow problem". Close every Bonsai first.
//
//   CameraCheck.exe [index] [seconds]
//
// Build with build.cmd. Uses Bonsai's OpenCV.Net (from %LOCALAPPDATA%\Bonsai\Packages).

using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using OpenCV.Net;

static class CameraCheck
{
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
        int index = args.Length > 0 ? int.Parse(args[0]) : 0;
        double seconds = args.Length > 1 ? double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 3;
        try { return Run(index, seconds); }
        catch (Exception ex) { Console.WriteLine("ERROR: " + ex.GetType().Name + ": " + ex.Message); return 2; }
    }

    static int Run(int index, double seconds)
    {
        var sw = Stopwatch.StartNew();
        using (var cap = Capture.CreateCameraCapture(index))
        {
            if (cap == null) { Console.WriteLine("FAIL: camera " + index + " could not be opened (busy, unplugged or stuck)"); return 1; }
            Console.WriteLine("opened camera " + index + " in " + sw.ElapsedMilliseconds + " ms");
            cap.SetProperty(CaptureProperty.FrameWidth, 640);
            cap.SetProperty(CaptureProperty.FrameHeight, 480);
            int n = 0, nulls = 0, w = 0, h = 0; double mean = 0;
            var t = Stopwatch.StartNew();
            while (t.Elapsed.TotalSeconds < seconds)
            {
                var img = cap.QueryFrame();
                if (img == null) { nulls++; if (nulls > 50) break; continue; }
                n++; w = img.Width; h = img.Height;
                if (n == 1 || n % 10 == 0) mean = CV.Avg(img).Val0;
            }
            double fps = n / t.Elapsed.TotalSeconds;
            Console.WriteLine(string.Format("frames {0}  empty reads {1}  size {2}x{3}  {4:0.0} fps  mean brightness {5:0}", n, nulls, w, h, fps, mean));
            if (n == 0) { Console.WriteLine("FAIL: opened but no frames (the 'Unable to acquire camera frame' state; replug the camera USB)"); return 1; }
            if (fps < 20) { Console.WriteLine("WARN: low frame rate"); return 0; }
            Console.WriteLine("OK");
            return 0;
        }
    }
}
