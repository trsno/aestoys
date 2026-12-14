using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Aestoys.Interop;

namespace Aestoys.Services;

/// <summary>
/// Where aestoys spends its time while nobody uses it: with AESTOYS_IDLEPROF=1, window-event hooks
/// and polling timers are counted and timed, and the totals go to the log once a minute. Off (the
/// default), Wrap returns the callback itself and Time just runs it.
/// </summary>
internal static class IdleProfile
{
    public static readonly bool On = Environment.GetEnvironmentVariable("AESTOYS_IDLEPROF") == "1";
    private static readonly Dictionary<string, (int Count, long Ticks)> Totals = new();
    private static System.Threading.Timer? _report;

    public static Win32.WinEventProc Wrap(string name, Win32.WinEventProc proc)
    {
        if (!On) return proc;
        return (hook, evt, hwnd, idObject, idChild, thread, time) =>
        {
            long t = Stopwatch.GetTimestamp();
            try { proc(hook, evt, hwnd, idObject, idChild, thread, time); }
            finally { Add(name, Stopwatch.GetTimestamp() - t); }
        };
    }

    public static void Time(string name, Action action)
    {
        if (!On) { action(); return; }
        long t = Stopwatch.GetTimestamp();
        try { action(); }
        finally { Add(name, Stopwatch.GetTimestamp() - t); }
    }

    private static void Add(string name, long ticks)
    {
        lock (Totals)
        {
            Totals.TryGetValue(name, out var v);
            Totals[name] = (v.Count + 1, v.Ticks + ticks);
            _report ??= new System.Threading.Timer(_ => Report(), null, 60_000, 60_000);
        }
    }

    private static void Report()
    {
        string line;
        lock (Totals)
        {
            line = string.Join(", ", Totals.OrderByDescending(k => k.Value.Ticks)
                .Select(k => $"{k.Key} {k.Value.Count}x {k.Value.Ticks * 1000.0 / Stopwatch.Frequency:F0} ms"));
            Totals.Clear();
        }
        App.Log("idle profile (last minute): " + line);
    }
}
