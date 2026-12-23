using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Aestoys.Tests;

/// <summary>
/// Runs every check and returns the number of failures. Nothing here touches the user's own data: settings,
/// clipboard history and File Converter's presets live in a "work" folder next to this program.
/// "--office" adds the checks that start (hidden) Excel, Word and PowerPoint.
/// </summary>
internal static class Program
{
    public static string Root { get; } = Path.Combine(AppContext.BaseDirectory, "work");
    private static int _passed, _failed, _skipped;

    [STAThread]
    private static int Main(string[] args)
    {
        if (Directory.Exists(Root)) Directory.Delete(Root, true);
        // Before any class that reads them is touched.
        Environment.SetEnvironmentVariable("AESTOYS_DATA", Dir("aestoys-data"));
        Environment.SetEnvironmentVariable("FILECONVERTER_DATA", Dir("fileconverter-data"));

        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        var run = new Thread(() =>
        {
            Group("settings", SettingsTests.Run);
            Group("clipboard", ClipboardTests.Run);
            Group("tools", ToolTests.Run);
            Group("previews", PreviewTests.Run);
            Group("file converter", () => FileConverterTests.Run(args.Contains("--office")));
            app.Dispatcher.Invoke(app.Shutdown);
        });
        run.SetApartmentState(ApartmentState.MTA);
        run.Start();
        app.Run();
        Console.WriteLine($"\n{_passed} passed, {_failed} failed, {_skipped} skipped");
        return _failed;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Group(string name, Action run)
    {
        Console.WriteLine($"\n== {name}");
        try { run(); }
        catch (Exception e) { Check(name + " ran to the end", false, e.ToString()); }
    }

    public static void Check(string name, bool ok, string detail = "")
    {
        if (ok) _passed++; else _failed++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}{(ok || detail.Length == 0 ? "" : ": " + detail)}");
    }

    public static void Skip(string name, string why) { _skipped++; Console.WriteLine($"SKIP {name}: {why}"); }

    public static string Dir(string name)
    {
        string d = Path.Combine(Root, name);
        Directory.CreateDirectory(d);
        return d;
    }
}
