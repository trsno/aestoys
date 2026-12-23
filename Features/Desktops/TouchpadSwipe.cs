using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Aestoys.Features.Desktops;

/// <summary>
/// Watches precision touchpads (read-only, Raw Input) for multi-finger swipes, so a desktop-switch
/// swipe that Windows ignores (on the first or last desktop) can wrap around. Windows handles the
/// swipe itself and sends no keys, so the keyboard hook never sees it.
/// <para>Cost: only while fingers touch the pad. Reports with fewer than three fingers are dropped
/// after reading one value; the device's layout is read once per device.</para>
/// </summary>
internal sealed class TouchpadSwipe : IDisposable
{
    /// <summary>A swipe of three or more fingers ended: most fingers, net movement as a fraction of
    /// the pad's width/height (right/down positive), and the desktop index when it started.</summary>
    public event Action<int, double, double, int>? Ended;

    private const int WM_INPUT = 0x00FF;
    private const uint RID_INPUT = 0x10000003, RIDI_PREPARSEDDATA = 0x20000005, RIDEV_INPUTSINK = 0x100, RIDEV_REMOVE = 0x1;
    private const int HidP_Input = 0, HIDP_STATUS_SUCCESS = 0x00110000;
    private const ushort PageDigitizer = 0x0D, PageGeneric = 0x01;
    private const ushort UsageTip = 0x42, UsageContactId = 0x51, UsageContactCount = 0x54, UsageX = 0x30, UsageY = 0x31;

    private readonly HwndSource _window;
    private readonly DispatcherTimer _quiet;
    private readonly Dictionary<IntPtr, Device?> _devices = new();
    private IntPtr _buffer = Marshal.AllocHGlobal(4096);
    private int _bufferSize = 4096;
    private readonly ushort[] _usages = new ushort[64];

    // One gesture at a time.
    private bool _active;
    private int _frameCount, _maxFingers, _startIndex;
    private readonly Dictionary<uint, (bool Down, double X, double Y)> _contacts = new();
    private (double X, double Y) _start, _end;
    private Device? _gestureDevice;

    private sealed class Device
    {
        public IntPtr Preparsed;
        public ushort CountLink;
        public bool HasCount;
        public readonly List<ushort> FingerLinks = new();
        public double RangeX = 1, RangeY = 1;
    }

