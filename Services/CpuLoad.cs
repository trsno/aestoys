using System;
using System.Runtime.InteropServices;

namespace Aestoys.Services;

/// <summary>
/// System-wide CPU use between two moments, from GetSystemTimes (one cheap call each, no timer).
/// <see cref="Mark"/> starts a window; <see cref="SinceMark"/> reads how busy all cores were since.
/// </summary>
internal static class CpuLoad
{
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    private static long _idle, _busyTotal;
    private static long _markedAt;

    public static void Mark()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return;
        _idle = idle;
        _busyTotal = kernel + user;   // kernel time includes idle time
        _markedAt = Environment.TickCount64;
    }

    /// <summary>Fraction (0..1) of all CPU time that was busy since the last Mark, or null if too short a window to tell.</summary>
    public static double? SinceMark()
    {
        if (_markedAt == 0 || Environment.TickCount64 - _markedAt < 40) return null;
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        long total = kernel + user - _busyTotal, idleDelta = idle - _idle;
        if (total <= 0) return null;
        return Math.Clamp(1 - (double)idleDelta / total, 0, 1);
    }
}
