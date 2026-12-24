using System;
using System.Collections.Generic;

namespace Aestoys.Services;

// Utilities carried over from PowerToys. Defaults are the values the user had in PowerToys; every
// utility starts switched off and is turned on by the one-time PowerToys import (PowerToysImport).

public enum AwakeMode { Off, Indefinite, Timed, Until }

public sealed class AwakeSettings
{
    public bool Enabled { get; set; } = false;
    public AwakeMode Mode { get; set; } = AwakeMode.Off;
    public bool KeepDisplayOn { get; set; } = true;
    public int IntervalHours { get; set; } = 1;
    public int IntervalMinutes { get; set; } = 0;
    /// <summary>When a Timed/Until session ends (absolute, so it survives restarts).</summary>
    public DateTime? ExpiresAt { get; set; }
}

public sealed class AlwaysOnTopSettings
{
    public bool Enabled { get; set; } = false;
    public Hotkey Hotkey { get; set; } = Hotkey.Parse("Win+Ctrl+T");
    public Hotkey IncreaseOpacity { get; set; } = Hotkey.Parse("Win+Ctrl+=");
    public Hotkey DecreaseOpacity { get; set; } = Hotkey.Parse("Win+Ctrl+-");
    public bool ShowFrame { get; set; } = true;
    public int FrameThickness { get; set; } = 7;
    public string FrameColor { get; set; } = "#0058CC";
    public int FrameOpacity { get; set; } = 40;
    public bool FrameUsesAccentColor { get; set; } = true;
    public bool RoundCorners { get; set; } = true;
    public bool Sound { get; set; } = true;
    public bool SkipInGameMode { get; set; } = true;
    public string ExcludedApps { get; set; } = "";
}

public enum ColorPickerActivation { OpenEditor, OpenColorPicker }
public enum ColorPickerClick { PickColorThenEditor, PickColorAndClose, Close }

public sealed class ColorPickerSettings
{
    public bool Enabled { get; set; } = false;
    public Hotkey Hotkey { get; set; } = Hotkey.Parse("Win+Shift+C");
    public ColorPickerActivation Activation { get; set; } = ColorPickerActivation.OpenColorPicker;
    public ColorPickerClick PrimaryClick { get; set; } = ColorPickerClick.PickColorAndClose;
    public ColorPickerClick MiddleClick { get; set; } = ColorPickerClick.PickColorThenEditor;
    public ColorPickerClick SecondaryClick { get; set; } = ColorPickerClick.Close;
    /// <summary>Format copied to the clipboard (one of the format names below).</summary>
    public string CopiedFormat { get; set; } = "HEX";
    public bool ShowColorName { get; set; } = true;
    public int HistoryLimit { get; set; } = 20;
    public List<string> History { get; set; } = new();
    /// <summary>Format name → (shown in the editor, template). PowerToys template syntax.</summary>
    public Dictionary<string, ColorFormat> Formats { get; set; } = ColorFormat.Defaults();
}

public sealed class ColorFormat
{
    public bool Visible { get; set; }
    public string Template { get; set; } = "";

    public static Dictionary<string, ColorFormat> Defaults() => new()
    {
        ["HEX"] = new() { Visible = true, Template = "%Rex%Grx%Blx" },
        ["RGB"] = new() { Visible = false, Template = "rgb(%Re, %Gr, %Bl)" },
        ["HSL"] = new() { Visible = false, Template = "hsl(%Hu, %Sl%, %Ll%)" },
        ["HSV"] = new() { Visible = false, Template = "hsv(%Hu, %Sb%, %Va%)" },
        ["CMYK"] = new() { Visible = false, Template = "cmyk(%Cy%, %Ma%, %Ye%, %Bk%)" },
        ["HSB"] = new() { Visible = false, Template = "hsb(%Hu, %Sb%, %Br%)" },
        ["HSI"] = new() { Visible = false, Template = "hsi(%Hu, %Si%, %In%)" },
        ["HWB"] = new() { Visible = false, Template = "hwb(%Hu, %Wh%, %Bn%)" },
        ["NCol"] = new() { Visible = false, Template = "%Hn, %Wh%, %Bn%" },
        ["Decimal"] = new() { Visible = false, Template = "%Dv" },
        ["HEX Int"] = new() { Visible = false, Template = "0xFF%ReX%GrX%BlX" },
        ["VEC4"] = new() { Visible = false, Template = "(%Reff, %Grff, %Blff, 1f)" },
    };
}

