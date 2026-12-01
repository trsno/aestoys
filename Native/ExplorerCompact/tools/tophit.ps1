# WM_NCHITTEST answers of the Explorer top-level window and the XAML bridge along a row.
param([int]$ProcessId, [int]$Y = 24, [int]$Step = 50)
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class TH {
  public delegate bool P(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern bool EnumWindows(P p, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string w);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
  public struct R { public int L,T,Rt,B; }
  static string Cls(IntPtr h){ var s = new StringBuilder(128); GetClassName(h,s,128); return s.ToString(); }
  public static IntPtr Top;
  public static void Find(uint pid) { EnumWindows((t,l) => { uint p; GetWindowThreadProcessId(t, out p); if (p == pid && Cls(t) == "CabinetWClass" && IsWindowVisible(t)) Top = t; return true; }, IntPtr.Zero); }
  public static int Hit(IntPtr h, int x, int y) { IntPtr r; SendMessageTimeout(h, 0x84, IntPtr.Zero, (IntPtr)((y << 16) | (x & 0xFFFF)), 2, 500, out r); return (int)r; }
}
'@
[TH]::SetThreadDpiAwarenessContext([IntPtr]-4) | Out-Null
[TH]::Find([uint32]$ProcessId)
$bridge = [TH]::FindWindowEx([TH]::Top, [IntPtr]::Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", $null)
$t = New-Object TH+R; [TH]::GetWindowRect([TH]::Top, [ref]$t) | Out-Null
$top = @(); $br = @()
for ($x = 20; $x -lt $t.Rt - $t.L; $x += $Step) { $top += "$x=" + [TH]::Hit([TH]::Top, $t.L + $x, $t.T + $Y); $br += "$x=" + [TH]::Hit($bridge, $t.L + $x, $t.T + $Y) }
"top:    " + ($top -join ' ')
"bridge: " + ($br -join ' ')
