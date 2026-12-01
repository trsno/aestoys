using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Aestoys.Interop;

namespace Aestoys.Features.Tools;

/// <summary>
/// Experimental: a one-row File Explorer header (back/forward/up/refresh, then the command bar;
/// no tabs, address bar or search). Explorer's header is WinUI 3, so the work happens inside
/// explorer.exe: explorer-compact.exe (Native\ExplorerCompact) attaches explorer_compact_tap.dll
/// through Windows' XAML Diagnostics API, once per Explorer window. The DLL changes the header's
/// XAML properties from rules.txt and shrinks the header with a hook whose address comes from
/// Microsoft's public symbols for Windows.UI.FileExplorer.dll.
///
/// aestoys switches the layout by writing "1"/"0" to <see cref="DataDir"/>\enabled; the DLL watches
/// that file and applies or undoes the layout live. The DLL can't be unloaded from Explorer, so
/// "off" (also written when aestoys quits) leaves it attached but inert.
/// </summary>
internal sealed class CompactExplorer : IDisposable
{
    public static string DataDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "aestoys", "ExplorerCompact");
    public static string RulesPath => Path.Combine(DataDir, "rules.txt");
    private static string Injector => Path.Combine(AppContext.BaseDirectory, "explorer-compact.exe");

    /// <summary>A new Explorer window gets its XAML a moment after it shows; try soon and twice more later.
    /// (Windows of a process the add-on is already in are attached from inside Explorer, at once.)</summary>
    private static readonly TimeSpan[] Attempts = { TimeSpan.FromSeconds(0.3), TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(4) };

    private readonly Win32.WinEventProc _proc;
    private IntPtr _hook;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    /// <summary>Explorer processes to attach to, and when.</summary>
    private readonly List<(uint Pid, DateTime Due)> _queue = new();
    private bool _running;

    private const uint EVENT_OBJECT_CREATE = 0x8000, GA_ROOT = 2;
    private readonly Win32.WinEventProc _createProc;
    private IntPtr _createHook;
    /// <summary>Explorer processes the add-on is in (or being put in right now).</summary>
    private readonly HashSet<uint> _attached = new();

    public CompactExplorer()
    {
        _proc = OnWinEvent;
        _createProc = OnCreated;
        _timer.Tick += (_, _) => Flush();
    }

    public void Apply(bool enabled)
    {
        if (enabled == _running) return;
        _running = enabled;
        Directory.CreateDirectory(DataDir);
        if (!File.Exists(RulesPath))
        {
            string shipped = Path.Combine(AppContext.BaseDirectory, "explorer-compact-rules.txt");
            if (File.Exists(shipped)) File.Copy(shipped, RulesPath);
        }
        WriteEnabled(enabled);
        if (enabled)
        {
            _hook = Win32.SetWinEventHook(Win32.EVENT_OBJECT_SHOW, Win32.EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, 0, 0, Win32.WINEVENT_SKIPOWNPROCESS);
            _createHook = Win32.SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_CREATE, IntPtr.Zero, _createProc, 0, 0, Win32.WINEVENT_SKIPOWNPROCESS);
            foreach (var p in Process.GetProcessesByName("explorer"))
            {
                Enqueue((uint)p.Id, TimeSpan.Zero);
                p.Dispose();
            }
        }
        else
        {
            if (_hook != IntPtr.Zero) { Win32.UnhookWinEvent(_hook); _hook = IntPtr.Zero; }
            if (_createHook != IntPtr.Zero) { Win32.UnhookWinEvent(_createHook); _createHook = IntPtr.Zero; }
            _queue.Clear();
            _timer.Stop();
        }
    }

    private static void WriteEnabled(bool on)
    {
        try { File.WriteAllText(Path.Combine(DataDir, "enabled"), on ? "1" : "0"); }
        catch (Exception e) { App.Log("compact explorer: can't write state: " + e.Message); }
    }

    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero || Win32.ClassName(hwnd) != "CabinetWClass") return;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        foreach (var delay in Attempts) Enqueue(pid, delay);
    }

    /// <summary>The first window of an Explorer process the add-on isn't in yet (after Explorer starts,
    /// or a separate-process window): its XAML header window is created a few hundred ms before the
    /// header is drawn. Attach right then, retrying until Explorer has loaded XAML, so the window
    /// never shows the stock header. Windows of a process already attached are handled inside Explorer.</summary>
    private void OnCreated(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero || Win32.ClassName(hwnd) != "Microsoft.UI.Content.DesktopChildSiteBridge") return;
        IntPtr root = Win32.GetAncestor(hwnd, GA_ROOT);
        if (root == IntPtr.Zero || Win32.ClassName(root) != "CabinetWClass") return;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (!_attached.Add(pid)) return;
        string args = $"--data \"{DataDir}\" --pid {pid}";
        Task.Run(() =>
        {
            var until = DateTime.UtcNow.AddSeconds(5);
            while (_running && DateTime.UtcNow < until)
            {
                if (RunInjector(args, logFailure: false)) return;
                System.Threading.Thread.Sleep(50);
            }
            // Not yet: the show-time attempts (and their retries) take over.
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => _attached.Remove(pid));
        });
    }

    private void Enqueue(uint pid, TimeSpan delay)
    {
        _queue.Add((pid, DateTime.UtcNow + delay));
        if (delay == TimeSpan.Zero) Flush();
        else _timer.Start();
    }

    /// <summary>Attaches to every Explorer process that is due. Attaching twice is harmless: the DLL
    /// keeps one watcher per window thread.</summary>
    private void Flush()
    {
        var now = DateTime.UtcNow;
        var due = _queue.Where(q => q.Due <= now).Select(q => q.Pid).Distinct().ToArray();
        _queue.RemoveAll(q => q.Due <= now);
        if (_queue.Count == 0) _timer.Stop();
        if (due.Length == 0 || !File.Exists(Injector)) return;
        string args = $"--data \"{DataDir}\" " + string.Join(" ", due.Select(p => $"--pid {p}"));
        Task.Run(() =>
        {
            if (RunInjector(args)) { _failures = 0; return; }
            // Usually the symbol server being busy (it answers 503 now and then): try again later.
            if (++_failures > 6) return;
            var delay = TimeSpan.FromSeconds(20 * _failures);
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (!_running) return;
                foreach (var pid in due) Enqueue(pid, delay);
            });
        });
    }

    private int _failures;

    /// <summary>Runs the injector; true when it attached to at least one process.</summary>
    private static bool RunInjector(string args, bool logFailure = true)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Injector, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p is null) return false;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            if (!p.WaitForExit(180_000)) { p.Kill(); output += "timed out\n"; }
            bool ok = p.HasExited && p.ExitCode == 0;
            if (ok || logFailure)
            {
                Directory.CreateDirectory(Path.Combine(DataDir, "logs"));
                File.AppendAllText(Path.Combine(DataDir, "logs", "injector.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {args}\n{output}");
            }
            return ok;
        }
        catch (Exception e) { App.Log("compact explorer: injector failed: " + e.Message); return false; }
    }

    private const string HomeKey = @"Software\Classes\CLSID\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}";
    private const string PinnedValue = "System.IsPinnedToNameSpaceTree";
    private static string HomeOriginalPath => Path.Combine(DataDir, "home-nav-original");

    /// <summary>Shows or hides Home in File Explorer's navigation pane, the per-user way Windows offers
    /// (System.IsPinnedToNameSpaceTree on Home's class). Home stays a working folder, so Quick access
    /// pinning is unaffected. The value found before hiding is kept and put back when shown again.
    /// Separate Explorer windows pick it up at once; Explorer's main process at its next restart.</summary>
    public static void ApplyHomeInNavigationPane(bool hide)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(HomeKey);
            object? current = key.GetValue(PinnedValue);
            if (hide)
            {
                if (File.Exists(HomeOriginalPath) && current is int c0 && c0 == 0) return;
                if (!File.Exists(HomeOriginalPath))
                {
                    Directory.CreateDirectory(DataDir);
                    File.WriteAllText(HomeOriginalPath, current is int c ? c.ToString() : "none");
                }
                key.SetValue(PinnedValue, 0, Microsoft.Win32.RegistryValueKind.DWord);
            }
            else
            {
                if (!File.Exists(HomeOriginalPath)) return;
                string original = File.ReadAllText(HomeOriginalPath).Trim();
                if (int.TryParse(original, out int v)) key.SetValue(PinnedValue, v, Microsoft.Win32.RegistryValueKind.DWord);
                else key.DeleteValue(PinnedValue, false);
                File.Delete(HomeOriginalPath);
            }
            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception e) { App.Log("compact explorer: Home in navigation pane: " + e.Message); }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    public void Dispose()
    {
        // Explorer goes back to stock when aestoys isn't running.
        if (_running) Apply(false);
    }
}