    public TouchpadSwipe()
    {
        _window = new HwndSource(new HwndSourceParameters("aestoys touchpad") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        _window.AddHook(WndProc);
        // Some pads don't send a last "lifted" report: no report for a moment means the fingers are up.
        _quiet = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Normal, (_, _) => End(), Dispatcher.CurrentDispatcher);
        _quiet.Stop();
        var dev = new RAWINPUTDEVICE { UsagePage = PageDigitizer, Usage = 0x05, Flags = RIDEV_INPUTSINK, Target = _window.Handle };
        if (!RegisterRawInputDevices(new[] { dev }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
            App.Log("touchpad: can't watch touchpads (" + Marshal.GetLastWin32Error() + ")");
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_INPUT)
        {
            try { OnInput(lParam); } catch (Exception e) { App.Log("touchpad: " + e.Message); }
        }
        return IntPtr.Zero;
    }

    private unsafe void OnInput(IntPtr handle)
    {
        int header = Marshal.SizeOf<RAWINPUTHEADER>();
        uint size = 0;
        GetRawInputData(handle, RID_INPUT, IntPtr.Zero, ref size, (uint)header);
        if (size == 0) return;
        if (size > _bufferSize) { Marshal.FreeHGlobal(_buffer); _bufferSize = (int)size * 2; _buffer = Marshal.AllocHGlobal(_bufferSize); }
        if (GetRawInputData(handle, RID_INPUT, _buffer, ref size, (uint)header) == unchecked((uint)-1)) return;
        var h = Marshal.PtrToStructure<RAWINPUTHEADER>(_buffer);
        if (h.Type != 2) return;   // RIM_TYPEHID
        var dev = DeviceFor(h.Device);
        if (dev is null) return;
        byte* p = (byte*)_buffer + header;
        uint reportSize = *(uint*)p, reportCount = *(uint*)(p + 4);
        for (uint i = 0; i < reportCount; i++)
            OnReport(dev, (IntPtr)(p + 8 + i * reportSize), reportSize);
    }

    private void OnReport(Device dev, IntPtr report, uint length)
    {
        // Contact count is only in a frame's first report (0 in the rest when a frame is split).
        if (dev.HasCount && HidP_GetUsageValue(HidP_Input, PageDigitizer, dev.CountLink, UsageContactCount, out uint count, dev.Preparsed, report, length) == HIDP_STATUS_SUCCESS && count > 0)
            _frameCount = (int)count;
        if (!_active && _frameCount < 3) return;   // ordinary pointing and scrolling: nothing more to do
        if (_gestureDevice is not null && _gestureDevice != dev) return;

        foreach (var link in dev.FingerLinks)
        {
            if (HidP_GetUsageValue(HidP_Input, PageDigitizer, link, UsageContactId, out uint id, dev.Preparsed, report, length) != HIDP_STATUS_SUCCESS) continue;
            if (HidP_GetUsageValue(HidP_Input, PageGeneric, link, UsageX, out uint x, dev.Preparsed, report, length) != HIDP_STATUS_SUCCESS) continue;
            HidP_GetUsageValue(HidP_Input, PageGeneric, link, UsageY, out uint y, dev.Preparsed, report, length);
            uint n = (uint)_usages.Length;
            bool tip = false;
            if (HidP_GetUsages(HidP_Input, PageDigitizer, link, _usages, ref n, dev.Preparsed, report, length) == HIDP_STATUS_SUCCESS)
                for (int i = 0; i < n; i++) if (_usages[i] == UsageTip) { tip = true; break; }
            _contacts[id] = (tip, x / dev.RangeX, y / dev.RangeY);
        }

        int down = 0; double cx = 0, cy = 0;
        foreach (var c in _contacts.Values) if (c.Down) { down++; cx += c.X; cy += c.Y; }
        if (down > 0) { cx /= down; cy /= down; }

        if (!_active)
        {
            if (down < 3) return;
            _active = true;
            _gestureDevice = dev;
            _startIndex = VirtualDesktops.State().index;
            _maxFingers = 0;
        }
        if (down > _maxFingers) { _maxFingers = down; _start = _end = (cx, cy); }   // measure from when all fingers are on
        else if (down == _maxFingers) _end = (cx, cy);
        _quiet.Stop();
        if (down == 0) { End(); return; }
        _quiet.Start();
    }

    private void End()
    {
        _quiet.Stop();
        if (!_active) return;
        _active = false;
        _gestureDevice = null;
        _contacts.Clear();
        _frameCount = 0;
        Ended?.Invoke(_maxFingers, _end.X - _start.X, _end.Y - _start.Y, _startIndex);
    }

    /// <summary>The device's layout (which link collection holds which finger), read once.</summary>
    private Device? DeviceFor(IntPtr handle)
    {
        if (_devices.TryGetValue(handle, out var known)) return known;
        Device? dev = null;
        IntPtr pre = IntPtr.Zero;
        try
        {
            uint size = 0;
            GetRawInputDeviceInfo(handle, RIDI_PREPARSEDDATA, IntPtr.Zero, ref size);
            if (size > 0)
            {
                pre = Marshal.AllocHGlobal((int)size);
                if (GetRawInputDeviceInfo(handle, RIDI_PREPARSEDDATA, pre, ref size) == unchecked((uint)-1)) { Marshal.FreeHGlobal(pre); }
                else
                {
                    dev = new Device { Preparsed = pre };
                    var caps = new byte[64];
                    HidP_GetCaps(pre, caps);
                    ushort n = BitConverter.ToUInt16(caps, 48);   // NumberInputValueCaps
                    const int Size = 72;                         // HIDP_VALUE_CAPS
                    var values = new byte[n * Size];
                    HidP_GetValueCaps(HidP_Input, values, ref n, pre);
                    var links = new HashSet<ushort>();
                    for (int i = 0; i < n; i++)
                    {
                        int o = i * Size;
                        ushort page = BitConverter.ToUInt16(values, o), link = BitConverter.ToUInt16(values, o + 6);
                        bool range = values[o + 16] != 0;
                        ushort usage = BitConverter.ToUInt16(values, o + 56);
                        int min = BitConverter.ToInt32(values, o + 40), max = BitConverter.ToInt32(values, o + 44);
                        if (range) continue;
                        if (page == PageDigitizer && usage == UsageContactCount) { dev.CountLink = link; dev.HasCount = true; }
                        else if (page == PageGeneric && usage == UsageX) { links.Add(link); dev.RangeX = Math.Max(1, max - min); }
                        else if (page == PageGeneric && usage == UsageY) dev.RangeY = Math.Max(1, max - min);
                    }
                    dev.FingerLinks.AddRange(links);
                    if (!dev.HasCount || dev.FingerLinks.Count == 0) { Marshal.FreeHGlobal(pre); dev = null; }
                    else App.Log($"touchpad: watching a touchpad ({dev.FingerLinks.Count} contacts per report)");
                }
            }
        }
        catch (Exception e) { App.Log("touchpad: device: " + e.Message); if (dev is not null) Marshal.FreeHGlobal(pre); dev = null; }
        _devices[handle] = dev;
        return dev;
    }

    public void Dispose()
    {
        _quiet.Stop();
        var dev = new RAWINPUTDEVICE { UsagePage = PageDigitizer, Usage = 0x05, Flags = RIDEV_REMOVE, Target = IntPtr.Zero };
        RegisterRawInputDevices(new[] { dev }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        _window.Dispose();
        foreach (var d in _devices.Values) if (d is not null) Marshal.FreeHGlobal(d.Preparsed);
        _devices.Clear();
        Marshal.FreeHGlobal(_buffer);
        _buffer = IntPtr.Zero;
    }

    // ---------------------------------------------------------------- interop

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER { public uint Type, Size; public IntPtr Device, WParam; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr handle, uint command, IntPtr data, ref uint size, uint headerSize);
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")]
    private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);
    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsed, byte[] caps);
    [DllImport("hid.dll")]
    private static extern int HidP_GetValueCaps(int reportType, byte[] caps, ref ushort length, IntPtr preparsed);
    [DllImport("hid.dll")]
    private static extern int HidP_GetUsageValue(int reportType, ushort page, ushort link, ushort usage, out uint value, IntPtr preparsed, IntPtr report, uint length);
    [DllImport("hid.dll")]
    private static extern int HidP_GetUsages(int reportType, ushort page, ushort link, ushort[] list, ref uint length, IntPtr preparsed, IntPtr report, uint reportLength);
}
