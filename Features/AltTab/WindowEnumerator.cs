using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aestoys.Interop;

namespace Aestoys.Features.AltTab;

public sealed class SwitchItem
{
    public required IntPtr Hwnd { get; init; }
    public required string Title { get; init; }
    public ImageSource? Icon { get; init; }
    public bool IsMinimized { get; init; }
}

internal static class WindowEnumerator
{
    /// <summary>Returns Alt+Tab-eligible windows on <paramref name="monitor"/>, in z-order (most recent first).</summary>
    public static List<SwitchItem> GetWindows(IntPtr monitor, bool includeMinimized)
    {
        var result = new List<SwitchItem>();
        Native.EnumWindows((hwnd, _) =>
        {
            if (!IsAltTabWindow(hwnd)) return true;
            bool minimized = Native.IsIconic(hwnd);
            if (minimized && !includeMinimized) return true;
            if (monitor != IntPtr.Zero && GetWindowMonitor(hwnd, minimized) != monitor) return true;

            result.Add(new SwitchItem
            {
                Hwnd = hwnd,
                Title = Native.GetWindowTitle(hwnd),
                Icon = GetIcon(hwnd),
                IsMinimized = minimized,
            });
            return true;
        }, IntPtr.Zero);
        return result;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr hwnd);

    /// <summary>The window to switch to: a window waiting for its dialog is disabled, and its dialog (an owned
    /// window, so not listed itself) takes the keyboard.</summary>
    internal static IntPtr Target(IntPtr hwnd)
    {
        if ((Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE).ToInt64() & Native.WS_DISABLED) == 0) return hwnd;
        IntPtr popup = GetLastActivePopup(hwnd);
        return popup != IntPtr.Zero && Native.IsWindowVisible(popup) ? popup : hwnd;
    }

    private static bool IsAltTabWindow(IntPtr hwnd)
    {
        if (!Native.IsWindowVisible(hwnd)) return false;

        // aestoys's own windows (Settings, Locksmith, the colour editor) are listed like any app's;
        // its switchers and overlays are tool or owned windows, which the rules below leave out.
        long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        long style = Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE).ToInt64();
        bool appWindow = (ex & Native.WS_EX_APPWINDOW) != 0;

        if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && !appWindow) return false;
        if ((ex & Native.WS_EX_NOACTIVATE) != 0 && !appWindow) return false;
        if ((style & Native.WS_DISABLED) != 0 && Target(hwnd) == hwnd) return false;
        if (Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero && !appWindow) return false;

        // Cloaked windows: UWP apps that are suspended, windows on other virtual desktops, etc.
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        if (Native.GetWindowTextLength(hwnd) == 0) return false;
        return true;
    }

    private static IntPtr GetWindowMonitor(IntPtr hwnd, bool minimized)
    {
        if (minimized)
        {
            // A minimized window sits at -32000,-32000; use where it will be restored to instead.
            var wp = new Native.WINDOWPLACEMENT { length = Marshal.SizeOf<Native.WINDOWPLACEMENT>() };
            if (Native.GetWindowPlacement(hwnd, ref wp))
            {
                var rc = wp.rcNormalPosition;
                return Native.MonitorFromRect(ref rc, Native.MONITOR_DEFAULTTONEAREST);
            }
        }
        return Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
    }

    private static readonly Dictionary<string, ImageSource?> ExeIconCache = new(StringComparer.OrdinalIgnoreCase);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, uint[]? ids, uint count, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

    private static readonly Dictionary<string, BitmapSource?> LargeIconCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// An icon at least <paramref name="px"/> pixels wide for the big Coverflow icons: the window's own
    /// icon when it is that big, else the app's icon read from its exe at 256 px (user32 only, no shell
    /// COM). Windows' WM_GETICON icons are 32 px, which looked blurry scaled to 60-200 px.
    /// </summary>
    public static BitmapSource? LargeIcon(IntPtr hwnd, ImageSource? windowIcon, int px)
    {
        var own = windowIcon as BitmapSource;
        if (own is not null && own.PixelWidth >= px) return own;
        string? path = Native.GetProcessPath(hwnd);
        // Store apps run in ApplicationFrameHost, whose exe icon isn't the app's.
        if (path is null || path.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return own;
        if (!LargeIconCache.TryGetValue(path, out var big))
        {
            var icons = new IntPtr[1];
            try
            {
                if (PrivateExtractIcons(path, 0, 256, 256, icons, null, 1, 0) == 1 && icons[0] != IntPtr.Zero)
                {
                    big = Imaging.CreateBitmapSourceFromHIcon(icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    big.Freeze();
                }
            }
            catch (Exception e) { Debug.WriteLine(e); }
            finally { if (icons[0] != IntPtr.Zero) DestroyIcon(icons[0]); }
            LargeIconCache[path] = big;
        }
        return big is not null && (own is null || big.PixelWidth > own.PixelWidth) ? big : own;
    }

    private static ImageSource? GetIcon(IntPtr hwnd)
    {
        IntPtr hIcon = IntPtr.Zero;
        foreach (int type in new[] { Native.ICON_BIG, Native.ICON_SMALL2, Native.ICON_SMALL })
        {
            Native.SendMessageTimeout(hwnd, Native.WM_GETICON, (IntPtr)type, IntPtr.Zero, Native.SMTO_ABORTIFHUNG, 40, out hIcon);
            if (hIcon != IntPtr.Zero) break;
        }
        if (hIcon == IntPtr.Zero) hIcon = Native.GetClassLongPtr(hwnd, Native.GCLP_HICON);
        if (hIcon == IntPtr.Zero) hIcon = Native.GetClassLongPtr(hwnd, Native.GCLP_HICONSM);

        if (hIcon != IntPtr.Zero)
        {
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            catch { }
        }

        string? path = Native.GetProcessPath(hwnd);
        if (path is null) return null;
        if (ExeIconCache.TryGetValue(path, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is not null)
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                img = src;
            }
        }
        catch (Exception e) { Debug.WriteLine(e); }
        ExeIconCache[path] = img;
        return img;
    }
}
