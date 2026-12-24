using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aestoys.Services;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Aestoys.Pages;

/// <summary>
/// The settings pages built in code (one per sidebar item, see CategoryPages.cs): one card per tool,
/// its on/off switch in the header and the main options inside, grouped into titled panels.
/// Each tool's card is one method here, so a page is a list of sections and tool calls.
/// </summary>
public abstract class ToolsPage : Page
{
    private readonly StackPanel _root = new() { Margin = new Thickness(32, 24, 32, 32), MaxWidth = 900 };
    private bool _loading = true;
    /// <summary>Re-reads each switch and choice from the settings (the tray menu changes some too).</summary>
    private readonly List<Action> _sync = new();

    private static AppSettings Settings => App.Settings;
    private static ToolsSettings T => App.Settings.Tools;

    protected ToolsPage(string title, string intro)
    {
        Title = title;
        var sv = new ScrollViewer { Content = _root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Content = sv;
        // Scroll inside the page; without this the navigation host measures it at full height and nothing scrolls.
        ScrollViewer.SetCanContentScroll(this, false);
        var heading = new TextBlock { Text = title, FontSize = 28, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _root.Children.Add(heading);
        _root.Children.Add(Note(intro));

        // Shown again, or changed from the tray menu while shown: show the current values.
        Loaded += (_, _) => { Sync(); App.SettingsChangedElsewhere -= Sync; App.SettingsChangedElsewhere += Sync; };   // Loaded can come twice in a row
        Unloaded += (_, _) => App.SettingsChangedElsewhere -= Sync;
    }

    private void Sync()
    {
        _loading = true;
        foreach (var s in _sync) s();
        _loading = false;
    }

    // ------------------------------------------------------------------ the tools

    protected void AlwaysOnTopTool()
    {
        Tool(SymbolRegular.Pin24, "Always On Top", $"{T.AlwaysOnTop.Hotkey} pins the active window on top with a coloured frame; {T.AlwaysOnTop.IncreaseOpacity} and {T.AlwaysOnTop.DecreaseOpacity} change its opacity",
            () => T.AlwaysOnTop.Enabled, v => T.AlwaysOnTop.Enabled = v, body =>
            {
                body.Children.Add(Switch("Show a frame", () => T.AlwaysOnTop.ShowFrame, v => T.AlwaysOnTop.ShowFrame = v));
                body.Children.Add(Slider("Frame thickness", 1, 15, () => T.AlwaysOnTop.FrameThickness, v => T.AlwaysOnTop.FrameThickness = v, "px"));
                body.Children.Add(Slider("Frame opacity", 10, 100, () => T.AlwaysOnTop.FrameOpacity, v => T.AlwaysOnTop.FrameOpacity = v, "%"));
                body.Children.Add(Switch("Use the accent colour for the frame", () => T.AlwaysOnTop.FrameUsesAccentColor, v => T.AlwaysOnTop.FrameUsesAccentColor = v));
                body.Children.Add(Switch("Rounded frame", () => T.AlwaysOnTop.RoundCorners, v => T.AlwaysOnTop.RoundCorners = v));
                body.Children.Add(Switch("Play a sound", () => T.AlwaysOnTop.Sound, v => T.AlwaysOnTop.Sound = v));
                body.Children.Add(Switch("Not while a fullscreen game runs", () => T.AlwaysOnTop.SkipInGameMode, v => T.AlwaysOnTop.SkipInGameMode = v));
            });
    }

    protected void FancyZonesTool()
    {
        Tool(SymbolRegular.Grid24, "FancyZones", $"Hold Shift while dragging a window to drop it into a zone; Win+Left/Right moves between zones; {T.FancyZones.EditorHotkey} edits zones",
            () => T.FancyZones.Enabled, v => T.FancyZones.Enabled = v, body =>
            {
                body.Children.Add(Action("Edit zones on this monitor", "Open editor", () => App.Zones?.OpenEditor()));
                body.Children.Add(Switch("Zones only while Shift is held", () => T.FancyZones.ShiftDrag, v => T.FancyZones.ShiftDrag = v));
                body.Children.Add(Switch("Win+Left/Right move between zones", () => T.FancyZones.OverrideSnapKeys, v => T.FancyZones.OverrideSnapKeys = v));
                body.Children.Add(Switch("Open apps in their last zone", () => T.FancyZones.MoveToLastZone, v => T.FancyZones.MoveToLastZone = v));
                body.Children.Add(Switch("Put windows back after display changes", () => T.FancyZones.MoveOnDisplayChange, v => T.FancyZones.MoveOnDisplayChange = v));
                body.Children.Add(Switch("See-through window while dragging over zones", () => T.FancyZones.MakeDraggedWindowTransparent, v => T.FancyZones.MakeDraggedWindowTransparent = v));
                body.Children.Add(Switch("Show zone numbers", () => T.FancyZones.ShowZoneNumbers, v => T.FancyZones.ShowZoneNumbers = v));
                body.Children.Add(Slider("Zone opacity", 0, 100, () => T.FancyZones.HighlightOpacity, v => T.FancyZones.HighlightOpacity = v, "%"));
            });
    }

    protected void GrabAndMoveTool()
    {
        Tool(SymbolRegular.ArrowMove24, "Grab And Move", "Hold the key and drag anywhere in a window to move it; drag with the right button to resize it",
            () => T.GrabAndMove.Enabled, v => T.GrabAndMove.Enabled = v, body =>
            {
                body.Children.Add(Choice("Hold", new[] { "Alt", "Win" }, () => (int)T.GrabAndMove.Modifier, v => T.GrabAndMove.Modifier = (GrabModifier)v));
                body.Children.Add(Switch("Right-drag resizes", () => T.GrabAndMove.ResizeWithRightButton, v => T.GrabAndMove.ResizeWithRightButton = v));
                body.Children.Add(Switch("Not while a fullscreen game runs", () => T.GrabAndMove.SkipInGameMode, v => T.GrabAndMove.SkipInGameMode = v));
            });
    }

    protected void CropAndLockTool()
    {
        Tool(SymbolRegular.Crop24, "Crop And Lock", $"{T.CropAndLock.ThumbnailHotkey}, then drag over the active window: the chosen part opens as its own live window",
            () => T.CropAndLock.Enabled, v => T.CropAndLock.Enabled = v, null);
    }

    protected void TransparencyTool()
    {
        Tool(SymbolRegular.Blur24, "Window transparency", $"{T.Transparency.Modifiers}+1…9 makes the active window see-through (1 = most), {T.Transparency.Modifiers}+0 makes it solid again",
            () => T.Transparency.Enabled, v => T.Transparency.Enabled = v, body =>
            {
                var mods = new[] { "Ctrl+Shift", "Ctrl+Alt", "Alt+Shift", "Ctrl+Alt+Shift" };
                body.Children.Add(Choice("Hold with a number key", mods, () => Math.Max(0, Array.IndexOf(mods, T.Transparency.Modifiers)), v => T.Transparency.Modifiers = mods[v]));
                body.Children.Add(Switch("Remember the level for that app's windows", () => T.Transparency.Remember, v => T.Transparency.Remember = v));
                if (T.Transparency.Rules.Count > 0)
                {
                    body.Children.Add(Note("Remembered:"));
                    foreach (var rule in T.Transparency.Rules.OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase).ToList())
                    {
                        var parts = rule.Key.Split('|');
                        string name = System.IO.Path.GetFileNameWithoutExtension(parts[0]);
                        UIElement row = null!;
                        row = Action($"{name}  ·  level {rule.Value}  ({100 * Features.Tools.WindowTransparency.Alpha(rule.Value) / 255}% visible)", "Forget", () =>
                        {
                            Changed(() => { if (App.Glass is { } g) g.Forget(rule.Key); else T.Transparency.Rules.Remove(rule.Key); });
                            ((Panel)((FrameworkElement)row).Parent).Children.Remove(row);
                        });
                        body.Children.Add(row);
                    }
                }
            });
    }

    protected void ClipboardTool()
    {
        Tool(SymbolRegular.ClipboardPaste24, "Clipboard history", $"{T.Clipboard.Hotkey} lists everything you've copied (text, images, files); Enter pastes, Shift+Enter pastes plain text",
            () => T.Clipboard.Enabled, v => T.Clipboard.Enabled = v, body =>
            {
                body.Children.Add(Action("Your saved clips", "Open", () => App.Clips?.Show()));
                var sizes = new[] { 500, 1000, 1500, 2000, 3000, 5000, 10000 };
                if (!sizes.Contains(T.Clipboard.MaxEntries)) sizes = sizes.Append(T.Clipboard.MaxEntries).Order().ToArray();
                var keep = new ComboBox { MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
                foreach (var s in sizes) keep.Items.Add(s.ToString("N0"));
                keep.SelectedIndex = Array.IndexOf(sizes, T.Clipboard.MaxEntries);
                bool reverting = false;
                keep.SelectionChanged += (_, _) =>
                {
                    if (reverting || keep.SelectedIndex < 0) return;
                    int v = keep.SelectedIndex, count = App.Clips?.Store.Count() ?? 0;
                    if (sizes[v] < count && System.Windows.MessageBox.Show(
                            $"You have {count:N0} clips. Keeping {sizes[v]:N0} deletes the oldest {count - sizes[v]:N0} the next time you copy something. Continue?",
                            "Clipboard history", System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.OK)
                    {
                        reverting = true;
                        keep.SelectedIndex = Array.IndexOf(sizes, T.Clipboard.MaxEntries);
                        reverting = false;
                        return;
                    }
                    Changed(() => T.Clipboard.MaxEntries = sizes[v]);
                };
                body.Children.Add(Row("Clips to keep (pinned ones are always kept)", keep));
                body.Children.Add(Switch("Number the first 10 clips (Ctrl+1…0 pastes them)", () => T.Clipboard.QuickPasteNumbers, v => T.Clipboard.QuickPasteNumbers = v));
                body.Children.Add(Switch("Alternating row colours", () => T.Clipboard.AlternateRows, v => T.Clipboard.AlternateRows = v));
                body.Children.Add(Slider("Lines of text shown per clip", 1, 10, () => T.Clipboard.PreviewLines, v => T.Clipboard.PreviewLines = v, "lines"));
                body.Children.Add(Slider("Window opacity", 30, 100, () => T.Clipboard.Opacity, v => T.Clipboard.Opacity = v, "%"));
                body.Children.Add(Switch("Blur what's behind the window (Acrylic)", () => T.Clipboard.Blur, v => T.Clipboard.Blur = v));
                body.Children.Add(Note("Copies that password managers mark as private aren't saved."));
            });
    }

    protected void TextExtractorTool()
    {
        Tool(SymbolRegular.ScanText24, "Text Extractor (OCR)", $"{T.TextExtractor.Hotkey} freezes the screens; drag around any text and it's copied. Hold Shift when letting go for one line; Esc cancels",
            () => T.TextExtractor.Enabled, v => T.TextExtractor.Enabled = v, body =>
            {
                var langs = Features.Tools.WindowsOcr.Languages();
                var names = new[] { "Automatic (your Windows language)" }.Concat(langs.Select(l => l.Name)).ToArray();
                body.Children.Add(Choice("Windows OCR language", names,
                    () => { int i = langs.ToList().FindIndex(l => string.Equals(l.Tag, T.TextExtractor.Language, StringComparison.OrdinalIgnoreCase)); return i + 1; },
                    v => T.TextExtractor.Language = v == 0 ? "" : langs[v - 1].Tag));
                body.Children.Add(Note("English also reads Indonesian and other Latin-script languages. For other scripts add the language's OCR in Windows Settings > Time & language > Language & region, or use Gemini."));
                body.Children.Add(Switch("Play sounds", () => T.TextExtractor.Sounds, v => T.TextExtractor.Sounds = v));
                body.Children.Add(Choice("Gemini", new[] { "Off (Windows OCR only)", "Gemini reads the text", "Gemini corrects Windows OCR" },
                    () => (int)T.TextExtractor.Gemini, v => T.TextExtractor.Gemini = (GeminiOcrMode)v));

                var key = new System.Windows.Controls.PasswordBox { Width = 260, VerticalAlignment = VerticalAlignment.Center };
                if (T.TextExtractor.GeminiKey.Length > 0) key.Password = Secret.Unprotect(T.TextExtractor.GeminiKey);
                key.PasswordChanged += (_, _) => ChangedSoon(() => T.TextExtractor.GeminiKey = Secret.Protect(key.Password.Trim()), 800);
                body.Children.Add(Row("Gemini API key (from aistudio.google.com)", key));
                body.Children.Add(Text("Gemini model", 260, () => T.TextExtractor.GeminiModel, v => T.TextExtractor.GeminiModel = v.Trim().Length > 0 ? v.Trim() : "gemini-flash-latest"));
                body.Children.Add(Text("Extra instructions for Gemini (optional)", 260, () => T.TextExtractor.GeminiInstructions, v => T.TextExtractor.GeminiInstructions = v));
                body.Children.Add(Note("With Gemini on, the selected area is sent to Google. The key is stored encrypted for your Windows account. If Gemini fails, Windows OCR is used. Gemini is told not to guess: words it can't read come out as <null>, and if nothing is readable no text is copied."));
            });
    }

    protected void ColorPickerTool()
    {
        Tool(SymbolRegular.Eyedropper24, "Color Picker", $"{T.ColorPicker.Hotkey} picks a colour from anywhere on screen and copies it as {T.ColorPicker.CopiedFormat}",
            () => T.ColorPicker.Enabled, v => T.ColorPicker.Enabled = v, body =>
            {
                body.Children.Add(Action("Picked colours and formats", "Open editor", () => App.ColorPick?.OpenEditor()));
                body.Children.Add(Choice("Hotkey opens", new[] { "The editor", "The picker" }, () => (int)T.ColorPicker.Activation, v => T.ColorPicker.Activation = (ColorPickerActivation)v));
                var formats = T.ColorPicker.Formats.Keys.ToArray();
                body.Children.Add(Choice("Copy as", formats, () => Math.Max(0, Array.IndexOf(formats, T.ColorPicker.CopiedFormat)), v => T.ColorPicker.CopiedFormat = formats[v]));
                body.Children.Add(Switch("Show the colour name", () => T.ColorPicker.ShowColorName, v => T.ColorPicker.ShowColorName = v));
            });
    }

    protected void LocksmithTool()
    {
        Tool(SymbolRegular.LockOpen24, "File Locksmith", "Right-click a file or folder > Unlock with File Locksmith to see which apps are using it",
            () => T.Locksmith.Enabled, v => T.Locksmith.Enabled = v, body =>
            {
                body.Children.Add(Switch("Only on Shift+right-click", () => T.Locksmith.ExtendedMenuOnly, v => T.Locksmith.ExtendedMenuOnly = v));
            });
    }

    protected void AwakeTool()
    {
        Tool(SymbolRegular.WeatherMoon24, "Awake", "Keeps the PC from sleeping; choose how long from the tray icon's Keep awake menu",
            () => T.Awake.Enabled, v => T.Awake.Enabled = v, body =>
            {
                // "For a set time" is there only while a time is running, so that Off can be chosen then.
                static bool Timed() => T.Awake.Mode is AwakeMode.Timed or AwakeMode.Until;
                body.Children.Add(Choice("Mode", ["Off (use the power plan)", "Indefinitely"], () => Timed() ? 2 : T.Awake.Mode == AwakeMode.Indefinite ? 1 : 0,
                    v => { if (v == 1) App.Awake?.SetIndefinite(); else if (v == 0) App.Awake?.SetOff(); },
                    c =>
                    {
                        if (Timed() && c.Items.Count == 2) c.Items.Add("For a set time (from the tray menu)");
                        else if (!Timed() && c.Items.Count == 3) c.Items.RemoveAt(2);
                    }));
                body.Children.Add(Switch("Keep the screen on", () => T.Awake.KeepDisplayOn, v => T.Awake.KeepDisplayOn = v));
            });
    }

    protected void ExplorerAddonsTool()
    {
        Tool(SymbolRegular.DocumentSearch24, "File Explorer add-ons", "Preview pane and thumbnails for SVG, Markdown, source code, PDF, G-code, STL and QOI files",
            () => T.ExplorerAddons.Enabled, v => T.ExplorerAddons.Enabled = v, body =>
            {
                foreach (var a in Features.Tools.ExplorerAddons.All)
                {
                    var addon = a;
                    body.Children.Add(Switch(addon.Name, () => T.ExplorerAddons.On.GetValueOrDefault(addon.Key, true), v => T.ExplorerAddons.On[addon.Key] = v));
                }
                var sizes = new[] { 11, 12, 13, 14, 16, 18, 20 };
                body.Children.Add(Choice("Source code font size", sizes.Select(s => s + " px").ToArray(), () => Math.Max(0, Array.IndexOf(sizes, T.ExplorerAddons.CodeFontSize)), v => T.ExplorerAddons.CodeFontSize = sizes[v]));
                body.Children.Add(Switch("Wrap long lines of code", () => T.ExplorerAddons.CodeWordWrap, v => T.ExplorerAddons.CodeWordWrap = v));
                var colours = new[] { ("Yellow", "#FFC924"), ("Grey", "#B0B0B0"), ("Blue", "#4DA3FF"), ("Orange", "#FF8A3D"), ("Green", "#5BC85B") };
                body.Children.Add(Choice("STL model colour", colours.Select(c => c.Item1).ToArray(), () => Math.Max(0, Array.FindIndex(colours, c => c.Item2.Equals(T.ExplorerAddons.StlColor, StringComparison.OrdinalIgnoreCase))), v => T.ExplorerAddons.StlColor = colours[v].Item2));
                body.Children.Add(Note("They run in Windows' own preview and thumbnail hosts, not in File Explorer. Previews never load anything from the internet; links open in your browser. Thumbnails already cached by Windows update when the file changes."));
            });
    }

    protected void ContextMenuTool()
    {
        Tool(SymbolRegular.TextBulletListLtr24, "Context menu", "File Explorer's right-click menu through Nilesoft Shell: choose which items show always, only with Shift held, or never",
            () => T.ContextMenu.Enabled, v => T.ContextMenu.Enabled = v, body =>
            {
                if (Features.Tools.NilesoftShell.InstallerVersionPresent())
                    body.Children.Add(Note("The installed Nilesoft Shell (from its installer) is still on this PC. Uninstall it in Settings > Apps so only aestoys' copy changes the menu."));
                var modes = new[] { "Show", "Only with Shift", "Hidden" };
                foreach (var (group, items) in Features.Tools.NilesoftShell.Catalog)
                {
                    var h = new TextBlock { Text = group, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 2) };
                    h.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
                    body.Children.Add(h);
                    foreach (var i in items)
                    {
                        var item = i;
                        body.Children.Add(Choice(item.Label, modes, () => (int)Features.Tools.NilesoftShell.Visibility(T.ContextMenu, item),
                            v => Features.Tools.NilesoftShell.SetVisibility(T.ContextMenu, item, (MenuVisibility)v)));
                    }
                }
                body.Children.Add(Switch("Hide greyed-out items", () => T.ContextMenu.HideDisabledItems, v => T.ContextMenu.HideDisabledItems = v));
                body.Children.Add(MenuRenames());
                body.Children.Add(MenuMoves());
                body.Children.Add(MenuSubmenus());
                body.Children.Add(Action("Icons, theme and your own rules", "Edit shell.nss", () =>
                {
                    if (System.IO.File.Exists(Features.Tools.NilesoftShell.ConfigPath))
                        System.Diagnostics.Process.Start("notepad.exe", $"\"{Features.Tools.NilesoftShell.ConfigPath}\"");
                }));
                body.Children.Add(Note("Changes apply on the next right-click. Hold Ctrl while right-clicking to reload by hand. Classic \"Show more options\" entries and the ones above are all in one menu. Elevated (administrator) apps' file dialogs keep Windows' own menu, since the menu is registered for your account only."));
            });
    }

    protected void FileConverterTool()
    {
        Tool(SymbolRegular.ArrowSync24, "File Converter", "Right-click files > File Converter: convert audio, video, images and documents with your presets (Adrien Allard's File Converter, bundled)",
            () => T.FileConverter.Enabled, v => T.FileConverter.Enabled = v, body =>
            {
                body.Children.Add(Action("Presets, output formats and folders", "Open File Converter settings", Features.Tools.FileConverterTool.OpenSettings));
                var ffBtn = new Wpf.Ui.Controls.Button { Content = "Update ffmpeg", VerticalAlignment = VerticalAlignment.Center };
                string FfLabel() => Features.Tools.FileConverterTool.FfmpegVersion() is { } v ? $"ffmpeg {v} (audio and video)" : "ffmpeg (audio and video): not downloaded yet";
                var ffRow = Row(FfLabel(), ffBtn);
                ffBtn.Click += async (_, _) =>
                {
                    ffBtn.IsEnabled = false; ffBtn.Content = "Downloading…";
                    string r = await Features.Tools.FileConverterTool.UpdateFfmpegAsync(App.Settings, quiet: true, notify: false);
                    App.Notify("File Converter", r);
                    ffBtn.Content = "Update ffmpeg"; ffBtn.IsEnabled = true;
                    if (ffRow.Children.OfType<TextBlock>().FirstOrDefault() is { } t) t.Text = FfLabel();
                };
                body.Children.Add(ffRow);
                body.Children.Add(Note("Presets and settings are kept in %LOCALAPPDATA%\\FileConverter, also while this is off. The menu is registered for your account only, so it needs no administrator rights. ffmpeg is gyan.dev's release \"essentials\" build, downloaded from its GitHub mirror and checked against its SHA-256; aestoys looks for a newer one once a week."));
            });
    }

    protected void WallpapersTool()
    {
        Tool(SymbolRegular.ImageMultiple24, "Wallpapers", "A picture for each monitor and each virtual desktop, each sized its own way",
            () => T.Wallpaper.Enabled, v => T.Wallpaper.Enabled = v, body =>
            {
                body.Children.Add(WallpaperEditor());
                body.Children.Add(WallpaperColour());
                body.Children.Add(Note("A desktop's own picture wins over \"Every desktop\". aestoys keeps its own copy of each picture, so moving or deleting the original changes nothing. Switching this off brings back the wallpaper you had before."));
            });
    }

    protected void EyeRestTool()
    {
        Tool(SymbolRegular.Eye24, "Eye rest reminders", $"Every {T.EyeRest.IntervalMinutes} minutes, a reminder to look away from the screen for 20 seconds (also in the tray menu)",
            () => T.EyeRest.Enabled, v => T.EyeRest.Enabled = v, body =>
            {
                body.Children.Add(Slider("Remind every", 1, 120, () => T.EyeRest.IntervalMinutes, v => T.EyeRest.IntervalMinutes = v, "min"));
                body.Children.Add(Switch("Show the reminder", () => T.EyeRest.ShowMessage, v => T.EyeRest.ShowMessage = v));
                body.Children.Add(Action("See what it looks like", "Test", () => App.Notify(Features.Tools.EyeRest.Title, Features.Tools.EyeRest.Message)));
                body.Children.Add(Note("Nothing is shown while the PC is locked; unlocking starts the countdown again."));
            });
    }

    protected void WaterTool()
    {
        Tool(SymbolRegular.Drop24, "Water reminders", "A regular reminder to drink some water (also in the tray menu)",
            () => T.Water.Enabled, v => T.Water.Enabled = v, body =>
            {
                body.Children.Add(Slider("Remind every", 5, 240, () => T.Water.IntervalMinutes, v => T.Water.IntervalMinutes = v, "min"));
                body.Children.Add(Action("See what it looks like", "Test", () => App.Notify(Features.Tools.WaterReminder.Title, Features.Tools.WaterReminder.Message)));
                body.Children.Add(Note("If a reminder comes due while the PC is locked, it's shown when you unlock."));
            });
    }

    protected void CompactExplorerTool()
    {
        Tool(SymbolRegular.Beaker24, "Compact File Explorer", "One-row header: back, forward, up and refresh, then the commands, centred. Tabs, address bar and search are hidden",
            () => T.CompactExplorer.Enabled, v => T.CompactExplorer.Enabled = v, body =>
            {
                body.Children.Add(Action("Layout, spacing and header height", "Edit rules.txt", () =>
                {
                    if (System.IO.File.Exists(Features.Tools.CompactExplorer.RulesPath))
                        System.Diagnostics.Process.Start("notepad.exe", $"\"{Features.Tools.CompactExplorer.RulesPath}\"");
                }));
                body.Children.Add(Note("Saving rules.txt updates open File Explorer windows right away."));
                body.Children.Add(Switch("Hide Home in the navigation pane", () => T.CompactExplorer.HideHomeInNavigationPane, v => T.CompactExplorer.HideHomeInNavigationPane = v));
                body.Children.Add(Note("Quick access pins move to the top of the navigation pane, and pinning or unpinning shows there right away. Explorer's main window process picks the change up when it restarts (or after signing out)."));                body.Children.Add(Note("aestoys changes File Explorer's own header from inside Explorer while aestoys runs; switching this off or quitting aestoys puts Explorer back. The header height needs Microsoft's public symbols for Windows.UI.FileExplorer.dll, downloaded once per Windows update. If they don't match, Explorer is left as it is."));
            });
    }

    // Virtual desktops and window placement (these were XAML cards on the old "Desktops and taskbar" page).
    private static DesktopSettings D => App.Settings.Desktops;

    protected void WrapAroundTool() => Tool(SymbolRegular.ArrowSync24, "Wrap around",
        "Ctrl+Win+Right on the last desktop goes to the first, Ctrl+Win+Left on the first goes to the last. The touchpad swipe too, once you have switched desktops with it once (so aestoys knows which way is next)",
        () => D.WrapAround, v => D.WrapAround = v, null);

    protected void MoveWindowTool() => Tool(SymbolRegular.WindowArrowUp24, "Take the window along",
        "Ctrl+Win+Shift+Left/Right moves the active window to the previous/next desktop and goes with it (wraps around too)",
        () => D.MoveWindowKeys, v => D.MoveWindowKeys = v, null);

    protected void PinWindowTool() => Tool(SymbolRegular.Pin24, "Show on all desktops",
        "Ctrl+Win+Shift+D pins the active window to every desktop and back. Pinned windows get a blue border.",
        () => D.PinKey, v => D.PinKey = v, null);

    protected void IndicatorTool() => Tool(SymbolRegular.GridDots24, "Desktop indicator on the Start button",
        "Each pane of the Windows logo is a desktop with its number; the current one stays lit. Hidden while a fullscreen app runs.",
        () => D.Indicator, v => D.Indicator = v, null);

    protected void CenterNewWindowsTool() => Tool(SymbolRegular.AlignCenterHorizontal24, "Open new windows centred",
        "App windows open in the middle of the monitor they appear on. Dialogs, maximized windows and tabs you drag out are left alone.",
        () => Settings.Placement.CenterNewWindows, v => Settings.Placement.CenterNewWindows = v, null);

    protected void AltSpaceTool() => Tool(SymbolRegular.KeyboardTab20, "Alt+Space centres the active window",
        "Replaces the window menu that Alt+Space normally opens",
        () => Settings.Placement.AltSpaceCenters, v => Settings.Placement.AltSpaceCenters = v, null);

    protected void DesktopDllInfo()
    {
        if (Features.Desktops.VirtualDesktops.DllLoaded)
            Info(InfoBarSeverity.Success, "Direct switching available",
                $"Using VirtualDesktopAccessor.dll ({Features.Desktops.VirtualDesktops.DllPath}). It is checked against Windows before every jump.");
        else
            Info(InfoBarSeverity.Warning, "VirtualDesktopAccessor.dll not found",
                "Wrapping still works by stepping through the desktops behind a snapshot, but moving and pinning windows need the DLL next to aestoys.exe.");
    }

    protected void AdminWindowsInfo() => Info(InfoBarSeverity.Informational, "Admin windows",
        "Windows that run as administrator can only be moved, centred or pinned while aestoys runs as administrator too (Settings page).");

    protected void Info(InfoBarSeverity severity, string title, string message) =>
        _root.Children.Add(new InfoBar { Severity = severity, Title = title, Message = message, IsOpen = true, IsClosable = false, Margin = new Thickness(0, 4, 0, 8) });

    // ------------------------------------------------------------------ building blocks

    protected void Section(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 8) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _root.Children.Add(t);
        // One rounded panel per section, rows separated by thin lines (like phone settings).
        _group = new StackPanel();
        var panel = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Padding = new Thickness(0, 4, 0, 4), Child = _group, Margin = new Thickness(0, 0, 0, 8) };
        panel.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        panel.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        _root.Children.Add(panel);
    }

