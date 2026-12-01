using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Aestoys.Pages;

/// <summary>
/// "About" page: where aestoys' features come from and the code it ships, with authors and
/// licences. Every entry is backed by the source (comments, commit messages, ThirdParty\ and
/// Native\ folders, package references); keep it that way when adding one.
/// </summary>
public sealed class AboutPage : Page
{
    private readonly StackPanel _root = new() { Margin = new Thickness(32, 24, 32, 32), MaxWidth = 900 };
    private StackPanel? _group;

    private sealed record Credit(string Name, string? Url, string By, string? Licence, string What);

    private static readonly Credit[] Ideas =
    {
        new("CoverflowAltTab", "https://github.com/dsheeler/CoverflowAltTab", "dsheeler and contributors (GNOME Shell extension)", null,
            "The Coverflow and Timeline layouts of the Alt+Tab switcher and most of their settings are modelled on it. aestoys draws them its own way for Windows."),
        new("Microsoft PowerToys", "https://github.com/microsoft/PowerToys", "Microsoft and contributors", "MIT",
            "Always On Top, Awake, Color Picker, Crop And Lock, FancyZones and its editor, File Locksmith, Grab And Move, Text Extractor and the File Explorer add-ons are ports of PowerToys utilities, and aestoys imports PowerToys' settings. The colour format and colour name helpers are PowerToys code (ThirdParty\\PowerToys)."),
        new("Ditto", "https://github.com/sabrogden/Ditto", "Scott Brogden and contributors", null,
            "Clipboard history keeps Ditto's database layout and saved formats, so a Ditto history imports unchanged, and its list is compact like Ditto's."),
        new("Glass2k", null, "Chime Software", null,
            "Per-app window transparency uses Glass2k's levels and remembers windows the same way; its saved windows and hotkey import."),
        new("EyeRest", null, "", null,
            "Eye rest reminders follow its 20-20-20 reminders and timing; its interval and choices import."),
        new("VirtualDesktopLoop.ahk", "https://www.autohotkey.com", "an AutoHotkey script aestoys replaced", null,
            "Desktop wrap-around, moving and pinning windows across desktops, the Start-button desktop indicator, centred windows and the Start launcher began there."),
        new("Nilesoft Shell", "https://github.com/moudey/Shell", "Moudey (Nilesoft) and contributors", "MIT",
            "The right-click menu (Utilities > Context menu) is Nilesoft Shell, built from source with fixes by MissinLinkk05551 (menus on monitors at negative coordinates, PR #834), loliri (no separator at the top of a menu, #836) and Jay Bee (config changes apply without restarting Explorer, #842)."),
    };

    private static readonly Credit[] Code =
    {
        new("Nilesoft Shell", "https://github.com/moudey/Shell", "Nilesoft", "MIT", "Shipped in nilesoft\\. It contains Microsoft Detours (MIT) and plutosvg by Samuel Ugochukwu (MIT)."),
        new("VirtualDesktopAccessor", "https://github.com/Ciantic/VirtualDesktopAccessor", "Jari Pennanen (Ciantic)", "MIT", "Jumping to a desktop, moving and pinning windows. Built from current source with a small patch (ThirdParty\\VirtualDesktopAccessor)."),
        new("WPF-UI", "https://github.com/lepoco/wpfui", "lepo.co (Leszek Pomianowski) and contributors", "MIT", "The Fluent look of the settings and every window."),
        new("Markdig", "https://github.com/xoofx/markdig", "Alexandre Mutel", "BSD-2-Clause", "Markdown preview in File Explorer."),
        new("ColorCode", "https://github.com/CommunityToolkit/ColorCode-Universal", "Microsoft and the .NET Community Toolkit", "MIT", "Syntax colours in the source code preview."),
        new("Svg.Skia", "https://github.com/wieslawsoltes/Svg.Skia", "Wiesław Šoltés", "MIT (Svg.Custom: MS-PL)", "SVG previews and thumbnails."),
        new("SkiaSharp", "https://github.com/mono/SkiaSharp", "Microsoft", "MIT", "Drawing for the SVG, STL, G-code and QOI previews and thumbnails."),
        new("Microsoft.Data.Sqlite", "https://github.com/dotnet/efcore", "Microsoft", "MIT", "The clipboard history database, with SQLitePCLRaw by Eric Sink (Apache-2.0) and SQLite (public domain)."),
        new("WebView2", "https://aka.ms/webview", "Microsoft", "Microsoft WebView2 SDK licence", "Shows Markdown and source code previews."),
        new("windows-rs", "https://github.com/microsoft/windows-rs", "Microsoft", "MIT or Apache-2.0", "Windows API bindings for Compact File Explorer (Rust)."),
        new("QOI", "https://qoiformat.org", "Dominic Szablewski", null, "The \"Quite OK Image\" format, decoded by aestoys' own reader for previews and thumbnails."),
    };

