using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Aestoys.Features.Shell;
using Aestoys.Interop;
using Aestoys.Services;
using Forms = System.Windows.Forms;

namespace Aestoys.Features.Tools;

/// <summary>
/// Text Extractor (Win+Shift+T, after PowerToys Text Extractor): the screens freeze, you drag a
/// rectangle, and the text in it goes to the clipboard. Windows OCR reads it (English, and Latin-script
/// languages such as Indonesian; more languages can be added in Windows); Gemini can read it instead,
/// or correct what Windows read. Hold Shift when letting go to get it as one line. Esc, right-click
/// or the hotkey again cancels.
///
/// Every monitor gets its own overlay window showing a frozen copy of that monitor, taken before any
/// overlay exists, so neither the overlay nor the "OCR" badge next to the pointer can end up in the text.
/// </summary>
internal sealed class TextExtractor : IDisposable
{
    private readonly AppSettings _settings;
    private readonly Dispatcher _ui;
    private readonly DispatcherTimer _timeout;
    private readonly List<Overlay> _overlays = new();
    private readonly Indicator _indicator = new();
    private volatile bool _selecting;
    private bool _demo;
    private CancellationTokenSource? _work;

    private TextExtractorSettings S => _settings.Tools.TextExtractor;

    public TextExtractor(AppSettings settings, HotkeyRouter hotkeys, KeyboardHook keyboard)
    {
        _settings = settings;
        _ui = Dispatcher.CurrentDispatcher;
        _timeout = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Normal, (_, _) => Cancel(), _ui) { IsEnabled = false };
        hotkeys.Register(() => S.Hotkey, () => S.Enabled, Toggle);
        keyboard.Add(OnKey);
    }

    private void Toggle()
    {
        if (_selecting) Cancel();
        else Begin();
    }

    public void Begin()
    {
        if (_selecting) return;
        try
        {
            _indicator.Hide();   // never capture our own indicator
            // Freeze a monitor before putting anything of ours on it. The one under the pointer comes
            // first so it reacts at once; an overlay never shows up in another monitor's capture.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Native.GetCursorPos(out var p);
            var at = new Point(p.X, p.Y);
            var bounds = Forms.Screen.AllScreens.Select(s => s.Bounds).ToList();
            var first = bounds.FirstOrDefault(b => b.Contains(at));
            if (first.IsEmpty) first = bounds[0];
            _selecting = true;
            Add(first, Capture(first), at);
            long tFirst = clock.ElapsedMilliseconds;
            foreach (var (b, shot) in bounds.Where(b => b != first).AsParallel().AsOrdered().Select(b => (b, Capture(b))).ToList())
                Add(b, shot, at);
            if (_demo) App.Log($"text extractor demo: first overlay up in {tFirst} ms, all in {clock.ElapsedMilliseconds} ms");
            _timeout.Start();
        }
        catch (Exception e)
        {
            App.Log("text extractor: " + e);
            Close();
        }
    }

    private void Add(Rectangle bounds, Bitmap shot, Point pointer)
    {
        var o = new Overlay(bounds, shot);
        o.Finished += OnFinished;
        o.Canceled += Cancel;
        _overlays.Add(o);
        o.Show();
        o.PointerAt(pointer);
        o.Update();   // paint now: the UI thread is about to be busy capturing the other monitors
    }

    public void Cancel()
    {
        Close();
    }

    private void Close()
    {
        _timeout.Stop();
        _selecting = false;
        foreach (var o in _overlays) { try { o.Close(); o.Dispose(); } catch { } }
        _overlays.Clear();
    }

    private bool OnKey(int vk, bool down, bool alt, bool injected)
    {
        if (!_selecting || injected || vk != 0x1B) return false;   // Esc
        if (down) _ui.BeginInvoke(Cancel);
        return true;
    }

    private static Bitmap Capture(Rectangle r)
    {
        var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            IntPtr dst = g.GetHdc(), screen = Win32.GetDC(IntPtr.Zero);
            try { Win32.BitBlt(dst, 0, 0, r.Width, r.Height, screen, r.Left, r.Top, 0x00CC0020); }   // SRCCOPY (DWM already composes layered windows in; CAPTUREBLT only slows it)
            finally { Win32.ReleaseDC(IntPtr.Zero, screen); g.ReleaseHdc(dst); }
        }
        return bmp;
    }

    // ------------------------------------------------------------------ reading

    private void OnFinished(Overlay o, Rectangle sel, bool singleLine)
    {
        var crop = o.Crop(sel);
        var screen = new Rectangle(o.ScreenBounds.X + sel.X, o.ScreenBounds.Y + sel.Y, sel.Width, sel.Height);
        Close();
        _ = Read(crop, screen, singleLine);
    }

    private async Task Read(Bitmap crop, Rectangle area, bool singleLine)
    {
        _work?.Cancel();
        var cts = _work = new CancellationTokenSource();
        bool demo = _demo;
        var anchor = new Point(area.Right, area.Bottom);
        var sinceShutter = System.Diagnostics.Stopwatch.StartNew();
        if (S.Sounds) Log("shutter", UiSounds.Capture());
        string key = S.Gemini == GeminiOcrMode.Off ? "" : Secret.Unprotect(S.GeminiKey);
        bool gemini = key.Length > 0;
        string model = string.IsNullOrWhiteSpace(S.GeminiModel) ? "gemini-flash-latest" : S.GeminiModel.Trim();
        string note = S.Gemini != GeminiOcrMode.Off && !gemini ? "No Gemini API key set, used Windows OCR" : "";
        bool fellBack = false, finished = false;
        // Busy steps only while this read is the current one and hasn't shown its result yet, so a
        // late update can't bring the spinner back over a result or over the next read.
        void Busy(string text, string detail)
        {
            if (finished || _work != cts || cts.IsCancellationRequested) return;
            _indicator.Show(anchor, text, Indicator.Kind.Busy, detail);
            if (demo) App.Log($"text extractor demo: indicator busy: {text} [{detail}]");
        }
        Busy(gemini ? "Reading with Gemini" : "Reading text", gemini ? model : "");

        string text = "", engine = "Windows OCR";
        try
        {
            string lang = S.Language;
            string? local = null;
            if (!gemini || S.Gemini == GeminiOcrMode.CorrectOcr)
                local = (await Task.Run(() => WindowsOcr.RecognizeAsync(crop, lang))).Text;
            if (gemini)
            {
                try
                {
                    byte[] png = await Task.Run(() => { using var ms = new MemoryStream(); crop.Save(ms, ImageFormat.Png); return ms.ToArray(); });
                    var took = System.Diagnostics.Stopwatch.StartNew();
                    var r = await GeminiOcr.ReadAsync(png, key, model, S.Gemini == GeminiOcrMode.CorrectOcr ? local ?? "" : null, S.GeminiInstructions,
                        (t, d) => _ui.BeginInvoke(() => Busy(t, d)), cts.Token);
                    text = r.Text;
                    engine = r.Model.Equals(model, StringComparison.OrdinalIgnoreCase) ? "Gemini" : "Gemini Flash-Lite";
                    App.Log($"text extractor: read by {r.Model} in {took.ElapsedMilliseconds} ms");
                    if (text == GeminiOcr.Unreadable)
                    {
                        // Gemini says nothing is legible: trust that rather than Windows OCR's guesses.
                        text = "";
                        note = "Gemini couldn't read any text";
                    }
                    else if (string.IsNullOrWhiteSpace(text))
                    {
                        // Nothing back (no text, or the reply was blocked): see what Windows reads.
                        Busy("Reading with Windows OCR", "Gemini returned nothing");
                        local ??= (await Task.Run(() => WindowsOcr.RecognizeAsync(crop, lang))).Text;
                        if (!string.IsNullOrWhiteSpace(local)) { text = local; engine = "Windows OCR"; note = "Windows OCR: Gemini returned nothing"; fellBack = true; }
                    }
                }
                catch (Exception e) when (!cts.IsCancellationRequested)
                {
                    App.Log("text extractor: gemini: " + e.Message);
                    string reason = GeminiOcr.ShortReason(e);
                    note = "Windows OCR: " + reason;
                    fellBack = true;
                    Busy("Reading with Windows OCR", reason);
                    local ??= (await Task.Run(() => WindowsOcr.RecognizeAsync(crop, lang))).Text;
                    text = local;
                }
            }
            else text = local ?? "";
        }
        catch (Exception e)
        {
            if (cts.IsCancellationRequested) { App.Log("text extractor: cancelled"); return; }   // not an error
            App.Log("text extractor: " + e);
            finished = true;
            if (S.Sounds) UiSounds.Nothing();
            _indicator.Show(anchor, "Couldn't read the text", Indicator.Kind.Failed, e.Message);
            return;
        }
        finally { crop.Dispose(); }
        if (cts.IsCancellationRequested) return;
        finished = true;

        if (singleLine) text = Regex.Replace(text, @"\s*\n\s*", " ").Trim();
        // Don't cut the shutter off: a new PlaySound stops the one playing.
        int wait = 140 - (int)sinceShutter.ElapsedMilliseconds;
        if (S.Sounds && wait > 0) await Task.Delay(wait);
        if (string.IsNullOrWhiteSpace(text))
        {
            if (S.Sounds) Log("nothing", UiSounds.Nothing());
            _indicator.Show(anchor, "No text found", Indicator.Kind.Failed, note);
            if (demo) App.Log($"text extractor demo: {area} -> (no text) [{engine}] {note}");
            return;
        }

        // What was read stays out of the log: the demo reads whatever is on screen.
        if (demo) App.Log($"text extractor demo: {area} -> [{engine}] {text.Length} characters, {(text.Length == 0 ? 0 : text.Split('\n').Length)} lines");
        else if (!ClipboardText.SetText(text))
        {
            if (S.Sounds) Log("not copied", UiSounds.Nothing());
            _indicator.Show(anchor, "Couldn't copy", Indicator.Kind.Failed, "The clipboard is in use by another app");
            return;
        }
        if (S.Sounds) Log("done", UiSounds.Done());
        int lines = text.Split('\n').Length;
        string what = lines > 1 ? $"{lines} lines" : text.Length <= 24 ? $"“{text}”" : $"{text.Length} characters";
        int unreadable = engine.StartsWith("Gemini") ? Regex.Matches(text, @"(?i)<null>").Count : 0;
        string detail = note.Length > 0 ? note
            : engine == "Gemini" ? "Read by Gemini"
            : engine == "Gemini Flash-Lite" ? "Read by Flash-Lite, Gemini was busy" : "";
        if (unreadable > 0) detail += (detail.Length > 0 ? " · " : "") + (unreadable == 1 ? "1 part unreadable" : $"{unreadable} parts unreadable");
        var kind = fellBack || unreadable > 0 ? Indicator.Kind.Warning : Indicator.Kind.Done;
        _indicator.Show(anchor, demo ? $"Read {what}" : $"Copied {what}", kind, detail);
        if (demo) App.Log($"text extractor demo: indicator {kind}: {(demo ? "Read" : "Copied")} {what} [{detail}]");
    }

    private void Log(string what, bool played) { if (_demo) App.Log($"text extractor demo: sound {what} played={played}"); }

    /// <summary>
    /// aestoys.exe --demo-ocr: drives the overlay through the same handlers the mouse uses (no
    /// injected input): a drag on each monitor (forwards, backwards, and one running off the top edge
    /// into the next monitor), then a click without dragging and a right-click to cancel. The text goes
    /// to the log, not the clipboard.
    /// </summary>
    public async void Demo()
    {
        if (_selecting || _demo) return;
        _demo = true;
        try
        {
            var screens = Forms.Screen.AllScreens.Select(s => s.Bounds).ToList();
            for (int i = 0; i < screens.Count; i++)
            {
                var b = screens[i];
                Point P(double x, double y) => new((int)(b.Width * x), (int)(b.Height * y));
                var (from, to, name) = (i % 3) switch
                {
                    0 => (P(0.2, 0.2), P(0.8, 0.8), "drag"),
                    1 => (P(0.8, 0.8), P(0.2, 0.2), "backwards drag"),
                    _ => (P(0.3, 0.6), new Point((int)(b.Width * 0.7), -400), "drag off the top edge"),
                };
                await Drag(b, from, to, name);
                await Task.Delay(2200);
            }

            // A click without a drag keeps selecting; a right-click then cancels.
            var first = screens[0];
            Begin();
            var o = _overlays.FirstOrDefault(x => x.ScreenBounds == first);
            if (o is not null)
            {
                var at = new Point(first.Width / 2, first.Height / 2);
                o.Script(Overlay.Input.Down, Forms.MouseButtons.Left, at);
                o.Script(Overlay.Input.Up, Forms.MouseButtons.Left, at);
                App.Log($"text extractor demo: click without drag -> still selecting={_selecting}");
                await Task.Delay(400);
                o.Script(Overlay.Input.Down, Forms.MouseButtons.Right, at);
                if (!o.IsDisposed) o.Script(Overlay.Input.Up, Forms.MouseButtons.Right, at);   // a right-click cancels on its release
                App.Log($"text extractor demo: right-click -> selecting={_selecting}, overlays={_overlays.Count}");
            }
        }
        catch (Exception e) { App.Log("text extractor demo: " + e); }
        finally { _demo = false; }
    }

    private async Task Drag(Rectangle screen, Point from, Point to, string name)
    {
        Begin();
        var o = _overlays.FirstOrDefault(x => x.ScreenBounds == screen);
        if (o is null) { App.Log("text extractor demo: no overlay for " + screen); return; }
        var paints = new List<double> { o.Script(Overlay.Input.Down, Forms.MouseButtons.Left, from) };
        const int steps = 20;
        for (int k = 1; k <= steps; k++)
        {
            await Task.Delay(16);
            var p = new Point(from.X + (to.X - from.X) * k / steps, from.Y + (to.Y - from.Y) * k / steps);
            paints.Add(o.Script(Overlay.Input.Move, Forms.MouseButtons.None, p));
        }
        await Task.Delay(300);
        App.Log($"text extractor demo: {name} on {screen.Width}x{screen.Height}: paint per move avg {paints.Average():0.0} ms, max {paints.Max():0.0} ms");
        o.Script(Overlay.Input.Up, Forms.MouseButtons.Left, to);
    }

    public void Dispose()
    {
        Close();
        _indicator.Dispose();
    }

    // ------------------------------------------------------------------ overlay (one per monitor)

    private sealed class Overlay : Forms.Form
    {
        private const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8;
        private const int WM_DPICHANGED = 0x02E0, WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;

        public event Action<Overlay, Rectangle, bool>? Finished;
        public event Action? Canceled;
        public Rectangle ScreenBounds { get; }

        private readonly Bitmap _shot;          // the frozen screen
        private readonly Bitmap _dim;           // the same, darkened
        private Point _start;
        private Rectangle _sel;                 // selection, client pixels
        private bool _dragging;
        private Point _pointer = new(-10000, -10000);
        private Rectangle _badgeRect, _labelRect;

        public Overlay(Rectangle bounds, Bitmap shot)
        {
            ScreenBounds = bounds;
            _shot = shot;
            _dim = Darken(shot);
            FormBorderStyle = Forms.FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = Forms.FormStartPosition.Manual;
            AutoScaleMode = Forms.AutoScaleMode.None;
            DoubleBuffered = true;
            Cursor = Forms.Cursors.Cross;
            Text = "aestoys text extractor";
            Bounds = bounds;
        }

        /// <summary>A copy at about 53 % brightness (a byte-wise pass; far quicker than GDI+ blending).</summary>
        private static Bitmap Darken(Bitmap src)
        {
            var dst = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppPArgb);
            var rect = new Rectangle(0, 0, src.Width, src.Height);
            var a = src.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            var b = dst.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                int stride = a.Stride, rows = src.Height;
                IntPtr sp = a.Scan0, dp = b.Scan0;
                System.Threading.Tasks.Parallel.For(0, Environment.ProcessorCount, part =>
                {
                    int from = rows * part / Environment.ProcessorCount, to = rows * (part + 1) / Environment.ProcessorCount;
                    var line = new byte[stride];
                    for (int y = from; y < to; y++)
                    {
                        Marshal.Copy(sp + y * stride, line, 0, stride);
                        for (int i = 0; i < stride; i += 4)
                        {
                            line[i] = (byte)(line[i] * 136 >> 8);
                            line[i + 1] = (byte)(line[i + 1] * 136 >> 8);
                            line[i + 2] = (byte)(line[i + 2] * 136 >> 8);
                            line[i + 3] = 255;
                        }
                        Marshal.Copy(line, 0, dp + y * stride, stride);
                    }
                });
            }
            finally { src.UnlockBits(a); dst.UnlockBits(b); }
            return dst;
        }

        // Created right on its monitor at its final size, so it starts with that monitor's DPI.
        protected override Forms.CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
                cp.X = ScreenBounds.X; cp.Y = ScreenBounds.Y; cp.Width = ScreenBounds.Width; cp.Height = ScreenBounds.Height;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        private float Scale => DeviceDpi / 96f;

        protected override void WndProc(ref Forms.Message m)
        {
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
            if (m.Msg == WM_DPICHANGED)
            {
                // Keep covering exactly this monitor; don't take Windows' rescaled size.
                Native.SetWindowPos(Handle, IntPtr.Zero, ScreenBounds.X, ScreenBounds.Y, ScreenBounds.Width, ScreenBounds.Height, 0x0004 | 0x0010);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        public Bitmap Crop(Rectangle r) => _shot.Clone(Rectangle.Intersect(r, new Rectangle(Point.Empty, _shot.Size)), PixelFormat.Format32bppPArgb);

        /// <summary>Where the pointer is now (screen pixels); shows the badge on the monitor it's on.</summary>
        public void PointerAt(Point screen)
        {
            var p = new Point(screen.X - ScreenBounds.X, screen.Y - ScreenBounds.Y);
            MovePointer(ClientRectangle.Contains(p) ? p : new Point(-10000, -10000));
        }

        private bool _scripted;   // demo: only scripted input, the real mouse is ignored

        public enum Input { Down, Move, Up }

        /// <summary>Demo: feeds the same handlers the mouse uses, then paints at once. Returns the paint time in ms.</summary>
        public double Script(Input kind, Forms.MouseButtons button, Point client)
        {
            _scripted = true;
            if (kind == Input.Down) Down(button, client);
            else if (kind == Input.Move) Move(client);
            else Up(button);
            if (IsDisposed) return 0;
            var t = System.Diagnostics.Stopwatch.StartNew();
            Update();
            return t.Elapsed.TotalMilliseconds;
        }

        protected override void OnMouseDown(Forms.MouseEventArgs e) { if (!_scripted) Down(e.Button, e.Location); }
        protected override void OnMouseMove(Forms.MouseEventArgs e) { if (!_scripted) Move(e.Location); }
        protected override void OnMouseUp(Forms.MouseEventArgs e) { if (!_scripted) Up(e.Button); }
        protected override void OnMouseLeave(EventArgs e) { if (!_scripted) MovePointer(new Point(-10000, -10000)); }

        private void Down(Forms.MouseButtons button, Point at)
        {
            if (button != Forms.MouseButtons.Left) return;   // right cancels on release (below), so its release can't reach the app underneath
            _dragging = true;
            _start = at;
            var old = Dirty();
            _sel = new Rectangle(at, Size.Empty);
            _pointer = at;
            Repaint(old);
        }

        private void Move(Point at)
        {
            // While dragging the mouse is captured, so points past this monitor's edge arrive here:
            // the selection stops at the edge.
            var p = new Point(Math.Clamp(at.X, 0, Width - 1), Math.Clamp(at.Y, 0, Height - 1));
            if (!_dragging) { MovePointer(p); return; }
            var old = Dirty();
            _sel = Rectangle.FromLTRB(Math.Min(_start.X, p.X), Math.Min(_start.Y, p.Y), Math.Max(_start.X, p.X) + 1, Math.Max(_start.Y, p.Y) + 1);
            _pointer = p;
            Repaint(old);
        }

        private void Up(Forms.MouseButtons button)
        {
            if (button == Forms.MouseButtons.Right) { Canceled?.Invoke(); return; }
            if (button != Forms.MouseButtons.Left || !_dragging) return;
            _dragging = false;
            if (_sel.Width < 4 || _sel.Height < 4) { var old = Dirty(); _sel = Rectangle.Empty; Repaint(old); return; }   // a click: keep selecting
            bool shift = (Native.GetAsyncKeyState(0x10) & 0x8000) != 0;   // physical state: the overlay never has keyboard focus
            Finished?.Invoke(this, _sel, shift);
        }

        private void MovePointer(Point p)
        {
            if (p == _pointer) return;
            var old = Dirty();
            _pointer = p;
            Repaint(old);
        }

        /// <summary>Everything that changes when the selection or pointer moves.</summary>
        private Rectangle Dirty()
        {
            int pad = (int)(4 * Scale);
            var r = _sel.IsEmpty ? Rectangle.Empty : Rectangle.Inflate(_sel, pad, pad);
            if (!_badgeRect.IsEmpty) r = r.IsEmpty ? _badgeRect : Rectangle.Union(r, _badgeRect);
            if (!_labelRect.IsEmpty) r = r.IsEmpty ? _labelRect : Rectangle.Union(r, _labelRect);
            return r;
        }

        private void Repaint(Rectangle old)
        {
            Layout_();
            var now = Dirty();
            if (!old.IsEmpty) Invalidate(Rectangle.Inflate(old, 2, 2));
            if (!now.IsEmpty) Invalidate(Rectangle.Inflate(now, 2, 2));
        }

        private Font? _font, _small;
        private int _fontDpi;

        private void Fonts()
        {
            if (_fontDpi == DeviceDpi && _font is not null) return;
            _font?.Dispose(); _small?.Dispose();
            // Sized in pixels: point sizes would follow the system DPI, not this monitor's.
            _font = new Font("Segoe UI Semibold", 11f * Scale, GraphicsUnit.Pixel);
            _small = new Font("Segoe UI", 11f * Scale, GraphicsUnit.Pixel);
            _fontDpi = DeviceDpi;
        }

        /// <summary>Places the "OCR" badge at the pointer's bottom right and the size label under the selection.</summary>
        private void Layout_()
        {
            Fonts();
            if (_pointer.X < -1000) _badgeRect = Rectangle.Empty;
            else
            {
                var size = Forms.TextRenderer.MeasureText("OCR", _font, Size.Empty, Forms.TextFormatFlags.NoPadding);
                int w = size.Width + (int)(34 * Scale), h = (int)(22 * Scale);
                int x = _pointer.X + (int)(12 * Scale), y = _pointer.Y + (int)(14 * Scale);
                if (x + w > Width) x = _pointer.X - (int)(10 * Scale) - w;   // keep it on this monitor
                if (y + h > Height) y = _pointer.Y - (int)(10 * Scale) - h;
                _badgeRect = new Rectangle(x, y, w, h);
            }
            if (_sel.Width < 4 || _sel.Height < 4) _labelRect = Rectangle.Empty;
            else
            {
                string label = $"{_sel.Width} × {_sel.Height}";
                var size = Forms.TextRenderer.MeasureText(label, _small, Size.Empty, Forms.TextFormatFlags.NoPadding);
                int w = size.Width + (int)(14 * Scale), h = (int)(20 * Scale);
                int x = _sel.X, y = _sel.Y - h - (int)(6 * Scale);
                if (y < 0) y = _sel.Bottom + (int)(6 * Scale);
                if (y + h > Height) y = _sel.Y + (int)(6 * Scale);
                _labelRect = new Rectangle(Math.Clamp(x, 0, Math.Max(0, Width - w)), y, w, h);
            }
        }

        protected override void OnPaintBackground(Forms.PaintEventArgs e) { }

        protected override void OnPaint(Forms.PaintEventArgs e)
        {
            var g = e.Graphics;
            var clip = e.ClipRectangle;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImage(_dim, clip, clip, GraphicsUnit.Pixel);
            var bright = Rectangle.Intersect(_sel, clip);
            if (!bright.IsEmpty) g.DrawImage(_shot, bright, bright, GraphicsUnit.Pixel);
            g.CompositingMode = CompositingMode.SourceOver;

            if (_sel.Width >= 1 && _sel.Height >= 1)
            {
                using var pen = new Pen(Color.FromArgb(235, 255, 255, 255), Math.Max(1, (int)Scale));
                pen.Alignment = PenAlignment.Inset;
                g.DrawRectangle(pen, _sel.X, _sel.Y, _sel.Width - 1, _sel.Height - 1);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            if (!_labelRect.IsEmpty && _labelRect.IntersectsWith(clip))
                Pill(g, _labelRect, Color.FromArgb(225, 32, 32, 32), Color.FromArgb(60, 255, 255, 255), $"{_sel.Width} × {_sel.Height}", _small!, Color.FromArgb(230, 230, 230));
            if (!_badgeRect.IsEmpty && _badgeRect.IntersectsWith(clip))
                Pill(g, _badgeRect, Indicator.Accent(), Color.FromArgb(90, 255, 255, 255), "OCR", _font!, Color.White, glyph: true);
        }

        private void Pill(Graphics g, Rectangle r, Color fill, Color border, string text, Font font, Color fore, bool glyph = false)
        {
            using var path = Indicator.RoundRect(r, r.Height / 2f);
            using (var b = new SolidBrush(fill)) g.FillPath(b, path);
            using (var p = new Pen(border, Math.Max(1f, Scale * 0.75f))) g.DrawPath(p, path);
            var textRect = r;
            if (glyph)
            {
                // A small "text" glyph in front of the label.
                using var gf = new Font(Indicator.IconFont, 10f * Scale, GraphicsUnit.Pixel);
                int gx = r.X + (int)(8 * Scale);
                Forms.TextRenderer.DrawText(g, "", gf, new Rectangle(gx, r.Y, (int)(14 * Scale), r.Height), fore, Forms.TextFormatFlags.VerticalCenter | Forms.TextFormatFlags.HorizontalCenter | Forms.TextFormatFlags.NoPadding);
                textRect = Rectangle.FromLTRB(gx + (int)(14 * Scale), r.Y, r.Right - (int)(6 * Scale), r.Bottom);
            }
            Forms.TextRenderer.DrawText(g, text, font, textRect, fore,
                Forms.TextFormatFlags.HorizontalCenter | Forms.TextFormatFlags.VerticalCenter | Forms.TextFormatFlags.SingleLine | Forms.TextFormatFlags.NoPadding | Forms.TextFormatFlags.NoClipping);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _shot.Dispose(); _dim.Dispose(); _font?.Dispose(); _small?.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // ------------------------------------------------------------------ indicator

    /// <summary>
    /// The small pill next to the selected area: "Reading text" with a spinner while it works, then
    /// the result for a moment. Click-through, never takes focus, sized for the monitor it's on.
    /// </summary>
    private sealed class Indicator : IDisposable
    {
        public enum Kind { Busy, Done, Warning, Failed }

        public static readonly string IconFont = FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
        private LayeredWindow? _window;
        private readonly DispatcherTimer _spin, _hide;
        private Point _anchor;
        private string _text = "", _detail = "";
        private Kind _kind;
        private int _frame;
        /// <summary>Time since the spinner first came up; it keeps running while the busy text changes.</summary>
        private readonly System.Diagnostics.Stopwatch _busyFor = new();

        public Indicator()
        {
            _spin = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Render, (_, _) => { _frame++; Draw(); }, Dispatcher.CurrentDispatcher) { IsEnabled = false };
            _hide = new DispatcherTimer(TimeSpan.FromMilliseconds(1800), DispatcherPriority.Normal, (_, _) => Hide(), Dispatcher.CurrentDispatcher) { IsEnabled = false };
        }

        public void Show(Point anchor, string text, Kind kind, string detail = "")
        {
            if (kind == Kind.Busy && (_kind != Kind.Busy || !_spin.IsEnabled || _anchor != anchor)) _busyFor.Restart();
            _anchor = anchor; _text = text; _kind = kind; _detail = detail ?? "";
            _window ??= new LayeredWindow(clickThrough: true);
            _hide.Stop();
            if (kind == Kind.Busy) _spin.Start();
            else
            {
                _spin.Stop(); _busyFor.Reset();
                // Warnings and failures stay up long enough to read why.
                _hide.Interval = TimeSpan.FromMilliseconds(kind is Kind.Warning or Kind.Failed ? 4500 : _detail.Length > 0 ? 2600 : 1600);
                _hide.Start();
            }
            Draw();
        }

        public void Hide()
        {
            _spin.Stop(); _hide.Stop();
            _window?.Hide();
        }

        public static Color Accent()
        {
            int abgr = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int v ? v : unchecked((int)0xFFD77800);
            return Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
        }

        private void Draw()
        {
            if (_window is null) return;
            var mon = Native.MonitorFromPoint(new Native.POINT { X = _anchor.X, Y = _anchor.Y }, 2);
            float s = Native.GetDpiForMonitor(mon, 0, out uint dpi, out _) == 0 ? dpi / 96f : 1f;
            using var font = new Font("Segoe UI Semibold", 12f * s, GraphicsUnit.Pixel);
            using var small = new Font("Segoe UI", 11f * s, GraphicsUnit.Pixel);
            using var icon = new Font(IconFont, 13f * s, GraphicsUnit.Pixel);
            var flags = Forms.TextFormatFlags.NoPadding | Forms.TextFormatFlags.SingleLine;
            // Busy for a while: count the seconds on the detail line. The width is measured with the
            // widest count it can show (digits are all the same width), so the pill doesn't jiggle.
            string detail = _detail, widest = _detail;
            if (_kind == Kind.Busy && _detail.Length > 0)
            {
                int secs = (int)_busyFor.Elapsed.TotalSeconds;
                if (secs >= 3) detail = $"{_detail} · {secs} s";
                widest = $"{_detail} · {(secs >= 100 ? "000" : "00")} s";
            }
            var ts = Forms.TextRenderer.MeasureText(_text, font, Size.Empty, flags);
            var ds = widest.Length > 0 ? Forms.TextRenderer.MeasureText(widest, small, Size.Empty, flags) : Size.Empty;
            int pad = (int)(14 * s), iconW = (int)(18 * s), gap = (int)(9 * s);
            int h = (int)((detail.Length > 0 ? 50 : 36) * s);
            int w = pad + iconW + gap + Math.Max(ts.Width, ds.Width) + pad;
            int shadow = (int)(8 * s);

            using var bmp = new Bitmap(w + 2 * shadow, h + 2 * shadow, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var r = new Rectangle(shadow, shadow, w, h);
                for (int i = shadow; i > 0; i -= Math.Max(1, shadow / 4))   // soft shadow
                {
                    using var sp = RoundRect(Rectangle.Inflate(r, i / 2, i / 2) with { Y = r.Y + i / 3 - i / 2 }, h / 2f + i / 2f);
                    using var sb = new SolidBrush(Color.FromArgb(10, 0, 0, 0));
                    g.FillPath(sb, sp);
                }
                using (var path = RoundRect(r, Math.Min(h / 2f, 14 * s)))
                {
                    using var fill = new SolidBrush(Color.FromArgb(245, 36, 36, 36));
                    g.FillPath(fill, path);
                    using var border = new Pen(Color.FromArgb(70, 255, 255, 255), Math.Max(1f, s * 0.75f));
                    g.DrawPath(border, path);
                }

                var accent = Accent();
                var iconRect = new RectangleF(r.X + pad, r.Y + (h - iconW) / 2f, iconW, iconW);
                if (_kind == Kind.Busy)
                {
                    using var track = new Pen(Color.FromArgb(60, 255, 255, 255), 2.2f * s);
                    using var arc = new Pen(Lighten(accent), 2.2f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    var ar = RectangleF.Inflate(iconRect, -2 * s, -2 * s);
                    g.DrawEllipse(track, ar);
                    g.DrawArc(arc, ar, _frame * 14 % 360, 100);
                }
                else
                {
                    var color = _kind switch { Kind.Done => Lighten(accent), Kind.Warning => Color.FromArgb(255, 205, 95), _ => Color.FromArgb(255, 160, 150) };
                    using var b = new SolidBrush(color);
                    using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    // Check mark; warning triangle when it fell back or parts were unreadable; X when nothing was read.
                    g.DrawString(_kind switch { Kind.Done => "", Kind.Warning => "", _ => "" }, icon, b, iconRect, sf);
                }

                int tx = r.X + pad + iconW + gap;
                using var fore = new SolidBrush(Color.FromArgb(245, 245, 245));
                using var dim = new SolidBrush(Color.FromArgb(175, 175, 175));
                if (detail.Length > 0)
                {
                    g.DrawString(_text, font, fore, tx, r.Y + h * 0.17f);
                    g.DrawString(detail, small, dim, tx, r.Y + h * 0.52f);
                }
                else
                {
                    using var sf = new StringFormat { LineAlignment = StringAlignment.Center };
                    g.DrawString(_text, font, fore, new RectangleF(tx, r.Y, w, h), sf);
                }
            }

            // Just below and left of the selection's bottom-right corner, kept on that monitor.
            var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            Native.GetMonitorInfo(mon, ref mi);
            var work = mi.rcWork;
            int x = _anchor.X - bmp.Width + shadow, y = _anchor.Y + (int)(4 * s);
            if (y + bmp.Height > work.Bottom) y = _anchor.Y - bmp.Height - (int)(4 * s);
            x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - bmp.Width));
            y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - bmp.Height));
            _window.Update(bmp, x, y);
        }

        private static Color Lighten(Color c) => Color.FromArgb((c.R + 255) / 2, (c.G + 255) / 2, (c.B + 255) / 2);

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static bool FontExists(string name)
        {
            using var f = new Font(name, 10f);
            return string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            Hide();
            _window?.Dispose();
        }
    }
}
