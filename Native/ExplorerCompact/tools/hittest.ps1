# Reports what each point of a window's top strip resolves to via WM_NCHITTEST,
# following HTTRANSPARENT up to the parent like the system does. No mouse input.
param([int]$ProcessId, [int[]]$Xs = @(20,130,195,215,300,450,560,590,620,660,710), [int[]]$Ys = @(6,24,44))
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class H {
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
  [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
  public struct RECT { public int L, T, R, B; }
  public struct POINT { public int X, Y; }
}
'@
[H]::SetThreadDpiAwarenessContext([IntPtr]-4) | Out-Null
$top = (Get-Process -Id $ProcessId).MainWindowHandle
$r = New-Object H+RECT; [H]::GetWindowRect($top, [ref]$r) | Out-Null
$names = @{1='client';2='CAPTION';8='MIN';9='MAX';20='CLOSE';12='TOP';13='TOPLEFT';14='TOPRIGHT';-1='transparent';0='nowhere'}
foreach ($y in $Ys) {
  $row = foreach ($x in $Xs) {
    $p = New-Object H+POINT; $p.X = $r.L + $x; $p.Y = $r.T + $y
    $w = [H]::WindowFromPoint($p); $l = [IntPtr](($p.Y -shl 16) -bor ($p.X -band 0xFFFF)); $res = 0
    while ($w -ne [IntPtr]::Zero) {
      $out = [IntPtr]::Zero; [H]::SendMessageTimeout($w, 0x84, [IntPtr]::Zero, $l, 2, 500, [ref]$out) | Out-Null
      $res = [int]$out; if ($res -ne -1) { break }; $w = [H]::GetParent($w)
    }
    $n = $names[$res]; if (-not $n) { $n = "$res" }; "x$x=$n"
  }
  "y=${y}: " + ($row -join '  ')
}
