using System;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Threading;
using Aestoys.Features.Shell;
using Aestoys.Interop;

namespace Aestoys.Features.Desktops;

/// <summary>
/// Turns the Windows logo on the Start button into a 2×2 desktop indicator:
/// <list type="bullet">
/// <item>each logo pane is one desktop, with its number inside;</item>
/// <item>inactive desktops are darkened (black 50%), the active one is left clear so the logo shows;</item>
/// <item>with more than 4 desktops it shows a page of 4 (1-4, 5-8…), the last page always full.</item>
/// </list>
/// Geometry follows the taskbar's own DPI every tick, so changes of main monitor, resolution or
/// scaling are picked up. Click-through, always on top, hidden for fullscreen apps. The registry is
/// polled ~7×/s and it only redraws on change. Assumes left-aligned taskbar icons.
/// </summary>
internal sealed class DesktopIndicator : IDisposable
{
    private readonly LayeredWindow _window = new(clickThrough: true);
    private readonly DispatcherTimer _timer;
    private IntPtr _tray, _lastForeground;
    private string _key = "";


    public DesktopIndicator()
    {
        _timer = new DispatcherTimer(FastTick, DispatcherPriority.Normal, (_, _) => Services.IdleProfile.Time("indicator timer", Tick), Dispatcher.CurrentDispatcher);
        Services.InputWake.Woke += OnWoke;
        WatchDesktops();
        Tick();
    }

    private void OnWoke() { _timer.Interval = FastTick; Tick(); }

    // ---------------------------------------------------------------- desktop switches as they happen
    //
    // Windows writes the current desktop to the registry on every switch (gesture, Win+Ctrl+arrow,
    // Task View), so a change notification redraws at once, also while the poll is slow.

    private Microsoft.Win32.RegistryKey? _desktopsKey;
    private System.Threading.AutoResetEvent? _desktopsChanged;
    private System.Threading.RegisteredWaitHandle? _desktopsWait;
    private volatile bool _disposed;

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(IntPtr key, bool subtree, int filter, IntPtr evt, bool async);

    private void WatchDesktops()
    {
        try
        {
            _desktopsKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops");
            if (_desktopsKey is null) return;
            _desktopsChanged = new System.Threading.AutoResetEvent(false);
            if (!ArmDesktopsNotify()) return;
            var ui = _timer.Dispatcher;
            _desktopsWait = System.Threading.ThreadPool.RegisterWaitForSingleObject(_desktopsChanged, (_, _) =>
            {
                if (_disposed || !ArmDesktopsNotify()) return;
                ui.BeginInvoke(() => { if (!_disposed) Services.IdleProfile.Time("indicator desktop switch", Tick); });
            }, null, -1, false);
        }
        catch (Exception e) { App.Log("indicator: can't watch desktop switches: " + e.Message); }
    }

    /// <summary>One notification per call; asked again before each redraw so none is missed.</summary>
    private bool ArmDesktopsNotify()
    {
        try
        {
            // REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC (pool threads come and go)
            return RegNotifyChangeKeyValue(_desktopsKey!.Handle.DangerousGetHandle(), false, 0x4 | 0x10000000,
                                           _desktopsChanged!.SafeWaitHandle.DangerousGetHandle(), true) == 0;
        }
        catch { return false; }
    }

    /// <summary>Redraw now (after a programmatic switch) instead of waiting for the next poll.</summary>
    public void Tick()
    {
        // Every 150 ms while the PC is in use; once a second after 3 s without input, until the next
        // key or mouse event (InputWake) or desktop switch (registry notification). Measured: this
        // poll was most of aestoys' idle CPU. The slow poll still catches a video going full screen.
        bool idle = Services.InputWake.Available && Services.InputWake.IdleMs() > 3000;
        if (idle) Services.InputWake.Arm();
        var want = idle ? SlowTick : FastTick;
        if (_timer is not null && _timer.Interval != want) _timer.Interval = want;
        try
        {
            IntPtr tray = ShellInfo.Taskbar();
            if (tray == IntPtr.Zero) return;
            if (tray != _tray) { _tray = tray; _key = ""; }
            var (count, idx) = VirtualDesktops.State();
            Native.GetWindowRect(tray, out var r);
            uint dpi = Win32.GetDpiForWindow(tray);
            bool full = ShellInfo.ForegroundIsFullscreen(tray);
            string key = $"{count}|{idx}|{r.Left}|{r.Top}|{r.Width}|{r.Height}|{dpi}|{full}";
            if (key == _key)
            {
                // The taskbar only rises above us when something gets focus, so re-assert topmost
                // only when the foreground window changes.
                IntPtr fg = Native.GetForegroundWindow();
                if (!full && fg != _lastForeground) _window.BringToTop();
                _lastForeground = fg;
                return;
            }
            _key = key;
            if (full || count < 1 || dpi == 0) { _window.Hide(); return; }
            Draw(count, idx, r.Left, r.Top, r.Height, dpi / 96.0);
        }
        catch (Exception e) { App.Log("indicator: " + e.Message); }
    }

    private static readonly TimeSpan FastTick = TimeSpan.FromMilliseconds(150), SlowTick = TimeSpan.FromSeconds(1);

    // AutoHotkey's Round() sends .5 away from zero; C#'s default goes to even and lands 1 px off the logo.
    private static int R(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

    private void Draw(int count, int idx, int tx, int ty, int th, double s)
    {
        // Windows logo geometry, measured at 150%: panes 17 px, gap 1 px, centre x = 32 logical px.
        const double LogoCx = 32, LogoPane = 17 / 1.5, LogoGap = 1 / 1.5;
        int pane = R(LogoPane * s);
        int gap = Math.Max(1, R(LogoGap * s));
        int size = 2 * pane + gap;
        int x = tx + R(LogoCx * s - size / 2.0);
        int y = ty + R(th / 2.0 - size / 2.0);

        // Which 4 desktops to show: pages of 4, the last page always full.
        int first = Math.Min(Math.Max(idx, 0) / 4 * 4, Math.Max(count - 4, 0));

        using var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.Clear(Color.Transparent);
            using var dim = new SolidBrush(Color.FromArgb(0x80, 0, 0, 0));
            using var text = new SolidBrush(Color.White);
            var accent = Services.AccentColor.Get();
            using var current = new SolidBrush(Color.FromArgb(0xE6, accent));   // the desktop you're on
            bool lightAccent = accent.R * 0.299 + accent.G * 0.587 + accent.B * 0.114 > 160;
            using var currentText = new SolidBrush(lightAccent ? Color.FromArgb(28, 28, 28) : Color.White);
            using var font = new Font("Segoe UI", (float)(pane * 0.72), FontStyle.Bold, GraphicsUnit.Pixel);
            using var fmt = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            for (int i = 0; i < 4; i++)
            {
                int px = i % 2 * (pane + gap), py = i / 2 * (pane + gap);
                int d = first + i;
                if (d >= count) { g.FillRectangle(dim, px, py, pane, pane); continue; }
                g.FillRectangle(d == idx ? current : dim, px, py, pane, pane);
                g.DrawString((d + 1).ToString(), font, d == idx ? currentText : text, new RectangleF(px, py + pane * 0.04f, pane, pane), fmt);
            }
        }
        _window.Update(bmp, x, y);
    }

    public void Dispose()
    {
        _disposed = true;
        Services.InputWake.Woke -= OnWoke;
        _desktopsWait?.Unregister(null);
        _desktopsKey?.Dispose();
        _desktopsChanged?.Dispose();
        _timer.Stop();
        _window.Dispose();
    }
}
