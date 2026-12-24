using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Aestoys.Features.Clipboard;
using Aestoys.Features.Tools;
using Aestoys.Services;
using ImageMagick;
using static Aestoys.Tests.Program;

namespace Aestoys.Tests;

internal static class SettingsTests
{
    public static void Run()
    {
        string file = Path.Combine(AppSettings.Dir, "settings.json");
        Check("uses the test folder", AppSettings.Dir.StartsWith(Root, StringComparison.OrdinalIgnoreCase), AppSettings.Dir);
        if (!AppSettings.Dir.StartsWith(Root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("not going near the real settings");

        var s = new AppSettings { IncludeMinimized = false };
        s.Save();
        Check("save and load", !AppSettings.Load().IncludeMinimized && !File.Exists(file + ".tmp"));

        string good = File.ReadAllText(file);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) s = AppSettings.Load();
        s.Save();
        Check("a locked file is never replaced by defaults", s.NotLoaded && File.ReadAllText(file) == good);

        File.WriteAllText(file, "{ broken");
        s = AppSettings.Load();
        Check("a damaged file is kept as .corrupt", !s.NotLoaded && s.LoadFailed && File.ReadAllText(file + ".corrupt") == "{ broken");
    }
}

internal static class ClipboardTests
{
    private static List<ClipFormat> Text(string s) => [new("CF_UNICODETEXT", Encoding.Unicode.GetBytes(s + "\0"))];

