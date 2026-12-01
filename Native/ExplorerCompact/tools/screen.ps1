# Copies an Explorer window's area from the real screen (what DWM composes),
# after bringing it to the front. Unlike PrintWindow it shows DWM effects.
param([int]$ProcessId, [string]$Out, [int]$Height = 260, [switch]$Activate, [string]$Title = '')
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class SC { public delegate bool P(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern bool EnumWindows(P p, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool f);
  [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
  [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
  public static void Activate(IntPtr h) { uint pid; uint fg = GetWindowThreadProcessId(GetForegroundWindow(), out pid); uint me = GetCurrentThreadId();
    AttachThreadInput(me, fg, true); BringWindowToTop(h); SetForegroundWindow(h); AttachThreadInput(me, fg, false); }
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
  public struct R { public int L,T,Rt,B; }
  public static IntPtr Find(uint pid) { IntPtr f = IntPtr.Zero; EnumWindows((t,l) => { uint p; GetWindowThreadProcessId(t, out p); var c = new StringBuilder(64); GetClassName(t,c,64); if (p == pid && c.ToString() == "CabinetWClass" && IsWindowVisible(t)) f = t; return true; }, IntPtr.Zero); return f; } }
'@
[SC]::SetThreadDpiAwarenessContext([IntPtr]-4) | Out-Null
$h = [SC]::Find([uint32]$ProcessId)
if ($Title) { Add-Type -Name FT -Namespace Scr -MemberDefinition '[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string w);'; $h = [Scr.FT]::FindWindow('CabinetWClass', $Title) }
# Topmost for a moment so nothing covers it (no focus change), then back.
$prev = [SC]::GetForegroundWindow()
[SC]::SetWindowPos($h, [IntPtr]-1, 0, 0, 0, 0, 0x13) | Out-Null
if ($Activate) { [SC]::Activate($h) }
Start-Sleep -Milliseconds 400
$r = New-Object SC+R; [SC]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.Rt - $r.L; $bmp = New-Object Drawing.Bitmap $w, $Height
[Drawing.Graphics]::FromImage($bmp).CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size)
[SC]::SetWindowPos($h, [IntPtr]-2, 0, 0, 0, 0, 0x13) | Out-Null
if ($Activate) { [SC]::Activate($prev) }
$bmp.Save($Out); "$w x $Height -> $Out"
