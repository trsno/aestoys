# Resizes the main window of a process by +/-Delta px (no activation) to force a relayout.
param([int]$ProcessId, [int]$Delta = 3)
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class N {
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
  public struct RECT { public int L, T, R, B; }
}
'@
[N]::SetThreadDpiAwarenessContext([IntPtr]-4) | Out-Null
$h = (Get-Process -Id $ProcessId).MainWindowHandle
$r = New-Object N+RECT; [N]::GetWindowRect($h, [ref]$r) | Out-Null
# SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE
[N]::SetWindowPos($h, [IntPtr]::Zero, 0, 0, $r.R - $r.L + $Delta, $r.B - $r.T + $Delta, 0x16) | Out-Null
Start-Sleep -Milliseconds 400
[N]::SetWindowPos($h, [IntPtr]::Zero, 0, 0, $r.R - $r.L, $r.B - $r.T, 0x16) | Out-Null
