using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using Aestoys.Services;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Aestoys.Pages;

/// <summary>
/// The "About" part of the Settings page: app header, project links, and the credits, meaning where
/// aestoys' features come from and the code it ships, with authors and licences. Every credit is
/// backed by the source (comments, commit messages, ThirdParty\ and Native\ folders, package
/// references); keep it that way when adding one, and leave out what the source doesn't say.
/// </summary>
internal static class AboutSection
{
    private const string Repo = "https://github.com/trsno/aestoys";

    private sealed record Credit(string Name, string? Url, string By, string? Licence, string What);

    private static readonly Credit[] Ideas =
    {
        new("CoverflowAltTab", "https://github.com/dsheeler/CoverflowAltTab", "dsheeler and contributors (GNOME Shell extension)", null,
            "The Coverflow and Timeline layouts of the Alt+Tab switcher and most of their settings are modelled on it. aestoys draws them its own way for Windows."),
        new("Microsoft PowerToys", "https://github.com/microsoft/PowerToys", "Microsoft and contributors", "MIT",
            "Always On Top, Awake, Color Picker, Crop And Lock, FancyZones and its editor, File Locksmith, Grab And Move, Text Extractor and the File Explorer add-ons are ports of PowerToys utilities, and aestoys imports PowerToys' settings. The colour format and colour name helpers are PowerToys code (ThirdParty\\PowerToys), including its Oklab colour maths after Björn Ottosson."),
        new("Ditto", "https://github.com/sabrogden/Ditto", "Scott Brogden and contributors", null,
            "Clipboard history keeps Ditto's database layout and saved formats, so a Ditto history imports unchanged, and its list is compact like Ditto's."),
        new("Glass2k", null, "", null,
            "Per-app window transparency uses Glass2k's levels and remembers windows the same way; its saved windows and hotkey import."),
        new("EyeRest", null, "", null,
            "Eye rest reminders follow its 20-20-20 reminders and timing; its interval and choices import."),
        new("VirtualDesktopLoop.ahk", null, "the AutoHotkey script aestoys replaced", null,
            "Desktop wrap-around, moving and pinning windows across desktops, the Start-button desktop indicator, centred windows and the Start launcher began there."),
        new("Windhawk: Windows 11 File Explorer Styler", "https://windhawk.net", "", null,
            "Compact File Explorer changes Explorer's header from a worker thread the way this mod does, and sizes it against the same base height."),
        new("Nilesoft Shell", "https://github.com/moudey/Shell", "Moudey (Nilesoft) and contributors", "MIT",
            "The right-click menu (Utilities > Context menu) is Nilesoft Shell, built from source with fixes by MissinLinkk05551 (menus on monitors at negative coordinates, PR #834), loliri (no separator at the top of a menu, #836) and Jay Bee (config changes apply without restarting Explorer, #842), plus stability and expression fixes from Abdullah Masood's Nilesoft Shell Pro fork (some originally by TCNOco)."),
    };

    private static readonly Credit[] Code =
    {
        new("Nilesoft Shell", "https://github.com/moudey/Shell", "Nilesoft", "MIT", "Shipped in nilesoft\\. It contains Microsoft Research Detours and plutosvg."),
        new("File Converter", "https://github.com/Tichau/FileConverter", "Adrien Allard and contributors", "GPL-3.0", "Shipped as its own program in fileconverter\\ (Utilities > File Converter): a .NET 10 port with upstream pull requests and fixes (github.com/trsno/FileConverter, source in Native\\FileConverter). It brings FFmpeg (GPL), Ghostscript (AGPL), ImageMagick through Magick.NET (Apache-2.0), SharpShell (MIT), NetOffice (MIT) and CommunityToolkit.Mvvm (MIT)."),
        new("VirtualDesktopAccessor", "https://github.com/Ciantic/VirtualDesktopAccessor", "Jari Pennanen (Ciantic)", "MIT", "Jumping to a desktop, moving and pinning windows. Built from current source with a small patch (ThirdParty\\VirtualDesktopAccessor)."),
        new("WPF-UI", "https://github.com/lepoco/wpfui", "lepo.co and contributors", "MIT", "The Fluent look of the settings and every window."),
        new("Markdig", "https://github.com/xoofx/markdig", "Alexandre Mutel", "BSD-2-Clause", "Markdown preview in File Explorer."),
        new("ColorCode", "https://github.com/CommunityToolkit/ColorCode-Universal", "Microsoft and the .NET Community Toolkit", "MIT", "Syntax colours in the source code preview."),
        new("Svg.Skia", "https://github.com/wieslawsoltes/Svg.Skia", "Wiesław Šoltés", "MIT (Svg.Custom: MS-PL)", "SVG previews and thumbnails."),
        new("SkiaSharp", "https://github.com/mono/SkiaSharp", "Microsoft", "MIT", "Drawing for the SVG, STL, G-code and QOI previews and thumbnails."),
        new("Microsoft.Data.Sqlite", "https://github.com/dotnet/efcore", "Microsoft", "MIT", "The clipboard history database, with SQLitePCLRaw by Eric Sink (Apache-2.0) and SQLite."),
        new("qpdf", "https://github.com/qpdf/qpdf", "Jay Berkenbilt and contributors", "Apache-2.0", "Shipped as qpdf.exe; turns PDF pages for the right-click Rotate menu without re-rendering them. Built from current source with open bug-fix pull requests and two fixes of aestoys' own (Native\\qpdf\\PATCHES.md). It contains zlib (zlib licence) and libjpeg-turbo (BSD-style/IJG)."),
        new("WebView2", "https://aka.ms/webview", "Microsoft", null, "Shows Markdown and source code previews."),
        new("windows-rs", "https://github.com/microsoft/windows-rs", "Microsoft", null, "Windows API bindings for Compact File Explorer (Rust)."),
        new("QOI", "https://qoiformat.org", "", null, "The \"Quite OK Image\" format, decoded by aestoys' own reader for previews and thumbnails."),
        new("Google Gemini API", "https://ai.google.dev", "Google", null, "Optional step for Text Extractor, only with your own API key."),
    };

