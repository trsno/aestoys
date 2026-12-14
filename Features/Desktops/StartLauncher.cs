using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Threading;
using Aestoys.Features.Shell;
using Aestoys.Interop;
using Aestoys.Services;

namespace Aestoys.Features.Desktops;

/// <summary>
/// The taskbar has no pins (only open apps show). Resting the mouse on the Start button shows a bar
/// with the pinned apps right next to it, styled like the taskbar (same slot width and icon size,
/// background colour sampled from the taskbar). Click an icon to launch; the bar hides when the
/// mouse leaves. Never takes focus. Apps: Settings + every .lnk in the launcher folder, sorted by
/// name (a number prefix sets the order).
/// </summary>
internal sealed class StartLauncher : IDisposable
{
    private const string SettingsApp = @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";

    private sealed record Item(string Target, string? Args, string IconSource);
    private sealed record Geometry(int Tx, int Ty, int Th, double S, int StartW, int SlotW, int Icon, int X, int W);

    private readonly AppSettings _settings;
    private readonly LayeredWindow _window = new(clickThrough: false);
    private readonly DispatcherTimer _timer;
    private List<Item> _items = new();
    private List<Bitmap?> _icons = new();
    private int _iconPx;
    private DateTime _folderStamp;
    private Geometry? _geo, _cache;
    private long _cacheAt, _hoverAt, _leaveAt, _demoUntil;
    private bool _shown, _down, _light;
    private int _slot = -1;
    private Color _bg;

    public StartLauncher(AppSettings settings)
    {
        _settings = settings;
        _window.Message += OnMouse;
        LoadItems();
        if (Measure() is { } g) LoadIcons(g.Icon);   // load icons now so the first hover is instant too
        _timer = new DispatcherTimer(FastTick, DispatcherPriority.Normal, (_, _) => Services.IdleProfile.Time("launcher timer", Tick), Dispatcher.CurrentDispatcher);
        _mouse = OnAnyMouse;
        App.Mouse?.Add(_mouse);
    }

    private readonly Interop.MouseHook.MouseHandler _mouse;
    private volatile bool _idle, _disposed;
    private int _wakePosted;

    /// <summary>On the mouse hook's thread: the first movement after an idle spell brings the
    /// 20/100 ms checks back at once, so hovering Start is as quick as ever.</summary>
    private bool OnAnyMouse(int msg, Native.POINT pt, int wheel, bool injected)
    {
        if (_idle && !_disposed && System.Threading.Interlocked.Exchange(ref _wakePosted, 1) == 0)
            _timer.Dispatcher.BeginInvoke(() =>
            {
                _wakePosted = 0;
                if (!_idle || _disposed) return;
                _idle = false;
                _timer.Interval = FastTick;
                Tick();
            });
        return false;
    }

    /// <summary>Re-reads the folder (after a settings change).</summary>
    public void Reload()
    {
        Hide();
        LoadItems();
        _iconPx = 0;
    }

    /// <summary>Shows the bar for a few seconds without the mouse (aestoys.exe --demo-launcher).</summary>
    public void Demo(double seconds)
    {
        _demoUntil = Environment.TickCount64 + (long)(seconds * 1000);
        if (Measure() is { } g) Show(g);
    }

    // ---------------------------------------------------------------- items and icons

