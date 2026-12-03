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
            foreach (var key in new[] { inproc, inproc.CreateSubKey(version) })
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
