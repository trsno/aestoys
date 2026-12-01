# Asks Explorer's title-bar drag window what it answers to WM_NCHITTEST along the
# header row (-1 = transparent: the click reaches the XAML control underneath).
param([int]$ProcessId, [int]$Y = 24, [int]$Step = 20)
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class SF {
  public delegate bool P(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern bool EnumWindows(P p, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, P p, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
  public struct R { public int L,T,Rt,B; }
  static string Cls(IntPtr h){ var s = new StringBuilder(128); GetClassName(h,s,128); return s.ToString(); }
  public static IntPtr Top, Scaffold;
  public static void Find(uint pid) { EnumWindows((t,l) => { uint p; GetWindowThreadProcessId(t, out p);
    if (p == pid && Cls(t) == "CabinetWClass") { Top = t; EnumChildWindows(t, (h,l2) => { if (Cls(h) == "TITLE_BAR_SCAFFOLDING_WINDOW_CLASS") Scaffold = h; return true; }, IntPtr.Zero); } return true; }, IntPtr.Zero); }
  public static int Hit(int x, int y) { IntPtr r; SendMessageTimeout(Scaffold, 0x84, IntPtr.Zero, (IntPtr)((y << 16) | (x & 0xFFFF)), 2, 500, out r); return (int)r; }
}
'@
[SF]::SetThreadDpiAwarenessContext([IntPtr]-4) | Out-Null
[SF]::Find([uint32]$ProcessId)
$t = New-Object SF+R; [SF]::GetWindowRect([SF]::Top, [ref]$t) | Out-Null
$s = New-Object SF+R; [SF]::GetWindowRect([SF]::Scaffold, [ref]$s) | Out-Null
"scaffold x=$($s.L - $t.L)..$($s.Rt - $t.L) y=$($s.T - $t.T)..$($s.B - $t.T)"
$out = for ($x = $s.L - $t.L; $x -lt $s.Rt - $t.L; $x += $Step) { "$x=" + [SF]::Hit($t.L + $x, $t.T + $Y) }
$out -join ' '
