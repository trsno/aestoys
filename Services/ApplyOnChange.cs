using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Aestoys.Services;

/// <summary>
/// Runs a feature's "apply" only when its settings differ from the last time it worked. After an hour it runs
/// again anyway: that repairs a registration something else removed, and is when a feature looks at things
/// that aren't settings (File Converter's weekly ffmpeg check).
/// </summary>
internal sealed class ApplyOnChange(Action<string> log)
{
    private readonly Dictionary<string, (string Settings, long When)> _done = new();

    internal Func<long> Now = () => Environment.TickCount64;

    public void Run(string name, Func<object> settings, Action apply)
    {
        if (_done.TryGetValue(name, out var last) && Now() - last.When < 3_600_000 && last.Settings == Text(settings())) return;
        _done.Remove(name);   // after a failure: again at the next change
        try { apply(); }
        catch (Exception e) { log($"{name}: {e.Message}"); return; }
        _done[name] = (Text(settings()), Now());   // read again: applying can fill in settings of its own
    }

    private static string Text(object settings) => JsonSerializer.Serialize(settings, settings.GetType());
}
