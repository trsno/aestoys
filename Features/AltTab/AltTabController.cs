using System;
using System.Collections.Generic;
using System.Windows.Threading;
using Aestoys.Interop;
using Aestoys.Services;

namespace Aestoys.Features.AltTab;

/// <summary>
/// Replaces Alt+Tab with a switcher that only lists windows on one monitor
/// (the one under the cursor, or the one holding the active window).
/// The switcher is either the compact grid or the 3D Coverflow/Timeline view.
/// </summary>
internal sealed class AltTabController : IDisposable
{
    private const int VK_Q = 0x51, VK_D = 0x44, VK_F4 = 0x73;

    private readonly AppSettings _settings;
    private readonly Dispatcher _dispatcher;
    private readonly KeyboardHook _hook;
    private readonly DispatcherTimer _showDelay;
    /// <summary>
    /// Coverflow's 3D drawing holds about 300 MB of graphics memory for each monitor size it has
    /// been shown at, and WPF keeps it while the window exists. After a minute without Alt+Tab the
    /// window is closed and rebuilt on the next use (about 25 ms more before it is on screen).
    /// </summary>
    private readonly DispatcherTimer _release;
    private static readonly TimeSpan ReleaseAfter = TimeSpan.FromSeconds(60);
    private SwitcherWindow? _grid;
    private ISwitcherView? _coverflow;

    /// <summary>The Coverflow view: the compositor version while its flag file exists, else WPF.</summary>
    private ISwitcherView NewCoverflow()
    {
        if (CompositionCoverflow.Wanted)
        {
            try { return new CompositionCoverflow(); }
            catch (Exception e)
            {
                App.Log("composition coverflow unavailable, using WPF: " + e.Message);
                // WPF was put in software mode for the compositor version; its 3D view needs the GPU.
                System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.Default;
            }
        }
        var w = new CoverflowWindow();
        new System.Windows.Interop.WindowInteropHelper(w).EnsureHandle();
        return w;
    }
    private ISwitcherView? _view;

    // Set on the hook thread, read on both; everything else runs on the UI thread.
    private volatile bool _active;
    internal bool IsActive => _active;

    // Session state.
    private List<SwitchItem> _items = new();
    private int _index;
    private IntPtr _monitor;

