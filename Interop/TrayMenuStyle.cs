using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Aestoys.Interop;

/// <summary>
/// Windows 11 look for the tray menu: follows the taskbar's light/dark setting, rounded corners,
/// rounded highlights, Fluent icons. Every row in the main menu and submenus uses the same columns:
/// [icon, or a dot for the chosen option] [text] [badge] [chevron].
/// A checked item with an icon is a switch that is on and shows an "On" badge (give it CheckOnClick
/// and clicking it toggles the badge while the menu stays open);
/// a checked item without one is the chosen option of a group and shows a dot.
/// Put an icon on an item with <see cref="Icon"/>.
/// </summary>
internal static class TrayMenuStyle
{
    public const string Settings = "", Awake = "", Eye = "", Exit = "", Screen = "";
    private const string Chevron = "";

    // Layout in logical pixels.
    private const int Inset = 5;          // highlight and separator inset from the window edge
    private const int IconCenter = 19;
    private const int TextX = 37;
    private const int ChevronCol = 26;    // chevron column at the right edge
    private const int RightPad = 10;      // space after text/badge when there's no chevron
    private const int RowHeight = 32;
    private const int SeparatorHeight = 5;
    private const int MinWidth = 140;
    private const int SubmenuOverlap = 3;
    private const string BadgeText = "On";

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static T Icon<T>(this T item, string glyph) where T : ToolStripItem { item.Tag = glyph; return item; }

