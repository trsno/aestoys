using System;
using System.Linq;
using System.Threading;
using System.Windows;
using Aestoys.Features.AltTab;
using Aestoys.Features.Desktops;
using Aestoys.Interop;
using Aestoys.Services;
using Wpf.Ui.Appearance;
using Forms = System.Windows.Forms;

namespace Aestoys;

public partial class App : Application
{
    private const string MutexName = @"Local\aestoys.single-instance";
    private const string ShowEventName = @"Local\aestoys.show-settings";
    private const string DemoEventName = @"Local\aestoys.demo";
    private const string DemoAllEventName = @"Local\aestoys.demo-all";
    private const string DemoMonitorsEventName = @"Local\aestoys.demo-monitors";
    private const string DemoOcrEventName = @"Local\aestoys.demo-ocr";
    private const string DemoLauncherEventName = @"Local\aestoys.demo-launcher";

    private Mutex? _mutex;
    private const string PingEventName = @"Local\aestoys.ping";
    private const string PongEventName = @"Local\aestoys.pong";
    /// <summary>Set when this copy starts to exit: its listener threads stop taking signals at once.</summary>
    private static readonly ManualResetEvent Quitting = new(false);

    /// <summary>
    /// Runs <paramref name="action"/> on the UI thread each time another copy signals the named event.
    /// Stops listening as soon as this copy starts to exit, so a copy that is shutting down never
    /// swallows a signal meant for the one that replaces it.
    /// </summary>
    private void Listen(string name, Action action, bool dropPending = false)
    {
        var evt = SharedEvent(name);
        if (dropPending) evt.Reset();   // drop a request left over from before this copy started
        new Thread(() =>
        {
            var handles = new WaitHandle[] { Quitting, evt };
            while (WaitHandle.WaitAny(handles) == 1)
                Dispatcher.BeginInvoke(action);
        }) { IsBackground = true, Name = "listen " + name }.Start();
    }

