using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Aestoys.Pages;

public partial class TaskbarPage : Page
{
    private bool _loading = true;

    public TaskbarPage()
    {
        InitializeComponent();
        SettingsStyle.Apply(this);
        var s = App.Settings;
        LauncherToggle.IsChecked = s.Launcher.Enabled;
        LauncherExpander.IsExpanded = s.Launcher.Enabled;
        FolderBox.Text = s.Launcher.Folder;
        SettingsAppToggle.IsChecked = s.Launcher.IncludeSettingsApp;
        HoverSlider.Value = s.Launcher.HoverDelayMs;
        LeaveSlider.Value = s.Launcher.LeaveDelayMs;
        HoverText.Text = $"{s.Launcher.HoverDelayMs} ms";
        LeaveText.Text = $"{s.Launcher.LeaveDelayMs} ms";

        _loading = false;
    }

    private void OnChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = App.Settings;
        bool launcherWasOn = s.Launcher.Enabled;
        s.Launcher.Enabled = LauncherToggle.IsChecked == true;
        s.Launcher.IncludeSettingsApp = SettingsAppToggle.IsChecked == true;
        if (s.Launcher.Enabled && !launcherWasOn) LauncherExpander.IsExpanded = true;
        s.Save();
        App.ApplyFeatureSettings();
    }

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        var s = App.Settings.Launcher;
        s.HoverDelayMs = (int)HoverSlider.Value;
        s.LeaveDelayMs = (int)LeaveSlider.Value;
        HoverText.Text = $"{s.HoverDelayMs} ms";
        LeaveText.Text = $"{s.LeaveDelayMs} ms";
        DeferredSave.Request(apply: false);
    }

    private void OnFolderChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || FolderBox.Text.Trim() == App.Settings.Launcher.Folder) return;
        App.Settings.Launcher.Folder = FolderBox.Text.Trim();
        DeferredSave.Request(apply: true, 800);   // as you type: apply once typing stops
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Folder with the launcher's shortcuts",
            InitialDirectory = Directory.Exists(FolderBox.Text) ? FolderBox.Text : null,
        };
        if (dlg.ShowDialog() != true) return;
        FolderBox.Text = dlg.FolderName;
        OnFolderChanged(sender, e);
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        var dir = FolderBox.Text.Trim();
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { App.Log("open folder: " + ex.Message); }
    }
}