public sealed class CropAndLockSettings
{
    public bool Enabled { get; set; } = false;
    public Hotkey ThumbnailHotkey { get; set; } = Hotkey.Parse("Win+Ctrl+Shift+T");
}

public sealed class LocksmithSettings
{
    public bool Enabled { get; set; } = false;
    /// <summary>Only in the Shift+right-click menu (PowerToys: showInExtendedContextMenu).</summary>
    public bool ExtendedMenuOnly { get; set; } = true;
}

public enum GrabModifier { Alt, Win }

public sealed class GrabAndMoveSettings
{
    public bool Enabled { get; set; } = false;
    public GrabModifier Modifier { get; set; } = GrabModifier.Win;
    /// <summary>Modifier + right-drag resizes from the nearest edge or corner.</summary>
    public bool ResizeWithRightButton { get; set; } = true;
    public bool SkipInGameMode { get; set; } = true;
    public string ExcludedApps { get; set; } = "";
}

public sealed class ZoneRect
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

/// <summary>A canvas layout: zones in reference coordinates, scaled to each monitor's work area.</summary>
public sealed class ZoneLayout
{
    public string Id { get; set; } = Guid.NewGuid().ToString("B").ToUpperInvariant();
    public string Name { get; set; } = "Layout";
    public int RefWidth { get; set; } = 1920;
    public int RefHeight { get; set; } = 1080;
    public int SensitivityRadius { get; set; } = 20;
    public List<ZoneRect> Zones { get; set; } = new();
}

public sealed class ZoneHistoryEntry
{
    public string AppPath { get; set; } = "";
    public string Monitor { get; set; } = "";
    public List<int> Zones { get; set; } = new();
}

public enum OverlapAlgorithm { Smallest, Largest, Positional, ClosestCenter }

public sealed class FancyZonesSettings
{
    public bool Enabled { get; set; } = false;
    public bool ShiftDrag { get; set; } = true;
    public bool OverrideSnapKeys { get; set; } = true;
    public OverlapAlgorithm OverlapAlgorithm { get; set; } = OverlapAlgorithm.Positional;
    public bool MoveOnDisplayChange { get; set; } = true;
    public bool MoveToLastZone { get; set; } = true;
    public bool MakeDraggedWindowTransparent { get; set; } = true;
    public bool UseSystemTheme { get; set; } = true;
    public string HighlightColor { get; set; } = "#4E26D7";
    public string ZoneColor { get; set; } = "#F5FCFF";
    public string BorderColor { get; set; } = "#FFFFFF";
    public int HighlightOpacity { get; set; } = 20;
    public bool ShowZoneNumbers { get; set; } = false;
    public Hotkey EditorHotkey { get; set; } = Hotkey.Parse("Win+Shift+`");
    public string ExcludedApps { get; set; } = "";
    public List<ZoneLayout> Layouts { get; set; } = new();
    /// <summary>Layout used on every monitor unless overridden below.</summary>
    public string DefaultLayoutId { get; set; } = "";
    /// <summary>Monitor device id → layout id ("" = no zones on that monitor).</summary>
    public Dictionary<string, string> MonitorLayouts { get; set; } = new();
    public List<ZoneHistoryEntry> History { get; set; } = new();
}

public sealed class ClipboardSettings
{
    public bool Enabled { get; set; } = false;
    public Hotkey Hotkey { get; set; } = Hotkey.Parse("Win+V");
    /// <summary>Clips kept (pinned ones don't count against it). Ditto's setting was 1500.</summary>
    public int MaxEntries { get; set; } = 1500;
    /// <summary>Lines of a text clip shown in the list (1-10).</summary>
    public int PreviewLines { get; set; } = 1;
    /// <summary>Every second row of the list gets a light fill.</summary>
    public bool AlternateRows { get; set; }
    /// <summary>Numbers the first 10 clips; Ctrl+1...0 pastes them (Ditto's quick paste). Off: no numbers, no shortcut.</summary>
    public bool QuickPasteNumbers { get; set; }
    /// <summary>Whole-window opacity, 30-100 %. Below 100 the window is layered with a uniform
    /// alpha (DWM blends it on the GPU; nothing redraws on the CPU).</summary>
    public int Opacity { get; set; } = 100;
    /// <summary>Acrylic backdrop (blurs what's behind) instead of Mica.</summary>
    public bool Blur { get; set; }
    public bool DittoImported { get; set; }
    public double Width { get; set; } = 460;
    public double Height { get; set; } = 560;
}

