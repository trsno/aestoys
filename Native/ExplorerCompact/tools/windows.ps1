# Lists every File Explorer frame window, hidden ones too: pid, UI thread,
# visibility, XAML header (bridge) height and title.
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text; using System.Collections.Generic;
public static class HW { public delegate bool P(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(P p, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, P p, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  public struct R { public int L,T,Rt,B; }
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  static string Cls(IntPtr h){ var s=new StringBuilder(128); GetClassName(h,s,128); return s.ToString(); }
  public static List<string> Run(){ SetThreadDpiAwarenessContext((IntPtr)(-4)); var o=new List<string>();
    EnumWindows((t,l)=>{ if(Cls(t)=="CabinetWClass"){ uint pid; uint tid=GetWindowThreadProcessId(t,out pid); var s=new StringBuilder(200); GetWindowText(t,s,200); string br="none";
      EnumChildWindows(t,(h,l2)=>{ if(Cls(h)=="Microsoft.UI.Content.DesktopChildSiteBridge"){ R r; GetWindowRect(h,out r); br=(r.B-r.T).ToString(); } return true; },IntPtr.Zero);
      o.Add(t.ToString("X")+" pid="+pid+" tid="+tid+" visible="+IsWindowVisible(t)+" bridge="+br+" '"+s+"'"); } return true; },IntPtr.Zero); return o; } }
'@
[HW]::Run()
