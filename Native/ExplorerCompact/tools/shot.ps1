# Captures a window of the given process with PrintWindow (per-monitor DPI aware).
param([int]$ProcessId, [string]$Out, [int]$Height = 0)
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class W {
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  public struct RECT { public int L, T, R, B; }
}
'@
[W]::SetThreadDpiAwarenessContext([IntPtr]-4) | Out-Null
$h = (Get-Process -Id $ProcessId).MainWindowHandle
$r = New-Object W+RECT; [W]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.R - $r.L; $ht = $r.B - $r.T
$bmp = New-Object Drawing.Bitmap $w, $ht
$g = [Drawing.Graphics]::FromImage($bmp); $dc = $g.GetHdc()
[W]::PrintWindow($h, $dc, 2) | Out-Null; $g.ReleaseHdc($dc); $g.Dispose()
if ($Height -gt 0 -and $Height -lt $ht) { $bmp = $bmp.Clone((New-Object Drawing.Rectangle 0,0,$w,$Height), $bmp.PixelFormat) }
$bmp.Save($Out, [Drawing.Imaging.ImageFormat]::Png); "$w x $ht -> $Out"
