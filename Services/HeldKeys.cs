using System;
using System.Collections.Generic;

namespace Aestoys.Services;

/// <summary>
/// Keys whose press was swallowed: their repeats and release are swallowed too. A release can go
/// unseen (the PC was locked, or an administrator prompt was up). A key held down repeats at least
/// every second, so one that comes back after longer is a new press, not a repeat.
/// Hook thread only.
/// </summary>
internal sealed class HeldKeys
{
    private const long RepeatMs = 1500;
    private readonly Dictionary<int, long> _last = new();

    internal Func<long> Now = () => Environment.TickCount64;   // replaced in tests

    public void Press(int vk) => _last[vk] = Now();

    /// <summary>True if this key-down is a repeat of a held key.</summary>
    public bool IsRepeat(int vk)
    {
        if (!_last.TryGetValue(vk, out long last)) return false;
        long now = Now();
        if (now - last > RepeatMs) { _last.Remove(vk); return false; }
        _last[vk] = now;
        return true;
    }

    /// <summary>True (and forgotten) if the key being released was swallowed.</summary>
    public bool Release(int vk) => _last.Remove(vk);
}
