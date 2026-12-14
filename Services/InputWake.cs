using System;
using System.Threading;
using System.Windows.Threading;
using Aestoys.Interop;

namespace Aestoys.Services;

/// <summary>
/// Lets polling features slow down while nobody uses the PC: a feature calls Arm() when it goes
/// slow, and the first key or mouse event after that raises Woke on the UI thread (once), so it
/// can return to its quick checks at once instead of at its next slow tick.
/// </summary>
internal static class InputWake
{
    private static volatile bool _armed;
    private static int _posted;
    private static Dispatcher? _ui;

    /// <summary>Raised on the UI thread by the first input after Arm().</summary>
    public static event Action? Woke;

    /// <summary>Whether input reaches us (the hooks are installed); without it nothing may go slow.</summary>
    public static bool Available { get; private set; }

    public static void Attach(KeyboardHook? keyboard, MouseHook? mouse, Dispatcher ui)
    {
        _ui = ui;
        keyboard?.Add((_, _, _, _) => { Poke(); return false; });
        mouse?.Add((_, _, _, _) => { Poke(); return false; });
        Available = keyboard is not null && mouse is not null;
    }

    public static void Arm() => _armed = true;

    /// <summary>On a hook thread: cheap unless armed, and then posts once.</summary>
    private static void Poke()
    {
        if (!_armed || _ui is null || Interlocked.Exchange(ref _posted, 1) != 0) return;
        _ui.BeginInvoke(() =>
        {
            _posted = 0;
            if (!_armed) return;
            _armed = false;
            Woke?.Invoke();
        });
    }

    /// <summary>Milliseconds since the last keyboard, mouse or touch input anywhere.</summary>
    public static uint IdleMs()
    {
        var li = new LASTINPUTINFO { cbSize = 8 };
        return GetLastInputInfo(ref li) ? (uint)Environment.TickCount - li.dwTime : 0;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
}