public sealed class WindowTransparencySettings
{
    public bool Enabled { get; set; } = false;
    /// <summary>Held with 0-9 to set the active window's transparency.</summary>
    public string Modifiers { get; set; } = "Ctrl+Shift";
    /// <summary>Remember the level for that kind of window (exe + window class).</summary>
    public bool Remember { get; set; } = true;
    /// <summary>"exe|window class" -> level 1-9.</summary>
    public Dictionary<string, int> Rules { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Glass2kImported { get; set; }
}

public sealed class EyeRestSettings
{
    public bool Enabled { get; set; } = false;
    public int IntervalMinutes { get; set; } = 20;
    public bool ShowMessage { get; set; } = true;
    public bool EyeRestImported { get; set; }
}

public sealed class WaterReminderSettings
{
    public bool Enabled { get; set; } = false;
    public int IntervalMinutes { get; set; } = 60;
}

/// <summary>File Converter (Features.Tools.FileConverterTool): right-click > Convert, bundled in fileconverter\.</summary>
public enum WallpaperFit { Fill, Fit, Stretch, Center, Tile }

/// <summary>One picture: which monitor, which virtual desktop (or all), how it's sized.</summary>
public sealed class WallpaperRule
{
    /// <summary>The monitor's device path (IDesktopWallpaper's monitor ID).</summary>
    public string Monitor { get; set; } = "";
    /// <summary>Name shown for the monitor, kept for when it isn't connected.</summary>
    public string MonitorName { get; set; } = "";
    /// <summary>A virtual desktop's ID ("{...}"), or empty for every desktop without its own picture.</summary>
    public string Desktop { get; set; } = "";
    /// <summary>aestoys' own copy of the picture (so moving or deleting the original changes nothing).</summary>
    public string Image { get; set; } = "";
    /// <summary>Where the picture was picked from, shown in Settings.</summary>
    public string Original { get; set; } = "";
    public WallpaperFit Fit { get; set; } = WallpaperFit.Fill;
}

/// <summary>Per-monitor, per-desktop wallpapers (Features.Tools.Wallpapers).</summary>
public sealed class WallpaperSettings
{
    public bool Enabled { get; set; } = false;
    public List<WallpaperRule> Rules { get; set; } = new();
    /// <summary>Colour around pictures that don't fill their monitor (#RRGGBB).</summary>
    public string Background { get; set; } = "#000000";
    /// <summary>Each desktop's wallpaper before aestoys took over, put back when switched off.</summary>
    public Dictionary<string, string>? Before { get; set; }
    /// <summary>Windows' picture position (DESKTOP_WALLPAPER_POSITION) before, or -1.</summary>
    public int BeforePosition { get; set; } = -1;
    /// <summary>aestoys created JPEGImportQuality (so it removes it again).</summary>
    public bool CreatedJpegQuality { get; set; }
}

public sealed class FileConverterSettings
{
    public bool Enabled { get; set; } = false;
    /// <summary>Set once a File Converter installed on its own was looked for (it switches this on).</summary>
    public bool InstallChecked { get; set; } = false;
    /// <summary>Last time a newer ffmpeg build was looked for (aestoys downloads ffmpeg.exe itself).</summary>
    public DateTime FfmpegChecked { get; set; }
}

public sealed class ExplorerAddonsSettings
{
    public bool Enabled { get; set; } = false;
    /// <summary>Per add-on switch (ExplorerAddons.All keys); missing = on.</summary>
    public Dictionary<string, bool> On { get; set; } = new();
    public string StlColor { get; set; } = "#FFC924";
    public bool CodeWordWrap { get; set; } = true;
    public int CodeFontSize { get; set; } = 14;
}

public enum GeminiOcrMode { Off, ReadImage, CorrectOcr }

public sealed class TextExtractorSettings
{
    public bool Enabled { get; set; } = true;
    public Hotkey Hotkey { get; set; } = Hotkey.Parse("Win+Shift+T");
    /// <summary>OCR language tag (e.g. "en-US"); empty = the first Windows display language that has OCR.</summary>
    public string Language { get; set; } = "";
    public bool Sounds { get; set; } = true;
    public GeminiOcrMode Gemini { get; set; } = GeminiOcrMode.Off;
    public string GeminiModel { get; set; } = "gemini-flash-latest";
    /// <summary>The Gemini API key, encrypted for this Windows user (DPAPI), base64.</summary>
    public string GeminiKey { get; set; } = "";
    /// <summary>Extra instructions for Gemini, e.g. "translate to English".</summary>
    public string GeminiInstructions { get; set; } = "";
}

public sealed class ToolsSettings
{
    public TextExtractorSettings TextExtractor { get; set; } = new();
    /// <summary>Set once the PowerToys settings have been imported (so it only happens once).</summary>
    public bool PowerToysImported { get; set; }
    public AwakeSettings Awake { get; set; } = new();
    public AlwaysOnTopSettings AlwaysOnTop { get; set; } = new();
    public ColorPickerSettings ColorPicker { get; set; } = new();
    public CropAndLockSettings CropAndLock { get; set; } = new();
    public LocksmithSettings Locksmith { get; set; } = new();
    public GrabAndMoveSettings GrabAndMove { get; set; } = new();
    public FancyZonesSettings FancyZones { get; set; } = new();
    public ClipboardSettings Clipboard { get; set; } = new();
    public WindowTransparencySettings Transparency { get; set; } = new();
    public EyeRestSettings EyeRest { get; set; } = new();
    public WaterReminderSettings Water { get; set; } = new();
    public ExplorerAddonsSettings ExplorerAddons { get; set; } = new();
    public CompactExplorerSettings CompactExplorer { get; set; } = new();
    public ContextMenuSettings ContextMenu { get; set; } = new();
    public FileConverterSettings FileConverter { get; set; } = new();
    public WallpaperSettings Wallpaper { get; set; } = new();
}

/// <summary>File Explorer's right-click menu through Nilesoft Shell (Features.Tools.NilesoftShell).
/// The script itself is %APPDATA%\aestoys\nilesoft\shell.nss.</summary>
public sealed class ContextMenuSettings
{
    public bool Enabled { get; set; } = false;
    /// <summary>Per menu item (NilesoftShell.Catalog keys); missing = shown.</summary>
    public Dictionary<string, MenuVisibility> Items { get; set; } = new();
    public bool HideDisabledItems { get; set; } = false;
    /// <summary>Items given a new title, in order.</summary>
    public List<MenuRename> Renames { get; set; } = new();
    /// <summary>Items moved to the top or bottom, or next to another item, in order.</summary>
    public List<MenuMove> Moves { get; set; } = new();
    /// <summary>Submenus aestoys makes and fills with existing items, in order (a submenu placed
    /// next to another one must come after it).</summary>
    public List<MenuSubmenu> Submenus { get; set; } = new();
    /// <summary>Set once the renames, moves and submenus in shell.nss were taken into the lists above.</summary>
    public bool ScriptRulesImported { get; set; } = false;
}

/// <summary>Where an item or submenu goes: at the top or bottom, or right after or before <c>Anchor</c>.</summary>
public enum MenuPlace { After, Before, Top, Bottom }

/// <summary>Which menus a move applies to (Shell's type=).</summary>
public enum MenuTarget { All, Files, Folders, Drives, Background }

/// <summary>Titles match anywhere in the item's title; in double quotes ("Copy") only the exact title.</summary>
public sealed class MenuRename
{
    public string Find { get; set; } = "";
    public string Title { get; set; } = "";
}

public sealed class MenuMove
{
    public string Find { get; set; } = "";
    public MenuPlace Place { get; set; } = MenuPlace.After;
    public string Anchor { get; set; } = "";
    public MenuTarget Target { get; set; } = MenuTarget.All;
}

public sealed class MenuSubmenu
{
    public string Title { get; set; } = "";
    /// <summary>Segoe Fluent Icons code point in hex (E83D), or empty for none.</summary>
    public string Icon { get; set; } = "";
    public bool ShiftOnly { get; set; } = true;
    public MenuPlace Place { get; set; } = MenuPlace.After;
    public string Anchor { get; set; } = "";
    /// <summary>Item titles to move in. "Parent > Item" takes the item out of another submenu
    /// (an app's own, e.g. "MEGA > Upload to MEGA"), and that submenu is then removed.</summary>
    public List<string> Items { get; set; } = new();
}

/// <summary>Experimental: one-row File Explorer header (Features.Tools.CompactExplorer). The layout
/// itself is in %LOCALAPPDATA%\aestoys\ExplorerCompact\rules.txt.</summary>
public sealed class CompactExplorerSettings
{
    public bool Enabled { get; set; } = false;
    /// <summary>Takes Home out of the navigation pane; Quick access pins then sit at the top of it.</summary>
    public bool HideHomeInNavigationPane { get; set; } = true;
}

/// <summary>A right-click menu item: always shown, only with Shift held, or never.</summary>
public enum MenuVisibility { Show, ShiftOnly, Hidden }
