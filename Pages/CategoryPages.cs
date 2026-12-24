namespace Aestoys.Pages;

// One class per sidebar item (the navigation keys its pages by type). Each lists its sections and
// cards; the cards themselves are built in ToolsPage.

public sealed class DesktopsPage : ToolsPage
{
    public DesktopsPage() : base("Virtual desktops", "Get around your desktops faster, keep windows with you, and see which desktop you're on.")
    {
        Section("Switching");
        WrapAroundTool();
        MoveWindowTool();
        PinWindowTool();
        DesktopDllInfo();
        Section("Which desktop you're on");
        IndicatorTool();
        WallpapersTool();
        AdminWindowsInfo();
    }
}

public sealed class WindowsPage : ToolsPage
{
    public WindowsPage() : base("Windows", "Where windows open, how you move and arrange them, and keeping one in view.")
    {
        Section("Placing and arranging");
        CenterNewWindowsTool();
        AltSpaceTool();
        FancyZonesTool();
        GrabAndMoveTool();
        Section("Keeping a window in view");
        AlwaysOnTopTool();
        TransparencyTool();
        CropAndLockTool();
        AdminWindowsInfo();
    }
}

public sealed class ExplorerPage : ToolsPage
{
    public ExplorerPage() : base("File Explorer", "The right-click menu, previews and thumbnails, and Explorer's own look.")
    {
        Section("Right-click menu");
        ContextMenuTool();
        FileConverterTool();
        LocksmithTool();
        Section("Previews and thumbnails");
        ExplorerAddonsTool();
        Section("Experimental");
        CompactExplorerTool();
    }
}

public sealed class CapturePage : ToolsPage
{
    public CapturePage() : base("Clipboard and capture", "Everything you copy, and grabbing text or colours from anywhere on screen.")
    {
        Section("Clipboard");
        ClipboardTool();
        Section("From the screen");
        TextExtractorTool();
        ColorPickerTool();
    }
}

public sealed class AwakePage : ToolsPage
{
    public AwakePage() : base("Awake and reminders", "Keep the PC awake when you need it, and reminders to rest your eyes and drink water.")
    {
        Section("Power");
        AwakeTool();
        Section("Breaks");
        EyeRestTool();
        WaterTool();
    }
}
