using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Aestoys.Services;
using Microsoft.Win32;

namespace Aestoys.Features.Tools;

/// <summary>
/// File Explorer's right-click menu, through Nilesoft Shell (github.com/moudey/Shell, MIT; built
/// from Native\NilesoftShell with a few fixes, see PATCHES.md there). Shell's DLL runs inside
/// Explorer and redraws and rearranges the menu from a script, shell.nss.
///
/// aestoys registers the DLL for the current user only (no administrator rights), keeps the
/// script in %APPDATA%\aestoys\nilesoft\ and writes aestoys-menu.nss there from the settings:
/// which items show always, only with Shift held, or never. Shell notices the change on the next
/// right-click (it watches shell.nss's time stamp, so that file is touched too).
/// </summary>
internal static class NilesoftShell
{


    /// <summary>A menu item aestoys can show, move behind Shift or hide. <see cref="Id"/> is Shell's
    /// language-independent id (id.copy_as_path); otherwise <see cref="Find"/> matches the title
    /// (a plain word matches anywhere in the title, '"Open"' only the exact title).</summary>
    public sealed record Item(string Key, string Label, string? Id = null, string? Find = null, MenuVisibility Default = MenuVisibility.Show);

    /// <summary>The item's setting; items not set yet use their <see cref="Item.Default"/>.</summary>
    public static MenuVisibility Visibility(ContextMenuSettings s, Item i) => s.Items.TryGetValue(i.Key, out var v) ? v : i.Default;

    public static void SetVisibility(ContextMenuSettings s, Item i, MenuVisibility v)
    {
        if (v == i.Default) s.Items.Remove(i.Key); else s.Items[i.Key] = v;
    }

    public static readonly (string Group, Item[] Items)[] Catalog =
    {
        ("Open", new Item[]
        {
            new("open", "Open", Find: "\"Open\""),
            new("open_with", "Open with", Id: "open_with"),
            new("open_new_window", "Open in new window", Find: "Open in new window"),
            new("open_new_tab", "Open in new tab", Find: "Open in new tab"),
            new("open_new_process", "Open in new process", Find: "Open in new process"),
            new("open_terminal", "Open in Terminal", Find: "Open in Terminal"),
            new("edit_notepad", "Edit in Notepad", Find: "Edit in Notepad"),
            new("run_as_admin", "Run as administrator", Id: "run_as_administrator"),
            new("run_as_other", "Run as different user", Find: "Run as different user"),
            new("troubleshoot", "Troubleshoot compatibility", Find: "Troubleshoot compatibility"),
        }),
        ("Edit and organise", new Item[]
        {
            new("cut", "Cut", Id: "cut"),
            new("copy", "Copy", Id: "copy"),
            new("copy_as_path", "Copy as path", Id: "copy_as_path"),
            new("paste", "Paste", Id: "paste"),
            new("create_shortcut", "Create shortcut", Id: "create_shortcut"),
            new("delete", "Delete", Id: "delete"),
            new("rename", "Rename", Id: "rename"),
            new("compress", "Compress to ZIP file", Id: "compressed"),
            new("extract_all", "Extract all", Id: "extract_all"),
            new("new", "New", Find: "\"New\""),
            new("properties", "Properties", Id: "properties"),
        }),
        ("Pin, share and send", new Item[]
        {
            new("pin_quick_access", "Pin to Quick access", Id: "pin_to_quick_access"),
            new("pin_start", "Pin to Start", Find: "Pin to Start"),
            new("pin_taskbar", "Pin to taskbar", Find: "Pin to taskbar"),
            new("add_favorites", "Add to Favorites", Find: "Add to Favorites"),
            new("include_library", "Include in library", Find: "Include in library"),
            new("give_access", "Give access to", Id: "give_access_to"),
            new("share", "Share", Id: "share"),
            new("send_to", "Send to", Id: "send_to"),
            new("cast", "Cast to Device", Find: "Cast to Device"),
            new("previous_versions", "Restore previous versions", Id: "restore_previous_versions"),
            new("print", "Print", Id: "print"),
            new("desktop_background", "Set as desktop background", Find: "Set as desktop background"),
        }),
        ("Folder and desktop background", new Item[]
        {
            new("view", "View", Id: "view"),
            new("sort_by", "Sort by", Id: "sort_by"),
            new("group_by", "Group by", Find: "Group by"),
            new("refresh", "Refresh", Id: "refresh"),
            new("undo", "Undo", Id: "undo"),
            new("customize_folder", "Customize this folder", Id: "customize_this_folder"),
            new("display_settings", "Display settings", Find: "Display settings"),
            new("personalize", "Personalize", Find: "Personalize"),
        }),
        ("Other apps (every item with the name in its title)", new Item[]
        {
            new("clipchamp", "Edit with Clipchamp", Find: "Edit with Clipchamp", Default: MenuVisibility.Hidden),
            new("defender", "Scan with Microsoft Defender", Find: "Scan with Microsoft Defender"),
            new("malwarebytes", "Malwarebytes", Find: "Malwarebytes"),
            new("7zip", "7-Zip", Find: "7-Zip"),
            new("mega", "MEGA", Find: "MEGA"),
            new("sharex", "ShareX", Find: "ShareX"),
            new("mpc_hc", "MPC-HC", Find: "MPC-HC"),
            new("mediainfo", "MediaInfo", Find: "MediaInfo"),
            new("open_with_app", "\"Open with …\" items from apps (Open with Code, …)", Find: "Open with"),
        }),
    };

