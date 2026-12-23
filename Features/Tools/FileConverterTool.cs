using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Aestoys.Services;
using Microsoft.Win32;

namespace Aestoys.Features.Tools;

/// <summary>
/// File Converter (github.com/Tichau/FileConverter, GPL-3; .NET 10 port in Native\FileConverter):
/// right-click files > File Converter > a preset. It stays its own program in fileconverter\ next to
/// aestoys.exe. Its Explorer extension is a .NET Framework COM DLL, registered here for this user only
/// (HKCU, like RegAsm /codebase would write it), so no administrator rights are needed; each build of
/// it sits in fileconverter\ext\&lt;hash&gt;\ because Explorer keeps the one it loaded open.
/// </summary>
public static class FileConverterTool
{
    private const string Clsid = "{af9b72b5-f4e4-44b0-a3d9-b55b748efe90}";
    private const string ClassName = "FileConverterExtension.FileConverterExtension";
    private const string HandlerKey = @"Software\Classes\*\shellex\ContextMenuHandlers\FileConverterExtension";
    private const string AppKey = @"Software\FileConverter";

    public static string Folder => Path.Combine(AppContext.BaseDirectory, "fileconverter");
    public static string Exe => Path.Combine(Folder, "FileConverter.exe");

    [DllImport("shell32.dll")] private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    /// <summary>The newest extension build, or null when this copy of aestoys has none (a dev build).</summary>
    private static string? ExtensionDll()
    {
        string root = Path.Combine(Folder, "ext");
        if (!Directory.Exists(root) || !File.Exists(Exe)) return null;
        return Directory.GetDirectories(root)
            .Select(d => new FileInfo(Path.Combine(d, "FileConverterExtension.dll")))
            .Where(f => f.Exists && File.Exists(Path.Combine(f.DirectoryName!, "SharpShell.dll")))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName;
    }

    public static void Apply(AppSettings settings)
    {
        var s = settings.Tools.FileConverter;
        if (!s.InstallChecked)
        {
            // A File Converter registered on its own before: keep right-click > Convert working, now from here.
            s.InstallChecked = true;
            using (var k = Registry.CurrentUser.OpenSubKey(AppKey)) if (k?.GetValue("Path") is string) s.Enabled = true;
            settings.Save();
        }
        RemoveMachineRegistration();
        string? dll = ExtensionDll();
        if (!s.Enabled)
        {
            if (IsRegisteredHere()) Unregister();
            return;
        }
        if (dll is null) return;
        bool firstTime = Register(dll);
        if (firstTime) RunQuiet("--post-install-init");   // default presets, as the installer does
        CleanOldBuilds(dll);
        // ffmpeg.exe isn't shipped: fetch it when missing, and look for a newer build once a week.
        // Apply runs on every settings change: after a failed try (no internet), not again for an hour.
        if ((!File.Exists(Ffmpeg) || DateTime.Now - s.FfmpegChecked > TimeSpan.FromDays(7))
            && (_ffmpegTried == 0 || Environment.TickCount64 - _ffmpegTried > 3_600_000))
        {
            _ffmpegTried = Math.Max(1, Environment.TickCount64);
            _ = UpdateFfmpegAsync(settings, quiet: File.Exists(Ffmpeg));
        }
    }

    private static long _ffmpegTried;   // Environment.TickCount64 of the last automatic try, 0 = none

    // ------------------------------------------------------------------ ffmpeg