    public AltTabController(AppSettings settings, Dispatcher dispatcher, KeyboardHook hook)
    {
        _settings = settings;
        _dispatcher = dispatcher;
        _showDelay = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Normal, (_, _) => ShowOverlay(), dispatcher) { IsEnabled = false };
        _release = new DispatcherTimer(ReleaseAfter, DispatcherPriority.Background, (_, _) => ReleaseCoverflow(), dispatcher) { IsEnabled = false };
        _altCheck = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal, (_, _) => CheckAlt(), dispatcher) { IsEnabled = false };
        _hook = hook;
        hook.Add(OnKey);

        // Build the switcher window ahead of time so the first Alt+Tab doesn't pay for it.
        dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            // The compositor version is built on first use (its graphics device costs memory).
            if (_settings.Coverflow.Enabled) { if (!CompositionCoverflow.Wanted) _coverflow ??= Wire(NewCoverflow()); }
            else new System.Windows.Interop.WindowInteropHelper((System.Windows.Window)(_grid ??= Wire(new SwitcherWindow()))).EnsureHandle();
            Services.MemProfile.Mark("switcher window pre-built");
        });
    }

    private readonly DispatcherTimer _altCheck;
    private int _altUp;

    /// <summary>Alt let go where the hook can't see it (the lock screen, an administrator prompt): closes the
    /// switcher, which would otherwise stay and take the arrow keys. Twice, as a normal release is on its way.</summary>
    private void CheckAlt()
    {
        if (!_active) { _altCheck.Stop(); return; }
        _altUp = IsDown(Native.VK_MENU) ? 0 : _altUp + 1;
        if (_altUp < 2) return;
        _altCheck.Stop();
        _active = false;
        Cancel();
    }

    private static bool IsDown(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    private readonly HeldKeys _held = new();   // hook thread only

    private bool OnKey(int vk, bool isDown, bool altDown, bool injected)
    {
        if (injected) return false;
        // Keys that acted on the switcher: held down, they'd close the next window too, or reach the window just switched to.
        if (isDown ? _held.IsRepeat(vk) : _held.Release(vk)) return true;
        if (!_active && !_settings.AltTabPerMonitorEnabled) return false;

        if (isDown)
        {
            if (vk == Native.VK_TAB && altDown && !IsDown(Native.VK_CONTROL) && !IsDown(Native.VK_LWIN) && !IsDown(Native.VK_RWIN))
            {
                bool shift = IsDown(Native.VK_SHIFT);
                if (!_active)
                {
                    _active = true;
                    // Tap an unassigned key while Alt is held so the window that had focus
                    // doesn't open its menu bar when Alt is released.
                    Native.SendKeys((Native.VK_DUMMY, false), (Native.VK_DUMMY, true));
                    _dispatcher.BeginInvoke(() => { Begin(shift); _altUp = 0; _altCheck.Start(); });
                }
                else
                {
                    _dispatcher.BeginInvoke(() => Move(shift ? -1 : 1));
                }
                return true;
            }

            if (_active)
            {
                if (vk is Native.VK_ESCAPE or Native.VK_RETURN or VK_Q or VK_F4 or VK_D) _held.Press(vk);
                switch (vk)
                {
                    case Native.VK_ESCAPE:
                        _active = false;
                        _dispatcher.BeginInvoke(Cancel);
                        return true;
                    case Native.VK_RETURN:
                        _active = false;
                        _dispatcher.BeginInvoke(Commit);
                        return true;
                    case Native.VK_LEFT:
                    case Native.VK_UP:
                        _dispatcher.BeginInvoke(() => Move(-1));
                        return true;
                    case Native.VK_RIGHT:
                    case Native.VK_DOWN:
                        _dispatcher.BeginInvoke(() => Move(1));
                        return true;
                    case VK_Q:
                    case VK_F4:
                        _dispatcher.BeginInvoke(CloseSelected);
                        return true;
                    case VK_D:
                        _active = false;
                        _dispatcher.BeginInvoke(ShowDesktop);
                        return true;
                }
            }
        }
        else if (_active)
        {
            if (vk is Native.VK_TAB or VK_Q or VK_F4) return true;
            if (vk is Native.VK_MENU or Native.VK_LMENU or Native.VK_RMENU)
            {
                _active = false;
                _dispatcher.BeginInvoke(Commit);
                return false; // let Alt-up through so key state stays consistent
            }
        }
        return false;
    }

    private void Begin(bool reverse)
    {
        CpuLoad.Mark();   // measured over the show delay, to pick the switcher's effects
        _release.Stop();
        _monitor = GetTargetMonitor();
        _items = WindowEnumerator.GetWindows(_monitor, _settings.IncludeMinimized);

        IntPtr fg = Native.GetForegroundWindow();
        if (_items.Count == 0) _index = -1;
        else if (reverse) _index = _items.Count - 1;
        else if (WindowEnumerator.Target(_items[0].Hwnd) == fg && _items.Count > 1) _index = 1;
        else _index = 0;

        _showDelay.Stop();
        _showDelay.Start();
        // Released after being idle: build it again during the show delay rather than after it
        // (about 25 ms), at a priority below input so Tab presses are still handled first.
        if (_settings.Coverflow.Enabled && _coverflow is null)
            _dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (_active && _coverflow is null && _settings.Coverflow.Enabled)
                    _coverflow = Wire(NewCoverflow());
            });
    }

    /// <summary>Shows the switcher for a few seconds without any key input (aestoys.exe --demo).</summary>
    public void Demo(double seconds, bool allMonitors = false)
    {
        if (_active) return;
        _active = true;
        Perf.Enabled = true;
        long t0 = Perf.Now;
        Begin(false);
        if (allMonitors)
        {
            _items = WindowEnumerator.GetWindows(IntPtr.Zero, _settings.IncludeMinimized);
            _index = _items.Count > 1 ? 1 : 0;
        }
        _showDelay.Stop();
        Perf.Log($"--- demo: {_items.Count} windows, enumerate {Perf.Ms(t0):0.0} ms");
        long t1 = Perf.Now;
        try { ShowOverlay(); }
        catch (Exception e) { App.Log("demo: " + e); }
        Perf.Log($"ShowOn {Perf.Ms(t1):0.0} ms");

        // Step through a few windows so switching animations get measured too.
        int steps = 0;
        var step = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        step.Tick += (_, _) => { if (!_active || ++steps > 4) { step.Stop(); return; } Move(1); };
        step.Start();

        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) => { t.Stop(); if (_active) { _active = false; Cancel(); } Perf.Enabled = false; };
        t.Start();
    }

    /// <summary>
    /// aestoys.exe --demo-monitors: opens and closes the switcher on every monitor in turn (and back
    /// to the first), so moving between monitors with different scaling can be checked without input.
    /// </summary>
    private int _demoVariant;

    public void DemoMonitors()
    {
        if (_active) return;
        var monitors = new List<IntPtr>();
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr _, ref Native.RECT _, IntPtr _) => { monitors.Add(m); return true; }, IntPtr.Zero);
        if (monitors.Count == 0) return;
        monitors.Add(monitors[0]);
        Perf.Enabled = true;
        // A/B: alternate runs force full quality, so Automatic can be compared with it. A file
        // named demo-speed next to the settings forces the fast mode instead (for screenshots).
        bool speed = System.IO.File.Exists(System.IO.Path.Combine(AppSettings.Dir, "demo-speed"));
        CoverflowWindow.DemoForce = speed ? CoverflowPerformance.Speed : _demoVariant++ % 2 == 0 ? CoverflowPerformance.Quality : null;
        Perf.Log($"=== variant {(speed ? "C-speed" : CoverflowWindow.DemoForce is null ? "B-auto" : "A-quality")}");
        Perf.Log($"=== demo-monitors, build {System.IO.File.GetLastWriteTime(Environment.ProcessPath!):HH:mm:ss}, pid {Environment.ProcessId}");
        int step = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1)};
        timer.Tick += (_, _) =>
        {
            int round = step / 3, phase = step % 3;
            step++;
            if (round >= monitors.Count) { timer.Stop(); CoverflowWindow.DemoForce = null; Perf.Enabled = false; return; }
            timer.Interval = TimeSpan.FromMilliseconds(phase == 0 ? 700 : phase == 1 ? 700 : 500);
            switch (phase)
            {
                case 0:   // open on this monitor
                    _active = true;
                    _monitor = monitors[round];
                    _items = WindowEnumerator.GetWindows(_monitor, _settings.IncludeMinimized);
                    if (_items.Count < 2) _items = WindowEnumerator.GetWindows(IntPtr.Zero, _settings.IncludeMinimized);
                    _index = _items.Count > 1 ? 1 : 0;
                    Perf.Log($"--- demo monitor {round}: {_items.Count} windows");
                    CpuLoad.Mark();          // as Begin does: the load is read over the show delay
                    _showDelay.Stop();
                    _showDelay.Start();
                    break;
                case 1: Move(1); break;
                case 2:
                    // Close the way a real Alt release does (Commit), picking the window that already
                    // has focus so the demo doesn't change it; Cancel when it isn't in the list.
                    _active = false;
                    int fg = _items.FindIndex(i => i.Hwnd == Native.GetForegroundWindow());
                    if (fg >= 0) { _index = fg; Perf.Log("demo: commit"); Commit(); } else Cancel();
                    break;
            }
        };
        timer.Start();
    }

    private IntPtr GetTargetMonitor()
    {
        if (_settings.MonitorMode == MonitorMode.ActiveWindow)
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero) return Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST);
        }
        Native.GetCursorPos(out var pt);
        return Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
    }

    private void ShowOverlay()
    {
        _showDelay.Stop();
        if (!_active) return;
        _view = _settings.Coverflow.Enabled ? (_coverflow ??= Wire(NewCoverflow())) : (_grid ??= Wire(new SwitcherWindow()));
        _view.ShowOn(_monitor, _items, _index);
    }

    private T Wire<T>(T view) where T : ISwitcherView
    {
        view.ItemClicked += i => { _index = i; _active = false; Commit(); };
        view.CancelRequested += () => { _active = false; Cancel(); };
        view.Scrolled += Move;
        return view;
    }

    private void Move(int delta)
    {
        if (_items.Count == 0) return;
        _index = ((_index < 0 ? 0 : _index) + delta + _items.Count) % _items.Count;
        if (_view?.IsShown == true) _view.Select(_index);
    }

    private void HideView()
    {
        _showDelay.Stop();
        _view?.HideView();
        _view = null;
        if (_coverflow is not null) { _release.Stop(); _release.Start(); }
    }

    private void ReleaseCoverflow()
    {
        _release.Stop();
        if (_active || _coverflow is null) return;
        bool wpf = _coverflow is CoverflowWindow;
        _coverflow.CloseView();
        _coverflow = null;
        WindowCapture.Prune();   // snapshots of windows closed since
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        if (wpf) CoverflowWindow.PumpRender();   // WPF frees the memory only once it draws again
    }

    private void Cancel()
    {
        HideView();
        _items = new();
    }

    private void Commit()
    {
        HideView();
        if (_index >= 0 && _index < _items.Count)
            Activate(_items[_index].Hwnd);
        _items = new();
    }

    /// <summary>Q / F4: close the selected window and keep the switcher open.</summary>
    private void CloseSelected()
    {
        if (_index < 0 || _index >= _items.Count) return;
        Native.PostMessage(WindowEnumerator.Target(_items[_index].Hwnd), Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        // A new list: the grid binds to it, and WPF ignores the same instance set again.
        _items = [.. _items];
        _items.RemoveAt(_index);
        if (_items.Count == 0) { _index = -1; }
        else if (_index >= _items.Count) _index = _items.Count - 1;
        if (_view?.IsShown == true) _view.ShowOn(_monitor, _items, _index);
    }

    /// <summary>D: minimize every window on this monitor.</summary>
    private void ShowDesktop()
    {
        HideView();
        foreach (var item in _items)
            if (!item.IsMinimized) Native.ShowOther(item.Hwnd, Native.SW_MINIMIZE);
        _items = new();
    }

    internal static void Activate(IntPtr hwnd)
    {
        if (!Native.IsWindow(hwnd)) return;
        if (Native.IsIconic(hwnd)) Native.ShowOther(hwnd, Native.SW_RESTORE);
        hwnd = WindowEnumerator.Target(hwnd);

        if (Native.SetForegroundWindow(hwnd) && Native.GetForegroundWindow() == hwnd) return;

        // Foreground lock: a synthetic Alt press grants this process permission to switch focus.
        Native.SendKeys((Native.VK_MENU, false), (Native.VK_DUMMY, false), (Native.VK_DUMMY, true));
        Native.SetForegroundWindow(hwnd);
        Native.SendKeys((Native.VK_MENU, true));
        if (Native.GetForegroundWindow() == hwnd) { Native.BringWindowToTop(hwnd); return; }

        Native.SwitchToThisWindow(hwnd, true);
    }

    public void Dispose()
    {
        _showDelay.Stop();
        _release.Stop();
        _altCheck.Stop();
        _grid?.CloseView();
        _coverflow?.CloseView();
    }
}
