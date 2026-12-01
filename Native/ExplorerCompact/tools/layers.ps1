# Lists the child windows of an Explorer window (z-order) with rects and their
# WM_NCHITTEST answer at window-relative point (X, Y).
param([int]$ProcessId, [int]$X, [int]$Y)
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text; using System.Collections.Generic;
public static class LY {
  public delegate bool P(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern bool EnumWindows(P p, IntPtr l);
  [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint c);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(PT p);
  [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
  [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
  public struct R { public int L,T,Rt,B; }
  public struct PT { public int X,Y; }
  public static string Cls(IntPtr h){ var s = new StringBuilder(128); GetClassName(h,s,128); return s.ToString(); }
  public static IntPtr Top;
  public static void Find(uint pid) { EnumWindows((t,l) => { uint p; GetWindowThreadProcessId(t, out p); if (p == pid && Cls(t) == "CabinetWClass" && IsWindowVisible(t)) Top = t; return true; }, IntPtr.Zero); }
  public static void Walk(IntPtr parent, int depth, int sx, int sy, List<string> o) {
    for (IntPtr c = GetWindow(GetWindow(parent, 5), 0); c != IntPtr.Zero; c = GetWindow(c, 2)) {
      R r; GetWindowRect(c, out r); R t; GetWindowRect(Top, out t); IntPtr res;
      SendMessageTimeout(c, 0x84, IntPtr.Zero, (IntPtr)((sy << 16) | (sx & 0xFFFF)), 2, 500, out res);
      bool inside = sx >= r.L && sx < r.Rt && sy >= r.T && sy < r.B;
      o.Add(new string(' ', depth*2) + Cls(c) + (IsWindowVisible(c) ? "" : " (hidden)") + " ex=" + GetWindowLong(c,-20).ToString("X") + " [" + (r.L-t.L) + "," + (r.T-t.T) + " " + (r.Rt-r.L) + "x" + (r.B-r.T) + "]" + (inside ? " HIT=" + (int)res : ""));
      Walk(c, depth+1, sx, sy, o);
    }
  }
}
'@
[LY]::SetThreadDpiAwarenessContext([IntPtr]-4) | Out-Null
[LY]::Find([uint32]$ProcessId)
$t = New-Object LY+R; [LY]::GetWindowRect([LY]::Top, [ref]$t) | Out-Null
$sx = $t.L + $X; $sy = $t.T + $Y
$p = New-Object LY+PT; $p.X = $sx; $p.Y = $sy
$w = [LY]::WindowFromPoint($p); "WindowFromPoint: " + [LY]::Cls($w)
$o = New-Object 'System.Collections.Generic.List[string]'; [LY]::Walk([LY]::Top, 0, $sx, $sy, $o); $o
