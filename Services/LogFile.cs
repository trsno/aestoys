using System.IO;

namespace Aestoys.Services;

/// <summary>Appends to a log next to the settings; past 1 MB the log moves to name.old (replacing the last one).</summary>
internal static class LogFile
{
    private const long MaxBytes = 1 << 20;
    private static readonly object Gate = new();

    public static void Append(string name, string text)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppSettings.Dir);
                string path = Path.Combine(AppSettings.Dir, name);
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes) File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, text);
            }
        }
        catch { }
    }
}
