using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aestoys.Services;

public enum MonitorMode { Cursor, ActiveWindow }
public enum CoverflowStyle { Coverflow, Timeline }
public enum LoopingMethod { FlipStack, Carousel }
public enum TitlePosition { Bottom, Top }
public enum IconStyle { Classic, Overlay, None }
/// <summary>Auto drops the costliest effects (background blur, edge smoothing, title shadow) while the PC is busy.</summary>
public enum CoverflowPerformance { Auto, Quality, Speed }
public enum Easing { Linear, EaseOutQuad, EaseOutCubic, EaseInOutCubic, EaseOutQuint, EaseInOutQuint, EaseOutExpo, EaseOutBack, EaseOutElastic, EaseOutBounce }

public sealed class CoverflowSettings
{
    public bool Enabled { get; set; } = true;
    public CoverflowStyle Style { get; set; } = CoverflowStyle.Coverflow;

    // Switcher
    public int VerticalOffset { get; set; } = 0;
    public TitlePosition TitlePosition { get; set; } = TitlePosition.Bottom;
    public double DimFactor { get; set; } = 0.6;
    public bool BlurBackground { get; set; } = true;
    public CoverflowPerformance Performance { get; set; } = CoverflowPerformance.Auto;
    public double PreviewToMonitorRatio { get; set; } = 0.5;

    // Animation
    public Easing Easing { get; set; } = Easing.EaseOutCubic;
    public double AnimationTime { get; set; } = 0.25;
    public bool RandomizeAnimationTimes { get; set; } = false;

    // Icons
    public IconStyle IconStyle { get; set; } = IconStyle.Classic;
    public double OverlayIconSize { get; set; } = 128;
    public double OverlayIconOpacity { get; set; } = 1.0;

    // Coverflow
    public LoopingMethod LoopingMethod { get; set; } = LoopingMethod.FlipStack;
    public double CoverflowScalingFactor { get; set; } = 0.8;
    public double CoverflowWindowAngle { get; set; } = 60;
    public double CoverflowOffsetWidth { get; set; } = 50;

    // Timeline
    public double TimelineDistance { get; set; } = 96;
    public double TimelineAngle { get; set; } = 29.357753542791272;
    public double TimelineTiltAngle { get; set; } = 15;
    public bool TimelineScaleWithDistance { get; set; } = true;
    public double TimelineScalingFactor { get; set; } = 0.8;
}

public sealed class DesktopSettings
{
    /// <summary>Ctrl+Win+Right on the last desktop goes to the first, Ctrl+Win+Left on the first to the last.</summary>
    public bool WrapAround { get; set; } = true;
    /// <summary>Learned from an ordinary touchpad desktop switch: the finger count Windows uses for it,
    /// and the sign of the sideways movement that goes to the next desktop (0 = not learned yet).</summary>
    public int SwipeFingers { get; set; }
    /// <summary>Every finger count Windows switched desktops with (bit n = n fingers): a resting
    /// thumb or palm can make a 4-finger swipe read as 5, and Windows switches either way.</summary>
    public int SwipeFingerMask { get; set; }
    public int SwipeNextSign { get; set; }
    /// <summary>Ctrl+Win+Shift+Left/Right takes the active window along to the previous/next desktop.</summary>
    public bool MoveWindowKeys { get; set; } = true;
    /// <summary>Ctrl+Win+Shift+D shows the active window on every desktop (blue border while pinned).</summary>
    public bool PinKey { get; set; } = true;
    /// <summary>Turns the Windows logo on the Start button into a 2×2 desktop indicator.</summary>
    public bool Indicator { get; set; } = true;
}

public sealed class WindowPlacementSettings
{
    /// <summary>New app windows open centred on their monitor.</summary>
    public bool CenterNewWindows { get; set; } = true;
    /// <summary>Alt+Space centres the active window (instead of opening the system menu).</summary>
    public bool AltSpaceCenters { get; set; } = true;
}

public sealed class LauncherSettings
{
    /// <summary>Resting the mouse on the Start button shows a bar of pinned apps next to it.</summary>
    public bool Enabled { get; set; } = true;
    public string Folder { get; set; } = @"C:\Warez\taskbar-launcher\shortcuts";
    public bool IncludeSettingsApp { get; set; } = true;
    public int HoverDelayMs { get; set; } = 0;
    public int LeaveDelayMs { get; set; } = 0;
}

public sealed class AppSettings
{
    public DesktopSettings Desktops { get; set; } = new();
    public WindowPlacementSettings Placement { get; set; } = new();
    public LauncherSettings Launcher { get; set; } = new();
    public ToolsSettings Tools { get; set; } = new();

    public bool AltTabPerMonitorEnabled { get; set; } = true;
    public MonitorMode MonitorMode { get; set; } = MonitorMode.Cursor;
    public bool IncludeMinimized { get; set; } = true;
    public CoverflowSettings Coverflow { get; set; } = new();

    public bool StartWithWindows { get; set; } = false;
    public bool RunAsAdmin { get; set; } = false;

    internal static readonly string Dir = 
        Environment.GetEnvironmentVariable("AESTOYS_DATA") is { Length: > 0 } test ? test   // tests keep away from the real settings
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "aestoys");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>The settings file is there but couldn't be opened, so these are only defaults. They are never
    /// saved over it, nor used to clean up files the real settings may need.</summary>
    internal bool NotLoaded { get; private set; }

    /// <summary>Defaults because the file couldn't be opened or was damaged: don't clean up what the real ones may need.</summary>
    internal bool LoadFailed { get; private set; }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(ReadWithRetry(), Json) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.Log($"settings: {FilePath} can't be opened ({e.Message}); using defaults, and nothing is saved until aestoys restarts");
            return new AppSettings { NotLoaded = true, LoadFailed = true };
        }
        catch (Exception e)
        {
            // Corrupt file: fall back to defaults, but keep it, since the next save would overwrite it.
            try { File.Copy(FilePath, FilePath + ".corrupt", overwrite: true); } catch { }
            App.Log($"settings: couldn't read {FilePath} ({e.Message}); using defaults, copy kept as .corrupt");
            return new AppSettings { LoadFailed = true };
        }
        return new AppSettings();
    }

    /// <summary>The file can be locked for a moment (antivirus, backup, another copy saving). Giving up at
    /// once would mean starting with defaults, and the next save would then replace the real settings.</summary>
    private static string ReadWithRetry()
    {
        for (int i = 0; ; i++)
        {
            try { return File.ReadAllText(FilePath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 20) { System.Threading.Thread.Sleep(100); }
        }
    }

    public void Save()
    {
        if (NotLoaded) { App.Log("settings: not saved, the settings file couldn't be read when aestoys started"); return; }
        try
        {
            Directory.CreateDirectory(Dir);
            // Write a new file and swap it in, so a crash or power cut mid-write can't leave half a file.
            string tmp = FilePath + ".tmp";
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(f, this, Json);
                f.Flush(flushToDisk: true);   // on disk before it takes the old file's place
            }
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception e) { App.Log("settings: save failed: " + e.Message); }
    }
}
