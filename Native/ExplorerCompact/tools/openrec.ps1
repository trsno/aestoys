# Opens a folder in Explorer's main process and records the new window's
# header from the real screen every ~15 ms for 1.5 s, saving a frame each time
# the header changes. Shows what the user sees while a window opens.
# -Launch: run explorer.exe (as Win+E does) and record whichever Explorer window appears.
# Neither -Folder nor -Launch: wait up to -WaitSeconds for the user to open a window.
param([string]$Folder, [string]$OutDir, [switch]$Launch, [string]$LaunchArgs = "", [int]$WaitSeconds = 8)
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @'
using System; using System.Drawing; using System.Runtime.InteropServices; using System.Diagnostics; using System.Collections.Generic;
public static class REC {
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string w);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  public delegate bool EP(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EP p, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
  static List<IntPtr> Visible() { var o = new List<IntPtr>(); EnumWindows((h, l) => { var s = new System.Text.StringBuilder(64); GetClassName(h, s, 64); if (s.ToString() == "CabinetWClass" && IsWindowVisible(h)) o.Add(h); return true; }, IntPtr.Zero); return o; }
  static List<IntPtr> before;
  public static void Snapshot() { before = Visible(); }
  public static void Launch(string args) { System.Diagnostics.Process.Start("explorer.exe", args); }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  public struct R { public int L,T,Rt,B; }
  public static string Run(string title, string dir, int waitMs) {
    SetThreadDpiAwarenessContext((IntPtr)(-4));
    var sw = Stopwatch.StartNew(); IntPtr w = IntPtr.Zero; long shown = -1; string last = null; var log = new List<string>(); int n = 0;
    while (sw.ElapsedMilliseconds < waitMs) {
      if (w == IntPtr.Zero) { if (string.IsNullOrEmpty(title)) { foreach (var h in Visible()) if (!before.Contains(h)) w = h; } else w = FindWindow("CabinetWClass", title); }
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
if ($Launch) {
  [REC]::Snapshot(); [REC]::Launch($LaunchArgs)
  [REC]::Run($null, $OutDir, 8000)
} elseif (-not $Folder) {
  [REC]::Snapshot()
  [REC]::Run($null, $OutDir, $WaitSeconds * 1000)
} else {
  $job = Start-Job -ArgumentList $Folder { param($f) Start-Sleep -Milliseconds 300; (New-Object -ComObject Shell.Application).Open($f) }
  [REC]::Run("$(Split-Path $Folder -Leaf) - File Explorer", $OutDir, 8000)
}
if ($job) { Receive-Job $job -Wait | Out-Null }