    public static void Apply(ContextMenuStrip menu)
    {
        var renderer = new Renderer();
        menu.ShowItemToolTips = true;
        menu.Opening += (_, _) => { renderer.Refresh(); Style(menu, renderer); };
        // Clicking a switch flips its "On" badge and leaves the menu open, like the Windows quick settings.
        ToolStripItem? clicked = null;
        menu.ItemClicked += (_, e) => clicked = e.ClickedItem;
        menu.Closing += (_, e) =>
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && IsSwitch(clicked)) e.Cancel = true;
            clicked = null;
        };
        Style(menu, renderer);
    }

    /// <summary>An item with an icon and CheckOnClick: toggles in place instead of closing the menu.</summary>
    private static bool IsSwitch(ToolStripItem? item) => item is ToolStripMenuItem { CheckOnClick: true } && item.Tag is string;

    /// <summary>
    /// A drop-down keeps the DPI of the monitor it was last shown on and only takes the new one once
    /// it is on screen. Windows then rescales the rows but not the fixed window size, so the rows
    /// overflowed and scroll arrows showed. Measure again at the new DPI and resize the window,
    /// keeping the edge it opened from in place.
    /// </summary>
    private sealed class DpiWatch : NativeWindow
    {
        private const int WM_DPICHANGED = 0x02E0;
        private readonly ToolStripDropDownMenu _menu;
        private readonly Renderer _r;

        public DpiWatch(ToolStripDropDownMenu menu, Renderer r)
        {
            _menu = menu; _r = r;
            AssignHandle(menu.Handle);
            menu.HandleDestroyed += (_, _) => ReleaseHandle();
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == WM_DPICHANGED) _menu.BeginInvoke(Refit);
        }

        private void Refit()
        {
            if (!_menu.Visible) return;
            var before = _menu.Bounds;
            Style(_menu, _r);
            var size = _menu.Size;   // what Style wants; an open drop-down ignores it, so move the window
            var area = System.Windows.Forms.Screen.FromRectangle(before).WorkingArea;
            bool upward = before.Top + before.Height / 2 > area.Top + area.Height / 2;   // opened above the pointer/taskbar
            int y = upward ? before.Bottom - size.Height : before.Top;
            int x = Math.Min(before.Left, area.Right - size.Width);
            y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - size.Height));
            SetWindowPos(_menu.Handle, IntPtr.Zero, x, y, size.Width, size.Height, 0x0004 | 0x0010);   // NOZORDER | NOACTIVATE
            _menu.PerformLayout();
            _menu.Invalidate();
        }
    }

    private static bool Badge(ToolStripItem item) => item is ToolStripMenuItem { Checked: true } && item.Tag is string;

    /// <summary>Sizes every row of a menu and its submenus (call again after items change).</summary>
    private static void Style(ToolStripDropDownMenu menu, Renderer r)
    {
        int D(int v) => menu.LogicalToDeviceUnits(v);
        menu.Renderer = r;
        menu.ShowCheckMargin = false;
        menu.ShowImageMargin = false;
        menu.Font = r.FontFor(menu.DeviceDpi);
        menu.BackColor = r.Back;
        if (menu.Tag is not true)
        {
            menu.Tag = true;
            menu.HandleCreated += (_, _) => { Round(menu, r); _ = new DpiWatch(menu, r); };
            if (menu.IsHandleCreated) { Round(menu, r); _ = new DpiWatch(menu, r); }
        }
        else if (menu.IsHandleCreated) Round(menu, r);

        // One width for the whole menu: the widest row's text, badge and chevron plus the fixed columns.
        int width = D(MinWidth);
        foreach (ToolStripItem item in menu.Items)
        {
            if (item is ToolStripSeparator || !item.Available) continue;
            int w = D(TextX) + TextRenderer.MeasureText(item.Text ?? "", r.FontFor(menu.DeviceDpi)).Width;
            if (Badge(item) || IsSwitch(item)) w += D(10) + r.BadgeWidth(menu);   // room for the badge even while off
            w += item is ToolStripMenuItem { HasDropDownItems: true } ? D(ChevronCol) : D(RightPad);
            width = Math.Max(width, w + D(Inset));
        }

        // Same gap above/below the rows as beside the highlight. A drop-down ignores Padding (it keeps
        // its own couple of pixels), so the first and last rows get the rest as extra height.
        int pad = D(Inset - 1);   // the highlight sits 1px inside its row
        int height = menu.Padding.Vertical;
        ToolStripItem? first = null, last = null;
        foreach (ToolStripItem item in menu.Items) if (item.Available) { first ??= item; last = item; }
        Extra.Clear(menu.Items);
        foreach (ToolStripItem item in menu.Items)
        {
            item.AutoSize = false;
            item.Margin = Padding.Empty;
            item.Padding = Padding.Empty;
            int top = item == first ? Math.Max(0, pad - menu.Padding.Top) : 0, bottom = item == last ? Math.Max(0, pad - menu.Padding.Bottom) : 0;
            if (top + bottom > 0) Extra.Set(item, top, bottom);
            item.Size = new Size(width, D(item is ToolStripSeparator ? SeparatorHeight : RowHeight) + top + bottom);
            if (item.Available) height += item.Height;   // Available = will be shown (Visible is false while the menu is closed)
            if (item is ToolStripMenuItem { HasDropDownItems: true } sub && sub.DropDown is ToolStripDropDownMenu dd)
            {
                if (dd.Tag is not true)
                {
                    dd.Opening += (_, _) => Style(dd, r);
                    dd.Opened += (_, _) => Tuck(dd, menu);
                }
                Style(dd, r);
            }
        }
        // The menu would size itself from its own text measurement and cut the rows short.
        menu.AutoSize = false;
        menu.Size = new Size(width, height);
    }

    /// <summary>Extra space above/below a row (first and last rows only).</summary>
    private static class Extra
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ToolStripItem, int[]> Map = new();
        public static void Set(ToolStripItem i, int top, int bottom) => Map.AddOrUpdate(i, new[] { top, bottom });
        public static void Clear(ToolStripItemCollection items) { foreach (ToolStripItem i in items) Map.Remove(i); }
        public static (int Top, int Bottom) Of(ToolStripItem i) => Map.TryGetValue(i, out var v) ? (v[0], v[1]) : (0, 0);
    }

    /// <summary>Submenus overlap their parent a little, and their first row lines up with the parent row.</summary>
    private static void Tuck(ToolStripDropDown dd, ToolStripDropDown parent)
    {
        int overlap = parent.LogicalToDeviceUnits(SubmenuOverlap);
        var b = dd.Bounds;
        int x = b.Right <= parent.Left + overlap ? b.X + overlap + (parent.Left - b.Right) : b.X - overlap - (b.Left - parent.Right);
        // WinForms ignores Bounds on an open drop-down; move the window itself.
        SetWindowPos(dd.Handle, IntPtr.Zero, x, b.Y - dd.Padding.Top, 0, 0, 0x0001 | 0x0004 | 0x0010);   // NOSIZE | NOZORDER | NOACTIVATE
    }

    private static void Round(Control c, Renderer r)
    {
        int round = 2;   // DWMWCP_ROUND
        DwmSetWindowAttribute(c.Handle, 33, ref round, 4);
        int border = ColorTranslator.ToWin32(r.Border);
        DwmSetWindowAttribute(c.Handle, 34, ref border, 4);
    }

    private sealed class Renderer : ToolStripRenderer
    {
        public Color Back, Fore, Dim, Hover, Line, Border, Accent, BadgeFill;
        // GDI turns points into pixels at the system DPI, not the menu's monitor's, so the fonts are
        // sized per DPI (otherwise text is too big on a 100% monitor and too small on a 200% one).
        private readonly System.Collections.Generic.Dictionary<(float, int), Font> _fonts = new();
        private static readonly int SystemDpi = GetDpiForSystem() is var d && d > 0 ? (int)d : 96;
        [DllImport("user32.dll")] private static extern uint GetDpiForSystem();

        private Font Sized(float pt, int dpi)
        {
            if (!_fonts.TryGetValue((pt, dpi), out var f)) _fonts[(pt, dpi)] = f = new Font("Segoe UI", pt * dpi / SystemDpi);
            return f;
        }
        public Font FontFor(int dpi) => Sized(9f, dpi);
        private Font BadgeFont(int dpi) => Sized(8.25f, dpi);
        private static readonly string IconFont = FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

        public Renderer() => Refresh();

        public int BadgeWidth(Control c) => TextRenderer.MeasureText(BadgeText, BadgeFont(c.DeviceDpi)).Width + c.LogicalToDeviceUnits(12);

        public void Refresh()
        {
            bool dark = ReadDword(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 1) == 0;
            Back = dark ? Color.FromArgb(44, 44, 44) : Color.FromArgb(249, 249, 249);
            Fore = dark ? Color.FromArgb(255, 255, 255) : Color.FromArgb(26, 26, 26);
            Dim = dark ? Color.FromArgb(140, 140, 140) : Color.FromArgb(140, 140, 140);
            Hover = dark ? Color.FromArgb(58, 58, 58) : Color.FromArgb(234, 234, 234);
            Line = dark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(224, 224, 224);
            Border = dark ? Color.FromArgb(66, 66, 66) : Color.FromArgb(214, 214, 214);
            // Accent colour (ABGR); a lighter tint reads better on dark, a darker one on light.
            int abgr = ReadDword(@"Software\Microsoft\Windows\DWM", "AccentColor", unchecked((int)0xFFD77800));
            var a = Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
            Accent = dark ? Mix(a, Color.White, 0.3) : Mix(a, Color.Black, 0.15);
            BadgeFill = Color.FromArgb(dark ? 40 : 28, Accent);
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Back);
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }   // DWM draws the rounded border
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }
        protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e) { }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { }

        /// <summary>The whole row: highlight, icon or dot, text, badge and chevron.</summary>
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.Item is not ToolStripMenuItem item || item.Owner is not { } o) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Math.Min(item.Width, o.ClientSize.Width - item.Bounds.X);
            var (extraTop, extraBottom) = Extra.Of(item);
            int h = item.Height - extraTop - extraBottom;
            g.TranslateTransform(0, extraTop);
            int D(int v) => o.LogicalToDeviceUnits(v);

            if ((item.Selected || item.DropDown.Visible && item.HasDropDownItems) && item.Enabled)
            {
                using var path = RoundRect(new Rectangle(D(Inset), D(1), w - 2 * D(Inset), h - D(2)), D(4));
                using var brush = new SolidBrush(Hover);
                g.FillPath(brush, path);
            }

            var color = item.Enabled ? Fore : Dim;
            var iconBox = new Rectangle(D(IconCenter - 14), 0, D(28), h);
            if (item.Tag is string glyph) Glyph(g, glyph, iconBox, color, 11f, o.DeviceDpi);
            else if (item.Checked)
            {
                int dot = D(5);
                using var b = new SolidBrush(color);
                g.FillEllipse(b, D(IconCenter) - dot / 2f, h / 2f - dot / 2f, dot, dot);
            }

            int right = w - D(Inset);
            if (item.HasDropDownItems)
            {
                Glyph(g, Chevron, new Rectangle(w - D(ChevronCol), 0, D(ChevronCol - Inset - 4), h), Dim, 7f, o.DeviceDpi);
                right = w - D(ChevronCol);
            }
            else right = w - D(Inset) - D(2);

            if (Badge(item))
            {
                int bw = BadgeWidth(o), bh = D(20);
                var badge = new Rectangle(right - bw - D(2), (h - bh) / 2, bw, bh);
                using (var path = RoundRect(badge, D(5)))
                {
                    using var fill = new SolidBrush(BadgeFill);
                    g.FillPath(fill, path);
                    using var pen = new Pen(Accent, Math.Max(1, D(1)));
                    g.DrawPath(pen, path);
                }
                TextRenderer.DrawText(g, BadgeText, BadgeFont(o.DeviceDpi), badge, Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsTranslateTransform);
                right = badge.X - D(6);
            }

            var text = new Rectangle(D(TextX), 0, Math.Max(0, right - D(TextX)), h);
            TextRenderer.DrawText(g, item.Text, item.Font, text, color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.HidePrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.PreserveGraphicsTranslateTransform);
            g.TranslateTransform(0, -extraTop);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int inset = e.Item.Owner?.LogicalToDeviceUnits(Inset) ?? Inset;
            int w = Math.Min(e.Item.Width, (e.Item.Owner?.ClientSize.Width ?? e.Item.Width) - e.Item.Bounds.X);
            int y = e.Item.Height / 2;
            using var pen = new Pen(Line);
            e.Graphics.DrawLine(pen, inset, y, w - inset - 1, y);
        }

        private static void Glyph(Graphics g, string glyph, Rectangle box, Color color, float size, int dpi)
        {
            // Icon fonts have tall line metrics, so centre the glyph's actual outline instead of its line box.
            using var family = new FontFamily(IconFont);
            using var path = new GraphicsPath();
            path.AddString(glyph, family, (int)FontStyle.Regular, size * dpi / 72f, Point.Empty, StringFormat.GenericTypographic);
            var b = path.GetBounds();
            using (var m = new Matrix())
            {
                m.Translate(MathF.Round(box.X + (box.Width - b.Width) / 2f - b.X), MathF.Round(box.Y + (box.Height - b.Height) / 2f - b.Y));
                path.Transform(m);
            }
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(color);
            g.FillPath(brush, path);
            // A hairline outline gives the thin Fluent strokes the weight of app menu icons.
            using var pen = new Pen(color, 0.6f * dpi / 96f);
            g.DrawPath(pen, path);
            g.SmoothingMode = mode;
        }

        private static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static Color Mix(Color a, Color b, double t) =>
            Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

        private static int ReadDword(string key, string name, int fallback)
        {
            try { using var k = Registry.CurrentUser.OpenSubKey(key); return k?.GetValue(name) is int v ? v : fallback; }
            catch { return fallback; }
        }

        private static bool FontExists(string name)
        {
            using var f = new Font(name, 10f);
            return string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase);
        }
    }
}
