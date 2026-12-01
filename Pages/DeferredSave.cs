using System;
using System.Windows.Threading;
using Aestoys.Services;

namespace Aestoys.Pages;

/// <summary>
/// Saves settings (and re-applies them to the features) shortly after the last change, for controls
/// that change continuously: a slider drag or typing would otherwise save and re-apply dozens of
/// times. Flushed when the settings window closes and when aestoys exits.
/// </summary>
internal static class DeferredSave
{
    private static DispatcherTimer? _timer;
    private static bool _apply;

    public static void Request(bool apply, int delayMs = 300)
    {
        _apply |= apply;
        _timer ??= new DispatcherTimer(DispatcherPriority.Background) { };
        _timer.Tick -= OnTick;
        _timer.Tick += OnTick;
        _timer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _timer.Stop();
        _timer.Start();
    }

    public static void Flush()
    {
        if (_timer?.IsEnabled != true) return;
        Commit();
    }

    private static void OnTick(object? sender, EventArgs e) => Commit();

    private static void Commit()
    {
        _timer?.Stop();
        bool apply = _apply;
        _apply = false;
        App.Settings.Save();
        if (apply) App.ApplyFeatureSettings();
    }
}