    private StackPanel? _group;

    private void AddRow(Control card)
    {
        card.Background = System.Windows.Media.Brushes.Transparent;
        card.BorderThickness = new Thickness(0);
        card.Margin = new Thickness(0);
        SettingsStyle.FlattenTemplate(card);
        if (_group is null) { _root.Children.Add(card); return; }
        if (_group.Children.Count > 0)
        {
            var line = new Border { Height = 1, Margin = new Thickness(56, 0, 16, 0) };
            line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
            _group.Children.Add(line);
        }
        _group.Children.Add(card);
    }

    private static TextBlock Note(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return t;
    }

    private void Tool(SymbolRegular icon, string name, string description, Func<bool> get, Action<bool> set, Action<StackPanel>? fill)
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        var n = new TextBlock { Text = name };
        n.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        var d = new TextBlock { Text = description, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        d.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        text.Children.Add(n);
        text.Children.Add(d);
        header.Children.Add(text);
        var toggle = new ToggleSwitch { IsChecked = get(), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, fill is null ? 30 : 12, 0) };   // rows without an arrow keep their switch in line
        System.Windows.Automation.AutomationProperties.SetName(toggle, "Enable " + name);
        toggle.Checked += (_, _) => Changed(() => set(true));
        toggle.Unchecked += (_, _) => Changed(() => set(false));
        _sync.Add(() => toggle.IsChecked = get());
        var bar = new Border { Width = 1, Height = 28, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        bar.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (fill is not null) right.Children.Add(bar);   // the divider separates the switch from an expand arrow only
        right.Children.Add(toggle);
        Grid.SetColumn(right, 1);
        header.Children.Add(right);

        if (fill is null)
        {
            var card = new CardControl { Icon = new SymbolIcon(icon), Header = header, Margin = new Thickness(0, 0, 0, 4) };
            AddRow(card);
            return;
        }
        var body = new StackPanel { Margin = new Thickness(40, 0, 0, 0) };
        fill(body);
        AddRow(new CardExpander { Icon = new SymbolIcon(icon), Header = header, Content = body });
    }

