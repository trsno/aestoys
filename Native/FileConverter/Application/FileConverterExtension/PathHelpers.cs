// <copyright file="FileConverterExtension.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverterExtension
{
    using System.IO;
    using System;
    using Microsoft.Win32;

    public static class PathHelpers
    {
        private static RegistryKey fileConverterRegistryKey;
        private static string fileConverterPath;

        public static string UserSettingsFilePath => Path.Combine(PathHelpers.GetUserDataFolderPath, "Settings.user.xml");

        public static string DefaultSettingsFilePath
        {
            get
            {
                // Prefer the defaults shipped next to this assembly (the app, or the extension DLL in the install folder),
                // so a copy that is not the registered one never reads another install's presets.
                string localDefaults = Path.Combine(Path.GetDirectoryName(typeof(PathHelpers).Assembly.Location) ?? string.Empty, "Settings.default.xml");
                if (File.Exists(localDefaults))
                {
                    return localDefaults;
                }

                string pathToFileConverterExecutable = PathHelpers.FileConverterPath;
                if (string.IsNullOrEmpty(pathToFileConverterExecutable))
                {
                    return null;
                }

                return Path.Combine(Path.GetDirectoryName(pathToFileConverterExecutable), "Settings.default.xml");
            }
        }

        public static RegistryKey FileConverterRegistryKey
        {
            get
            {
                if (PathHelpers.fileConverterRegistryKey == null)
                {
                    PathHelpers.fileConverterRegistryKey = Registry.CurrentUser.OpenSubKey(@"Software\FileConverter")
                        ?? Registry.LocalMachine.OpenSubKey(@"Software\FileConverter");
                }

                return PathHelpers.fileConverterRegistryKey;
            }
        }

        public static string FileConverterPath
        {
            get
            {
                if (string.IsNullOrEmpty(PathHelpers.fileConverterPath))
                {
                    PathHelpers.fileConverterPath = PathHelpers.FileConverterRegistryKey?.GetValue("Path") as string;
                    if (string.IsNullOrEmpty(PathHelpers.fileConverterPath))
                    {
                        string localDir = Path.GetDirectoryName(typeof(PathHelpers).Assembly.Location);
                        string localExe = Path.Combine(localDir, "FileConverter.exe");
                        if (File.Exists(localExe))
                        {
                            PathHelpers.fileConverterPath = localExe;
                        }
                    }
                }

                return PathHelpers.fileConverterPath;
            }
        }

        public static string GetUserDataFolderPath
        {
            get
            {
                // FILECONVERTER_DATA lets test runs use their own settings, registry and diagnostics folder
                // instead of the live %LOCALAPPDATA%\FileConverter.
                string path = System.Environment.GetEnvironmentVariable("FILECONVERTER_DATA");
                if (string.IsNullOrEmpty(path))
                {
                    path = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
                    path = Path.Combine(path, "FileConverter");
                }

                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }

                return path;
            }
        }
    }
}
