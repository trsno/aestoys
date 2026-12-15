using System;
using System.Collections.Generic;
using Aestoys.Pages;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Aestoys;

public partial class MainWindow : FluentWindow
{
    public MainWindow()
    {
        InitializeComponent();
        SystemThemeWatcher.Watch(this);
        Nav.SetPageProviderService(new PageProvider());
        Nav.Loaded += (_, _) => StyleSeparators();
        DpiChanged += (_, _) => StyleSeparators();
        Loaded += (_, _) => Dispatcher.BeginInvoke(() => Pages.A11y.NameTemplateParts(this), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Loaded += (_, _) => Nav.Navigate(App.StartPage?.ToLowerInvariant() switch
        {
            "windows" or "tools" => typeof(WindowsPage),
            "desktops" => typeof(DesktopsPage),
            "taskbar" or "start" => typeof(TaskbarPage),
            "explorer" => typeof(ExplorerPage),
            "clipboard" or "capture" => typeof(CapturePage),
            "awake" or "eyerest" => typeof(AwakePage),
            "general" => typeof(GeneralPage),
            "settings" or "about" => typeof(GeneralPage),
            _ => typeof(AltTabPage),
        });
    }

    /// <summary>
    /// WPF-UI's pane separators (under the menu button and above Settings) are 1.33 DIP gradient bars,
    /// which at 150% land on two device pixels as a dark band with a light edge. Make them the same
    /// one-pixel hairline as the lines between settings rows, inset from the pane edges.
    /// </summary>
    private void StyleSeparators()
    {
        double px = 1 / System.Windows.Media.VisualTreeHelper.GetDpi(Nav).DpiScaleY;
        foreach (var name in new[] { "PART_TopSeparator", "PART_FooterSeparator" })
            if (Nav.Template?.FindName(name, Nav) is System.Windows.Controls.Border b)
            {
                b.Height = px;
                b.Margin = new System.Windows.Thickness(12, 4, 12, 4);
                b.SnapsToDevicePixels = true;
                b.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
            }
    }

    private sealed class PageProvider : INavigationViewPageProvider
    {
        private readonly Dictionary<Type, object> _cache = new();
        public object? GetPage(Type pageType)
        {
            if (!_cache.TryGetValue(pageType, out var page))
                _cache[pageType] = page = Activator.CreateInstance(pageType)!;
            return page;
        }
    }
}