    public static void Run()
    {
        string db = Path.Combine(Dir("clipboard"), "clips.db");
        using (var store = new ClipboardStore(db))
        {
            var pinned = Enumerable.Range(0, 3).Select(i => store.Add("pin" + i, Text("pin" + i), 100)).ToList();
            foreach (long id in pinned) store.SetPinned(id, true);
            for (int i = 0; i < 6; i++) store.Add("clip" + i, Text("clip" + i), 4);
            var rows = store.List(null, 100);
            Check("pinned clips don't count toward the limit", rows.Count == 7 && rows.Count(r => r.Pinned) == 3, $"{rows.Count} rows");
            Check("the newest clips stay", rows.Where(r => !r.Pinned).Select(r => r.Text).SequenceEqual(["clip5", "clip4", "clip3", "clip2"]));

            string big = new string('x', 100_000) + "needle";
            long bigId = store.Add(big, Text(big), 4);
            var found = store.List("needle", 10);
            Check("long clips: whole text searched, start listed, all kept", found.Count == 1 && found[0].Text.Length == 20001 && store.Formats(bigId)[0].Data.Length == (big.Length + 1) * 2);
        }
        Check("clip text ends at the first null", ClipboardHistory.Describe(Text("shown\0left over")) == "shown");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(db);
        Check("the database can be replaced after ClearAllPools", !File.Exists(db));
    }
}

internal static class ToolTests
{
    public static void Run()
    {
        int runs = 0;
        long now = 0;
        var value = new AppSettings();
        var apply = new ApplyOnChange(_ => { }) { Now = () => now };
        void Go(bool fail = false) => apply.Run("x", () => value.Launcher, () => { runs++; if (fail) throw new IOException(); });
        Go(); Go();
        value.Launcher.IncludeSettingsApp ^= true;
        Go(fail: true); Go(); Go();
        now += 3_600_001;
        Go(); Go();
        Check("a feature is applied when its settings change, after a failure, and hourly", runs == 4, $"{runs} runs");

        var pids = CompactExplorer.AttachedPids("pid 10: already attached\r\npid 11: connection 1: 0x00000000\npid 11: 2 connection(s)\npid 12: 0 connection(s)\npid 13: access denied\n");
        Check("the injector's output says which processes worked", pids.SetEquals([10u, 11u]), string.Join(",", pids));

        long tick = 0;
        var held = new HeldKeys { Now = () => tick };
        held.Press(65);
        tick += 1000; bool repeat = held.IsRepeat(65);
        tick += 40; repeat &= held.IsRepeat(65);
        Check("a held hotkey's repeats and release are swallowed", repeat && held.Release(65) && !held.Release(65));
        held.Press(65);
        tick += 5000;   // released on the lock screen, pressed again later
        Check("a hotkey works again after a release nobody saw", !held.IsRepeat(65) && !held.Release(65));

        var wheel = new Aestoys.Features.AltTab.WheelSteps();
        int touchpad = Enumerable.Range(0, 8).Sum(_ => wheel.Turn(-30)), notches = wheel.Turn(120) + wheel.Turn(-120) + wheel.Turn(-120);
        Check("a touchpad scrolls the switcher at the pace of a wheel", touchpad == 2 && notches == 1, $"{touchpad}, {notches}");

        const int Down = 0x201, Up = 0x202;   // WM_LBUTTONDOWN, WM_LBUTTONUP
        var buttons = new Aestoys.Interop.MouseHook.HeldButtons();
        bool Msg(int msg) => buttons.TakeRelease(msg);
        bool plain = Msg(Down) | Msg(Up);
        Msg(Down); buttons.Press(Down);
        bool ours = Msg(Up);
        Msg(Down); buttons.Press(Down);   // its release goes unseen (lock screen); then an ordinary click
        Check("a taken click's release is swallowed, an ordinary click's never", !plain && ours && !Msg(Down) && !Msg(Up));

        var walls = new WallpaperSettings { Enabled = true };
        bool none = Wallpapers.InUse(walls);
        walls.Rules.Add(new WallpaperRule { Image = "" });
        none |= Wallpapers.InUse(walls);
        walls.Rules.Add(new WallpaperRule { Image = "x.png" });
        Check("wallpapers are left alone while no picture is chosen", !none && Wallpapers.InUse(walls));

        using (var evt = App.SharedEvent(@"Local\aestoys.test-event"))
        using (var mutex = App.SharedMutex(@"Local\aestoys.test-mutex"))
        using (var same = App.SharedMutex(@"Local\aestoys.test-mutex"))
        using (var opened = System.Threading.EventWaitHandle.OpenExisting(@"Local\aestoys.test-event"))
        {
            using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            bool Mine(System.Security.AccessControl.NativeObjectSecurity acl) => acl.GetAccessRules(true, false, typeof(System.Security.Principal.SecurityIdentifier)).Cast<System.Security.AccessControl.AccessRule>().Any(r => r.IdentityReference == me.User);
            opened.Set();
            Check("another copy of this user can signal this one, also from administrator mode",
                evt.WaitOne(0) && same.WaitOne(0) && Mine(System.Threading.ThreadingAclExtensions.GetAccessControl(evt)) && Mine(System.Threading.ThreadingAclExtensions.GetAccessControl(mutex)));
            same.ReleaseMutex();
        }
        Check("a startup task that isn't there is told from one that is", Startup.TaskMissing("aestoys-no-such-task") && !Startup.TaskMissing(@"Microsoft\Windows\Defrag\ScheduledDefrag"));

        string locked = Path.Combine(Dir("locksmith"), "held.txt");
        using (var holder = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c ping -n 30 127.0.0.1 > \"{locked}\"") { CreateNoWindow = true, UseShellExecute = false })!)
        {
            for (int i = 0; i < 50 && !File.Exists(locked); i++) System.Threading.Thread.Sleep(50);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var users = LocksmithScanner.Find([locked]);
            string took = $"{watch.ElapsedMilliseconds} ms, {string.Join(", ", users.Select(u => u.Name))}";
            holder.Kill(entireProcessTree: true);
            Check("File Locksmith finds who has a file open", users.Any(u => u.Pid == holder.Id && u.Files.Contains(locked)), took);
            Console.WriteLine("     File Locksmith scan: " + took);
        }

