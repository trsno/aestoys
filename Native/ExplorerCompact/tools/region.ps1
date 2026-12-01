# Prints the drag window's size and which points along rows Y are inside its
# region (1 = drags/handled by the drag window, 0 = cut out: goes to XAML).
param([int]$ProcessId, [int[]]$Rows = @(20, 40, 46), [int]$Step = 40)
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class RG {
  public delegate bool P(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern bool EnumWindows(P p, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, P p, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern int GetWindowRgn(IntPtr h, IntPtr rgn);
  [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int a, int b, int c, int d);
  [DllImport("gdi32.dll")] public static extern bool PtInRegion(IntPtr r, int x, int y);
  public struct R { public int L,T,Rt,B; }
  static string Cls(IntPtr h){ var s = new StringBuilder(128); GetClassName(h,s,128); return s.ToString(); }
  public static IntPtr Top, Scaffold;
  public static void Find(uint pid) { EnumWindows((t,l) => { uint p; GetWindowThreadProcessId(t, out p); if (p == pid && Cls(t) == "CabinetWClass" && IsWindowVisible(t)) { Top = t; EnumChildWindows(t, (h,l2) => { if (Cls(h) == "TITLE_BAR_SCAFFOLDING_WINDOW_CLASS") Scaffold = h; return true; }, IntPtr.Zero); } return true; }, IntPtr.Zero); }
}
'@
[RG]::SetThreadDpiAwarenessContext([IntPtr]-4) | Out-Null
[RG]::Find([uint32]$ProcessId)
$t = New-Object RG+R; [RG]::GetWindowRect([RG]::Top, [ref]$t) | Out-Null
$s = New-Object RG+R; [RG]::GetWindowRect([RG]::Scaffold, [ref]$s) | Out-Null
$rgn = [RG]::CreateRectRgn(0,0,0,0); $kind = [RG]::GetWindowRgn([RG]::Scaffold, $rgn)
"window width $($t.Rt - $t.L); drag window x=$($s.L - $t.L)..$($s.Rt - $t.L) y=$($s.T - $t.T)..$($s.B - $t.T); region kind $kind"
foreach ($y in $Rows) {
  $line = for ($x = $s.L - $t.L; $x -lt $s.Rt - $t.L; $x += $Step) { $in = if ($kind -le 1) { 1 } elseif ([RG]::PtInRegion($rgn, $x - ($s.L - $t.L), $y - ($s.T - $t.T))) { 1 } else { 0 }; "$x=$in" }
  "y=$y " + ($line -join ' ')
}
