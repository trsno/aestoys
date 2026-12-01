using System;
using System.Diagnostics;
using System.IO;

namespace Aestoys.Services;

/// <summary>
/// Start-up memory breakdown, on only while a mem-profile file exists next to the settings: logs
/// private bytes, working set and the managed heap after each step to perf.log, with the change
/// since the previous mark.
/// </summary>
internal static class MemProfile
{
    public static readonly bool On = File.Exists(Path.Combine(AppSettings.Dir, "mem-profile"));
    private static long _lastPrivate;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    public static void Mark(string step)
    {
        if (!On) return;
        using var p = Process.GetCurrentProcess();
        long priv = p.PrivateMemorySize64, ws = p.WorkingSet64, managed = GC.GetTotalMemory(false);
        LogFile.Append("perf.log", $"{DateTime.Now:HH:mm:ss.fff} mem {Clock.ElapsedMilliseconds,6} ms {step,-28} private {priv >> 20,4} MB ({(priv - _lastPrivate) >> 20:+0;-0;0}), working set {ws >> 20,4} MB, managed heap {managed >> 20,3} MB, modules {p.Modules.Count}\n");
        _lastPrivate = priv;
    }
}
