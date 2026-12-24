using System;
using System.Windows.Threading;
using Aestoys.Services;
using Microsoft.Win32;

namespace Aestoys.Features.Tools;

/// <summary>
/// Water reminders: every N minutes a notification says to drink some water. Unlike the eye rest
/// reminder, locking the PC doesn't start the countdown again (being away isn't drinking): one that
/// comes due while the PC is locked is shown once, right after unlocking.
/// </summary>
internal sealed class WaterReminder : IDisposable
{
    public const string Title = "Water reminder";
    public const string Message = "Time to drink some water.";

    private readonly AppSettings _settings;
    private readonly Action _show;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Normal);
    private bool _locked, _due;

    private WaterReminderSettings S => _settings.Tools.Water;

    public WaterReminder(AppSettings settings, Action? show = null)
    {
        _settings = settings;
        _show = show ?? (() => App.Notify(Title, Message));
        _timer.Tick += (_, _) => Remind();
        SystemEvents.SessionSwitch += OnSessionSwitch;
        ApplySettings();
    }

    public DateTime? Next { get; private set; }

    public void ApplySettings()
    {
        if (!S.Enabled) { _timer.Stop(); Next = null; _due = false; return; }
        var interval = TimeSpan.FromMinutes(Math.Clamp(S.IntervalMinutes, 1, 480));
        if (_timer.IsEnabled && _timer.Interval == interval) return;
        Restart(interval);
    }

    private void Restart(TimeSpan interval)
    {
        _timer.Stop();
        _timer.Interval = interval;
        _timer.Start();
        Next = DateTime.Now + interval;
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
            _timer.Dispatcher.BeginInvoke(() => SetLocked(e.Reason == SessionSwitchReason.SessionLock));
    }

    internal void SetLocked(bool locked)
    {
        _locked = locked;
        if (locked || !_due) return;
        Restart(_timer.Interval);   // a full interval after the one shown now
        Remind();
    }

    internal void Remind()
    {
        if (!S.Enabled) return;
        Next = DateTime.Now + _timer.Interval;
        _due = _locked;
        if (!_locked) _show();
    }

    public void Dispose()
    {
        _timer.Stop();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
    }
}