    private const string Clsid = "{BAE3934B-8A6A-4BFB-81BD-3FC599A1BAF1}";
    // Folder extensions role: Explorer loads every Drive\shellex\FolderExtensions DLL while it starts,
    // so Shell's taskbar hook is in before the first right-click (the installer got this from its
    // machine-wide icon overlay).
    private const string FolderExtClsid = "{BAE3934B-8A6A-4BFB-81BD-3FC599A1BAF3}";
    private const string FolderExtKey = @"Software\Classes\Drive\shellex\FolderExtensions\" + FolderExtClsid;
    // Windows 11's new right-click menu. Since the November 2026 update (26H2) it has a second class,
    // and while either is active Explorer never shows the classic menu Shell hooks. An empty
    // InprocServer32 per user turns each off. Only the ones aestoys created are removed again.
    private static readonly string[] NewMenuClsids = { "{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}", "{51668040-5e31-4023-bbe3-149163bd80f1}" };
    private const string CreatedNewMenuKeysValue = "aestoysClassicMenuKeys";
    private const string HandlerName = " @nilesoft.shell";   // Shell's own name for its handler key
    private static readonly string[] HandlerTypes = { "*", "Directory", "Drive", "Folder", @"Directory\Background", "DesktopBackground", "LibraryFolder", @"LibraryFolder\Background" };
    private const string ShellKey = @"Software\Nilesoft\Shell";
    private static readonly string InstalledDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Nilesoft Shell");

    public static string ConfigDir { get; } = Path.Combine(AppSettings.Dir, "nilesoft");
    public static string ConfigPath => Path.Combine(ConfigDir, "shell.nss");
    public static string MenuPath => Path.Combine(ConfigDir, "aestoys-menu.nss");
    private const string ImportLine = "import 'aestoys-menu.nss'";