        string quote = Directory.CreateDirectory(Path.Combine(Dir("nss"), "O'Brien @home")).FullName;
        string? safe = NilesoftShell.ScriptPath(quote);
        Check("a path with ' or @ can't break the menu script", NilesoftShell.ScriptPath(@"C:\a b\x.exe") == @"C:\a b\x.exe" && (safe is null || (safe.IndexOfAny(['\'', '@']) < 0 && Directory.Exists(safe))), safe ?? "no short name");

        string pic = Path.Combine(Dir("wallpaper"), "p.png"), broken = Path.Combine(Dir("wallpaper-bad"), "b.png");
        using (var img = new MagickImage(MagickColors.Blue, 20, 20)) img.Write(pic);
        File.WriteAllText(broken, "not a picture");
        bool Draw(string image, string file) => Wallpapers.Compose(new("d", 0, new(0, 0, 40, 20), [(new(0, 0, 40, 20), new WallpaperRule { Image = image })], System.Drawing.Color.Black, file));
        string ok = pic + ".jpg", no = broken + ".jpg";
        Check("a wallpaper is only kept when its picture could be read", Draw(pic, ok) && File.Exists(ok) && !Draw(broken, no) && !File.Exists(no));

        string ini = Path.Combine(Dir("eyerest"), "e.ini");
        File.WriteAllLines(ini, ["ShowMessage=1", "ReminderIntervalMinutes=20", "ReminderIntervalMinutes=25"]);
        var imported = new AppSettings();
        EyeRest.ImportEyeRest(imported, ini);
        Check("a setting listed twice in an old file doesn't stop the import", imported.Tools.EyeRest.IntervalMinutes == 25);

        var drinks = new AppSettings();
        drinks.Tools.Water.Enabled = true;
        int shown = 0;
        using (var water = new WaterReminder(drinks, () => shown++))
        {
            bool planned = water.Next is DateTime n && Math.Abs((n - DateTime.Now).TotalMinutes - 60) < 1;
            water.Remind();
            bool once = shown == 1;
            water.SetLocked(true); water.Remind(); water.Remind();
            bool quiet = shown == 1;
            water.SetLocked(false);
            bool unlocked = shown == 2;
            water.SetLocked(true); water.SetLocked(false);
            Check("a water reminder due while locked is shown once, after unlocking", planned && once && quiet && unlocked && shown == 2, $"{shown} shown");
            water.SetLocked(true); water.Remind();
            drinks.Tools.Water.Enabled = false; water.ApplySettings(); water.SetLocked(false);
            Check("water reminders stop when switched off", shown == 2 && water.Next is null);
        }

        Check("folders any program can change are told apart", Elevation.FolderIsOpen(Dir("open")) && !Elevation.FolderIsOpen(Path.GetDirectoryName(typeof(object).Assembly.Location)!) && !Elevation.FolderIsOpen(Environment.SystemDirectory));
        Check("folders aestoys can write to are told apart", FileConverterTool.CanWrite(Dir("open")) && Directory.GetFileSystemEntries(Dir("open")).Length == 0 && !FileConverterTool.CanWrite(Environment.SystemDirectory));

        string pdf = Path.Combine(Dir("rotate"), "a (1).pdf");
        using (var page = new MagickImage(MagickColors.Green, 200, 100)) page.Write(pdf);
        Rotate.RotatePdf(pdf, 90);
        var after = Encoding.Latin1.GetString(File.ReadAllBytes(pdf));
        Check("rotate a pdf", after.Contains("/Rotate 90") && Directory.GetFiles(Path.GetDirectoryName(pdf)!).Length == 1, string.Join(", ", Directory.GetFiles(Path.GetDirectoryName(pdf)!)));
        string bad = Path.Combine(Dir("rotate-bad"), "bad.pdf");
        File.WriteAllText(bad, "not a pdf");
        bool threw = false;
        try { Rotate.RotatePdf(bad, 90); } catch (IOException) { threw = true; }
        Check("a damaged pdf stays as it was", threw && File.ReadAllText(bad) == "not a pdf");
    }
}
