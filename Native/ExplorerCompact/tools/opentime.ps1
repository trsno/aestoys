# Opens a folder in Explorer's main process and reports the height of the
# XAML header host over time (136 = stock, 46-48 = compact) from the moment
# the window becomes visible.
param([string]$Folder)
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Diagnostics;
public static class TM {
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string w);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string w);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  public struct R { public int L,T,Rt,B; }
  public static string Run(string title) {
    SetThreadDpiAwarenessContext((IntPtr)(-4));
    var sw = Stopwatch.StartNew(); IntPtr w = IntPtr.Zero; long shown = -1; int last = -1; var log = "";
    while (sw.ElapsedMilliseconds < 6000) {
      if (w == IntPtr.Zero) w = FindWindow("CabinetWClass", title);
      if (w != IntPtr.Zero) {
        if (shown < 0 && IsWindowVisible(w)) shown = sw.ElapsedMilliseconds;
        IntPtr b = FindWindowEx(w, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
        if (b != IntPtr.Zero) { R r; GetWindowRect(b, out r); int h = r.B - r.T; if (h != last) { log += " t=" + (shown < 0 ? -1 : sw.ElapsedMilliseconds - shown) + "ms h=" + h; last = h; } }
      }
      System.Threading.Thread.Sleep(5);
    }
    return log;
  } }
'@
$job = Start-Job -ArgumentList $Folder { param($f) Start-Sleep -Milliseconds 300; (New-Object -ComObject Shell.Application).Open($f) }
"$(Split-Path $Folder -Leaf):" + [TM]::Run("$(Split-Path $Folder -Leaf) - File Explorer")
Receive-Job $job -Wait | Out-Null