    public AboutPage()
    {
        Title = "About";
        var sv = new ScrollViewer { Content = _root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Content = sv;
        ScrollViewer.SetCanContentScroll(this, false);

        var title = new TextBlock { Text = "About aestoys", FontSize = 28, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _root.Children.Add(title);
        var version = typeof(AboutPage).Assembly.GetName().Version;
        _root.Children.Add(Secondary($"Version {version?.ToString(3)}. Built with .NET 10 and WPF; Compact File Explorer in Rust, the context menu in C++. Thank you to everyone below: aestoys stands on their work."));
        AddLink(_root, "Source code on GitHub", "https://github.com/trsno/aestoys");

        Section("Where the features come from");
        foreach (var c in Ideas) Row(c);
        Section("Code and libraries in aestoys");
        foreach (var c in Code) Row(c);
        Section("Online services (only when you turn them on)");
        Row(new Credit("Google Gemini API", "https://ai.google.dev", "Google", null, "Optional step for Text Extractor, with your own API key."));
    }

    private void Section(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 8) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _root.Children.Add(t);
        _group = new StackPanel();
        var panel = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Padding = new Thickness(0, 4, 0, 4), Child = _group, Margin = new Thickness(0, 0, 0, 8) };
        panel.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        panel.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        _root.Children.Add(panel);
    }

    private void Row(Credit c)
    {
        if (_group!.Children.Count > 0)
        {
            var line = new Border { Height = 1, Margin = new Thickness(16, 0, 16, 0) };
            line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
            _group.Children.Add(line);
        }
        var p = new StackPanel { Margin = new Thickness(16, 10, 16, 10) };
        var head = new TextBlock { TextWrapping = TextWrapping.Wrap };
        head.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        if (c.Url is null) head.Inlines.Add(new Run(c.Name) { FontWeight = FontWeights.SemiBold });
        else head.Inlines.Add(Link(c.Name, c.Url, bold: true));
        string meta = string.Join(" · ", new[] { c.By, c.Licence is null ? "" : c.Licence + " licence" }.Where(s => s.Length > 0));
        if (meta.Length > 0)
        {
            var m = new Run("   " + meta) { FontSize = 12 };
            m.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorSecondaryBrush");
            head.Inlines.Add(m);
        }
        p.Children.Add(head);
        var what = Secondary(c.What);
        what.Margin = new Thickness(0, 2, 0, 0);
        p.Children.Add(what);
        _group.Children.Add(p);
    }

    private static TextBlock Secondary(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return t;
    }

    private static void AddLink(Panel to, string text, string url)
    {
        var t = new TextBlock { Margin = new Thickness(0, 0, 0, 4) };
        t.Inlines.Add(Link(text, url, bold: false));
        to.Children.Add(t);
    }

    private static Hyperlink Link(string text, string url, bool bold)
    {
        var h = new Hyperlink(new Run(text)) { NavigateUri = new Uri(url), TextDecorations = null };
        if (bold) h.FontWeight = FontWeights.SemiBold;
        h.SetResourceReference(TextElement.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        h.RequestNavigate += (_, e) =>
        {
            try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
            e.Handled = true;
        };
        return h;
    }
}
