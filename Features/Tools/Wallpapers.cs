using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using Aestoys.Features.Desktops;
using Aestoys.Services;
using Microsoft.Win32;

namespace Aestoys.Features.Tools;

/// <summary>
/// A picture per monitor, per virtual desktop, each with its own sizing.
/// <para>Windows can't do that reliably itself: the picture position (fill, fit, …) is one setting
/// for all monitors, and per-monitor pictures and per-desktop pictures don't combine. So aestoys
/// draws one image per virtual desktop covering all monitors exactly (in physical pixels, from
/// IDesktopWallpaper's monitor rectangles), with each monitor's picture placed in its own area, and
/// gives it to that desktop with Windows' "Span" position. Windows then switches the wallpaper with
/// the desktop by itself: nothing runs in aestoys at switch time.</para>
/// <para>Images are only drawn again when something they depend on changes (pictures, sizing,
/// monitor layout, colour): files are named by a hash of all of it, and a desktop is only given a
/// new file when its current one differs, since every change makes Windows reload the wallpaper.</para>
/// </summary>
public static class Wallpapers
{
    // ------------------------------------------------------------------ Windows' wallpaper API

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint index);
        uint GetMonitorDevicePathCount();
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out RECT rect);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(int position);
        int GetPosition();
        [PreserveSig] int SetSlideshow(IntPtr items);
        [PreserveSig] int GetSlideshow(out IntPtr items);
        [PreserveSig] int SetSlideshowOptions(int options, uint ms);
        [PreserveSig] int GetSlideshowOptions(out int options, out uint ms);
        [PreserveSig] int AdvanceSlideshow(IntPtr monitorId, int direction);
        [PreserveSig] int GetStatus(out int state);
        [PreserveSig] int Enable([MarshalAs(UnmanagedType.Bool)] bool enable);   // does nothing on 26320
    }

    /// <summary>Windows' background type: 0 picture, 1 solid colour, 2 slideshow, 3 Spotlight.</summary>
    private static int BackgroundType()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers");
            return k?.GetValue("BackgroundType") is int t ? t : 0;
        }
        catch { return 0; }
    }

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperClass { }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private const int PositionSpan = 5;   // DWPOS_SPAN

    /// <summary>A connected monitor: ID (device path), name, and rectangle in physical pixels.</summary>
    public sealed record Monitor(string Id, string Name, Rectangle Bounds);

    /// <summary>Connected monitors, left to right. Call on the UI thread.</summary>
    public static List<Monitor> Monitors()
    {
        var list = new List<Monitor>();
        try
        {
            var dw = (IDesktopWallpaper)new DesktopWallpaperClass();
            var names = MonitorNames();
            uint n = dw.GetMonitorDevicePathCount();
            for (uint i = 0; i < n; i++)
            {
                string id;
                try { id = dw.GetMonitorDevicePathAt(i); } catch { continue; }
                // Fails (or is empty) for a monitor Windows knows but isn't showing anything on.
                if (string.IsNullOrEmpty(id) || dw.GetMonitorRECT(id, out var r) != 0 || r.Right <= r.Left || r.Bottom <= r.Top) continue;
                names.TryGetValue(id, out var name);
                list.Add(new Monitor(id, string.IsNullOrWhiteSpace(name) ? $"Monitor {list.Count + 1}" : name, Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom)));
            }
            Marshal.ReleaseComObject(dw);
        }
        catch (Exception ex) { App.Log("wallpapers: monitors: " + ex.Message); }
        return list.OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ToList();
    }

    // ------------------------------------------------------------------ monitor names (EDID, via DisplayConfig)

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] byte[] pathArray, ref uint modes, [Out] byte[] modeArray, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref TargetName request);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public int Type, Size;
        public uint AdapterLow; public int AdapterHigh; public uint Id;
        public uint Flags, OutputTechnology; public ushort EdidManufacture, EdidProduct; public uint ConnectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }

    /// <summary>Device path → the monitor's own name ("LG ULTRAWIDE"), for active displays.</summary>
    /// <summary>Some monitors report their name twice over ("ARZOPAARZOPA"); keep one.</summary>
    private static string Undoubled(string name) =>
        name.Length >= 4 && name.Length % 2 == 0 && string.Equals(name[..(name.Length / 2)], name[(name.Length / 2)..], StringComparison.Ordinal)
            ? name[..(name.Length / 2)] : name;

    private static Dictionary<string, string> MonitorNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            const uint QDC_ONLY_ACTIVE_PATHS = 2;
            const int PathSize = 72, ModeSize = 64;   // DISPLAYCONFIG_PATH_INFO, DISPLAYCONFIG_MODE_INFO
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) != 0) return names;
            var paths = new byte[np * PathSize];
            var modes = new byte[nm * ModeSize];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return names;
            for (int i = 0; i < np; i++)
            {
                int t = i * PathSize + 20;   // targetInfo: adapterId (8), id (4)
                var req = new TargetName
                {
                    Type = 2, // DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME
                    Size = Marshal.SizeOf<TargetName>(),
                    AdapterLow = BitConverter.ToUInt32(paths, t), AdapterHigh = BitConverter.ToInt32(paths, t + 4), Id = BitConverter.ToUInt32(paths, t + 8),
                };
                if (DisplayConfigGetDeviceInfo(ref req) == 0 && !string.IsNullOrEmpty(req.DevicePath))
                    // Laptop panels usually have no name of their own.
                    names[req.DevicePath] = !string.IsNullOrWhiteSpace(req.FriendlyName) ? Undoubled(req.FriendlyName.Trim())
                        : req.OutputTechnology is 0x80000000 or 6 or 11 or 13 ? "Built-in display" : "";   // internal, LVDS, eDP, embedded UDI
            }
        }
        catch { }
        return names;
    }

    // ------------------------------------------------------------------ applying

    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "aestoys", "wallpaper");
    private static DispatcherTimer? _debounce, _watch;
    private static int _generation;
    private static string _desktopsKey = "";
    /// <summary>Desktop ID → the image aestoys gave it.</summary>
    private static Dictionary<string, string> _planned = new(StringComparer.OrdinalIgnoreCase);
    private static (string Desktop, string File, DateTime When) _shown;

    /// <summary>What Windows has on screen now (the documented setting, kept up to date by Windows).</summary>
    private static string ShownWallpaper()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"); return k?.GetValue("WallPaper") as string ?? ""; }
        catch { return ""; }
    }

    /// <summary>Puts the current desktop's image on screen if Windows shows something else.</summary>
    private static void ShowCurrent(string[] ids, bool force = false)
    {
        var (_, index) = VirtualDesktops.State();
        if (index < 0 || index >= ids.Length || !_planned.TryGetValue(ids[index], out var file)) return;
        if (file.Length > 0 && !File.Exists(file)) return;
        if (!force && string.Equals(ShownWallpaper(), file, StringComparison.OrdinalIgnoreCase)) return;
        // Don't fight anything that keeps changing it back: once per desktop and image every 10 s at most.
        if (!force && _shown.Desktop == ids[index] && _shown.File == file && DateTime.UtcNow - _shown.When < TimeSpan.FromSeconds(10)) return;
        _shown = (ids[index], file, DateTime.UtcNow);
        try
        {
            if (file.Length == 0)
            {
                // No picture: Windows' solid colour (an empty wallpaper; the current desktop only).
                SystemParametersInfo(0x0014 /* SPI_SETDESKWALLPAPER */, 0, "", 3 /* update ini, send change */);
                return;
            }
            // Changes the current desktop only (checked on 26320), and makes Windows redraw; it also
            // switches Windows to picture mode from a solid colour or slideshow.
            var dw = (IDesktopWallpaper)new DesktopWallpaperClass();
            dw.SetWallpaper(null, file);
            Marshal.ReleaseComObject(dw);
        }
        catch (Exception ex) { App.Log("wallpapers: show: " + ex.Message); }
    }
    private static bool _hooked;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfo(uint action, uint param, string value, uint flags);

    /// <summary>Called whenever settings change (UI thread). Cheap when nothing changed.</summary>
    public static void Apply(AppSettings settings)
    {
        var s = settings.Tools.Wallpaper;
        if (!InUse(s))
        {
            Stop();
            if (s.Before is not null) Restore(settings);
            CleanPictures(s);
            return;
        }
        if (!_hooked)
        {
            _hooked = true;
            // Docking, sleep and resolution changes come in bursts with half-known monitors: wait them out.
            SystemEvents.DisplaySettingsChanged += (_, _) => App.Current?.Dispatcher.BeginInvoke(() => Schedule(App.Settings, 2000));
        }
        // Every 2 s, a few registry reads: a desktop added (Windows gives it the default wallpaper) or
        // removed means a new run; and if something else put another picture on screen (another app,
        // a slideshow), the current desktop's is put back. Windows itself redraws on desktop switches.
        _watch ??= new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) =>
        {
            if (!App.Settings.Tools.Wallpaper.Enabled) return;
            var ids = VirtualDesktops.DesktopIds();
            string key = string.Join(",", ids);
            if (key != _desktopsKey) { Schedule(App.Settings, 300); return; }
            ShowCurrent(ids);
        }, Dispatcher.CurrentDispatcher);
        _watch.Start();
        Schedule(settings, 400);
    }

    private static void Stop()
    {
        _watch?.Stop();
        _debounce?.Stop();
        _generation++;
    }

    /// <summary>On, with at least one picture: without any, the user's own wallpapers are left alone.</summary>
    internal static bool InUse(WallpaperSettings s) => s.Enabled && s.Rules.Any(r => !string.IsNullOrWhiteSpace(r.Image));

    private static int _readRetries;

    private static void Schedule(AppSettings settings, int delayMs)
    {
        if (!InUse(settings.Tools.Wallpaper)) return;
        _debounce ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher.CurrentDispatcher);
        _debounce.Stop();
        _debounce.Interval = TimeSpan.FromMilliseconds(delayMs);
        _debounce.Tick -= OnDebounce;
        _debounce.Tick += OnDebounce;
        _debounce.Start();
    }

    private static bool _running, _again;
    private static string _drawInfo = "";

    private static async void OnDebounce(object? sender, EventArgs e)
    {
        _debounce!.Stop();
        // Two runs at once would draw the same file; one waits for the other and then runs once.
        if (_running) { _again = true; return; }
        _running = true;
        try { await RunAsync(App.Settings); }
        catch (Exception ex) { App.Log("wallpapers: " + ex.Message); }
        finally { _running = false; }
        if (_again) { _again = false; Schedule(App.Settings, 100); }
    }

    /// <summary>What one desktop's image is made of.</summary>
    internal sealed record Plan(string DesktopId, int Number, Rectangle Canvas, List<(Rectangle Area, WallpaperRule? Rule)> Areas, Color Background, string File);

    /// <summary>aestoys' copies of the pictures in use.</summary>
    public static readonly string Pictures = Path.Combine(Folder, "pictures");

    /// <summary>Copies a picture into aestoys' folder (named after it, plus a hash of its contents, so
    /// one picture is kept once) and returns the copy. Runs off the UI thread: pictures can be large.</summary>
    public static string KeepPicture(string source)
    {
        if (IsKept(source)) return source;
        Directory.CreateDirectory(Pictures);
        string hash;
        using (var fs = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
            hash = Convert.ToHexString(SHA256.HashData(fs))[..10].ToLowerInvariant();
        string name = Path.GetFileNameWithoutExtension(source);
        if (name.Length > 60) name = name[..60];
        string copy = Path.Combine(Pictures, $"{name}-{hash}{Path.GetExtension(source).ToLowerInvariant()}");
        lock (_justKept) _justKept[copy] = DateTime.UtcNow;   // not in a rule yet: CleanPictures leaves it
        if (!File.Exists(copy))
        {
            File.Copy(source, copy + ".tmp", true);
            File.Move(copy + ".tmp", copy, true);
        }
        return copy;
    }

    private static readonly Dictionary<string, DateTime> _justKept = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsKept(string path) => path.StartsWith(Pictures + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Deletes copies no rule uses any more.</summary>
    private static void CleanPictures(WallpaperSettings s)
    {
        try
        {
            if (App.Settings.LoadFailed || !Directory.Exists(Pictures)) return;   // the real rules are unknown
            var used = new HashSet<string>(s.Rules.Select(r => r.Image), StringComparer.OrdinalIgnoreCase);
            lock (_justKept)
            {
                foreach (var k in _justKept.Where(k => k.Value < DateTime.UtcNow.AddMinutes(-10)).Select(k => k.Key).ToList()) _justKept.Remove(k);
                used.UnionWith(_justKept.Keys);
            }
            foreach (var f in Directory.EnumerateFiles(Pictures))
                if (!used.Contains(f) && !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    try { File.Delete(f); } catch { }
        }
        catch { }
    }

    private static async Task RunAsync(AppSettings settings)
    {
        int gen = ++_generation;
        var s = settings.Tools.Wallpaper;
        var monitors = Monitors();
        string[] desktops = VirtualDesktops.DesktopIds();
        _desktopsKey = string.Join(",", desktops);   // set before any early return, or the watch would retry forever
        if (monitors.Count == 0 || desktops.Length == 0) return;
        var (count, current) = VirtualDesktops.State();
        if (!VirtualDesktops.DllAgrees(count, current))
        {
            App.Log("wallpapers: VirtualDesktopAccessor.dll is missing or disagrees with the registry; not changing wallpapers");
            return;
        }
        if (s.Before is null) SaveBefore(settings, desktops);

        var canvas = monitors.Select(m => m.Bounds).Aggregate(Rectangle.Union);
        var background = ParseColour(s.Background);
        var plans = new List<Plan>();
        int missingPictures = 0;
        for (int i = 0; i < desktops.Length; i++)
        {
            string d = desktops[i];
            var areas = new List<(Rectangle, WallpaperRule?)>();
            // Monitors without a picture of their own keep the desktop's previous one, sized as before
            // (Span stretches whatever a desktop has across all monitors, so every desktop needs an image).
            var previous = Previous(s, d);
            bool gone = false;
            foreach (var m in monitors)
            {
                var rule = Pick(s.Rules, m.Id, d) ?? Pick(s.Rules, m.Id, "");
                if (rule is not null && !File.Exists(rule.Image)) gone = true;
                areas.Add((m.Bounds, rule ?? previous));
            }
            // A picture was moved or deleted: keep what this desktop shows rather than draw it without
            // (Settings marks it as missing). It's drawn again once the file is back or replaced.
            if (gone) { missingPictures++; continue; }
            plans.Add(new Plan(d, i, canvas, areas, background, Path.Combine(Folder, Hash(canvas, areas, background) + ".jpg")));
        }
        // Even with no picture for any connected monitor (say, only a docked one had one), the images
        // are drawn again for the monitors there are: the previous picture or the colour on each,
        // rather than the old layout's image cropped by Span.

        // Draw the images that don't exist yet, off the UI thread.
        var missing = plans.Select(p => p).GroupBy(p => p.File).Select(g => g.First()).Where(p => !File.Exists(p.File)).ToList();
        if (missing.Count > 0)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var failed = new HashSet<string>();
            try { await Task.Run(() => { foreach (var p in missing) if (!Compose(p)) failed.Add(p.File); }); }
            catch (Exception ex) { App.Log("wallpapers: " + ex.Message); return; }
            _drawInfo = $" in {sw.ElapsedMilliseconds} ms";
            // A picture couldn't be read (busy, offline or damaged): as with a missing one, those desktops
            // keep what they show. It's tried again a few times, in case the file was only busy or offline.
            missingPictures += plans.RemoveAll(p => failed.Contains(p.File));
            if (failed.Count == 0) _readRetries = 0;
            else if (_readRetries++ < 3) Schedule(settings, 30_000);
        }
        else _drawInfo = "";
        if (gen != _generation) return;   // settings changed meanwhile: the newer run takes over

        bool changed = false;
        try
        {
            var dw = (IDesktopWallpaper)new DesktopWallpaperClass();
            if (dw.GetPosition() != PositionSpan) { dw.SetPosition(PositionSpan); changed = true; }
            Marshal.ReleaseComObject(dw);
        }
        catch (Exception ex) { App.Log("wallpapers: position: " + ex.Message); }
        EnsureJpegQuality(settings);
        foreach (var p in plans)
        {
            if (string.Equals(VirtualDesktops.DesktopWallpaper(p.DesktopId), p.File, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (VirtualDesktops.SetDesktopWallpaper(p.Number, p.File) != 1) App.Log($"wallpapers: desktop {p.Number + 1} refused the wallpaper");
                else changed = true;
            }
            catch (EntryPointNotFoundException) { App.Log("wallpapers: this VirtualDesktopAccessor.dll can't set wallpapers (an older build)"); return; }
        }
        _planned = plans.ToDictionary(p => p.DesktopId, p => p.File, StringComparer.OrdinalIgnoreCase);
        // In solid colour or slideshow mode the pictures above are stored but not shown; the documented
        // call switches Windows to picture mode (for every desktop).
        // In picture mode Windows redraws for the per-desktop call itself (the watch covers the rest).
        if (BackgroundType() != 0) ShowCurrent(desktops, force: true);
        if (missingPictures > 0 && changed) App.Log($"wallpapers: {missingPictures} desktop(s) kept as they are: a picture is missing or can't be read");
        CleanPictures(s);
        if (changed || missing.Count > 0) App.Log($"wallpapers: {plans.Count} desktop(s) up to date, {missing.Count} image(s) drawn{_drawInfo}");
        CleanUp();
    }

    /// <summary>A desktop's wallpaper from before aestoys (a desktop added since gets the first one), as a rule.</summary>
    private static WallpaperRule? Previous(WallpaperSettings s, string desktop)
    {
        if (s.Before is null) return null;
        // "" = a solid colour. A desktop added since gets the first desktop's.
        if (!s.Before.TryGetValue(desktop, out var image))
            image = s.Before.Values.FirstOrDefault() ?? "";
        if (string.IsNullOrEmpty(image) || !File.Exists(image)) return null;
        // DESKTOP_WALLPAPER_POSITION: center, tile, stretch, fit, fill, span.
        var fit = s.BeforePosition switch { 0 => WallpaperFit.Center, 1 => WallpaperFit.Tile, 2 => WallpaperFit.Stretch, 3 => WallpaperFit.Fit, _ => WallpaperFit.Fill };
        return new WallpaperRule { Image = image, Fit = fit };
    }

    private static WallpaperRule? Pick(List<WallpaperRule> rules, string monitor, string desktop) =>
        rules.LastOrDefault(r => !string.IsNullOrWhiteSpace(r.Image) && string.Equals(r.Monitor, monitor, StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.Desktop ?? "", desktop, StringComparison.OrdinalIgnoreCase));

    private static string Hash(Rectangle canvas, List<(Rectangle Area, WallpaperRule? Rule)> areas, Color background)
    {
        var sb = new StringBuilder().Append("v1|").Append(canvas).Append('|').Append(background.ToArgb());
        foreach (var (area, rule) in areas)
        {
            sb.Append('|').Append(area);
            if (rule is null) { sb.Append(":none"); continue; }
            var f = new FileInfo(rule.Image);
            sb.Append(':').Append(f.FullName.ToLowerInvariant()).Append(':').Append(f.Exists ? f.Length : -1).Append(':')
              .Append(f.Exists ? f.LastWriteTimeUtc.Ticks : 0).Append(':').Append(rule.Fit);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..20].ToLowerInvariant();
    }

    private static Color ParseColour(string? hex)
    {
        try { var c = ColorTranslator.FromHtml(string.IsNullOrWhiteSpace(hex) ? "#000000" : hex.Trim()); return Color.FromArgb(255, c); }
        catch { return Color.Black; }
    }

    // ------------------------------------------------------------------ drawing

    /// <summary>Draws one desktop's image: each monitor's picture in its own rectangle. Pictures are
    /// read one at a time and released straight away, so memory is the canvas plus one picture.
    /// False, and nothing saved, if a picture couldn't be read.</summary>
    internal static bool Compose(Plan p)
    {
        Directory.CreateDirectory(Folder);
        using var canvas = new Bitmap(p.Canvas.Width, p.Canvas.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(canvas))
        {
            g.Clear(p.Background);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.SmoothingMode = SmoothingMode.None;
            // Grouped by picture: each is decoded once (the previous wallpaper is often on several
            // monitors) and released before the next, so memory is the canvas plus one picture.
            foreach (var group in p.Areas.Where(a => a.Rule is not null).GroupBy(a => a.Rule!.Image, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using var img = Load(group.Key);
                    foreach (var (area, rule) in group)
                        Draw(g, img.Image, area with { X = area.X - p.Canvas.X, Y = area.Y - p.Canvas.Y }, rule!.Fit);
                }
                catch (Exception ex) { App.Log($"wallpapers: {group.Key}: {ex.Message}"); return false; }
            }
        }
        // Written aside and renamed, so Windows never reads a half-written file.
        string tmp = p.File + ".tmp";
        var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using (var ep = new EncoderParameters(1))
        {
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
            canvas.Save(tmp, jpeg, ep);
        }
        File.Move(tmp, p.File, true);
        return true;
    }

    private static void Draw(Graphics g, Image img, Rectangle r, WallpaperFit fit)
    {
        var state = g.Save();
        g.SetClip(r);
        using var attrs = new ImageAttributes();
        attrs.SetWrapMode(WrapMode.TileFlipXY);   // no faint border at scaled edges
        double sx = (double)r.Width / img.Width, sy = (double)r.Height / img.Height;
        switch (fit)
        {
            case WallpaperFit.Tile:
                using (var brush = new TextureBrush(img, WrapMode.Tile))
                {
                    brush.TranslateTransform(r.X, r.Y);
                    g.FillRectangle(brush, r);
                }
                break;
            case WallpaperFit.Stretch:
                g.DrawImage(img, r, 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, attrs);
                break;
            default:
                double scale = fit switch { WallpaperFit.Fill => Math.Max(sx, sy), WallpaperFit.Fit => Math.Min(sx, sy), _ => 1.0 };
                int w = (int)Math.Round(img.Width * scale), h = (int)Math.Round(img.Height * scale);
                var dest = new Rectangle(r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
                g.DrawImage(img, dest, 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, attrs);
                break;
        }
        g.Restore(state);
    }

    /// <summary>Reads a picture the right way up (EXIF orientation). Formats GDI+ can't read (WebP,
    /// HEIC, AVIF with Windows' codecs) go through WIC.</summary>
    private sealed class Loaded(Image image, Stream? stream) : IDisposable
    {
        public Image Image { get; } = image;
        public void Dispose() { Image.Dispose(); stream?.Dispose(); }
    }

    private static Loaded Load(string path)
    {
        FileStream? fs = null;
        try
        {
            // GDI+ reads from the stream while the picture is in use, so it stays open (no second copy).
            fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            var src = Image.FromStream(fs, false, false);
            if (src.PropertyIdList.Contains(0x0112))
            {
                var flip = src.GetPropertyItem(0x0112)?.Value?[0] switch
                {
                    2 => RotateFlipType.RotateNoneFlipX, 3 => RotateFlipType.Rotate180FlipNone, 4 => RotateFlipType.Rotate180FlipX,
                    5 => RotateFlipType.Rotate90FlipX, 6 => RotateFlipType.Rotate90FlipNone, 7 => RotateFlipType.Rotate270FlipX,
                    8 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone,
                };
                src.RotateFlip(flip);
            }
            return new Loaded(src, fs);
        }
        catch (Exception) when (File.Exists(path))
        {
            fs?.Dispose();
            var frame = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(path), System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            var conv = new System.Windows.Media.Imaging.FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var bmp = new Bitmap(conv.PixelWidth, conv.PixelHeight, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { conv.CopyPixels(System.Windows.Int32Rect.Empty, data.Scan0, data.Stride * data.Height, data.Stride); }
            finally { bmp.UnlockBits(data); }
            return new Loaded(bmp, null);
        }
    }

    // ------------------------------------------------------------------ before / after

    private static void SaveBefore(AppSettings settings, string[] desktops)
    {
        var s = settings.Tools.Wallpaper;
        // Copies, since the originals can be deleted or moved meanwhile (or already are: Windows keeps
        // showing its own converted copy, TranscodedWallpaper, after the picture is gone).
        string dir = Path.Combine(Folder, "before");
        Directory.CreateDirectory(dir);
        var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string Keep(string path)
        {
            string source = File.Exists(path) ? path
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
            if (!File.Exists(source)) return path;
            if (copies.TryGetValue(source, out var done)) return done;
            string ext = File.Exists(path) ? Path.GetExtension(path) : ".jpg";
            string copy = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{copies.Count + 1}{ext}");
            try { File.Copy(source, copy, false); } catch { return path; }
            return copies[source] = copy;
        }
        bool picture = BackgroundType() == 0;   // else a solid colour, slideshow or Spotlight: kept as a solid colour
        s.Before = desktops.ToDictionary(d => d, d =>
        {
            if (!picture) return "";
            string now = VirtualDesktops.DesktopWallpaper(d);
            if (string.IsNullOrEmpty(now)) return "";
            // A copy from an earlier time: keep using it. Another drawn image (settings lost): nothing worth keeping.
            if (now.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return now;
            return now.StartsWith(Folder, StringComparison.OrdinalIgnoreCase) ? "" : Keep(now);
        });
        try
        {
            var dw = (IDesktopWallpaper)new DesktopWallpaperClass();
            s.BeforePosition = dw.GetPosition();
            Marshal.ReleaseComObject(dw);
        }
        catch { s.BeforePosition = -1; }
        settings.Save();
    }

    /// <summary>Switched off: each desktop gets its old picture back, and Windows its old position.</summary>
    private static void Restore(AppSettings settings)
    {
        var s = settings.Tools.Wallpaper;
        var (count, current) = VirtualDesktops.State();
        if (!VirtualDesktops.DllAgrees(count, current)) return;   // try again next time
        try
        {
            if (s.BeforePosition >= 0)
            {
                var dw = (IDesktopWallpaper)new DesktopWallpaperClass();
                dw.SetPosition(s.BeforePosition);
                Marshal.ReleaseComObject(dw);
            }
            string[] ids = VirtualDesktops.DesktopIds();
            bool failed = false;
            var old = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ids.Length; i++)
            {
                // "" (a solid colour) also when the old picture is gone.
                string o = Previous(s, ids[i])?.Image ?? "";
                old[ids[i]] = o;
                if (!string.Equals(VirtualDesktops.DesktopWallpaper(ids[i]), o, StringComparison.OrdinalIgnoreCase)
                    && VirtualDesktops.SetDesktopWallpaper(i, o) != 1)
                    failed = true;
            }
            // Keep what's needed to try again (the next settings change or start).
            if (failed) { App.Log("wallpapers: restore: a desktop refused its previous wallpaper"); return; }
            // Put it on screen too (Windows doesn't redraw for the call above).
            _planned = old;
            ShowCurrent(ids, force: true);
            _planned = new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) { App.Log("wallpapers: restore: " + ex.Message); return; }
        if (s.CreatedJpegQuality)
            try { using var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true); k?.DeleteValue("JPEGImportQuality", false); } catch { }
        s.Before = null;
        s.BeforePosition = -1;
        s.CreatedJpegQuality = false;
        settings.Save();
        CleanUp(force: true);   // nothing is being drawn: Stop() ended any run
        App.Log("wallpapers: previous wallpapers put back");
    }

    /// <summary>Windows re-encodes wallpapers at JPEG quality 85 unless told otherwise.</summary>
    private static void EnsureJpegQuality(AppSettings settings)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true);
            if (k is null || k.GetValue("JPEGImportQuality") is not null) return;
            k.SetValue("JPEGImportQuality", 100, RegistryValueKind.DWord);
            settings.Tools.Wallpaper.CreatedJpegQuality = true;
            settings.Save();
        }
        catch { }
    }

    /// <summary>Deletes drawn images no desktop uses any more.</summary>
    private static void CleanUp(bool force = false)
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            var used = new HashSet<string>(VirtualDesktops.DesktopIds().Select(VirtualDesktops.DesktopWallpaper), StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.EnumerateFiles(Folder))
                if (!used.Contains(f) && (force || File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddMinutes(-1)))
                    try { File.Delete(f); } catch { }
        }
        catch { }
    }
}
