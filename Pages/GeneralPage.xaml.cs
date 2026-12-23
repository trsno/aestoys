using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Aestoys.Services;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Aestoys.Pages;

public partial class GeneralPage : Page
{
    private bool _loading = true;

    public GeneralPage()
    {
        InitializeComponent();
        if (Content is ScrollViewer { Content: StackPanel root })
        {
            root.Children.Add(ImportNote());
            AboutSection.AddTo(root);
        }
        SettingsStyle.Apply(this);
        var s = App.Settings;
        StartupToggle.IsChecked = s.StartWithWindows;
        AdminToggle.IsChecked = s.RunAsAdmin;
        _loading = false;
    }

    /// <summary>Where the tools' settings came from, or how to bring old settings over.</summary>
    private static TextBlock ImportNote()
    {
        var t = App.Settings.Tools;
        var from = new System.Collections.Generic.List<string>();
        if (t.PowerToysImported) from.Add("PowerToys");
        if (t.Clipboard.DittoImported) from.Add("Ditto");
        var note = new TextBlock
        {
            Text = from.Count > 0
                ? $"Settings, layouts and history were imported from {(from.Count > 1 ? string.Join(", ", from.GetRange(0, from.Count - 1)) + " and " + from[^1] : from[0])}."
                : "Run aestoys with --import-powertoys or --import-ditto once to bring over your old settings.",
            FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8),
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return note;
    }

    private void Set(bool loadingValue, ToggleSwitch toggle, bool value)
    {
        _loading = true;
        toggle.IsChecked = value;
        _loading = loadingValue;
    }

    private void Status(string message, InfoBarSeverity severity)
    {
        StatusBar.Message = message;
        StatusBar.Severity = severity;
        StatusBar.IsOpen = true;
    }

    private void OnStartupChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = App.Settings;
        bool want = StartupToggle.IsChecked == true;
        bool hadTask = s.StartWithWindows && s.RunAsAdmin;
        if (want && s.RunAsAdmin && RefuseOpenFolder(StartupToggle)) return;
        if (Startup.Apply(want, s.RunAsAdmin, hadTask))
        {
            s.StartWithWindows = want;
            s.Save();
            StatusBar.IsOpen = false;
        }
        else
        {
            Set(false, StartupToggle, s.StartWithWindows);
            Status("Couldn't change the startup setting. Administrator permission is needed when \"Run as administrator\" is on.", InfoBarSeverity.Warning);
        }
    }

    private void OnAdminChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = App.Settings;
        bool want = AdminToggle.IsChecked == true;
        if (want && RefuseOpenFolder(AdminToggle)) return;

        // Switch the startup entry between the Run key (normal) and a scheduled task (elevated).
        if (s.StartWithWindows && !Startup.Apply(true, want, hadTask: s.RunAsAdmin))
        {
            Set(false, AdminToggle, s.RunAsAdmin);
            Status("Windows didn't grant administrator permission, so nothing was changed.", InfoBarSeverity.Warning);
            return;
        }

        s.RunAsAdmin = want;
        s.Save();

        if (want && !Elevation.IsElevated)
        {
            if (!((App)Application.Current).RestartElevated(tray: false))
                Status("Saved. aestoys will ask for administrator permission next time it starts.", InfoBarSeverity.Informational);
        }
        else if (!want && Elevation.IsElevated)
        {
            Status("Saved. aestoys is still running as administrator until you quit and start it again.", InfoBarSeverity.Informational);
        }
        else StatusBar.IsOpen = false;
    }

    /// <summary>Nothing that starts aestoys as administrator, while other programs could replace it.</summary>
    private bool RefuseOpenFolder(ToggleSwitch toggle)
    {
        if (!Elevation.FolderIsOpen(System.AppContext.BaseDirectory)) return false;
        Set(false, toggle, false);
        Status($"Not turned on: any program can change the files in {System.AppContext.BaseDirectory.TrimEnd('\\')}, and would get administrator rights through aestoys. Move aestoys to a folder in Program Files first.", InfoBarSeverity.Warning);
        return true;
    }

    private void OnQuit(object sender, RoutedEventArgs e) => ((App)Application.Current).ExitApp();
}
