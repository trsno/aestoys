using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Aestoys.Services;

/// <summary>
/// Timing log for the switcher, written to %AppData%\aestoys\perf.log. Only on while a --demo runs.
/// Lines are queued and written by a timer on a pool thread, so logging never blocks a frame.
/// </summary>
internal static class Perf
{
    public static volatile bool Enabled;
    private static readonly ConcurrentQueue<string> Pending = new();
    private static readonly Timer Writer = new(_ => Flush(), null, 500, 500);
    private static readonly object Gate = new();

    public static long Now => Stopwatch.GetTimestamp();
    public static double Ms(long since) => Stopwatch.GetElapsedTime(since).TotalMilliseconds;

    public static void Log(string message)
    {
        if (!Enabled) return;
        Pending.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {message}");
        GC.KeepAlive(Writer);
    }

    public static void Flush()
    {
        if (Pending.IsEmpty) return;
        lock (Gate)
        {
            var sb = new StringBuilder();
            while (Pending.TryDequeue(out var line)) sb.AppendLine(line);
            try { File.AppendAllText(Path.Combine(AppSettings.Dir, "perf.log"), sb.ToString()); }
            catch { }
        }
    }
}
