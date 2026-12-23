using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using Aestoys.Interop;
using Aestoys.Services;

namespace Aestoys.Features.Clipboard;

/// <summary>
/// Clipboard history (replaces Ditto). Every copy is saved with the formats Ditto saves by
/// default (text, Unicode text, rich text, HTML, images as DIB and PNG, file lists), exact bytes.
/// Win+V opens the quick paste list; picking a clip puts all its formats back on the clipboard and
/// pastes into the window that was active. Copies marked as private by the source app (password
/// managers set "ExcludeClipboardContentFromMonitorProcessing" or "CanIncludeInClipboardHistory"
/// = 0) are not recorded, and neither are aestoys' own clipboard writes.
/// </summary>
internal sealed class ClipboardHistory : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr mem);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClipboardFormatName(uint format, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr mem);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr mem);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr mem);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr mem);

    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const uint CF_TEXT = 1, CF_DIB = 8, CF_UNICODETEXT = 13, CF_HDROP = 15, GMEM_MOVEABLE = 2;
    private const int MaxFormatBytes = 64 << 20;

    private static readonly Dictionary<uint, string> Standard = new() { [CF_TEXT] = "CF_TEXT", [CF_DIB] = "CF_DIB", [CF_UNICODETEXT] = "CF_UNICODETEXT", [CF_HDROP] = "CF_HDROP" };
    private static readonly string[] Registered = { "Rich Text Format", "HTML Format", "PNG" };

    private readonly AppSettings _settings;
    private readonly MessageWindow _window;

    /// <summary>
    /// Plain Win32 message-only window for WM_CLIPBOARDUPDATE. Not a WPF HwndSource: that gets a WPF
    /// render target, and drawing it starts WPF's GPU renderer (~90 MB with the graphics driver).
    /// </summary>
    private sealed class MessageWindow : System.Windows.Forms.NativeWindow, IDisposable
    {
        private readonly Func<int, bool> _handler;
        public MessageWindow(Func<int, bool> handler)
        {
            _handler = handler;
            CreateHandle(new System.Windows.Forms.CreateParams { Caption = "aestoys clipboard", Parent = new IntPtr(-3) /* HWND_MESSAGE */ });
        }
        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (_handler(m.Msg)) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }
        public void Dispose() => DestroyHandle();
    }
    private readonly uint _excludeMonitor = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private readonly uint _viewerIgnore = RegisterClipboardFormat("Clipboard Viewer Ignore");
    private readonly uint _canInclude = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    private uint _ownSequence;
    private QuickPasteWindow? _quick;

    public ClipboardStore Store { get; }

    private ClipboardSettings S => _settings.Tools.Clipboard;

    public ClipboardHistory(AppSettings settings, HotkeyRouter hotkeys)
    {
        _settings = settings;
        Store = new ClipboardStore(ClipboardStore.DefaultPath);
        Store.PackOldBitmapsInBackground();
        _window = new MessageWindow(OnMessage);
        hotkeys.Register(() => S.Hotkey, () => S.Enabled, Show);
        ApplySettings();
    }

    private bool _listening;

    public void ApplySettings()
    {
        if (S.Enabled && !_listening) _listening = AddClipboardFormatListener(_window.Handle);
        else if (!S.Enabled && _listening) { RemoveClipboardFormatListener(_window.Handle); _listening = false; }
    }

    private bool OnMessage(int msg)
    {
        if (msg != WM_CLIPBOARDUPDATE) return false;
        _captureTries = 0;
        TryCapture();
        return true;
    }

    private void TryCapture()
    {
        _captureAgain?.Stop();
        try { Capture(); } catch (Exception e) { App.Log("clipboard: " + e.Message); }
    }

    private System.Windows.Threading.DispatcherTimer? _captureAgain;
    private int _captureTries;

    /// <summary>Another app holds the clipboard: try again a little later, or the copy would be missing from the history.</summary>
    private void CaptureLater()
    {
        if (++_captureTries > 4) { App.Log("clipboard: a copy wasn't saved, another app kept the clipboard"); return; }
        _captureAgain ??= new(TimeSpan.FromMilliseconds(250), System.Windows.Threading.DispatcherPriority.Background, (_, _) => TryCapture(), System.Windows.Threading.Dispatcher.CurrentDispatcher);
        _captureAgain.Stop();
        _captureAgain.Start();
    }

    // ------------------------------------------------------------------ recording

    private void Capture()
    {
        if (!S.Enabled) return;
        if (GetClipboardSequenceNumber() == _ownSequence) return;
        if (!Open()) { CaptureLater(); return; }
        List<ClipFormat> formats;
        try
        {
            if (IsClipboardFormatAvailable(_excludeMonitor) || IsClipboardFormatAvailable(_viewerIgnore)) return;
            if (IsClipboardFormatAvailable(_canInclude) && Read(_canInclude) is { Length: >= 4 } inc && BitConverter.ToInt32(inc, 0) == 0) return;

            formats = new List<ClipFormat>();
            // Ditto's order: the first format is what dedupe compares.
            foreach (uint f in new[] { CF_UNICODETEXT, CF_TEXT })
                if (IsClipboardFormatAvailable(f) && Read(f) is { } b) formats.Add(new ClipFormat(Standard[f], b));
            foreach (var name in Registered)
            {
                uint id = RegisterClipboardFormat(name);
                if (IsClipboardFormatAvailable(id) && Read(id) is { } b) formats.Add(new ClipFormat(name, b));
            }
            if (IsClipboardFormatAvailable(CF_HDROP) && Read(CF_HDROP) is { } drop) formats.Add(new ClipFormat("CF_HDROP", drop));
            // CF_DIB is also synthesised by Windows from CF_BITMAP, so screenshots are caught too.
            if (IsClipboardFormatAvailable(CF_DIB) && Read(CF_DIB) is { } dib) formats.Add(new ClipFormat("CF_DIB", dib));
        }
        finally { CloseClipboard(); }

        if (formats.Count == 0) return;
        string text = Describe(formats);
        int max = S.MaxEntries;
        // One after another, so two quick copies can't be saved (and listed) in the wrong order.
        _saving = _saving.ContinueWith(_ =>
        {
            try { Store.Add(text, formats, max); var quick = _quick; quick?.Dispatcher.BeginInvoke(() => quick.ReloadIfVisible()); }
            catch (Exception e) { App.Log("clipboard save: " + e.Message); }
        }, TaskScheduler.Default);
    }

    private Task _saving = Task.CompletedTask;

    /// <param name="owner">Must be a window when writing: with no owner, EmptyClipboard works but
    /// every SetClipboardData fails, which would wipe the clipboard.</param>
    private static bool Open(IntPtr owner = default)
    {
        for (int i = 0; i < 10; i++)
        {
            if (OpenClipboard(owner)) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    private static byte[]? Read(uint format)
    {
        IntPtr h = GetClipboardData(format);
        if (h == IntPtr.Zero) return null;
        long size = (long)GlobalSize(h).ToUInt64();
        if (size <= 0 || size > MaxFormatBytes) return null;
        IntPtr p = GlobalLock(h);
        if (p == IntPtr.Zero) return null;
        try
        {
            var b = new byte[size];
            Marshal.Copy(p, b, 0, (int)size);
            return b;
        }
        finally { GlobalUnlock(h); }
    }

    [DllImport("kernel32.dll")] private static extern uint GetACP();

    /// <summary>The Windows ANSI code page (Encoding.Default is UTF-8 on .NET, which garbles CF_TEXT).</summary>
    private static readonly Encoding Ansi = CreateAnsi();

    private static Encoding CreateAnsi()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); return Encoding.GetEncoding((int)GetACP()); }
        catch { return Encoding.Latin1; }
    }

    /// <summary>The text Ditto shows and searches: the text itself, the file paths, or the format name.</summary>
    internal static string Describe(IReadOnlyList<ClipFormat> formats)
    {
        if (formats.FirstOrDefault(f => f.Name == "CF_UNICODETEXT") is { } u)
            return UntilNull(Encoding.Unicode.GetString(u.Data));
        if (formats.FirstOrDefault(f => f.Name == "CF_HDROP") is { } d)
            return string.Join(Environment.NewLine, Files(d.Data));
        if (formats.FirstOrDefault(f => f.Name == "CF_TEXT") is { } t)
            return UntilNull(Ansi.GetString(t.Data));
        return formats.Count > 0 ? formats[0].Name : "";
    }

    /// <summary>Clipboard text ends at the first null; what follows is whatever was in the app's memory.</summary>
    private static string UntilNull(string s) => s.IndexOf('\0') is >= 0 and var end ? s[..end] : s;

    private static bool HasText(IReadOnlyList<ClipFormat> formats) => formats.Any(f => f.Name is "CF_UNICODETEXT" or "CF_TEXT" or "CF_HDROP");

    /// <summary>Paths in a DROPFILES block.</summary>
    internal static List<string> Files(byte[] dropfiles)
    {
        var list = new List<string>();
        if (dropfiles.Length < 20) return list;
        int offset = BitConverter.ToInt32(dropfiles, 0);
        bool wide = BitConverter.ToInt32(dropfiles, 16) != 0;
        var enc = wide ? Encoding.Unicode : Ansi;
        string all = enc.GetString(dropfiles, offset, dropfiles.Length - offset);
        foreach (var s in all.Split('\0')) if (s.Length > 0) list.Add(s);
        return list;
    }

    // ------------------------------------------------------------------ pasting

    public void Show()
    {
        if (_quick is null)
        {
            _quick = new QuickPasteWindow(this, _settings);
            _quick.Closed += (_, _) => _quick = null;
        }
        _quick.Open(Native.GetForegroundWindow());
    }

    /// <summary>Puts a clip back on the clipboard (all formats, or just its text) and pastes it into <paramref name="target"/>.</summary>
    public void Paste(long id, bool plainText, IntPtr target)
    {
        var formats = Store.Formats(id);
        if (formats.Count == 0) { App.Log($"clipboard: clip {id} has no data to paste"); return; }
        if (plainText && !HasText(formats)) plainText = false;   // an image has no plain text: paste it as it is
        if (plainText)
        {
            string text = Describe(formats);
            formats = new List<ClipFormat> { new("CF_UNICODETEXT", Encoding.Unicode.GetBytes(text + "\0")) };
        }
        if (!SetClipboard(formats)) { App.Log("clipboard: couldn't open the clipboard to paste"); return; }
        if (!plainText) Store.MoveToTop(id);

        if (target != IntPtr.Zero && Native.IsWindow(target))
        {
            Win32.AllowSetForegroundWindow(-1);
            Native.SetForegroundWindow(target);
        }
        // Give the target a moment to take focus, then Ctrl+V (tagged so our own hooks ignore it).
        // Release any modifier still held (Shift from Shift+Enter, Win/Alt) so the app sees plain Ctrl+V,
        // not Ctrl+Shift+V, which means something else in many apps.
        Task.Delay(60).ContinueWith(_ =>
        {
            // Not into some other window, if the target didn't come back to the front (the clip is on the clipboard).
            for (int i = 0; target != IntPtr.Zero && !InFront(target); i++)
            {
                if (i == 10) { App.Log("clipboard: not pasted, the window to paste into isn't in front"); return; }
                Thread.Sleep(30);
            }
            var keys = new List<(ushort, bool)>();
            foreach (ushort vk in new ushort[] { 0xA0, 0xA1, 0xA4, 0xA5, Native.VK_LWIN, Native.VK_RWIN })   // L/R Shift, L/R Alt, Win
                if ((Native.GetAsyncKeyState(vk) & 0x8000) != 0) keys.Add((vk, true));
            if (keys.Any(k => k.Item1 is 0xA4 or 0xA5 or Native.VK_LWIN or Native.VK_RWIN)) keys.Insert(0, (Native.VK_DUMMY, false)); // keep Start/menus from opening
            if (keys.Count > 0 && keys[0].Item1 == Native.VK_DUMMY) keys.Add((Native.VK_DUMMY, true));
            keys.AddRange(new (ushort, bool)[] { (Native.VK_CONTROL, false), (0x56, false), (0x56, true), (Native.VK_CONTROL, true) });
            Native.SendKeys(keys.ToArray());
        });
    }

    /// <summary>Whether the window, or another of its app's (a dialog of it), has the focus.</summary>
    private static bool InFront(IntPtr target)
    {
        IntPtr fg = Native.GetForegroundWindow();
        if (fg == target) return true;
        if (fg == IntPtr.Zero || Native.GetWindowThreadProcessId(target, out uint app) == 0) return false;
        Native.GetWindowThreadProcessId(fg, out uint front);
        return front == app;
    }

    private bool SetClipboard(IReadOnlyList<ClipFormat> formats)
    {
        if (!Open(_window.Handle)) return false;
        int set = 0;
        try
        {
            EmptyClipboard();
            foreach (var f in formats)
            {
                uint id = Standard.FirstOrDefault(kv => kv.Value == f.Name).Key;
                if (id == 0) id = RegisterClipboardFormat(f.Name);
                IntPtr mem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)Math.Max(1, f.Data.Length));
                if (mem == IntPtr.Zero) continue;
                IntPtr p = GlobalLock(mem);
                if (p == IntPtr.Zero) { GlobalFree(mem); continue; }
                Marshal.Copy(f.Data, 0, p, f.Data.Length);
                GlobalUnlock(mem);
                if (SetClipboardData(id, mem) == IntPtr.Zero) GlobalFree(mem);   // on success the clipboard owns it
                else set++;
            }
        }
        finally
        {
            CloseClipboard();
            _ownSequence = GetClipboardSequenceNumber();
        }
        return set > 0;
    }

    public void Dispose()
    {
        if (_listening) RemoveClipboardFormatListener(_window.Handle);
        _captureAgain?.Stop();
        _quick?.CloseForGood();
        _window.Dispose();
        try { _saving.Wait(2000); } catch { }   // a copy made just before exiting
        Store.Dispose();
    }
}