    /// <summary>The newest build next to aestoys.exe (nilesoft\&lt;hash&gt;\shell.dll), or null.</summary>
    public static string? Dll()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "nilesoft");
        if (!Directory.Exists(root)) return null;
        return Directory.GetDirectories(root)
            .Select(d => new FileInfo(Path.Combine(d, "shell.dll")))
            .Where(f => f.Exists)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName;
    }

    /// <summary>The installer version (HKLM registration) is still there; it would keep its own menu.</summary>
    public static bool InstallerVersionPresent()
    {
        using var k = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\CLSID\{Clsid}");
        return k is not null;
    }

    /// <summary>Registers or unregisters Shell and writes the menu rules. Safe to call repeatedly.</summary>
    public static void Apply(AppSettings settings)
    {
        var s = settings.Tools.ContextMenu;
        if (!s.Enabled)
        {
            if (IsRegisteredForUser()) Unregister();
            return;
        }
        string? dll = Dll();
        if (dll is null) return;   // a dev build without the binaries: leave things as they are
        EnsureConfig(dll);
        WriteMenu(s);
        Register(dll);
        CleanOldBuilds(dll);
    }

    // ------------------------------------------------------------------ config

    /// <summary>
    /// First run: take the config of an installed Nilesoft Shell (shell.nss, imports, scripts) so the
    /// menu stays as it was, or else Shell's stock config. Paths into the old install folder are
    /// pointed at the copy. Then make sure shell.nss imports aestoys' rules.
    /// </summary>
    private static void EnsureConfig(string dll)
    {
        if (!File.Exists(ConfigPath))
        {
            Directory.CreateDirectory(ConfigDir);
            bool fromInstall = File.Exists(Path.Combine(InstalledDir, "shell.nss"));
            string from = fromInstall ? InstalledDir : Path.GetDirectoryName(dll)!;
            File.Copy(Path.Combine(from, "shell.nss"), ConfigPath);
            foreach (var sub in new[] { "imports", "scripts" })
                if (Directory.Exists(Path.Combine(from, sub))) CopyDir(Path.Combine(from, sub), Path.Combine(ConfigDir, sub));
            if (fromInstall)
            {
                foreach (var f in Directory.EnumerateFiles(ConfigDir, "*.nss", SearchOption.AllDirectories))
                {
                    string text = File.ReadAllText(f);
                    string moved = text.Replace(InstalledDir + @"\", ConfigDir + @"\", StringComparison.OrdinalIgnoreCase);
                    if (moved != text) File.WriteAllText(f, moved, new UTF8Encoding(false));
                }
            }
            App.Log($"nilesoft: config copied from {from}");
        }
        string nss = File.ReadAllText(ConfigPath);
        if (!nss.Contains(ImportLine, StringComparison.OrdinalIgnoreCase))
        {
            // Right after the last top-level import (theme, images), so the rules come before the
            // script's own renames and moves; otherwise at the end.
            var lines = nss.Split('\n').ToList();
            int at = lines.FindLastIndex(l => l.TrimStart().StartsWith("import ", StringComparison.Ordinal) && !char.IsWhiteSpace(l.FirstOrDefault()));
            lines.Insert(at < 0 ? lines.Count : at + 1, ImportLine + (nss.Contains("\r\n") ? "\r" : ""));
            File.WriteAllText(ConfigPath, string.Join('\n', lines), new UTF8Encoding(false));
        }
    }

    /// <summary>The rules for the settings, as Shell script.</summary>
    public static string MenuScript(ContextMenuSettings s)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// Written by aestoys from its Context menu settings. Changes here are overwritten;");
        sb.AppendLine("// put your own rules in shell.nss.");
        var all = Catalog.SelectMany(g => g.Items).ToList();
        foreach (var (mode, rule) in new[] { (MenuVisibility.ShiftOnly, "modify"), (MenuVisibility.Hidden, "remove") })
        {
            var items = all.Where(i => Visibility(s, i) == mode).ToList();
            string shift = mode == MenuVisibility.ShiftOnly ? "!key.shift() and " : "";
            string tail = mode == MenuVisibility.ShiftOnly ? " vis=vis.remove" : "";
            string label = mode == MenuVisibility.ShiftOnly ? "Only when Shift is held while right-clicking" : "Never shown";
            var ids = items.Where(i => i.Id is not null).Select(i => "id." + i.Id).ToList();
            var finds = items.Where(i => i.Find is not null).Select(i => i.Find!).ToList();
            if (ids.Count + finds.Count > 0) sb.AppendLine().AppendLine("// " + label);
            if (ids.Count > 0)
                sb.AppendLine($"{rule}(mode=mode.multiple where={shift}this.id({string.Join(", ", ids)}){tail})");
            // Exact titles ('"Open"') get a rule each, as Shell's own examples write them; the rest share one.
            string where = shift.Length > 0 ? " where=!key.shift()" : "";
            var exact = finds.Where(f => f.StartsWith('"')).ToList();
            var partial = finds.Except(exact).ToList();
            if (partial.Count > 0) sb.AppendLine($"{rule}(mode=mode.multiple{where} find='{string.Join("|", partial)}'{tail})");
            foreach (var f in exact) sb.AppendLine($"{rule}(mode=mode.multiple{where} find='{f}'{tail})");
        }
        if (s.HideDisabledItems)
            sb.AppendLine().AppendLine("// Greyed-out items").AppendLine("modify(mode=mode.multiple where=this.disabled vis=vis.remove)");
        return sb.ToString();
    }

    private static void WriteMenu(ContextMenuSettings s)
    {
        string script = MenuScript(s);
        if (File.Exists(MenuPath) && File.ReadAllText(MenuPath) == script) return;
        File.WriteAllText(MenuPath, script, new UTF8Encoding(false));
        // Shell only watches shell.nss itself; touching it makes the next right-click reload.
        File.SetLastWriteTimeUtc(ConfigPath, DateTime.UtcNow);
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string dest = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest, overwrite: false);
        }
    }

    // ------------------------------------------------------------------ registration (HKCU)

    [DllImport("shell32.dll")] private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    private static bool IsRegisteredForUser()
    {
        using var k = Registry.CurrentUser.OpenSubKey($@"Software\Classes\CLSID\{Clsid}");
        return k is not null;
    }

    private static void Register(string dll)
    {
        bool changed = false;
        using (var c = Registry.CurrentUser.CreateSubKey($@"Software\Classes\CLSID\{Clsid}"))
        {
            c.SetValue("", "Nilesoft.Shell");
            using var inproc = c.CreateSubKey("InprocServer32");
            if (!string.Equals(inproc.GetValue("") as string, dll, StringComparison.OrdinalIgnoreCase)) changed = true;
            inproc.SetValue("", dll);
            inproc.SetValue("ThreadingModel", "Apartment");
        }
        foreach (var t in HandlerTypes)
        {
            using var k = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{t}\shellex\ContextMenuHandlers\{HandlerName}");
            if (!string.Equals(k.GetValue("") as string, Clsid, StringComparison.OrdinalIgnoreCase)) { k.SetValue("", Clsid); changed = true; }
        }
        using (var c = Registry.CurrentUser.CreateSubKey($@"Software\Classes\CLSID\{FolderExtClsid}"))
        {
            c.SetValue("", "Nilesoft.Shell");
            using var inproc = c.CreateSubKey("InprocServer32");
            if (!string.Equals(inproc.GetValue("") as string, dll, StringComparison.OrdinalIgnoreCase)) changed = true;
            inproc.SetValue("", dll);
            inproc.SetValue("ThreadingModel", "Apartment");
        }
        using (var k = Registry.CurrentUser.CreateSubKey(FolderExtKey))
            k.SetValue("DriveMask", 0xff, RegistryValueKind.DWord);
        using (var k = Registry.CurrentUser.CreateSubKey(ShellKey))
        {
            if (!string.Equals(k.GetValue("config") as string, ConfigPath, StringComparison.OrdinalIgnoreCase)) { k.SetValue("config", ConfigPath); changed = true; }
            var created = ((k.GetValue(CreatedNewMenuKeysValue) as string) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
            foreach (var id in NewMenuClsids)
            {
                string path = $@"Software\Classes\CLSID\{id}\InprocServer32";
                using (var existing = Registry.CurrentUser.OpenSubKey(path)) if (existing is not null) continue;
                using (var n = Registry.CurrentUser.CreateSubKey(path)) n.SetValue("", "");
                created.Add(id); changed = true;
            }
            if (created.Count > 0) k.SetValue(CreatedNewMenuKeysValue, string.Join(";", created.Distinct()));
        }
        if (changed)
        {
            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
            App.Log("nilesoft: registered " + dll);
        }
    }

    /// <summary>Removes the per-user registration. A DLL Explorer already loaded stays loaded but
    /// stops changing menus at once: it checks the registration on every right-click.</summary>
    private static void Unregister()
    {
        foreach (var t in HandlerTypes)
            try { Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{t}\shellex\ContextMenuHandlers\{HandlerName}", false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\CLSID\{Clsid}", false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(FolderExtKey, false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\CLSID\{FolderExtClsid}", false); } catch { }
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(ShellKey, true);
            k?.DeleteValue("config", false);
            foreach (var id in ((k?.GetValue(CreatedNewMenuKeysValue) as string) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
                try { Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\CLSID\{id}", false); } catch { }
            k?.DeleteValue(CreatedNewMenuKeysValue, false);
        }
        catch { }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        App.Log("nilesoft: unregistered");
    }

    /// <summary>Deletes older builds; one Explorer still has loaded can't be deleted and is left for next time.</summary>
    private static void CleanOldBuilds(string dll)
    {
        string keep = Path.GetDirectoryName(dll)!;
        foreach (var d in Directory.GetDirectories(Path.GetDirectoryName(keep)!))
            if (!string.Equals(d, keep, StringComparison.OrdinalIgnoreCase))
                try { Directory.Delete(d, true); } catch { }
    }
}
