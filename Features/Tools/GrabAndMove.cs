using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Aestoys.Interop;
using Aestoys.Services;

namespace Aestoys.Features.Tools;

/// <summary>
/// Grab And Move (PowerToys, MIT): hold Win (or Alt) and drag anywhere in a window with the left
/// button to move it, or with the right button to resize it from the nearest of its 8 handles.
/// A press only becomes a drag after the system drag distance; if the button comes up first, the
/// click is replayed so ordinary Win+clicks still work. Maximised windows are restored on the
/// first move, keeping the grab point in proportion. Win is masked afterwards so Start doesn't open.
/// The mouse-hook thread only works out where the window should be; one mover thread applies the
/// newest position with a blocking SetWindowPos. So at most one move is in flight, positions the
/// app can't keep up with are skipped rather than queued (the window never trails behind the
/// cursor), and a hung app can't stall the mouse.
/// </summary>
internal sealed class GrabAndMove
{
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Native.POINT pt);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT wp);

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT { public int length, flags, showCmd; public Native.POINT min, max; public Native.RECT normal; }

    private const uint SWP_ASYNC = 0x4000, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_NOSIZE = 0x1;
    private const long WS_THICKFRAME = 0x40000;

    private enum Mode { None, PendingMove, PendingResize, Moving, Resizing }

    private readonly AppSettings _settings;
    private readonly Dispatcher _ui;
    private volatile bool _winDown, _altDown, _usedModifier;
    private Mode _mode;
    private IntPtr _target;
    private Native.POINT _press;
    private Native.RECT _startRect;
    private int _handleX, _handleY;          // -1 left/top edge, 0 none, 1 right/bottom edge
    private bool _wasMaximized;

    // Mover thread: the newest wanted position, handed over from the hook thread.
    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private IntPtr _wantHwnd;
    private Native.RECT _want;
    private uint _wantFlags;
    private bool _hasWant, _wantRestore;
    private int _moverGen;                 // a new mover thread takes over when this changes
    private long _applyingSince;           // Stopwatch time the mover entered SetWindowPos (0: idle)
    private IntPtr _applyingHwnd;          // the window it is moving then

    // Per-drag numbers, logged when the drag ends.
    private int _events, _applied;
    private long _dragStart, _releasedAt;
    private double _worstHook, _worstApply;

    private GrabAndMoveSettings S => _settings.Tools.GrabAndMove;

    public GrabAndMove(AppSettings settings, KeyboardHook keyboard, MouseHook mouse)
    {
        _settings = settings;
        _ui = Dispatcher.CurrentDispatcher;
        keyboard.Add(OnKey);
        mouse.Add(OnMouse);
        StartMover();
    }

    private void StartMover()
    {
        int gen = Interlocked.Increment(ref _moverGen);
        new Thread(() => MoverLoop(gen)) { IsBackground = true, Name = "aestoys grab mover", Priority = ThreadPriority.AboveNormal }.Start();
    }

    private void MoverLoop(int gen)
    {
        while (_wake.WaitOne())
        {
            if (gen != _moverGen) { _wake.Set(); return; }   // replaced: hand the signal on
            while (true)
            {
                IntPtr hwnd; Native.RECT r; uint flags; bool restore;
                lock (_gate)
                {
                    if (gen != _moverGen) return;
                    if (!_hasWant) break;
                    _hasWant = false;
                    hwnd = _wantHwnd; r = _want; flags = _wantFlags; restore = _wantRestore; _wantRestore = false;
                }
                long t = Perf.Now;
                _applyingHwnd = hwnd;
                Interlocked.Exchange(ref _applyingSince, t);
                // Un-maximise on this thread too, so it can't land after a move and undo it.
                if (restore) Native.ShowWindow(hwnd, 1 /* SW_SHOWNORMAL */);   // gives it its normal size; the move only places it
                Native.SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, flags);
                if (gen != _moverGen) return;   // it hung and was replaced meanwhile (the new mover owns the marker now)
                Interlocked.Exchange(ref _applyingSince, 0);
                double ms = Perf.Ms(t);
                if (ms > _worstApply) _worstApply = ms;
                _applied++;
            }
            if (_releasedAt != 0) LogDrag();
        }
    }

    /// <summary>Hands the newest position to the mover.</summary>
    private void Want(Native.RECT r, uint flags, bool restore = false)
    {
        // A window that stopped responding mid-move blocks the mover inside SetWindowPos until it
        // recovers (it then gets the latest position). Dragging another window meanwhile gets a
        // new mover, so one hung app can't take every later drag down with it.
        long since = Interlocked.Read(ref _applyingSince);
        if (since != 0 && _applyingHwnd != _target && Perf.Ms(since) > 250) { Interlocked.Exchange(ref _applyingSince, 0); StartMover(); }
        lock (_gate) { _wantHwnd = _target; _want = r; _wantFlags = flags; _hasWant = true; _wantRestore |= restore; }
        _wake.Set();
    }

    private void EndDrag()
    {
        bool dragged = _mode is Mode.Moving or Mode.Resizing;
        _mode = Mode.None;
        if (!dragged) return;
        _releasedAt = Perf.Now;
        _wake.Set();   // the mover logs once it has applied the last position
    }

    private void LogDrag()
    {
        double secs = Math.Max(0.001, (_releasedAt - _dragStart) / (double)System.Diagnostics.Stopwatch.Frequency);
        string line = $"grab: {_events} mouse events ({_events / secs:0}/s), {_applied} moves applied, worst hook {_worstHook:0.00} ms, " +
                      $"worst move {_worstApply:0.0} ms, settled {Perf.Ms(_releasedAt):0.0} ms after release";
        _releasedAt = 0;
        if (!FrameStats.Wanted) return;
        bool was = Perf.Enabled;
        Perf.Enabled = true; Perf.Log(line); Perf.Enabled = was;
    }

    // The hook misses the key's release on the lock screen (Win+L) and UAC prompts, so ask Windows
    // too: otherwise plain clicks would drag windows until the key is pressed again.
    private bool ModifierDown => S.Modifier == GrabModifier.Win ? _winDown && (IsDown(0x5B) || IsDown(0x5C)) : _altDown && IsDown(0x12);
    private static bool IsDown(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    // ------------------------------------------------------------------ keyboard

    private bool OnKey(int vk, bool down, bool alt, bool injected)
    {
        if (injected) return false;
        bool isWin = vk is 0x5B or 0x5C, isAlt = vk is 0x12 or 0xA4 or 0xA5;
        if (!isWin && !isAlt) return false;
        if (isWin) _winDown = down; else _altDown = down;
        if (down) return false;
        // Released after a grab: an extra key press stops Start (Win) or the menu bar (Alt) opening.
        bool ours = (isWin && S.Modifier == GrabModifier.Win) || (isAlt && S.Modifier == GrabModifier.Alt);
        if (ours && _usedModifier)
        {
            _usedModifier = false;
            Native.SendKeys((Native.VK_DUMMY, false), (Native.VK_DUMMY, true));
        }
        if (ours && _mode != Mode.None) EndDrag();   // let go of the key: drop the drag
        return false;
    }

    // ------------------------------------------------------------------ mouse

    private MouseHook.HeldButtons _held;   // hook thread: buttons whose press we swallowed

    private bool OnMouse(int msg, Native.POINT pt, int wheel, bool injected)
    {
        if (injected) return false;
        // The press we took is ours to the end: also when the drag ended before the button came up (the
        // key was let go first, the window closed), or the app would get a lone button-up.
        bool held = _held.TakeRelease(msg);
        switch (msg)
        {
            case MouseHook.WM_LBUTTONDOWN or MouseHook.WM_RBUTTONDOWN:
                if (_mode != Mode.None || !S.Enabled || !ModifierDown) return false;
                bool resize = msg == MouseHook.WM_RBUTTONDOWN;
                if (resize && !S.ResizeWithRightButton) return false;
                if (!Grab(pt, resize)) return false;
                _held.Press(msg);
                _usedModifier = true;
                return true;

            case MouseHook.WM_MOUSEMOVE:
                if (_mode == Mode.None) return false;
                long t = Perf.Now;
                Move(pt);
                double ms = Perf.Ms(t);
                if (ms > _worstHook) _worstHook = ms;
                _events++;
                return false;

            case MouseHook.WM_LBUTTONUP or MouseHook.WM_RBUTTONUP:
                if (_mode == Mode.None) return held;
                bool rightUp = msg == MouseHook.WM_RBUTTONUP;
                bool rightMode = _mode is Mode.PendingResize or Mode.Resizing;
                if (rightUp != rightMode) return held;
                var was = _mode;
                EndDrag();
                if (was is Mode.PendingMove or Mode.PendingResize)
                    MouseHook.SendClick(rightUp ? 2 : 1);   // no drag happened: give the app its click
                return true;
        }
        return false;
    }

    private bool Grab(Native.POINT pt, bool resize)
    {
        if (App.AltTab?.IsActive == true) return false;
        IntPtr hwnd = Win32.GetAncestor(WindowFromPoint(pt), 2 /* GA_ROOT */);
        if (hwnd == IntPtr.Zero || IsHungAppWindow(hwnd)) return false;
        if (Win32.ClassName(hwnd) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow") return false;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;
        if (S.SkipInGameMode && AlwaysOnTop.GameMode()) return false;
        if (AlwaysOnTop.IsExcluded(hwnd, S.ExcludedApps)) return false;
        long style = Native.GetWindowLongPtr(hwnd, -16).ToInt64();
        if (resize && (style & WS_THICKFRAME) == 0) return false;
        if (resize && Win32.IsZoomed(hwnd)) return false;
        if (!Native.GetWindowRect(hwnd, out _startRect)) return false;

        _target = hwnd;
        _press = pt;
        _wasMaximized = Win32.IsZoomed(hwnd);
        _mode = resize ? Mode.PendingResize : Mode.PendingMove;
        if (resize) PickHandle(pt);
        return true;
    }

    /// <summary>The nearest of the 4 corners and 4 edge midpoints.</summary>
    private void PickHandle(Native.POINT pt)
    {
        var r = _startRect;
        int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
        (int x, int y, int hx, int hy)[] handles =
        {
            (r.Left, r.Top, -1, -1), (cx, r.Top, 0, -1), (r.Right, r.Top, 1, -1),
            (r.Left, cy, -1, 0), (r.Right, cy, 1, 0),
            (r.Left, r.Bottom, -1, 1), (cx, r.Bottom, 0, 1), (r.Right, r.Bottom, 1, 1),
        };
        long best = long.MaxValue;
        foreach (var h in handles)
        {
            long d = (long)(h.x - pt.X) * (h.x - pt.X) + (long)(h.y - pt.Y) * (h.y - pt.Y);
            if (d < best) { best = d; _handleX = h.hx; _handleY = h.hy; }
        }
    }

    private void Move(Native.POINT pt)
    {
        if (!Native.IsWindow(_target)) { _mode = Mode.None; return; }
        int dx = pt.X - _press.X, dy = pt.Y - _press.Y;
        bool restored = false;
        var mode = _mode;   // the keyboard hook's thread can end the drag at any moment
        if (mode == Mode.None) return;
        if (mode is Mode.PendingMove or Mode.PendingResize)
        {
            if (Math.Abs(dx) < Win32.GetSystemMetrics(68 /* SM_CXDRAG */) && Math.Abs(dy) < Win32.GetSystemMetrics(69 /* SM_CYDRAG */)) return;
            var next = mode == Mode.PendingMove ? Mode.Moving : Mode.Resizing;
            if (Interlocked.CompareExchange(ref _mode, next, mode) != mode) return;
            mode = next;
            _events = _applied = 0; _worstHook = _worstApply = 0; _dragStart = Perf.Now;
            IntPtr target = _target;
            _ui.BeginInvoke(() => { Native.SetForegroundWindow(target); App.Zones?.Forget(target); });
            if (mode == Mode.Moving && _wasMaximized) { RestoreForDrag(); restored = true; }
        }

        var r = _startRect;
        if (mode == Mode.Moving)
        {
            Want(new Native.RECT { Left = r.Left + dx, Top = r.Top + dy, Right = r.Right + dx, Bottom = r.Bottom + dy }, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSIZE, restored);
            return;
        }

        int left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom;
        if (_handleX < 0) left += dx; else if (_handleX > 0) right += dx;
        if (_handleY < 0) top += dy; else if (_handleY > 0) bottom += dy;
        int minW = Win32.GetSystemMetrics(34 /* SM_CXMINTRACK */), minH = Win32.GetSystemMetrics(35 /* SM_CYMINTRACK */);
        if (right - left < minW) { if (_handleX < 0) left = right - minW; else right = left + minW; }
        if (bottom - top < minH) { if (_handleY < 0) top = bottom - minH; else bottom = top + minH; }
        Want(new Native.RECT { Left = left, Top = top, Right = right, Bottom = bottom }, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>
    /// Demo: drags the window whose title contains <paramref name="title"/> along a loop for 2 s,
    /// calling the real move path at <paramref name="hz"/> events a second (no input is injected),
    /// once per entry in <paramref name="modes"/>, and logs each.
    /// </summary>
    internal void Demo(string title, int hz, bool[] modes, bool resize = false)
    {
        IntPtr found = IntPtr.Zero;
        Native.EnumWindows((h, _) =>
        {
            if (Native.IsWindowVisible(h) && Native.GetWindowTitle(h).Contains(title, StringComparison.OrdinalIgnoreCase)) { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        Perf.Enabled = true;
        if (found == IntPtr.Zero) { Perf.Enabled = true; Perf.Log($"grab demo: no window titled *{title}*"); Perf.Enabled = false; return; }
        new Thread(() =>
        {
            foreach (var _ in modes)
            {
                Native.GetWindowRect(found, out var start);
                _target = found; _startRect = start; _wasMaximized = Win32.IsZoomed(found);
                _press = new Native.POINT { X = start.Left + 100, Y = start.Top + 20 };
                _mode = resize ? Mode.Resizing : _wasMaximized ? Mode.PendingMove : Mode.Moving;   // a maximised one is restored on the first move
                if (resize) { _handleX = 1; _handleY = 1; }
                _events = _applied = 0; _worstHook = _worstApply = 0; _dragStart = Perf.Now;
                long period = System.Diagnostics.Stopwatch.Frequency / hz, next = Perf.Now;
                int n = hz * 2;
                for (int i = 0; i <= n; i++)
                {
                    while (Perf.Now < next) Thread.SpinWait(50);
                    next += period;
                    double a = 2 * Math.PI * i / n;
                    var pt = new Native.POINT { X = _press.X + (int)(300 * Math.Sin(a)), Y = _press.Y + (int)(150 * (1 - Math.Cos(a))) };
                    long t = Perf.Now;
                    Move(pt);
                    double ms = Perf.Ms(t);
                    if (ms > _worstHook) _worstHook = ms;
                    _events++;
                }
                EndDrag();
                Thread.Sleep(1500);
                if (resize)
                {
                    Native.GetWindowRect(found, out var end);
                    bool was = Perf.Enabled; Perf.Enabled = true;
                    Perf.Log($"grab demo: resize {start.Left},{start.Top} {start.Width}x{start.Height} -> {end.Left},{end.Top} {end.Width}x{end.Height} (should end where it began)");
                    Perf.Enabled = was;
                    Native.SetWindowPos(found, IntPtr.Zero, start.Left, start.Top, start.Width, start.Height, SWP_NOZORDER | SWP_NOACTIVATE);
                    Thread.Sleep(500);
                }
                if (_wasMaximized)
                {
                    Native.GetWindowRect(found, out var end);
                    bool was = Perf.Enabled; Perf.Enabled = true;
                    Perf.Log($"grab demo: maximised {start.Left},{start.Top} {start.Width}x{start.Height} -> {end.Left},{end.Top} {end.Width}x{end.Height}, still maximised {Win32.IsZoomed(found)}");
                    Perf.Enabled = was;
                }
            }
            Perf.Enabled = false;
        }) { IsBackground = true, Name = "grab demo" }.Start();
    }

    /// <summary>Un-maximise, keeping the grab point at the same fraction across the restored window.</summary>
    private void RestoreForDrag()
    {
        var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(_target, ref wp)) return;
        var max = _startRect;
        int nw = wp.normal.Width, nh = wp.normal.Height;
        double fx = max.Width > 0 ? (_press.X - max.Left) / (double)max.Width : 0.5;
        int left = _press.X - (int)(nw * fx);
        int top = _press.Y - Math.Min(nh / 2, Math.Max(8, _press.Y - max.Top));
        // The mover un-maximises with the first move (see Move), keeping the order of the two.
        _startRect = new Native.RECT { Left = left, Top = top, Right = left + nw, Bottom = top + nh };
    }
}
