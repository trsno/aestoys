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