    // gyan.dev's "essentials" release build (one static ffmpeg.exe, GPL), from gyan's own GitHub mirror:
    // gyan.dev itself serves the app only a few KB/s, GitHub's CDN the same file at full speed, and the
    // release data carries each package's SHA-256.
    private const string FfmpegReleaseApi = "https://api.github.com/repos/GyanD/codexffmpeg/releases/latest";
    // Next to File Converter if aestoys may write there, else (Program Files) in the user's own data
    // folder. File Converter looks in both, in this order (ConversionJob_FFMPEG.FfmpegPath).
    private static readonly Lazy<string> _ffmpegFolder = new(() =>
    {
        string own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "aestoys", "fileconverter");
        if (File.Exists(Path.Combine(Folder, "ffmpeg.exe")) || !Directory.Exists(Folder) || CanWrite(Folder)) return Folder;
        Directory.CreateDirectory(own);
        return own;
    });
    public static string Ffmpeg => Path.Combine(_ffmpegFolder.Value, "ffmpeg.exe");
    private static string FfmpegVersionFile => Path.Combine(_ffmpegFolder.Value, "ffmpeg.version");

    internal static bool CanWrite(string folder)
    {
        try { using (File.Create(Path.Combine(folder, Path.GetRandomFileName()), 1, FileOptions.DeleteOnClose)) return true; }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return false; }
    }
    private static int _ffmpegBusy;

    /// <summary>The installed ffmpeg version (as gyan.dev names it), or null when there is none.</summary>
    public static string? FfmpegVersion()
    {
        if (!File.Exists(Ffmpeg)) return null;
        try { if (File.Exists(FfmpegVersionFile)) return File.ReadAllText(FfmpegVersionFile).Trim(); } catch { }
        if (Services.Elevation.IsElevated && Services.Elevation.FolderIsOpen(_ffmpegFolder.Value)) return "unknown";   // don't run it with administrator rights
        try
        {
            // A copy that came without a version file: ask it ("ffmpeg version 8.0.1-essentials_build-...").
            using var p = Process.Start(new ProcessStartInfo(Ffmpeg, "-hide_banner -version") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            string line = p.StandardOutput.ReadLine() ?? "";
            p.WaitForExit(5000);
            var m = System.Text.RegularExpressions.Regex.Match(line, @"^ffmpeg version (\d+(?:\.\d+)*)");
            if (m.Success) { File.WriteAllText(FfmpegVersionFile, m.Groups[1].Value); return m.Groups[1].Value; }
        }
        catch { }
        return "unknown";
    }

    public static bool FfmpegUpdating => _ffmpegBusy != 0;

    /// <summary>
    /// Downloads the latest ffmpeg.exe when it's missing or older. The package is
    /// checked against the SHA-256 GitHub lists for it before anything is replaced. A running conversion keeps the
    /// old copy (renamed aside), the next one gets the new one. Returns a line for the user; with
    /// <paramref name="notify"/> off, showing it is up to the caller.
    /// </summary>
    public static async System.Threading.Tasks.Task<string> UpdateFfmpegAsync(AppSettings settings, bool quiet, bool notify = true)
    {
        if (System.Threading.Interlocked.Exchange(ref _ffmpegBusy, 1) != 0) return "ffmpeg is already being downloaded.";
        string tmpZip = Path.Combine(_ffmpegFolder.Value, "ffmpeg.download.zip"), tmpExe = Ffmpeg + ".new";
        try
        {
            if (!Directory.Exists(Folder)) return "File Converter isn't in this copy of aestoys.";
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("aestoys");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            using var release = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync(FfmpegReleaseApi));
            string latest = release.RootElement.GetProperty("tag_name").GetString() ?? "";
            if (!System.Text.RegularExpressions.Regex.IsMatch(latest, @"^\d+(\.\d+)*$")) throw new InvalidDataException("unexpected version \"" + latest + "\"");
            var asset = release.RootElement.GetProperty("assets").EnumerateArray()
                .FirstOrDefault(a => a.GetProperty("name").GetString() == $"ffmpeg-{latest}-essentials_build.zip");
            if (asset.ValueKind != System.Text.Json.JsonValueKind.Object) throw new InvalidDataException($"no essentials package in release {latest}");
            string url = asset.GetProperty("browser_download_url").GetString()!;
            string want = (asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "").Replace("sha256:", "").ToLowerInvariant();
            if (want.Length != 64) throw new InvalidDataException("the release has no SHA-256 for the package");
            string? have = await System.Threading.Tasks.Task.Run(FfmpegVersion);
            settings.Tools.FileConverter.FfmpegChecked = DateTime.Now;
            settings.Save();
            if (have == latest) return $"ffmpeg {latest} is the latest.";

            using (var resp = await http.GetAsync(url, System.Net.Http.HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var dst = File.Create(tmpZip);
                await src.CopyToAsync(dst);
            }
            string got;
            await using (var f = File.OpenRead(tmpZip))
                got = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(f)).ToLowerInvariant();
            if (got != want) throw new InvalidDataException("the download doesn't match its SHA-256");
            await System.Threading.Tasks.Task.Run(() =>
            {
                using var zip = System.IO.Compression.ZipFile.OpenRead(tmpZip);
                var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("no bin/ffmpeg.exe in the package");
                System.IO.Compression.ZipFileExtensions.ExtractToFile(entry, tmpExe, true);
            });
            string old = Ffmpeg + ".old";
            try { File.Delete(old); } catch { }
            if (File.Exists(Ffmpeg)) File.Move(Ffmpeg, old, true);   // renaming works while it runs
            try { File.Move(tmpExe, Ffmpeg); }
            catch when (File.Exists(old)) { File.Move(old, Ffmpeg); throw; }   // keep the working copy
            try { File.Delete(old); } catch { }
            File.WriteAllText(FfmpegVersionFile, latest);
            App.Log($"file converter: ffmpeg {have ?? "(none)"} -> {latest}");
            string msg = have is null ? $"ffmpeg {latest} downloaded." : $"ffmpeg updated from {have} to {latest}.";
            if (notify && (!quiet || have is not null)) App.Notify("File Converter", msg);
            return msg;
        }
        catch (Exception ex)
        {
            App.Log("file converter: ffmpeg download: " + ex.Message);
            if (notify && !quiet) App.Notify("File Converter", "Couldn't download ffmpeg: " + ex.Message);
            return "Couldn't download ffmpeg: " + ex.Message;
        }
        finally
        {
            try { File.Delete(tmpZip); } catch { }
            try { File.Delete(tmpExe); } catch { }
            System.Threading.Interlocked.Exchange(ref _ffmpegBusy, 0);
        }
    }

    /// <summary>Opens File Converter's own settings (presets, formats).</summary>
    public static void OpenSettings()
    {
        if (File.Exists(Exe)) Process.Start(new ProcessStartInfo(Exe, "--settings") { UseShellExecute = false });
    }

    private static bool IsRegisteredHere()
    {
        using var k = Registry.CurrentUser.OpenSubKey($@"Software\Classes\CLSID\{Clsid}");
        return k is not null;
    }

    /// <summary>Writes the per-user registration; true when File Converter wasn't set up for this copy yet.</summary>
    private static bool Register(string dll)
    {
        bool changed = false;
        string codeBase = new Uri(dll).AbsoluteUri;   // file:///C:/...
        string assembly = System.Reflection.AssemblyName.GetAssemblyName(dll).FullName;
        string version = System.Reflection.AssemblyName.GetAssemblyName(dll).Version?.ToString() ?? "1.0.0.0";
        using (var c = Registry.CurrentUser.CreateSubKey($@"Software\Classes\CLSID\{Clsid}"))
        {
            c.SetValue("", ClassName);
            using (var p = c.CreateSubKey("ProgId")) p.SetValue("", ClassName);
            using (c.CreateSubKey(@"Implemented Categories\{62C8FE65-4EBB-45e7-B440-6E39B2CDBF29}")) { }
            using var inproc = c.CreateSubKey("InprocServer32");
            if (!string.Equals(inproc.GetValue("CodeBase") as string, codeBase, StringComparison.OrdinalIgnoreCase)) changed = true;
            using var versioned = inproc.CreateSubKey(version);
            foreach (var key in new[] { inproc, versioned })
            {
                key.SetValue("Class", ClassName);
                key.SetValue("Assembly", assembly);
                key.SetValue("RuntimeVersion", "v4.0.30319");
                key.SetValue("CodeBase", codeBase);
            }
            inproc.SetValue("", "mscoree.dll");
            inproc.SetValue("ThreadingModel", "Both");
            foreach (var old in inproc.GetSubKeyNames().Where(n => n != version)) inproc.DeleteSubKeyTree(old, false);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(HandlerKey))
            if (!string.Equals(k.GetValue("") as string, Clsid, StringComparison.OrdinalIgnoreCase)) { k.SetValue("", Clsid); changed = true; }
        bool first;
        using (var k = Registry.CurrentUser.CreateSubKey(AppKey))
        {
            first = !string.Equals(k.GetValue("Path") as string, Exe, StringComparison.OrdinalIgnoreCase);
            if (first) { k.SetValue("Path", Exe); changed = true; }
        }
        if (changed)
        {
            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
            App.Log("file converter: registered " + dll);
        }
        return first;
    }

    /// <summary>Removes the registration; File Converter's own settings and presets stay.</summary>
    private static void Unregister()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(HandlerKey, false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\CLSID\{Clsid}", false); } catch { }
        try { using var k = Registry.CurrentUser.OpenSubKey(AppKey, true); k?.DeleteValue("Path", false); } catch { }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        App.Log("file converter: unregistered");
    }

    /// <summary>
    /// File Converter installed on its own registers the extension for all users (HKLM, needs admin).
    /// That registration points at the old copy; once aestoys runs as administrator it removes it, so
    /// only the per-user one (pointing here) is left.
    /// </summary>
    private static void RemoveMachineRegistration()
    {
        if (!Elevation.IsElevated) return;
        try
        {
            using (var k = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\CLSID\{Clsid}\InprocServer32"))
            {
                if (k is null) return;
                if (k.GetValue("CodeBase") is string cb && cb.Contains("/fileconverter/ext/", StringComparison.OrdinalIgnoreCase)
                    && cb.Contains(new Uri(AppContext.BaseDirectory).AbsoluteUri, StringComparison.OrdinalIgnoreCase)) return;
            }
            Registry.LocalMachine.DeleteSubKeyTree($@"SOFTWARE\Classes\CLSID\{Clsid}", false);
            Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Classes\*\shellex\ContextMenuHandlers\FileConverterExtension", false);
            Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Classes\FileConverterExtension.FileConverterExtension", false);
            using (var a = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Approved", true))
                a?.DeleteValue(Clsid, false);
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            App.Log("file converter: removed the old all-users registration");
        }
        catch (Exception ex) { App.Log("file converter: old registration: " + ex.Message); }
    }

    private static void RunQuiet(string args)
    {
        try { Process.Start(new ProcessStartInfo(Exe, args) { UseShellExecute = false, CreateNoWindow = true }); }
        catch (Exception ex) { App.Log("file converter: " + ex.Message); }
    }

    /// <summary>Deletes older extension builds; one Explorer still has loaded can't be and is left for next time.</summary>
    private static void CleanOldBuilds(string dll)
    {
        string keep = Path.GetDirectoryName(dll)!;
        foreach (var d in Directory.GetDirectories(Path.GetDirectoryName(keep)!))
            if (!string.Equals(d, keep, StringComparison.OrdinalIgnoreCase))
                try { Directory.Delete(d, true); } catch { }
    }
}