    /// <summary>Adds the section to the page's root panel (before SettingsStyle groups the cards).</summary>
    public static void AddTo(StackPanel root)
    {
        var title = new TextBlock { Text = "About", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 24, 0, 8) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        root.Children.Add(title);

        // Header: icon, name and version, owner.
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
        // The .ico's largest frame: WPF otherwise picks a small one and scales it up blurry.
        var frames = BitmapDecoder.Create(new Uri("pack://application:,,,/Assets/app.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
        var icon = frames.OrderByDescending(f => f.PixelWidth).First();
        head.Children.Add(new System.Windows.Controls.Image { Source = icon, Width = 56, Height = 56, Margin = new Thickness(0, 0, 16, 0) });
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(head.Children[^1], System.Windows.Media.BitmapScalingMode.HighQuality);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = $"aestoys v{v?.ToString(3)}", FontSize = 20, FontWeight = FontWeights.SemiBold };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        names.Children.Add(name);
        var by = new TextBlock { FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
        by.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        by.Inlines.Add(new Run("© 2026 "));
        by.Inlines.Add(Link("trsno", "https://github.com/trsno", bold: false));
        by.Inlines.Add(new Run(" · " + (Elevation.IsElevated ? "running as administrator" : "running as standard user")));
        names.Children.Add(by);
        head.Children.Add(names);
        root.Children.Add(new Card { Content = head });
        root.Children.Add(new Border { Height = 0 });   // keeps the header in its own panel

        root.Children.Add(LinkRow(SymbolRegular.Code24, "Open GitHub project page", Repo));
        root.Children.Add(LinkRow(SymbolRegular.Bug24, "Report an issue", Repo + "/issues"));

        var credits = new StackPanel { Margin = new Thickness(40, 0, 0, 0) };
        AddCredits(credits, "Where the features come from", Ideas);
        AddCredits(credits, "Code and libraries in aestoys", Code);
        var header = new StackPanel();
        var ct = new TextBlock { Text = "Credits" };
        ct.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        var cs = new TextBlock { Text = "Built on PowerToys, Ditto, Nilesoft Shell, CoverflowAltTab and more. Thank you!", FontSize = 12, TextWrapping = TextWrapping.Wrap };
        cs.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        header.Children.Add(ct);
        header.Children.Add(cs);
        root.Children.Add(new CardExpander { Icon = new SymbolIcon(SymbolRegular.Heart24), Header = header, Content = credits });
    }

    private static CardControl LinkRow(SymbolRegular icon, string text, string url)
    {
        var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        var row = new CardControl { Icon = new SymbolIcon(icon), Header = t, Content = new SymbolIcon(SymbolRegular.ChevronRight20) { Margin = new Thickness(0, 0, 8, 0) }, Cursor = System.Windows.Input.Cursors.Hand };
        row.Click += (_, _) => Open(url);
        return row;
    }

    private static void AddCredits(StackPanel to, string heading, Credit[] credits)
    {
        var h = new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 4) };
        h.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        to.Children.Add(h);
        foreach (var c in credits)
        {
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            line.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            if (c.Url is null) line.Inlines.Add(new Run(c.Name) { FontWeight = FontWeights.SemiBold });
            else line.Inlines.Add(Link(c.Name, c.Url, bold: true));
            string meta = string.Join(" · ", new[] { c.By, c.Licence is null ? "" : c.Licence + " licence" }.Where(s => s.Length > 0));
            if (meta.Length > 0)
            {
                var m = new Run("   " + meta) { FontSize = 12 };
                m.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorSecondaryBrush");
                line.Inlines.Add(m);
            }
            to.Children.Add(line);
            var what = new TextBlock { Text = c.What, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) };
            what.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            to.Children.Add(what);
        }
    }

    private static Hyperlink Link(string text, string url, bool bold)
    {
        var h = new Hyperlink(new Run(text)) { NavigateUri = new Uri(url), TextDecorations = null };
        if (bold) h.FontWeight = FontWeights.SemiBold;
        h.SetResourceReference(TextElement.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        h.RequestNavigate += (_, e) => { Open(e.Uri.AbsoluteUri); e.Handled = true; };
        return h;
    }

    private static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
