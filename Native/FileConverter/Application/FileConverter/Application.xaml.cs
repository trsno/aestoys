// <copyright file="Application.xaml.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

/*  File Converter - This program allow you to convert file format to another.
    Copyright (C) 2026 Adrien Allard
    email: adrien.allard.pro@gmail.com

    This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or any later version.

    This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU General Public License for more details.

    You should have received a copy of the GNU General Public License along with this program.  If not, see <http://www.gnu.org/licenses/>.
 */

namespace FileConverter
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Security.Principal;
    using System.Threading;
    using System.Windows;
    using System.Windows.Controls;

    using CommunityToolkit.Mvvm.DependencyInjection;

    using FileConverter.ConversionJobs;
    using FileConverter.Services;
    using FileConverter.ViewModels;
    using FileConverter.Views;
    using Microsoft.Extensions.DependencyInjection;
    using Debug = FileConverter.Diagnostics.Debug;

    public partial class Application : System.Windows.Application
    {
        private static readonly Version Version = new Version()
                                                      {
                                                          Major = 3,
                                                          Minor = 0,
                                                          Patch = 0,
                                                      };

        private bool needToRunConversionThread;
        private bool cancelAutoExit;
        private bool isSessionEnding;
        private bool verbose;
        private bool showSettings;
        private bool showHelp;

        [DllImport("kernel32.dll")]
        static extern bool AttachConsole(uint dwProcessId);

        const uint ATTACH_PARENT_PROCESS = 0x0ffffffff;

        public event EventHandler<ApplicationTerminateArgs> OnApplicationTerminate;

        public static Version ApplicationVersion => Application.Version;

        public static bool IsInAdmininstratorPrivileges
        {
            get
            {
                return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public void CancelAutoExit()
        {
            this.cancelAutoExit = true;

            if (this.OnApplicationTerminate != null)
            {
                this.OnApplicationTerminate.Invoke(this, new ApplicationTerminateArgs(float.NaN));
            }
        }

        public static void AskForShutdown()
        {
            // Null when the window was closed already.
            Application.Current?.Dispatcher.BeginInvoke((Action)(() => Application.Current?.Shutdown(Debug.FirstErrorCode)));
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            this.ApplyTheme();

            // Redirect standard output to the parent process in case the application is launch from command line.
            AttachConsole(ATTACH_PARENT_PROCESS);
            
            this.RegisterServices();

            this.Initialize();

            // Navigate to the wanted view.
            INavigationService navigationService = Ioc.Default.GetRequiredService<INavigationService>();

            if (this.showHelp)
            {
                navigationService.Show(Pages.Help);
                return;
            }

            if (this.needToRunConversionThread)
            {
                navigationService.Show(Pages.Main);

                IConversionService conversionService = Ioc.Default.GetRequiredService<IConversionService>();
                conversionService.ConversionJobsTerminated += this.ConversionService_ConversionJobsTerminated;
                conversionService.ConvertFilesAsync();
            }

            if (this.showSettings)
            {
                navigationService.Show(Pages.Settings);
            }

            if (this.verbose)
            {
                navigationService.Show(Pages.Diagnostics);
            }
        }

        /// <summary>
        /// Follows the Windows app theme (upstream #771): Fluent theme for standard controls and a dark
        /// variant of the app palette when Windows apps use dark mode. FILECONVERTER_THEME=light|dark overrides it.
        /// </summary>
        private void ApplyTheme()
        {
            bool dark = false;
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    dark = key?.GetValue("AppsUseLightTheme") is int light && light == 0;
                }
            }
            catch (Exception exception)
            {
                Debug.Log($"Can't read the Windows app theme: {exception.Message}");
            }

            string forced = Environment.GetEnvironmentVariable("FILECONVERTER_THEME");
            if (string.Equals(forced, "dark", StringComparison.OrdinalIgnoreCase))
            {
                dark = true;
            }
            else if (string.Equals(forced, "light", StringComparison.OrdinalIgnoreCase))
            {
                dark = false;
            }

            // Windows 11 look (WPF-UI, same as aestoys/HotkeyP): theme dictionaries + Mica on FluentWindows.
            Wpf.Ui.Appearance.ApplicationThemeManager.Apply(
                dark ? Wpf.Ui.Appearance.ApplicationTheme.Dark : Wpf.Ui.Appearance.ApplicationTheme.Light,
                Wpf.Ui.Controls.WindowBackdropType.Mica,
                updateAccent: true);

            if (dark)
            {
                // Swap the app palette (conversion state colors, markdown) for its dark variant.
                var merged = this.Resources.MergedDictionaries;
                for (int index = merged.Count - 1; index >= 0; index--)
                {
                    if ((merged[index].Source?.OriginalString ?? string.Empty).EndsWith("Colors.xaml", StringComparison.OrdinalIgnoreCase))
                    {
                        merged[index] = new ResourceDictionary { Source = new Uri("pack://application:,,,/FileConverter;component/Views/Resources/Colors.Dark.xaml") };
                    }
                }
            }

            this.ApplyAccentColor(dark);

            // The theme gives check boxes and radio buttons MinWidth=120, which breaks the compact preset rows (e.g. Rotate 270°).
            foreach (Type type in new[] { typeof(RadioButton), typeof(CheckBox) })
            {
                var style = new Style(type, this.TryFindResource(type) as Style);
                style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
                this.Resources[type] = style;
            }

            // Labels (preset editor): primary text when enabled, the theme's disabled text otherwise.
            var labelStyle = new Style(typeof(Label), this.TryFindResource(typeof(Label)) as Style);
            labelStyle.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("TextFillColorPrimaryBrush")));
            var disabledLabel = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabledLabel.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("TextFillColorDisabledBrush")));
            labelStyle.Triggers.Add(disabledLabel);
            this.Resources[typeof(Label)] = labelStyle;

            // Text boxes keep the theme look and get the app's validation error marker.
            var textBoxStyle = new Style(typeof(TextBox), this.TryFindResource(typeof(TextBox)) as Style);
            textBoxStyle.Setters.Add(new Setter(System.Windows.Controls.Validation.ErrorTemplateProperty, this.TryFindResource("ValidationErrorTemplate")));
            this.Resources[typeof(TextBox)] = textBoxStyle;
        }

        /// <summary>
        /// Uses the Windows accent color where it fits: jobs being converted and the help headings (controls, the
        /// overall progress bar and the selected settings page already follow it through WPF-UI).
        /// A converting job keeps the amber "pending" color when the accent would read as failed (red) or done (green).
        /// FILECONVERTER_ACCENT=#RRGGBB overrides the Windows accent, for tests.
        /// </summary>
        private void ApplyAccentColor(bool dark)
        {
            try
            {
                string forcedAccent = Environment.GetEnvironmentVariable("FILECONVERTER_ACCENT");
                if (!string.IsNullOrEmpty(forcedAccent) && System.Windows.Media.ColorConverter.ConvertFromString(forcedAccent) is System.Windows.Media.Color forcedColor)
                {
                    Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply(
                        forcedColor,
                        dark ? Wpf.Ui.Appearance.ApplicationTheme.Dark : Wpf.Ui.Appearance.ApplicationTheme.Light);
                }

                // The theme's accent text brush is already tuned for contrast on the current background.
                if (!(this.TryFindResource("AccentTextFillColorPrimaryBrush") is System.Windows.Media.SolidColorBrush accentText))
                {
                    return;
                }

                this.Resources["Markdown_Heading2ForegroundBrush"] = accentText;
                this.Resources["Markdown_Heading3ForegroundBrush"] = accentText;
                this.Resources["AccentForegroundBrush"] = accentText;

                double accentHue = Hue(accentText.Color);
                bool looksFailed = this.TryFindResource("ErrorForegroundColor") is System.Windows.Media.Color error && HueDistance(accentHue, Hue(error)) < 35;
                bool looksDone = this.TryFindResource("SuccessForegroundColor") is System.Windows.Media.Color success && HueDistance(accentHue, Hue(success)) < 35;
                bool grayish = Saturation(accentText.Color) < 0.25;
                if (!looksFailed && !looksDone && !grayish)
                {
                    this.Resources["InProgressForegroundBrush"] = accentText;
                }

                Debug.Log($"Accent {accentText.Color}: in progress uses {(looksFailed || looksDone || grayish ? "the pending color" : "the accent")}.");
            }
            catch (Exception exception)
            {
                Debug.Log($"Can't apply the accent color: {exception.Message}");
            }

            static double Hue(System.Windows.Media.Color color) => System.Drawing.Color.FromArgb(color.R, color.G, color.B).GetHue();

            static double Saturation(System.Windows.Media.Color color) => System.Drawing.Color.FromArgb(color.R, color.G, color.B).GetSaturation();

            static double HueDistance(double a, double b)
            {
                double distance = Math.Abs(a - b) % 360;
                return distance > 180 ? 360 - distance : distance;
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            base.OnExit(e);

            Debug.Log("Exit application.");

            IUpgradeService upgradeService = Ioc.Default.GetRequiredService<IUpgradeService>();

            if (!this.isSessionEnding && upgradeService.UpgradeVersionDescription != null && upgradeService.UpgradeVersionDescription.NeedToUpgrade)
            {
                Debug.Log($"A new version of file converter has been found: {upgradeService.UpgradeVersionDescription.LatestVersion}.");

                if (string.IsNullOrEmpty(upgradeService.UpgradeVersionDescription.InstallerPath))
                {
                    Debug.LogError("Invalid installer path.");
                }
                else
                {
                    Debug.Log("Wait for the end of the installer download.");
                    while (upgradeService.UpgradeVersionDescription.InstallerDownloadInProgress)
                    {
                        Thread.Sleep(1000);
                    }

                    string installerPath = upgradeService.UpgradeVersionDescription.InstallerPath;
                    if (!System.IO.File.Exists(installerPath))
                    {
                        Debug.LogError($"Can't find upgrade installer ({installerPath}). Try to restart the application.");
                        return;
                    }

                    // Start process.
                    Debug.Log($"Start file converter upgrade from version {ApplicationVersion} to {upgradeService.UpgradeVersionDescription.LatestVersion}.");

                    ProcessStartInfo startInfo = new System.Diagnostics.ProcessStartInfo(installerPath) { UseShellExecute = true, };

                    Debug.Log($"Start upgrade process: {System.IO.Path.GetFileName(startInfo.FileName)}{startInfo.Arguments}.");
                    Process process = new System.Diagnostics.Process { StartInfo = startInfo };

                    process.Start();
                }
            }

            Debug.Release();
        }

        protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
        {
            base.OnSessionEnding(e);

            this.isSessionEnding = true;
            this.Shutdown();
        }

        private void RegisterServices()
        {
            var services = new ServiceCollection();

            if (this.TryFindResource("Locator") is ViewModelLocator viewModelLocator)
            {
                viewModelLocator.RegisterViewModels(services);
            }
            else
            {
                Debug.LogError("Can't retrieve view model locator.");
                Application.AskForShutdown();
            }

            if (this.TryFindResource("Upgrade") is UpgradeService upgradeService)
            {
                services.AddSingleton<IUpgradeService>(upgradeService);
            }
            else
            {
                Debug.LogError("Can't retrieve Upgrade service.");
                Application.AskForShutdown();
            }

            services
              .AddSingleton<INavigationService, NavigationService>()
              .AddSingleton<IConversionService, ConversionService>()
              .AddSingleton<ISettingsService, SettingsService>();

            Ioc.Default.ConfigureServices(services.BuildServiceProvider());

            INavigationService navigationService = Ioc.Default.GetRequiredService<INavigationService>();

            navigationService.RegisterPage<HelpWindow>(Pages.Help, false, true);
            navigationService.RegisterPage<MainWindow>(Pages.Main, false, true);
            navigationService.RegisterPage<SettingsWindow>(Pages.Settings, true, true);
            navigationService.RegisterPage<DiagnosticsWindow>(Pages.Diagnostics, true, false);
            navigationService.RegisterPage<UpgradeWindow>(Pages.Upgrade, true, false);
        }

        private void Initialize()
        {
#if BUILD32
            Diagnostics.Debug.Log("File Converter v" + ApplicationVersion.ToString() + " (32 bits)");
#else
            Diagnostics.Debug.Log("File Converter v" + ApplicationVersion.ToString() + " (64 bits)");
#endif

            // Retrieve arguments.
            Debug.Log("Retrieve arguments...");
            string[] args = Environment.GetCommandLineArgs();

            // Log arguments.
            for (int index = 0; index < args.Length; index++)
            {
                string argument = args[index];
                Debug.Log($"Arg{index}: {argument}");
            }

            Debug.Log(string.Empty);

            if (args.Length == 1)
            {
                // Display help windows to explain that this application is a context menu extension.
                this.showHelp = true;
                return;
            }

            // Parse arguments.
            List<string> filePaths = new List<string>();
            string conversionPresetName = null;
            for (int index = 1; index < args.Length; index++)
            {
                string argument = args[index];
                if (string.IsNullOrEmpty(argument))
                {
                    continue;
                }

                if (argument.StartsWith("--"))
                {
                    // This is an optional parameter.
                    string parameterTitle = argument.Substring(2).ToLowerInvariant();

                    switch (parameterTitle)
                    {
                        case "post-install-init":
                            ISettingsService settingsService = Ioc.Default.GetRequiredService<ISettingsService>();
                            if (!settingsService.PostInstallationInitialization())
                            {
                                Debug.LogError(errorCode: 0x0F, $"Failed to execute post install initialization.");
                            }

                            Application.AskForShutdown();
                            return;

                        case "register-shell-extension":
                            {
                                if (index >= args.Length - 1)
                                {
                                    Debug.LogError(errorCode: 0x0B, $"Invalid format.");
                                    break;
                                }

                                string shellExtensionPath = args[index + 1];
                                index++;

                                if (!Helpers.RegisterShellExtension(shellExtensionPath))
                                {
                                    Debug.LogError(errorCode: 0x0C, $"Failed to register shell extension {shellExtensionPath}.");
                                }

                                Application.AskForShutdown();
                                return;
                            }

                        case "unregister-shell-extension":
                            {
                                if (index >= args.Length - 1)
                                {
                                    Debug.LogError(errorCode: 0x0D, $"Invalid format.");
                                    break;
                                }

                                string shellExtensionPath = args[index + 1];
                                index++;

                                if (!Helpers.UnregisterExtension(shellExtensionPath))
                                {
                                    Debug.LogError(errorCode: 0x0E, $"Failed to unregister shell extension {shellExtensionPath}.");
                                }

                                Application.AskForShutdown();
                                return;
                            }

                        case "version":
                            Console.WriteLine(ApplicationVersion.ToString());
                            Application.AskForShutdown();
                            return;

                        case "settings":
                            this.showSettings = true;
                            break;

                        case "conversion-preset":
                            if (index >= args.Length - 1)
                            {
                                Debug.LogError(errorCode: 0x01, $"Invalid format.");
                                Application.AskForShutdown();
                                return;
                            }

                            conversionPresetName = args[index + 1];
                            index++;
                            break;

                        case "input-files":
                            if (index >= args.Length - 1)
                            {
                                Debug.LogError(errorCode: 0x02, $"Invalid format.");
                                Application.AskForShutdown();
                                return;
                            }

                            string fileListPath = args[index + 1];
                            try
                            {
                                using (FileStream file = File.OpenRead(fileListPath))
                                using (StreamReader reader = new StreamReader(file))
                                {
                                    while (!reader.EndOfStream)
                                    {
                                        filePaths.Add(reader.ReadLine());
                                    }
                                }
                            }
                            catch (Exception exception)
                            {
                                Debug.LogError(errorCode: 0x03, $"Can't read input files list: {exception}");
                                Application.AskForShutdown();
                                return;
                            }

                            index++;
                            break;

                        case "verbose":
                            {
                                this.verbose = true;
                            }

                            break;

                        default:
                            Debug.LogError($"Unknown application argument: '--{parameterTitle}'.");
                            Application.AskForShutdown();
                            return;
                    }
                }
                else
                {
                    filePaths.Add(argument);
                }
            }

            this.RunConversions(filePaths, conversionPresetName);
        }

        private void RunConversions(List<string> filePaths, string conversionPresetName)
        {
            ISettingsService settingsService = Ioc.Default.GetRequiredService<ISettingsService>();
            if (settingsService.Settings == null)
            {
                Debug.LogError(errorCode: 0x04, "Can't load File Converter settings. The application will now shutdown, if you want to fix the problem yourself please edit or delete the file: C:\\Users\\UserName\\AppData\\Local\\FileConverter\\Settings.user.xml.");
                this.showSettings = false; // There are none to show.
                Application.AskForShutdown();
                return;
            }

            Debug.Assert(Debug.FirstErrorCode == 0, "An error happened during the initialization.");

            // Check for upgrade. Not when bundled with aestoys: that copy is updated with aestoys, and an
            // upstream installer would put a second File Converter next to it.
            bool bundled = File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "aestoys.exe"));
            if (settingsService.Settings.CheckUpgradeAtStartup && !bundled)
            {
                IUpgradeService upgradeService = Ioc.Default.GetRequiredService<IUpgradeService>();
                upgradeService.NewVersionAvailable += this.UpgradeService_NewVersionAvailable;
                upgradeService.CheckForUpgrade();
            }

            ConversionPreset conversionPreset = null;
            if (!string.IsNullOrEmpty(conversionPresetName))
            {
                conversionPreset = settingsService.Settings.GetPresetFromName(conversionPresetName);
                if (conversionPreset == null)
                {
                    Debug.LogError(errorCode: 0x02, $"Invalid conversion preset '{conversionPresetName}'.");
                    Application.AskForShutdown();
                    return;
                }
            }

            if (conversionPreset != null)
            {
                IConversionService conversionService = Ioc.Default.GetRequiredService<IConversionService>();

                // Create conversion jobs.
                Debug.Log($"Create jobs for conversion preset: '{conversionPreset.FullName}'");
                try
                {
                    if (filePaths.Count == 0)
                    {
                        Debug.Log("No input file.");
                    }
                    else if (conversionPreset.OutputType == OutputType.Pdf &&
                        conversionPreset.GetSettingsValue<bool>(ConversionPreset.ConversionSettingKeys.PdfCombineFiles))
                    {
                        // One job for the whole selection: a single multi-page PDF.
                        conversionService.RegisterConversionJob(new ConversionJob_CombinePdf(conversionPreset, filePaths));
                        this.needToRunConversionThread = true;
                        return;
                    }

                    for (int index = 0; index < filePaths.Count; index++)
                    {
                        string inputFilePath = filePaths[index];
                        ConversionJob conversionJob = ConversionJobFactory.Create(conversionPreset, inputFilePath);

                        conversionService.RegisterConversionJob(conversionJob);
                    }
                }
                catch (Exception exception)
                {
                    Debug.LogError(exception.Message);
                    throw;
                }

                this.needToRunConversionThread = true;
            }
            else if (!this.showSettings)
            {
                // Files without a preset, or only "--verbose": without a window this process would never end.
                this.showHelp = true;
            }
        }

        private void UpgradeService_NewVersionAvailable(object sender, UpgradeVersionDescription e)
        {
            Ioc.Default.GetRequiredService<INavigationService>().Show(Pages.Upgrade);

            IUpgradeService upgradeService = Ioc.Default.GetRequiredService<IUpgradeService>();
            upgradeService.NewVersionAvailable -= this.UpgradeService_NewVersionAvailable;
        }

        private void ConversionService_ConversionJobsTerminated(object sender, ConversionJobsTerminatedEventArgs e)
        {
            IConversionService conversionService = Ioc.Default.GetRequiredService<IConversionService>();
            conversionService.ConversionJobsTerminated -= this.ConversionService_ConversionJobsTerminated;

            ISettingsService settingsService = Ioc.Default.GetRequiredService<ISettingsService>();

            if (!settingsService.Settings.ExitApplicationWhenConversionsFinished)
            {
                return;
            }
            
            if (this.cancelAutoExit)
            {
                return;
            }

            if (e.AllConversionsSucceed)
            {
                float remainingTime = settingsService.Settings.DurationBetweenEndOfConversionsAndApplicationExit;
                while (remainingTime > 0f)
                {
                    if (this.OnApplicationTerminate != null)
                    {
                        this.OnApplicationTerminate.Invoke(this, new ApplicationTerminateArgs(remainingTime));
                    }

                    Thread.Sleep(1000);
                    remainingTime--;

                    if (this.cancelAutoExit)
                    {
                        return;
                    }
                }

                if (this.OnApplicationTerminate != null)
                {
                    this.OnApplicationTerminate.Invoke(this, new ApplicationTerminateArgs(remainingTime));
                }

                Application.AskForShutdown();
            }
        }
    }
}