    private void Changed(Action apply)
    {
        if (_loading) return;
        apply();
        Settings.Save();
        App.ApplyFeatureSettings();
    }

    /// <summary>For sliders and typing: applies the value now, saves once the changes stop.</summary>
    private void ChangedSoon(Action apply, int delayMs = 300)
    {
        if (_loading) return;
        apply();
        DeferredSave.Request(apply: true, delayMs);
    }

    private static Grid Row(string label, UIElement control)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 4), MinHeight = 36 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var t = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        g.Children.Add(t);
        A11y.NameInputs(control, label);
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    private UIElement Switch(string label, Func<bool> get, Action<bool> set)
    {
        var s = new ToggleSwitch { IsChecked = get(), VerticalAlignment = VerticalAlignment.Center };
        s.Checked += (_, _) => Changed(() => set(true));
        s.Unchecked += (_, _) => Changed(() => set(false));
        _sync.Add(() => s.IsChecked = get());
        return Row(label, s);
    }

    private UIElement Slider(string label, int min, int max, Func<int> get, Action<int> set, string unit)
    {
        var value = new TextBlock { Width = 60, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Text = Value(get()) };
        string Value(int v) => unit == "lines" && v == 1 ? "1 line" : $"{v} {unit}";
        value.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var s = new System.Windows.Controls.Slider { Minimum = min, Maximum = max, Value = get(), Width = 220, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
        s.ValueChanged += (_, e) => { value.Text = Value((int)e.NewValue); ChangedSoon(() => set((int)e.NewValue)); };
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(s);
        p.Children.Add(value);
        return Row(label, p);
    }

    private UIElement Choice(string label, IReadOnlyList<string> options, Func<int> get, Action<int> set, Action<ComboBox>? refresh = null)
    {
        var c = new ComboBox { MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
        foreach (var o in options) c.Items.Add(o);
        void Show() { refresh?.Invoke(c); c.SelectedIndex = Math.Clamp(get(), 0, c.Items.Count - 1); }
        Show();
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) Changed(() => set(c.SelectedIndex)); };
        _sync.Add(Show);
        return Row(label, c);
    }

    private UIElement Text(string label, double width, Func<string> get, Action<string> set)
    {
        var t = new System.Windows.Controls.TextBox { Width = width, Text = get(), VerticalAlignment = VerticalAlignment.Center };
        t.TextChanged += (_, _) => { if (t.Text != get()) ChangedSoon(() => set(t.Text), 800); };
        return Row(label, t);
    }

    // ------------------------------------------------------------------ wallpapers

    private static readonly string[] FitNames = { "Fill", "Fit", "Stretch", "Center", "Tile" };

    /// <summary>One block per monitor (connected ones, then ones that only have saved pictures): a
    /// header with the monitor's name, size and an Add button, then its pictures, "Every desktop" first.</summary>
    private UIElement WallpaperEditor()
    {
        var outer = new StackPanel();
        void Rebuild()
        {
            outer.Children.Clear();
            var monitors = Features.Tools.Wallpapers.Monitors();
            var ids = Features.Desktops.VirtualDesktops.DesktopIds();
            var blocks = monitors.Select(m => (m.Id, m.Name, Detail: $"{m.Bounds.Width} × {m.Bounds.Height}", Connected: true)).ToList();
            foreach (var r in T.Wallpaper.Rules)
                if (!blocks.Any(b => string.Equals(b.Id, r.Monitor, StringComparison.OrdinalIgnoreCase)))
                    blocks.Add((r.Monitor, string.IsNullOrEmpty(r.MonitorName) ? "Monitor" : r.MonitorName, "not connected", false));
            if (blocks.Count == 0) { outer.Children.Add(Note("No monitors found.")); return; }
            int Order(WallpaperRule r)
            {
                if (string.IsNullOrEmpty(r.Desktop)) return -1;
                int i = Array.FindIndex(ids, d => string.Equals(d, r.Desktop, StringComparison.OrdinalIgnoreCase));
                return i < 0 ? int.MaxValue : i;
            }
            foreach (var (id, name, detail, connected) in blocks)
            {
                var rules = T.Wallpaper.Rules.Where(r => string.Equals(r.Monitor, id, StringComparison.OrdinalIgnoreCase)).OrderBy(Order).ToList();
                if (outer.Children.Count > 0)
                {
                    var line = new Border { Height = 1, Margin = new Thickness(0, 10, 0, 0) };
                    line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
                    outer.Children.Add(line);
                }
                // Header: name, then size (or "not connected") in grey, and Add on the right.
                var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                var n = new System.Windows.Documents.Run(name) { FontWeight = FontWeights.SemiBold };
                n.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, connected ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
                var d = new System.Windows.Documents.Run("   " + detail) { FontSize = 12 };
                d.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextFillColorSecondaryBrush");
                title.Inlines.Add(n);
                title.Inlines.Add(d);
                var head = new Grid { Margin = new Thickness(0, 10, 0, 4), MinHeight = 32 };
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = Star });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                head.Children.Add(title);
                if (connected)
                {
                    var add = new Wpf.Ui.Controls.Button { Content = "Add a picture", Icon = new SymbolIcon(SymbolRegular.Add24), VerticalAlignment = VerticalAlignment.Center };
                    System.Windows.Automation.AutomationProperties.SetName(add, "Add a picture for " + name);
                    add.Click += async (_, _) =>
                    {
                        var used = T.Wallpaper.Rules.Where(r => string.Equals(r.Monitor, id, StringComparison.OrdinalIgnoreCase)).Select(r => r.Desktop ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
                        string desktop = !used.Contains("") ? "" : ids.FirstOrDefault(x => !used.Contains(x)) ?? "";
                        string? file = PickImage(null);
                        if (file is null) return;
                        string? copy = await KeepPicture(file);
                        if (copy is null) return;
                        Changed(() => T.Wallpaper.Rules.Add(new WallpaperRule { Monitor = id, MonitorName = name, Desktop = desktop, Image = copy, Original = file }));
                        Rebuild();
                    };
                    Grid.SetColumn(add, 1);
                    head.Children.Add(add);
                }
                outer.Children.Add(head);
                if (rules.Count == 0)
                    outer.Children.Add(Note("No picture yet: this monitor shows the colour below."));
                foreach (var rule in rules)
                    outer.Children.Add(WallpaperRow(rule, ids, () => Dispatcher.BeginInvoke(Rebuild)));
            }
        }
        Rebuild();
        _sync.Add(Rebuild);
        var wrap = new StackPanel();
        wrap.Children.Add(outer);
        var end = new Border { Height = 1, Margin = new Thickness(0, 10, 0, 8) };
        end.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
        wrap.Children.Add(end);
        // Monitors plugged in or out while the page is open.
        void OnDisplay(object? s, EventArgs e) => Dispatcher.BeginInvoke(Rebuild);
        Loaded += (_, _) =>
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplay;   // Loaded can come twice in a row
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplay;
        };
        Unloaded += (_, _) => Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplay;
        return wrap;
    }

    /// <summary>One picture: its thumbnail (click to change it), which desktop, how it's sized, remove.
    /// <paramref name="rebuild"/> runs later (it replaces this row), after a remove or a desktop change.</summary>
    private UIElement WallpaperRow(WallpaperRule rule, string[] desktopIds, Action rebuild)
    {
        // Desktop: "Every desktop", then each desktop by number (and name), plus a removed one still saved.
        var desktops = new List<(string Id, string Label)> { ("", "Every desktop") };
        for (int i = 0; i < desktopIds.Length; i++)
        {
            string n = Features.Desktops.VirtualDesktops.DesktopName(desktopIds[i]);
            desktops.Add((desktopIds[i], string.IsNullOrWhiteSpace(n) ? $"Desktop {i + 1}" : $"Desktop {i + 1}: {n}"));
        }
        if (!desktops.Any(d => string.Equals(d.Id, rule.Desktop ?? "", StringComparison.OrdinalIgnoreCase)))
            desktops.Add((rule.Desktop!, "A removed desktop"));
        var desk = Pick(desktops.Select(d => d.Label).ToList(),
            () => desktops.FindIndex(d => string.Equals(d.Id, rule.Desktop ?? "", StringComparison.OrdinalIgnoreCase)),
            i => { rule.Desktop = desktops[i].Id; rebuild(); });   // re-sorts the rows
        desk.Width = double.NaN;
        desk.MinWidth = 160;
        var fit = Pick(FitNames, () => (int)rule.Fit, i => rule.Fit = (WallpaperFit)i);
        fit.Width = 110;
        desk.VerticalAlignment = fit.VerticalAlignment = VerticalAlignment.Center;
        desk.Margin = fit.Margin = new Thickness(0, 2, 6, 2);
        System.Windows.Automation.AutomationProperties.SetName(desk, "Which desktop");
        System.Windows.Automation.AutomationProperties.SetName(fit, "Sizing");

        // The thumbnail is the "change picture" button; a missing picture shows a placeholder there.
        var image = new System.Windows.Controls.Image { Stretch = Stretch.UniformToFill };
        var placeholder = new SymbolIcon(SymbolRegular.ImageOff24) { FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var face = new Border { Width = 96, Height = 54, CornerRadius = new CornerRadius(6), ClipToBounds = true };
        face.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
        var faceGrid = new Grid();
        faceGrid.Children.Add(placeholder);
        faceGrid.Children.Add(image);
        face.Child = faceGrid;
        face.Clip = new RectangleGeometry(new Rect(0, 0, 96, 54), 6, 6);
        var thumb = new Wpf.Ui.Controls.Button { Content = face, Padding = new Thickness(2), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(thumb, "Change picture");
        var status = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Text = "Picture missing: click the thumbnail to choose it again", Margin = new Thickness(0, 2, 0, 0) };
        status.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
        void Show()
        {
            string shown = string.IsNullOrEmpty(rule.Original) ? rule.Image : rule.Original;
            bool ok = System.IO.File.Exists(rule.Image);
            thumb.ToolTip = ok ? $"{shown}\nClick to choose another picture" : $"Missing: {shown}\nClick to choose a picture";
            status.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            image.Source = null;
            placeholder.Symbol = ok ? SymbolRegular.ImageMultiple24 : SymbolRegular.ImageOff24;
            if (!ok) return;
            // Decoded off the UI thread: a large PNG is read whole even for a small thumbnail.
            string path = rule.Image;
            _ = Task.Run(() =>
            {
                try
                {
                    var bi = new System.Windows.Media.Imaging.BitmapImage();
                    bi.BeginInit();
                    bi.UriSource = new Uri(path);
                    bi.DecodePixelWidth = 192;   // a thumbnail, not the whole picture in memory
                    bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bi.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;
                    bi.EndInit();
                    bi.Freeze();
                    return bi;
                }
                catch { return null; }
            }).ContinueWith(t => { if (rule.Image == path) image.Source = t.Result; }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        Show();
        thumb.Click += async (_, _) =>
        {
            if (PickImage(string.IsNullOrEmpty(rule.Original) ? rule.Image : rule.Original) is not { } f) return;
            if (await KeepPicture(f) is not { } copy) return;
            Changed(() => { rule.Image = copy; rule.Original = f; });
            Show();
        };
        var del = new Wpf.Ui.Controls.Button { Icon = new SymbolIcon(SymbolRegular.Delete24), ToolTip = "Remove", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(del, "Remove this picture");
        del.Click += (_, _) => { Changed(() => T.Wallpaper.Rules.Remove(rule)); rebuild(); };

        var choices = new WrapPanel { Orientation = Orientation.Horizontal };
        choices.Children.Add(desk);
        choices.Children.Add(fit);
        var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        middle.Children.Add(choices);
        middle.Children.Add(status);
        var row = Cols((thumb, GridLength.Auto), (middle, Star), (del, GridLength.Auto));
        row.Margin = new Thickness(0, 4, 0, 4);
        return row;
    }

    /// <summary>The colour around pictures, with a swatch that follows what's typed.</summary>
    private UIElement WallpaperColour()
    {
        var swatch = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        swatch.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        var box = new System.Windows.Controls.TextBox { Width = 100, Text = T.Wallpaper.Background, VerticalAlignment = VerticalAlignment.Center };
        void Paint()
        {
            try { swatch.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(box.Text.Trim())); }
            catch { swatch.Background = Brushes.Transparent; }
        }
        Paint();
        box.TextChanged += (_, _) => { Paint(); if (box.Text != T.Wallpaper.Background) ChangedSoon(() => T.Wallpaper.Background = box.Text, 800); };
        _sync.Add(() => { if (box.Text != T.Wallpaper.Background) box.Text = T.Wallpaper.Background; });
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(swatch);
        p.Children.Add(box);
        return Row("Colour around pictures that don't fill the screen", p);
    }

    /// <summary>aestoys' copy of a picked picture, or null (with a message) when it can't be read.</summary>
    private static async Task<string?> KeepPicture(string file)
    {
        try { return await Task.Run(() => Features.Tools.Wallpapers.KeepPicture(file)); }
        catch (Exception e) { App.Notify("Wallpapers", $"Can't use {System.IO.Path.GetFileName(file)}: {e.Message}"); return null; }
    }

    private static string? PickImage(string? current)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a picture",
            Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic;*.avif;*.jxr|All files|*.*",
        };
        if (!string.IsNullOrEmpty(current) && System.IO.File.Exists(current))
        {
            dlg.InitialDirectory = System.IO.Path.GetDirectoryName(current);
            dlg.FileName = System.IO.Path.GetFileName(current);
        }
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    // ------------------------------------------------------------------ context menu: renames, moves, submenus

    private static readonly string[] PlaceNames = { "Right after", "Right before", "At the top", "At the bottom" };
    private static readonly string[] TargetNames = { "Every menu", "Files", "Folders", "Drives", "Folder background" };
    private const string TitleHelp = "A title matches anywhere in an item's title; put it in double quotes (\"Copy\") to match only that exact title. Titles are matched after renames, without the & access-key marker.";

    private UIElement MenuRenames() => MenuList("Renames", "Give items a new title.",
        () => T.ContextMenu.Renames, () => new MenuRename(), r => Cols(
            (Field("Title now", () => r.Find, v => r.Find = v), Star),
            (Arrow(), GridLength.Auto),
            (Field("New title", () => r.Title, v => r.Title = v), Star)));

    private UIElement MenuMoves() => MenuList("Moves", "Move items to the top or bottom, or next to another item. " + TitleHelp,
        () => T.ContextMenu.Moves, () => new MenuMove(), m =>
        {
            var anchor = Field("Next to this item", () => m.Anchor, v => m.Anchor = v);
            anchor.IsEnabled = m.Place is MenuPlace.After or MenuPlace.Before;
            var p = new StackPanel();
            p.Children.Add(Cols(
                (Field("Item", () => m.Find, v => m.Find = v), Star),
                (Pick(TargetNames, () => (int)m.Target, v => m.Target = (MenuTarget)v, "Which menus"), GridLength.Auto)));
            var where = Cols(
                (Pick(PlaceNames, () => (int)m.Place, v => { m.Place = (MenuPlace)v; anchor.IsEnabled = v < 2; }, "Where it goes"), GridLength.Auto),
                (anchor, Star));
            where.Margin = new Thickness(0, 6, 0, 0);
            p.Children.Add(where);
            return p;
        });

    private UIElement MenuSubmenus() => MenuList("Submenus",
        "Gather items into a submenu of your own, one item title per line. \"MEGA > Upload to MEGA\" takes an item out of an app's own submenu (MEGA), which is then removed. "
        + "The icon is a Segoe Fluent Icons code, such as E83D. A submenu placed next to another of these submenus must be listed after it.",
        () => T.ContextMenu.Submenus, () => new MenuSubmenu(), m =>
        {
            var anchor = Field("Next to this item", () => m.Anchor, v => m.Anchor = v);
            anchor.IsEnabled = m.Place is MenuPlace.After or MenuPlace.Before;
            var shift = new CheckBox { Content = "Only with Shift", IsChecked = m.ShiftOnly, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            shift.Checked += (_, _) => Changed(() => m.ShiftOnly = true);
            shift.Unchecked += (_, _) => Changed(() => m.ShiftOnly = false);
            var items = Field("Items, one title per line", () => string.Join("\r\n", m.Items),
                v => m.Items = v.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList());
            items.AcceptsReturn = true;
            items.TextWrapping = TextWrapping.NoWrap;
            items.MinHeight = 64;
            items.Margin = new Thickness(0, 6, 6, 0);
            var p = new StackPanel();
            p.Children.Add(Cols(
                (Field("Submenu title", () => m.Title, v => m.Title = v), Star),
                (Field("Icon", () => m.Icon, v => m.Icon = v, 72), GridLength.Auto),
                (shift, GridLength.Auto)));
            var where = Cols(
                (Pick(PlaceNames, () => (int)m.Place, v => { m.Place = (MenuPlace)v; anchor.IsEnabled = v < 2; }, "Where it goes"), GridLength.Auto),
                (anchor, Star));
            where.Margin = new Thickness(0, 6, 0, 0);
            p.Children.Add(where);
            p.Children.Add(items);
            return p;
        });

    private static readonly GridLength Star = new(1, GridUnitType.Star);

    /// <summary>An editable list: a heading, a note, one row per entry with a remove button, and Add.</summary>
    private UIElement MenuList<TItem>(string heading, string note, Func<List<TItem>> list, Func<TItem> create, Func<TItem, UIElement> row)
    {
        var outer = new StackPanel();
        var h = new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 2) };
        h.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        outer.Children.Add(h);
        outer.Children.Add(Note(note));
        var rows = new StackPanel();
        outer.Children.Add(rows);
        void Rebuild()
        {
            rows.Children.Clear();
            foreach (var entry in list().ToList())
            {
                var e = entry;
                var g = new Grid { Margin = new Thickness(0, 4, 0, 8) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = Star });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.Children.Add(row(e));
                var del = new Wpf.Ui.Controls.Button { Icon = new SymbolIcon(SymbolRegular.Delete24), ToolTip = "Remove", VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) };
                System.Windows.Automation.AutomationProperties.SetName(del, "Remove");
                del.Click += (_, _) => { Changed(() => list().Remove(e)); Rebuild(); };
                Grid.SetColumn(del, 1);
                g.Children.Add(del);
                rows.Children.Add(g);
            }
        }
        Rebuild();
        _sync.Add(Rebuild);
        var add = new Wpf.Ui.Controls.Button { Content = "Add", Icon = new SymbolIcon(SymbolRegular.Add24), Margin = new Thickness(0, 4, 0, 4) };
        add.Click += (_, _) => { Changed(() => list().Add(create())); Rebuild(); };   // an empty row writes no rule
        outer.Children.Add(add);
        return outer;
    }

    private static Grid Cols(params (UIElement Element, GridLength Width)[] cells)
    {
        var g = new Grid();
        for (int i = 0; i < cells.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = cells[i].Width });
            Grid.SetColumn(cells[i].Element, i);
            g.Children.Add(cells[i].Element);
        }
        return g;
    }

    private static TextBlock Arrow()
    {
        var t = new TextBlock { Text = "→", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return t;
    }

    private Wpf.Ui.Controls.TextBox Field(string placeholder, Func<string> get, Action<string> set, double width = double.NaN)
    {
        var t = new Wpf.Ui.Controls.TextBox { PlaceholderText = placeholder, Text = get(), Width = width, MinWidth = 60, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 6, 0) };
        t.TextChanged += (_, _) => { if (t.Text != get()) ChangedSoon(() => set(t.Text), 800); };
        A11y.Name(t, placeholder);   // the placeholder is all the label it has
        return t;
    }

    private ComboBox Pick(IReadOnlyList<string> options, Func<int> get, Action<int> set, string? name = null)
    {
        var c = new ComboBox { Width = 150, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 6, 0) };
        if (name is not null) A11y.Name(c, name);
        foreach (var o in options) c.Items.Add(o);
        c.SelectedIndex = Math.Clamp(get(), 0, options.Count - 1);
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) Changed(() => set(c.SelectedIndex)); };
        return c;
    }

    private static UIElement Action(string label, string button, Action click)
    {
        var b = new Wpf.Ui.Controls.Button { Content = button, VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => click();
        return Row(label, b);
    }
}