    // Open to every process of this user. By default, only administrators could use what a copy running as
    // administrator makes: a normal copy then couldn't show its settings or ask it to exit, and crashed.
    internal static EventWaitHandle SharedEvent(string name)
    {
        var acl = new System.Security.AccessControl.EventWaitHandleSecurity();
        acl.AddAccessRule(new(User(), System.Security.AccessControl.EventWaitHandleRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        return EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out _, acl);
    }

    internal static Mutex SharedMutex(string name)
    {
        var acl = new System.Security.AccessControl.MutexSecurity();
        acl.AddAccessRule(new(User(), System.Security.AccessControl.MutexRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        return MutexAcl.Create(false, name, out _, acl);
    }

    private static System.Security.Principal.SecurityIdentifier User()
    {
        using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
        return id.User!;
    }

    private Forms.NotifyIcon? _tray;
    private MainWindow? _main;

    internal static AppSettings Settings { get; private set; } = new();
    /// <summary>Settings changed outside the settings window (the tray menu): open pages re-read them.</summary>
    internal static event Action? SettingsChangedElsewhere;
    internal static AltTabController? AltTab { get; private set; }
    internal static KeyboardHook? Hook { get; private set; }
    /// <summary>Settings page to open first (--page alttab|windows|desktops|taskbar|explorer|clipboard|awake|general).</summary>
    internal static string? StartPage { get; private set; }
    internal static DesktopController? Desktops { get; private set; }
    internal static WindowPlacement? Placement { get; private set; }
    internal static StartLauncher? Launcher { get; private set; }
    internal static HotkeyRouter? Hotkeys { get; private set; }
    internal static MouseHook? Mouse { get; private set; }
    internal static Features.Tools.Awake? Awake { get; private set; }
    internal static Features.Tools.AlwaysOnTop? OnTop { get; private set; }
    internal static Features.Tools.ColorPicker? ColorPick { get; private set; }
    internal static Features.Tools.TextExtractor? Ocr { get; private set; }
    internal static Features.Tools.CropAndLock? Crop { get; private set; }
    internal static Features.Tools.GrabAndMove? Grab { get; private set; }
    internal static Features.Tools.FancyZones? Zones { get; private set; }
    internal static Features.Clipboard.ClipboardHistory? Clips { get; private set; }
    internal static Features.Tools.WindowTransparency? Glass { get; private set; }
    internal static Features.Tools.EyeRest? Eyes { get; private set; }
    internal static Features.Tools.WaterReminder? Water { get; private set; }
    internal static Features.Tools.CompactExplorer? CompactExplorer { get; private set; }
    private const string ClipboardEventName = @"Local\aestoys.clipboard";
    private const string DemoTrayMenuEventName = @"Local\aestoys.demo-traymenu";
    private const string DemoZonesEventName = @"Local\aestoys.demo-zones";
    private const string DemoColorEventName = @"Local\aestoys.demo-colorpicker";
    private const string ColorEditorEventName = @"Local\aestoys.color-editor";

    private const string ExitEventName = @"Local\aestoys.exit";

    protected override void OnStartup(StartupEventArgs e)
    {
        // --rotate 90|180|270 <files>: the right-click Rotate menu; rotates and quits, no tray instance.
        int rotIdx = Array.FindIndex(e.Args, a => a.Equals("--rotate", StringComparison.OrdinalIgnoreCase));
        if (rotIdx >= 0)
        {
            int code = 1;
            try { code = Features.Tools.Rotate.Run(e.Args.Skip(rotIdx + 1)); } catch (Exception ex) { Log("rotate: " + ex); }
            Shutdown(code);
            return;
        }

        // File Locksmith runs as its own short-lived window, separate from the tray instance.
        int lockIdx = Array.FindIndex(e.Args, a => a.Equals("--locksmith", StringComparison.OrdinalIgnoreCase));
        if (lockIdx >= 0)
        {
            base.OnStartup(e);
            DispatcherUnhandledException += (_, ex) => { Log("locksmith: " + ex.Exception); ex.Handled = true; };
            Settings = AppSettings.Load();
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            if (!Features.Tools.LocksmithWindow.Run(e.Args.Skip(lockIdx + 1), out _)) Shutdown();
            return;
        }

        // --launcher-icons: short-lived helper that does the launcher's shell work (see StartLauncher).
        if (e.Args.Contains("--launcher-icons", StringComparer.OrdinalIgnoreCase))
        {
            try { Features.Desktops.StartLauncher.RunIconHelper(e.Args); } catch (Exception ex) { Log("icon helper: " + ex.Message); }
            Shutdown();
            return;
        }

        // --demo-gemini: one Gemini read of a generated picture (see GeminiOcr.RunDemo), then exit.
        if (e.Args.Contains("--demo-gemini", StringComparer.OrdinalIgnoreCase))
        {
            Features.Tools.GeminiOcr.RunDemo();
            Shutdown();
            return;
        }

        // --exit: ask the running copy to quit cleanly (undoing what it changed on other windows).
        if (e.Args.Contains("--exit", StringComparer.OrdinalIgnoreCase))
        {
            try { EventWaitHandle.OpenExisting(ExitEventName).Set(); } catch { }
            Shutdown();
            return;
        }

        bool waitForPrevious = e.Args.Contains("--wait-mutex", StringComparer.OrdinalIgnoreCase);
        bool owned;
        try
        {
            _mutex = SharedMutex(MutexName);
            owned = _mutex.WaitOne(waitForPrevious ? 15000 : 0);
        }
        catch (AbandonedMutexException) { owned = true; }
        catch (UnauthorizedAccessException) { owned = false; }   // an older copy, running as administrator
        if (!owned && !OtherInstanceAlive())
        {
            // The owner has exited but is stuck in the kernel (it can't be killed and never releases
            // the mutex until reboot). Don't let that block aestoys from starting.
            Log("previous aestoys has exited but is stuck; starting anyway");
            owned = true;
        }
        if (!owned)
        {
            // Already running: ask that instance to show its settings window.
            bool demoAll = e.Args.Contains("--demo-all", StringComparer.OrdinalIgnoreCase);
            bool demo = demoAll || e.Args.Contains("--demo", StringComparer.OrdinalIgnoreCase);
            bool demoLauncher = e.Args.Contains("--demo-launcher", StringComparer.OrdinalIgnoreCase);
            bool demoColor = e.Args.Contains("--demo-colorpicker", StringComparer.OrdinalIgnoreCase);
            bool colorEditor = e.Args.Contains("--color-editor", StringComparer.OrdinalIgnoreCase);
            bool demoZones = e.Args.Contains("--demo-zones", StringComparer.OrdinalIgnoreCase);
            bool clipboard = e.Args.Contains("--clipboard", StringComparer.OrdinalIgnoreCase);
            bool demoTray = e.Args.Contains("--demo-traymenu", StringComparer.OrdinalIgnoreCase);
            bool demoMonitors = e.Args.Contains("--demo-monitors", StringComparer.OrdinalIgnoreCase);
            bool demoOcr = e.Args.Contains("--demo-ocr", StringComparer.OrdinalIgnoreCase);
            bool demoGrab = e.Args.Contains("--demo-grab", StringComparer.OrdinalIgnoreCase);
            bool demoOnTop = e.Args.Contains("--demo-ontop", StringComparer.OrdinalIgnoreCase);
            string evt = demoOnTop ? @"Local\aestoys.demo-ontop" : demoGrab ? @"Local\aestoys.demo-grab" : demoOcr ? DemoOcrEventName : demoMonitors ? DemoMonitorsEventName : demoTray ? DemoTrayMenuEventName : clipboard ? ClipboardEventName : demoZones ? DemoZonesEventName : colorEditor ? ColorEditorEventName : demoColor ? DemoColorEventName : demoLauncher ? DemoLauncherEventName : demoAll ? DemoAllEventName : demo ? DemoEventName : ShowEventName;
            try { EventWaitHandle.OpenExisting(evt).Set(); } catch { }
            _mutex = null;
            Shutdown();
            return;
        }

        // Answers "are you alive?" from a copy that is starting. It runs on its own thread, from now
        // on: a busy UI thread or a copy still loading its features is alive. One that is shutting
        // down (or stuck doing so) doesn't answer, so the new one starts instead of handing over.
        {
            var ping = SharedEvent(PingEventName);
            var pong = SharedEvent(PongEventName);
            new Thread(() =>
            {
                var handles = new WaitHandle[] { Quitting, ping };
                while (WaitHandle.WaitAny(handles) == 1) pong.Set();
            }) { IsBackground = true, Name = "listen ping" }.Start();
        }

        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) => { Log(ex.Exception.ToString()); ex.Handled = true; };
        Settings = AppSettings.Load();
        // With Coverflow on the compositor, no window needs WPF's GPU renderer, and it costs ~100 MB
        // (the graphics driver it loads) the first time any WPF window is drawn. The settings,
        // clipboard and colour windows are small and mostly still: drawn on the CPU instead.
        if (Features.AltTab.CompositionCoverflow.Wanted)
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        Services.MemProfile.Mark("settings loaded");
        if (!Settings.StartWithWindows && Services.Startup.RunKeyExists) Settings.StartWithWindows = true; // migrate 0.1 setting
        if (e.Args.Contains("--import-powertoys", StringComparer.OrdinalIgnoreCase))
        {
            try { Log("import: " + Features.Tools.PowerToysImport.Run(Settings)); }
            catch (Exception ex) { Log("import failed: " + ex); }
        }
        if (e.Args.Contains("--import-ditto", StringComparer.OrdinalIgnoreCase))
        {
            try { Log("import: " + Features.Clipboard.DittoImport.Run(Settings)); }
            catch (Exception ex) { Log("Ditto import failed: " + ex); }
        }
        if (e.Args.Contains("--import-glass2k", StringComparer.OrdinalIgnoreCase))
        {
            try { Log(Features.Tools.WindowTransparency.ImportGlass2k(Settings)); }
            catch (Exception ex) { Log("Glass2k import failed: " + ex); }
        }
        if (e.Args.Contains("--import-eyerest", StringComparer.OrdinalIgnoreCase))
        {
            try { Log(Features.Tools.EyeRest.ImportEyeRest(Settings)); }
            catch (Exception ex) { Log("EyeRest import failed: " + ex); }
        }

        // "Run as administrator": hand over to an elevated copy. If UAC is declined, keep running normally.
        if (Settings.StartWithWindows && !Settings.RunAsAdmin)
            try { Services.Startup.FixMovedPath(); } catch (Exception ex) { Log("startup entry: " + ex.Message); }
        if (Elevation.IsElevated && Elevation.FolderIsOpen(AppContext.BaseDirectory))
            Log("running as administrator, but other programs can change the files in " + AppContext.BaseDirectory);
        if (Settings.RunAsAdmin && !Elevation.IsElevated && !e.Args.Contains("--no-elevate", StringComparer.OrdinalIgnoreCase))
        {
            if (Elevation.FolderIsOpen(AppContext.BaseDirectory)) Log("not started as administrator: other programs can change the files in " + AppContext.BaseDirectory);
            else if (RestartElevated(e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase))) return;
        }

        try
        {
            Hook = new KeyboardHook();
            AltTab = new AltTabController(Settings, Dispatcher, Hook);
            Services.MemProfile.Mark("keyboard hook + alt-tab");
        }
        catch (Exception ex) { MessageBox.Show("Could not install the keyboard hook:\n" + ex.Message, "aestoys"); }
        try
        {
            if (Hook is not null) Desktops = new DesktopController(Settings, Dispatcher, Hook);
            Placement = new WindowPlacement(Settings);
            Services.MemProfile.Mark("desktops + placement");
        }
        catch (Exception ex) { Log("desktop features: " + ex); }
        // Each on its own: one that can't start (a damaged clipboard database, say) leaves the others working.
        static void Tool(string name, Action start)
        {
            try { start(); Services.MemProfile.Mark(name); }
            catch (Exception ex) { Log($"tools: {name}: {ex}"); }
        }
        Tool("hotkeys", () => { if (Hook is not null) Hotkeys = new HotkeyRouter(Hook, Dispatcher); });
        Tool("mouse hook", () => Mouse = new MouseHook());
        Tool("awake", () => Awake = new Features.Tools.Awake(Settings));
        if (Hotkeys is not null)
        {
            Tool("always on top", () => OnTop = new Features.Tools.AlwaysOnTop(Settings, Hotkeys));
            if (Hook is not null && Mouse is not null)
            {
                Tool("color picker", () => ColorPick = new Features.Tools.ColorPicker(Settings, Hotkeys, Hook, Mouse));
                Tool("crop and lock", () => Crop = new Features.Tools.CropAndLock(Settings, Hotkeys, Hook, Mouse));
                Tool("grab and move", () => Grab = new Features.Tools.GrabAndMove(Settings, Hook, Mouse));
                Tool("text extractor", () => Ocr = new Features.Tools.TextExtractor(Settings, Hotkeys, Hook));
            }
            Tool("fancyzones", () => Zones = new Features.Tools.FancyZones(Settings, Hotkeys));
            Tool("clipboard history", () => Clips = new Features.Clipboard.ClipboardHistory(Settings, Hotkeys));
            Tool("window transparency", () => Glass = new Features.Tools.WindowTransparency(Settings, Hotkeys));
        }
        Tool("eye rest", () => Eyes = new Features.Tools.EyeRest(Settings));
        Tool("water reminder", () => Water = new Features.Tools.WaterReminder(Settings));
        Services.InputWake.Attach(Hook, Mouse, Dispatcher);
        ApplyFeatureSettings();
        Services.MemProfile.Mark("feature settings applied");
        // WPF-UI's title bar is 48 DIP but its template pins minimize/maximize/close at 30 and to
        // the top; let them fill the bar like Windows' own (a local value beats the template's).
        EventManager.RegisterClassHandler(typeof(Wpf.Ui.Controls.TitleBar), FrameworkElement.LoadedEvent, new RoutedEventHandler((o, _) =>
        {
            if (o is not Wpf.Ui.Controls.TitleBar bar || bar.Template is null) return;
            foreach (var name in new[] { "PART_HelpButton", "PART_MinimizeButton", "PART_MaximizeButton", "PART_CloseButton" })
                if (bar.Template.FindName(name, bar) is FrameworkElement b)
                {
                    b.Height = bar.ActualHeight > 0 ? bar.ActualHeight : 48;
                    Pages.A11y.Name(b, name[5..^6]);   // icon-only: screen readers and UI Automation need a name
                }
        }));
        Pages.A11y.Register();
        if (Services.MemProfile.On)
        {
            // Which WPF window gets drawn first (that is when WPF's GPU renderer loads).
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((o, _) => Services.MemProfile.Mark("window loaded: " + o.GetType().Name)));
            EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ContextMenu), System.Windows.Controls.ContextMenu.OpenedEvent, new RoutedEventHandler((o, _) => Services.MemProfile.Mark("context menu opened")));
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => Services.MemProfile.Mark("first idle"));
            var later = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            later.Tick += (_, _) => { later.Stop(); Services.MemProfile.Mark("idle 20 s"); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); Services.MemProfile.Mark("idle 20 s, after full GC"); };
            later.Start();
        }
        DesktopController.ExplorerRestarted += OnExplorerRestarted;

        Listen(ShowEventName, ShowSettings);
        Listen(DemoEventName, () => AltTab?.Demo(3));
        Listen(DemoAllEventName, () => AltTab?.Demo(3, allMonitors: true));
        Listen(DemoMonitorsEventName, () => AltTab?.DemoMonitors());
        Listen(DemoOcrEventName, () => Ocr?.Demo());
        Listen(ExitEventName, ExitApp, dropPending: true);
        Listen(DemoLauncherEventName, () => Launcher?.Demo(4));
        int demoZoom = 0;
        Listen(DemoColorEventName, () => ColorPick?.Demo(demoZoom++ % 2 == 0 ? 0 : 2));
        Listen(DemoTrayMenuEventName, DemoTrayMenu);
        Listen(ClipboardEventName, () => Clips?.Show());
        int zoneDemo = -1;
        Listen(DemoZonesEventName, () => Zones?.Demo(zoneDemo++ % 3));
        Listen(ColorEditorEventName, () => ColorPick?.OpenEditor());
        // --demo-ontop: pins (or unpins) the window titled as in the demo-ontop file, like Win+Ctrl+T on it.
        Listen(@"Local\aestoys.demo-ontop", () =>
        {
            string f = System.IO.Path.Combine(AppSettings.Dir, "demo-ontop");
            string title = System.IO.File.Exists(f) ? System.IO.File.ReadAllText(f).Trim() : "";
            IntPtr found = IntPtr.Zero;
            if (title.Length > 0)
                Native.EnumWindows((h, _) =>
                {
                    if (Native.IsWindowVisible(h) && Native.GetWindowTitle(h).Contains(title, StringComparison.OrdinalIgnoreCase)) { found = h; return false; }
                    return true;
                }, IntPtr.Zero);
            if (found != IntPtr.Zero) OnTop?.Toggle(found);
            else Log($"demo-ontop: no window titled *{title}*");
        });
        // --demo-grab: drag a window (title from the demo-grab file, else "WINDOW 1") the old and the new way.
        Listen(@"Local\aestoys.demo-grab", () =>
        {
            string f = System.IO.Path.Combine(AppSettings.Dir, "demo-grab");
            string[] parts = (System.IO.File.Exists(f) ? System.IO.File.ReadAllText(f) : "").Split('|', StringSplitOptions.TrimEntries);
            bool[] modes = parts.Length > 2 ? parts[2].Split(',').Select(m => m == "old").ToArray() : [true, false, true, false];
            Grab?.Demo(parts[0].Length > 0 ? parts[0] : "WINDOW 1", parts.Length > 1 && int.TryParse(parts[1], out int hz) ? hz : 1000, modes, parts.Length > 3 && parts[3] == "resize");
        });
        CreateTray();
        if (Settings.NotLoaded)
            Notify("aestoys", "Your settings file is in use by another program, so aestoys started with default settings. Nothing is lost: exit aestoys and start it again.");

        int page = Array.FindIndex(e.Args, a => a.Equals("--page", StringComparison.OrdinalIgnoreCase));
        if (page >= 0 && page + 1 < e.Args.Length) StartPage = e.Args[page + 1];
        if (!e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase))
            ShowSettings();
    }

    private static readonly TimeSpan NotifyGap = TimeSpan.FromSeconds(8);
    private static string _lastNotify = "";
    private static DateTime _notifyFree;

    /// <summary>A Windows notification from the tray icon. The icon has room for one at a time and a new
    /// one replaces it, so one with another title waits until the last has been up for a few seconds
    /// (eye rest and water reminders often come due together).</summary>
    internal static async void Notify(string title, string text)
    {
        var now = DateTime.UtcNow;
        var wait = title == _lastNotify || _notifyFree <= now ? TimeSpan.Zero : _notifyFree - now;
        if (wait > NotifyGap * 4) wait = NotifyGap * 4;   // the clock was set back
        _lastNotify = title;
        _notifyFree = now + wait + NotifyGap;
        if (wait > TimeSpan.Zero) await System.Threading.Tasks.Task.Delay(wait);
        if (Current is App app && app._tray is { } tray) tray.ShowBalloonTip(10000, title, text, Forms.ToolTipIcon.None);
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(new Forms.ToolStripMenuItem("Settings", null, (_, _) => ShowSettings()).Icon(Interop.TrayMenuStyle.Settings));
        // Shown while Color Picker is on; starts it like its hotkey, once the menu has closed.
        var picker = new Forms.ToolStripMenuItem("Color Picker", null,
            (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => ColorPick?.Activate())).Icon(Interop.TrayMenuStyle.ColorPicker);
        menu.Items.Add(picker);
        menu.Opening += (_, _) =>
        {
            picker.Visible = Settings.Tools.ColorPicker.Enabled && ColorPick is not null;
        };
        var awake = new Forms.ToolStripMenuItem("Keep awake").Icon(Interop.TrayMenuStyle.Awake);
        menu.Items.Add(awake);
        menu.Opening += (_, _) => FillAwakeMenu(awake);
        FillAwakeMenu(awake);
        var eyes = new Forms.ToolStripMenuItem("Eye rest reminders") { CheckOnClick = true, Name = Toggle }.Icon(Interop.TrayMenuStyle.Eye);
        eyes.Click += (_, _) => { Settings.Tools.EyeRest.Enabled = eyes.Checked; Settings.Save(); ApplyFeatureSettings(); SettingsChangedElsewhere?.Invoke(); };
        menu.Items.Add(eyes);
        var water = new Forms.ToolStripMenuItem("Water reminders") { CheckOnClick = true, Name = Toggle }.Icon(Interop.TrayMenuStyle.Water);
        water.Click += (_, _) => { Settings.Tools.Water.Enabled = water.Checked; Settings.Save(); ApplyFeatureSettings(); SettingsChangedElsewhere?.Invoke(); };
        menu.Items.Add(water);
        menu.Opening += (_, _) =>
        {
            water.Checked = Settings.Tools.Water.Enabled;
            water.ToolTipText = Water?.Next is DateTime drink && Settings.Tools.Water.Enabled ? $"Next reminder at {drink:t}" : "";
            eyes.Checked = Settings.Tools.EyeRest.Enabled;
            eyes.ToolTipText = Eyes?.Next is DateTime next && Settings.Tools.EyeRest.Enabled ? $"Next reminder at {next:t}" : "";
        };
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Exit", null, (_, _) => ExitApp()).Icon(Interop.TrayMenuStyle.Exit));
        Interop.TrayMenuStyle.Apply(menu);
        KeepOpenOnToggle(menu);
        KeepOpenOnToggle(awake.DropDown);

        _tray = new Forms.NotifyIcon
        {
            Text = "aestoys",
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            ContextMenuStrip = menu,
            Visible = true,
        };
        Services.MemProfile.Mark("tray icon + menu");
        _tray.MouseClick += (_, a) => { if (a.Button == Forms.MouseButtons.Left) ShowSettings(); };
    }

    /// <summary>--demo-traymenu: opens the tray menu and its Keep awake submenu (for screenshots).</summary>
    private int _demoTrayCount;

    private void DemoTrayMenu()
    {
        if (_tray?.ContextMenuStrip is not { } menu) return;
        // Alternates between monitors, so the menu's switch between scalings gets exercised too.
        var screens = Forms.Screen.AllScreens;
        var area = screens[_demoTrayCount++ % screens.Length].WorkingArea;
        menu.Show(new System.Drawing.Point(area.Right - 420, area.Bottom - 10), Forms.ToolStripDropDownDirection.AboveRight);
        if (menu.Items.OfType<Forms.ToolStripMenuItem>().FirstOrDefault(i => i.Text == "Keep awake") is { } awake)
        {
            awake.Select(); awake.ShowDropDown();
            // Click "Keep screen on" twice (back to where it was) and check both menus stay open.
            if (awake.DropDownItems.OfType<Forms.ToolStripMenuItem>().LastOrDefault() is { } display)
            {
                int n = 0;
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                t.Tick += (_, _) =>
                {
                    if (n++ == 2) { t.Stop(); menu.Close(); return; }
                    bool before = display.Checked;
                    display.Select();   // as if the mouse were over it
                    display.PerformClick();
                    Dispatcher.BeginInvoke(() => Log($"tray demo: clicked '{display.Text}' {before}->{display.Checked}, menu open={menu.Visible}, submenu open={awake.DropDown.Visible}"),
                        System.Windows.Threading.DispatcherPriority.ContextIdle);
                };
                t.Start();
            }
        }
    }

    /// <summary>Marks a tray menu item that switches something on or off: clicking it leaves the menu open.</summary>
    private const string Toggle = "toggle";
    private static bool _keepMenuOpen;

    /// <summary>
    /// A click on a toggle item flips its check mark and the menu stays open (a click inside the
    /// Keep awake submenu would otherwise close the submenu and the menu under it).
    /// </summary>
    private static void KeepOpenOnToggle(Forms.ToolStripDropDown dropDown)
    {
        // WinForms starts closing the menus before it raises Click, so decide here: the item being
        // clicked is the highlighted one (under the mouse, or picked with the keyboard). A click in
        // the submenu also closes the menu under it, with the same reason.
        dropDown.Closing += (_, e) =>
        {
            // Right after a toggle click WinForms also reports a focus change to the menu under the
            // submenu; ignore that too (only in that moment, so clicking elsewhere still closes it).
            if (_keepMenuOpen && e.CloseReason == Forms.ToolStripDropDownCloseReason.AppFocusChange) { e.Cancel = true; return; }
            if (e.CloseReason != Forms.ToolStripDropDownCloseReason.ItemClicked) return;
            if (!_keepMenuOpen && !dropDown.Items.OfType<Forms.ToolStripItem>().Any(i => i.Selected && i.Name == Toggle)) return;
            e.Cancel = true;
            if (_keepMenuOpen) return;
            _keepMenuOpen = true;
            Current.Dispatcher.BeginInvoke(() => _keepMenuOpen = false, System.Windows.Threading.DispatcherPriority.Background);
        };
    }

    /// <summary>The timed Keep awake choice last picked, checked while that timer runs.</summary>
    private static string? _awakeTimedChoice;

    /// <summary>
    /// Keep awake submenu: the current state is checked, and picking a mode switches the feature on.
    /// The menu stays open after a pick, so the checks and the status line update in place.
    /// </summary>
    private static void FillAwakeMenu(Forms.ToolStripMenuItem root)
    {
        root.DropDownItems.Clear();
        var s = Settings.Tools.Awake;
        root.Visible = Awake is not null;
        if (Awake is null) return;
        var awake = Awake;   // the closures below run later, after ExitApp may have cleared Awake
        var modes = new System.Collections.Generic.List<(Forms.ToolStripMenuItem Item, Func<bool> IsOn)>();
        // Always present (so the submenu keeps its size when the state changes): what's happening now.
        var info = new Forms.ToolStripMenuItem { Enabled = false };
        root.DropDownItems.Add(info);
        root.DropDownItems.Add(new Forms.ToolStripSeparator());
        var display = new Forms.ToolStripMenuItem("Keep screen on") { Name = Toggle, CheckOnClick = true }.Icon(Interop.TrayMenuStyle.Screen);

        void Refresh()
        {
            root.Checked = awake.Active;
            info.Text = awake.Active ? awake.Describe() : "The PC sleeps as usual";
            foreach (var (item, isOn) in modes) item.Checked = isOn();
            display.Checked = s.KeepDisplayOn;
        }
        void Item(string text, Func<bool> isOn, Action act)
        {
            var i = new Forms.ToolStripMenuItem(text) { Name = Toggle };
            i.Click += (_, _) => { s.Enabled = true; act(); _awakeTimedChoice = s.Mode == AwakeMode.Timed ? text : null; Refresh(); SettingsChangedElsewhere?.Invoke(); };
            modes.Add((i, isOn));
            root.DropDownItems.Add(i);
        }
        bool Timed(string text) => awake.Active && s.Mode == AwakeMode.Timed && _awakeTimedChoice == text;

        Item("Off", () => !awake.Active, awake.SetOff);
        Item("Indefinitely", () => awake.Active && s.Mode == AwakeMode.Indefinite, awake.SetIndefinite);
        Item("For 30 minutes", () => Timed("For 30 minutes"), () => awake.SetFor(TimeSpan.FromMinutes(30)));
        Item("For 1 hour", () => Timed("For 1 hour"), () => awake.SetFor(TimeSpan.FromHours(1)));
        Item("For 2 hours", () => Timed("For 2 hours"), () => awake.SetFor(TimeSpan.FromHours(2)));
        Item("For 4 hours", () => Timed("For 4 hours"), () => awake.SetFor(TimeSpan.FromHours(4)));
        root.DropDownItems.Add(new Forms.ToolStripSeparator());
        display.Click += (_, _) => { awake.SetKeepDisplayOn(!s.KeepDisplayOn); Refresh(); };
        root.DropDownItems.Add(display);
        Refresh();
    }

    internal void ShowSettings()
    {
        if (_main is null)
        {
            ApplicationThemeManager.ApplySystemTheme();
            _main = new MainWindow();
            _main.Closed += (_, _) => { _main = null; Pages.DeferredSave.Flush(); CollectSoon(); };
        }
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    /// <summary>
    /// The closed settings window is garbage, but an idle tray app allocates too little for the GC to
    /// run on its own, so its ~30 MB would stay until something else allocates. One full, compacting
    /// collection a few seconds after closing gives it back (skipped if Settings is open again).
    /// </summary>
    private void CollectSoon()
    {
        var t = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(5) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (_main is not null) return;
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            Log($"settings closed: memory collected in {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms");
        };
        t.Start();
    }

    /// <summary>
    /// Makes every feature match the settings; called on each change. Features that only start or stop
    /// something do that check themselves. The ones that write to the registry or to files, or reload things, are
    /// skipped while their own settings are the same.
    /// </summary>
    internal static void ApplyFeatureSettings()
    {
        var t = Settings.Tools;
        Desktops?.ApplySettings();
        Placement?.ApplySettings();
        Changes.Run("launcher", () => Settings.Launcher, () =>
        {
            if (!Settings.Launcher.Enabled) { Launcher?.Dispose(); Launcher = null; }
            else if (Launcher is null) Launcher = new StartLauncher(Settings);
            else Launcher.Reload();
        });
        Awake?.Apply();
        OnTop?.ApplySettings();
        Zones?.ApplySettings();
        Clips?.ApplySettings();
        Glass?.ApplySettings();
        Eyes?.ApplySettings();
        Water?.ApplySettings();
        // Only defaults, because the settings file was in use: don't unregister what the real ones have on.
        if (Settings.NotLoaded) Log("settings not loaded: Explorer menus and add-ons stay as they are");
        else
        {
            Changes.Run("explorer add-ons", () => t.ExplorerAddons, () => Features.Tools.ExplorerAddons.Apply(Settings));
            Changes.Run("nilesoft", () => t.ContextMenu, () => Features.Tools.NilesoftShell.Apply(Settings));
            Changes.Run("file converter", () => t.FileConverter, () => Features.Tools.FileConverterTool.Apply(Settings));
            Changes.Run("locksmith menu", () => t.Locksmith, () => Features.Tools.LocksmithMenu.Apply(t.Locksmith.Enabled, t.Locksmith.ExtendedMenuOnly));
        }
        Changes.Run("wallpapers", () => t.Wallpaper, () => Features.Tools.Wallpapers.Apply(Settings));
        try
        {
            if (t.CompactExplorer.Enabled) CompactExplorer ??= new Features.Tools.CompactExplorer();
            CompactExplorer?.Apply(t.CompactExplorer.Enabled);
            CompactExplorer?.ApplyHomeInNavigationPane(t.CompactExplorer.Enabled && t.CompactExplorer.HideHomeInNavigationPane);
        }
        catch (Exception ex) { Log("compact explorer: " + ex.Message); }
    }

    private static readonly Services.ApplyOnChange Changes = new(Log);

    private System.Windows.Threading.DispatcherTimer? _explorerTimer;

    /// <summary>
    /// Explorer restarted: the DLL and the COM objects still point at the old Explorer, and rebuilding
    /// them in place wasn't reliable (the AHK version learned this). Once Explorer has settled, start
    /// a fresh copy and end this one without the normal COM cleanup, which Windows can kill with a
    /// fail-fast in combase.dll. Repeated broadcasts push the timer back.
    /// </summary>
    private void OnExplorerRestarted()
    {
        _explorerTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(5), System.Windows.Threading.DispatcherPriority.Normal, (_, _) => RestartAfterExplorer(), Dispatcher);
        _explorerTimer.Stop();
        _explorerTimer.Start();
    }

    private void RestartAfterExplorer()
    {
        _explorerTimer?.Stop();
        Log("Explorer restarted: restarting aestoys");
        try { Pages.DeferredSave.Flush(); } catch { }   // the new copy reads the settings file; this one ends without ExitApp
        try { Placement?.Dispose(); } catch { }
        try { Desktops?.Dispose(); } catch { }
        try { Launcher?.Dispose(); } catch { }
        try { OnTop?.Dispose(); } catch { }      // un-pin and restore opacity; the new copy starts clean
        try { Glass?.Dispose(); } catch { }      // the same for see-through windows
        try { Mouse?.Dispose(); } catch { }
        try { Hook?.Dispose(); } catch { }
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        try
        {
            System.Diagnostics.Process.Start(Environment.ProcessPath!, "--tray --wait-mutex" + (Elevation.IsElevated ? "" : " --no-elevate"));
        }
        catch (Exception e) { Log("restart failed: " + e.Message); return; }
        Win32.TerminateProcess(Win32.GetCurrentProcess(), 0);
    }

    internal static void Log(string message)
    {
        Services.LogFile.Append("error.log", $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
    }

    /// <summary>Starts an elevated copy and shuts this one down. Returns false if UAC was declined.</summary>
    internal bool RestartElevated(bool tray)
    {
        Pages.DeferredSave.Flush();   // before the new copy can read the settings file
        if (!Elevation.RelaunchElevated(tray ? "--tray --wait-mutex" : "--wait-mutex")) return false;
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex = null;
        ExitApp();
        return true;
    }

    /// <summary>
    /// Whether a working copy holds the single-instance mutex: it must answer a ping. A copy that is exiting, or stuck in the kernel after exiting (it can't be killed and
    /// keeps the mutex until a reboot), doesn't answer.
    /// </summary>
    private static bool OtherInstanceAlive()
    {
        try
        {
            using var pong = SharedEvent(PongEventName);
            pong.Reset();
            if (!EventWaitHandle.TryOpenExisting(PingEventName, out var ping)) return false;
            using (ping) ping.Set();
            return pong.WaitOne(3000);
        }
        catch { return true; }
    }

    internal void ExitApp()
    {
        Quitting.Set();
        DisposeFeatures();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        Shutdown();
    }

    private static void DisposeFeatures()
    {
        Pages.DeferredSave.Flush();   // a slider moved or text typed just before exiting
        static void Step(string what, Action dispose)
        {
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            try { dispose(); } catch (Exception e) { Log($"exit: {what} threw {e.GetType().Name}"); }
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            if (ms > 50) Log($"exit: {what} took {ms:0} ms");
        }
        Step("alt-tab", () => AltTab?.Dispose());
        Step("desktops", () => Desktops?.Dispose());
        Step("placement", () => Placement?.Dispose());
        Step("launcher", () => Launcher?.Dispose());
        Step("on-top", () => OnTop?.Dispose());
        Step("color picker", () => ColorPick?.Dispose());
        Step("ocr", () => Ocr?.Dispose());
        Step("crop", () => Crop?.Dispose());
        Step("zones", () => Zones?.Dispose());
        Step("clipboard", () => Clips?.Dispose());
        Step("glass", () => Glass?.Dispose());
        Step("eyes", () => Eyes?.Dispose());
        Step("water", () => Water?.Dispose());
        Step("compact explorer", () => CompactExplorer?.Dispose());
        Step("awake", () => Awake?.Dispose());
        Step("mouse hook", () => Mouse?.Dispose());
        Step("keyboard hook", () => Hook?.Dispose());
        AltTab = null; Desktops = null; Placement = null; Launcher = null; Hook = null;
        OnTop = null; Awake = null; Mouse = null; Hotkeys = null; ColorPick = null; Ocr = null; Crop = null; Zones = null; Grab = null; Clips = null; Glass = null; Eyes = null; Water = null; CompactExplorer = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Quitting.Set();
        DisposeFeatures();
        _tray?.Dispose();
        base.OnExit(e);
    }
}
