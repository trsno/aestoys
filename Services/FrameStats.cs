using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Threading;

namespace Aestoys.Services;

/// <summary>
/// Per-session frame timing for an animated window: intervals between WPF frames (in refreshes of
/// the display WPF paces itself to), the refresh rate of the monitor the window is on, and how long
/// the UI thread took to answer a probe sent every 5 ms. Logged as one line when the session ends,
/// while a perf-sessions file exists next to the settings (or perf logging is on).
/// </summary>
internal sealed class FrameStats
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX { public int cbSize; public Interop.Native.RECT rcMonitor, rcWork; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra; public int dmFields;
        public int x, y, orientation, fixedOutput;
        public short color, duplex, yRes, ttOption, collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short logPixels; public int bitsPerPel, pelsWidth, pelsHeight, displayFlags, displayFrequency;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX mi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);

    /// <summary>Refresh rate of a monitor in Hz (0 if unknown).</summary>
    public static int RefreshRate(IntPtr monitor)
    {
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(monitor, ref mi)) return 0;
        var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        return EnumDisplaySettings(mi.szDevice, -1 /* ENUM_CURRENT_SETTINGS */, ref dm) ? dm.displayFrequency : 0;
    }

    public static bool Wanted => Perf.Enabled || System.IO.File.Exists(System.IO.Path.Combine(AppSettings.Dir, "perf-sessions"));

    private readonly Dispatcher _ui;
    private readonly int[] _ticks = new int[6];   // intervals of 1..5 and 6+ refreshes of WPF's clock
    private double _tickMs, _worstFrame, _worstUi;
    private int _frames, _uiLate;
    private string _label = "";
    private long _start;
    private TimeSpan _lastRendering;
    private volatile bool _running;

    public FrameStats(Dispatcher ui) => _ui = ui;

    public void Start(string label, double tickMs)
    {
        Array.Clear(_ticks); _frames = 0; _uiLate = 0; _worstFrame = _worstUi = 0;
        _label = label; _tickMs = tickMs; _start = Perf.Now; _lastRendering = TimeSpan.Zero;
        if (_running) return;
        _running = true;
        new Thread(Probe) { IsBackground = true, Name = "aestoys ui probe" }.Start();
    }

    /// <summary>Call once per real frame with WPF's RenderingTime.</summary>
    public void Frame(TimeSpan renderingTime)
    {
        if (!_running) return;
        if (_lastRendering != TimeSpan.Zero)
        {
            double dt = (renderingTime - _lastRendering).TotalMilliseconds;
            _frames++;
            _worstFrame = Math.Max(_worstFrame, dt);
            int n = (int)Math.Round(dt / _tickMs);
            _ticks[Math.Clamp(n, 1, 6) - 1]++;
        }
        _lastRendering = renderingTime;
    }

    /// <summary>The animation paused (nothing moving): the next frame starts a new interval.</summary>
    public void Pause() => _lastRendering = TimeSpan.Zero;

    public void Stop(string extra = "")
    {
        if (!_running) return;
        _running = false;
        if (_frames == 0) return;
        var sb = new StringBuilder();
        sb.Append($"session {_label}: {Perf.Ms(_start):0} ms, {_frames} frames, intervals in {_tickMs:0.0} ms ticks:");
        for (int i = 0; i < _ticks.Length; i++) if (_ticks[i] > 0) sb.Append($" {(i == 5 ? "6+" : (i + 1).ToString())}x{_ticks[i]}");
        sb.Append($", worst frame {_worstFrame:0.0} ms, UI thread late >10 ms {_uiLate}x (worst {_worstUi:0.0} ms){extra}");
        bool was = Perf.Enabled;
        Perf.Enabled = true; Perf.Log(sb.ToString()); Perf.Enabled = was;
    }

    /// <summary>Every 5 ms: how long the UI thread takes to run a high-priority callback.</summary>
    private void Probe()
    {
        while (_running)
        {
            long sent = Perf.Now;
            var op = _ui.BeginInvoke(DispatcherPriority.Send, () =>
            {
                double ms = Perf.Ms(sent);
                if (ms > 10) { _uiLate++; if (ms > _worstUi) _worstUi = ms; }
            });
            op.Wait(TimeSpan.FromMilliseconds(500));
            Thread.Sleep(5);
        }
    }
}
