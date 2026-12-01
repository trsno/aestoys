# Opens a folder in Explorer's main process and records the new window's
# header from the real screen every ~15 ms for 1.5 s, saving a frame each time
# the header changes. Shows what the user sees while a window opens.
param([string]$Folder, [string]$OutDir)
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @'
using System; using System.Drawing; using System.Runtime.InteropServices; using System.Diagnostics; using System.Collections.Generic;
public static class REC {
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string w);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  public struct R { public int L,T,Rt,B; }
  public static string Run(string title, string dir) {
    SetThreadDpiAwarenessContext((IntPtr)(-4));
    var sw = Stopwatch.StartNew(); IntPtr w = IntPtr.Zero; long shown = -1; string last = null; var log = new List<string>(); int n = 0;
    while (sw.ElapsedMilliseconds < 8000) {
      if (w == IntPtr.Zero) w = FindWindow("CabinetWClass", title);
      if (w != IntPtr.Zero && IsWindowVisible(w)) {
        if (shown < 0) shown = sw.ElapsedMilliseconds;
        long t = sw.ElapsedMilliseconds - shown; if (t > 1500) break;
        R r; GetWindowRect(w, out r); int width = Math.Min(r.Rt - r.L, 1400);
        using (var bmp = new Bitmap(width, 160)) {
          using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.L, r.T, 0, 0, bmp.Size);
          // signature: a coarse sample of the header rows
          var sb = new System.Text.StringBuilder();
          for (int y = 4; y < 160; y += 8) for (int x = 10; x < width; x += 40) { var c = bmp.GetPixel(x, y); sb.Append(c.R >> 4).Append(c.G >> 4); }
          string sig = sb.ToString();
          if (sig != last) { n++; string f = System.IO.Path.Combine(dir, "f" + n.ToString("00") + "_" + t + "ms.png"); bmp.Save(f); log.Add(t + "ms"); last = sig; }
        }
      }
      System.Threading.Thread.Sleep(10);
    }
    return "frames at: " + string.Join(", ", log);
  } }
'@
New-Item -ItemType Directory -Force $OutDir | Out-Null; Remove-Item "$OutDir\*.png" -EA SilentlyContinue
$job = Start-Job -ArgumentList $Folder { param($f) Start-Sleep -Milliseconds 300; (New-Object -ComObject Shell.Application).Open($f) }
[REC]::Run("$(Split-Path $Folder -Leaf) - File Explorer", $OutDir)
Receive-Job $job -Wait | Out-Null