    private void LoadItems()
    {
        var items = new List<Item>();
        var s = _settings.Launcher;
        if (s.IncludeSettingsApp) items.Add(new Item("explorer.exe", SettingsApp, SettingsApp));
        try
        {
            if (Directory.Exists(s.Folder))
            {
                _folderStamp = Directory.GetLastWriteTimeUtc(s.Folder);
                foreach (var f in Directory.GetFiles(s.Folder, "*.lnk").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    items.Add(new Item(f, null, f));   // the icon helper resolves the .lnk; no shell COM in this process
            }
        }
        catch (Exception e) { App.Log("launcher: " + e.Message); }
        _items = items;
        foreach (var b in _icons) b?.Dispose();
        _icons = new List<Bitmap?>(new Bitmap?[items.Count]);
    }

    private int _iconGen;
    private static readonly TimeSpan FastTick = TimeSpan.FromMilliseconds(20), SlowTick = TimeSpan.FromMilliseconds(100), IdleTick = TimeSpan.FromSeconds(2);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    private static uint IdleMs()
    {
        var li = new LASTINPUTINFO { cbSize = 8 };
        return GetLastInputInfo(ref li) ? (uint)Environment.TickCount - li.dwTime : 0;
    }

    /// <summary>
    /// Loads the icons in the background (the first time, or after a change, that starts the icon
    /// helper, which can take seconds); the bar is drawn again with them once they are ready.
    /// </summary>
    private void LoadIcons(int px)
    {
        _iconPx = px;   // don't start a second load for the same size
        int gen = ++_iconGen;
        var items = _items;
        var sources = items.Select(i => i.IconSource).ToList();
        var ui = Dispatcher.CurrentDispatcher;
        System.Threading.Tasks.Task.Run(() => LoadCachedIcons(sources, px)).ContinueWith(t => ui.BeginInvoke(() =>
        {
            if (t.IsFaulted) { App.Log("launcher icons: " + t.Exception?.GetBaseException().Message); return; }
            if (gen != _iconGen || !ReferenceEquals(items, _items)) { foreach (var b in t.Result) b?.Dispose(); return; }   // outdated
            foreach (var b in _icons) b?.Dispose();
            _icons = t.Result;
            if (_shown && _geo is { } g) Draw(g);
        }));
    }

    // ---------------------------------------------------------------- icon helper process
    //
    // Reading .lnk files and asking the shell for icons loads shell extensions into the process
    // (here: Nilesoft Shell). With those loaded, aestoys could not finish exiting: a thread stayed
    // stuck in the kernel, the process lingered and kept holding the single-instance mutex. So the
    // shell work runs in a short-lived "aestoys --launcher-icons" copy that writes PNGs to a cache;
    // later starts reuse the cache and don't need the helper at all.

    private static string CacheDir(IReadOnlyList<string> sources, int px)
    {
        var key = new StringBuilder().Append(px);
        foreach (var s in sources)
        {
            key.Append('|').Append(s);
            try { if (File.Exists(s)) key.Append('@').Append(File.GetLastWriteTimeUtc(s).Ticks); } catch { }
        }
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(key.ToString())))[..16];
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "aestoys", "launcher-icons", hash);
    }

    private static List<Bitmap?> LoadCachedIcons(IReadOnlyList<string> sources, int px)
    {
        string dir = CacheDir(sources, px);
        if (!File.Exists(Path.Combine(dir, "done")))
        {
            try
            {
                var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("--launcher-icons");
                psi.ArgumentList.Add(dir);
                psi.ArgumentList.Add(px.ToString());
                foreach (var s in sources) psi.ArgumentList.Add(s);
                using var helper = Process.Start(psi);
                if (helper is not null && !helper.WaitForExit(8000)) App.Log("launcher: icon helper is slow; icons will appear next time");
            }
            catch (Exception e) { App.Log("launcher icons: " + e.Message); }
            PruneCache(dir);
        }
        var icons = new List<Bitmap?>();
        for (int i = 0; i < sources.Count; i++)
        {
            string f = Path.Combine(dir, i + ".png");
            try
            {
                if (!File.Exists(f)) { icons.Add(null); continue; }
                using var fs = File.OpenRead(f);
                using var loaded = new Bitmap(fs);
                icons.Add(new Bitmap(loaded));   // copy, so the file isn't kept open
            }
            catch { icons.Add(null); }
        }
        return icons;
    }

    /// <summary>Keeps the newest few cache folders (one per icon size / shortcut set).</summary>
    private static void PruneCache(string keep)
    {
        try
        {
            var root = Path.GetDirectoryName(keep)!;
            foreach (var d in new DirectoryInfo(root).GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc).Skip(4))
                if (!string.Equals(d.FullName, keep, StringComparison.OrdinalIgnoreCase)) d.Delete(true);
        }
        catch { }
    }

    /// <summary>"aestoys --launcher-icons dir px source…": render each source's icon to dir\N.png.</summary>
    public static void RunIconHelper(string[] args)
    {
        int at = Array.FindIndex(args, a => a.Equals("--launcher-icons", StringComparison.OrdinalIgnoreCase));
        if (at < 0 || at + 2 >= args.Length || !int.TryParse(args[at + 2], out int px)) return;
        string dir = args[at + 1];
        Directory.CreateDirectory(dir);
        var sources = args.Skip(at + 3).ToList();
        for (int i = 0; i < sources.Count; i++)
        {
            try
            {
                string src = sources[i].EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? LnkIconSource(sources[i]) : sources[i];
                using var bmp = ShellIcon(src, px);
                bmp?.Save(Path.Combine(dir, i + ".png"), ImageFormat.Png);
            }
            catch { }
        }
        File.WriteAllText(Path.Combine(dir, "done"), "");
    }
    /// <summary>
    /// Where to take a shortcut's icon from. If the shortcut's icon (or else its target) is a program,
    /// use the program directly: Windows' icon cache can hold a broken entry for the .lnk itself.
    /// A custom .ico (Chrome profiles, web apps) keeps the .lnk.
    /// </summary>
    private static string LnkIconSource(string lnk)
    {
        try
        {
            var link = (Win32.IShellLinkW)new Win32.ShellLink();
            ((IPersistFile)link).Load(lnk, 0);
            var sb = new StringBuilder(1024);
            link.GetIconLocation(sb, sb.Capacity, out _);
            string loc = Environment.ExpandEnvironmentVariables(sb.ToString().Trim());
            if (loc != "" && !loc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return lnk;
            if (loc == "")
            {
                sb.Clear();
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                loc = Environment.ExpandEnvironmentVariables(sb.ToString());
            }
            if (loc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(loc)) return loc;
        }
        catch { }
        return lnk;
    }

    /// <summary>High-quality icon for any shell item (.lnk, exe, Store app) with alpha.</summary>
    private static Bitmap? ShellIcon(string parseName, int px)
    {
        var iid = typeof(Win32.IShellItemImageFactory).GUID;
        if (Win32.SHCreateItemFromParsingName(parseName, IntPtr.Zero, ref iid, out var factory) != 0 || factory is null) return null;
        IntPtr hbm = IntPtr.Zero;
        try
        {
            if (factory.GetImage(new Win32.SIZE { cx = px, cy = px }, 0x4 /* SIIGBF_ICONONLY */, out hbm) != 0 || hbm == IntPtr.Zero) return null;
            IntPtr ds = Marshal.AllocHGlobal(104);   // DIBSECTION
            try
            {
                if (Win32.GetObject(hbm, 104, ds) == 0) return null;
                int w = Marshal.ReadInt32(ds, 4), h = Marshal.ReadInt32(ds, 8), stride = Marshal.ReadInt32(ds, 12);
                short bpp = Marshal.ReadInt16(ds, 18);
                IntPtr bits = Marshal.ReadIntPtr(ds, 24);
                if (bits == IntPtr.Zero || bpp != 32) return Image.FromHbitmap(hbm);
                bool bottomUp = Marshal.ReadInt32(ds, 40) > 0;   // biHeight sign = row order

                var raw = new byte[stride * h];
                Marshal.Copy(bits, raw, 0, raw.Length);
                // The shell sometimes hands back an icon with no alpha at all (every alpha byte 0);
                // read as ARGB it would be invisible, so treat it as opaque.
                bool hasAlpha = false;
                for (int i = 3; i < raw.Length && !hasAlpha; i += 4) hasAlpha = raw[i] != 0;

                var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var row = new byte[w * 4];
                    for (int y = 0; y < h; y++)
                    {
                        Buffer.BlockCopy(raw, (bottomUp ? h - 1 - y : y) * stride, row, 0, row.Length);
                        if (!hasAlpha) for (int i = 3; i < row.Length; i += 4) row[i] = 255;
                        Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, row.Length);
                    }
                }
                finally { bmp.UnlockBits(data); }
                return bmp;
            }
            finally { Marshal.FreeHGlobal(ds); }
        }
        catch { return null; }
        finally
        {
            if (hbm != IntPtr.Zero) Win32.DeleteObject(hbm);
            Marshal.ReleaseComObject(factory);
        }
    }

    // ---------------------------------------------------------------- geometry and hover tracking

    private Geometry? Measure()
    {
        IntPtr tray = ShellInfo.Taskbar();
        if (tray == IntPtr.Zero || !Native.GetWindowRect(tray, out var r)) return null;
        double s = Win32.GetDpiForWindow(tray) / 96.0;
        if (s <= 0) return null;
        int startW = RoundA(55.33 * s), slotW = RoundA(44 * s);
        return new Geometry(r.Left, r.Top, r.Height, s, startW, slotW, RoundA(24 * s), r.Left + startW, slotW * _items.Count);
    }

    private void Tick()
    {
        // Taskbar geometry is cached for 1 s while the bar is hidden (this runs 50×/s and the
        // taskbar almost never moves) and refreshed every tick while the bar is shown.
        long now = Environment.TickCount64;
        if (_shown || _cache is null || now - _cacheAt > 1000) { _cache = Measure(); _cacheAt = now; }
        var g = _cache;
        if (g is null) return;
        Native.GetCursorPos(out var pt);
        int mx = pt.X, my = pt.Y;
        bool inY = my >= g.Ty && my < g.Ty + g.Th;
        bool inStart = inY && mx >= g.Tx && mx < g.Tx + g.StartW;
        // Far from the taskbar nothing can happen soon: check 10x a second instead of 50x (measured:
        // the 20 ms tick was most of aestoys's idle CPU). Near it, or while shown, every 20 ms.
        bool near = _shown || Math.Abs(my - (g.Ty + g.Th / 2)) < g.Th / 2 + 300;
        // Nobody at the PC for 3 s (and the bar hidden): every 2 s, until the mouse moves again.
        _idle = !_shown && IdleMs() > 3000 && App.Mouse is not null;
        var want = _idle ? IdleTick : near ? FastTick : SlowTick;
        if (_timer.Interval != want) _timer.Interval = want;
        if (!_shown && !inStart) { _hoverAt = 0; return; }   // fast path: mouse not on Start

        if (!_shown)
        {
            if (_hoverAt == 0) _hoverAt = now;
            if (now - _hoverAt >= _settings.Launcher.HoverDelayMs && !ShellInfo.ForegroundIsFullscreen(ShellInfo.Taskbar()))
                Show(g);
            return;
        }
        bool inBar = inY && mx >= g.X && mx < g.X + g.W;
        if (inStart || inBar || now < _demoUntil)
        {
            _leaveAt = 0;
            int slot = inBar ? (mx - g.X) / g.SlotW : -1;
            if (slot != _slot) { _slot = slot; Draw(g); }
        }
        else
        {
            if (_leaveAt == 0) _leaveAt = now;
            if (now - _leaveAt >= _settings.Launcher.LeaveDelayMs) Hide();
        }
    }

    private void Show(Geometry g)
    {
        try
        {
            if (Directory.Exists(_settings.Launcher.Folder) && Directory.GetLastWriteTimeUtc(_settings.Launcher.Folder) != _folderStamp)
            { LoadItems(); _iconPx = 0; g = Measure() ?? g; }
        }
        catch { }
        if (_items.Count == 0) return;
        if (_iconPx != g.Icon) LoadIcons(g.Icon);    // first time, or scaling changed

        // Match the taskbar's colour: sample an empty pixel at the Start button's top-left corner.
        IntPtr hdc = Win32.GetDC(IntPtr.Zero);
        uint c = Win32.GetPixel(hdc, g.Tx + RoundA(3 * g.S), g.Ty + RoundA(3 * g.S));
        Win32.ReleaseDC(IntPtr.Zero, hdc);
        int r = (int)(c & 0xFF), gr = (int)((c >> 8) & 0xFF), b = (int)((c >> 16) & 0xFF);
        _bg = Color.FromArgb(255, r, gr, b);
        _light = r + gr + b > 384;

        _shown = true; _slot = -1; _leaveAt = 0; _geo = g;
        Draw(g);
    }

    private void Hide()
    {
        _shown = false; _hoverAt = 0; _leaveAt = 0; _slot = -1; _down = false;
        _window.Hide();
    }

    private void Draw(Geometry g)
    {
        // The bar is ~4 px shorter than the taskbar (2 px top and bottom at 150%), vertically centred.
        int inset = Math.Max(1, RoundA(2 * g.S / 1.5));
        int w = g.W, h = g.Th - 2 * inset;
        if (w <= 0 || h <= 0) return;
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using (var gfx = Graphics.FromImage(bmp))
        {
            gfx.SmoothingMode = SmoothingMode.AntiAlias;
            gfx.InterpolationMode = InterpolationMode.HighQualityBicubic;
            gfx.PixelOffsetMode = PixelOffsetMode.HighQuality;
            gfx.Clear(_bg);
            if (_slot >= 0)
            {
                using var hover = new SolidBrush(_light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x18, 255, 255, 255));
                using var path = Toast.RoundRect((float)(_slot * g.SlotW + 3 * g.S), (float)(4 * g.S), (float)(g.SlotW - 6 * g.S), (float)(h - 8 * g.S), (float)(5 * g.S));
                gfx.FillPath(hover, path);
            }
            for (int i = 0; i < _icons.Count; i++)
                if (_icons[i] is { } icon)
                    gfx.DrawImage(icon, new Rectangle(i * g.SlotW + (g.SlotW - g.Icon) / 2, (h - g.Icon) / 2, g.Icon, g.Icon));
        }
        _window.Update(bmp, g.X, g.Ty + inset);
    }

    // ---------------------------------------------------------------- clicks

    private void OnMouse(int msg, int x, int y)
    {
        if (msg == 0x201) { _down = true; return; }                     // WM_LBUTTONDOWN
        if (msg != 0x202 || _geo is null) return;                        // WM_LBUTTONUP
        if (!_down) return;  // only a press AND release on the bar launches, not a drag that ends here
        _down = false;
        int i = x / _geo.SlotW;
        Hide();
        _demoUntil = 0;
        if (i < 0 || i >= _items.Count) return;
        // The bar never takes focus, so Windows wouldn't let the launched app come to the front.
        // This process just received the click, so it may hand the foreground on (ASFW_ANY).
        Win32.AllowSetForegroundWindow(-1);
        var item = _items[i];
        try
        {
            Process.Start(new ProcessStartInfo(item.Target) { Arguments = item.Args ?? "", UseShellExecute = true });
        }
        catch (Exception e) { App.Log("launcher: " + e.Message); }
    }

    private static int RoundA(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

    public void Dispose()
    {
        _disposed = true;
        App.Mouse?.Remove(_mouse);
        _timer.Stop();
        _window.Dispose();
        foreach (var b in _icons) b?.Dispose();
    }
}
