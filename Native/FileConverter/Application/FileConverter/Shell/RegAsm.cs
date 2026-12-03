// <copyright file="RegAsm.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverter.Shell
{
    using System;
    using System.Diagnostics;
    using System.IO;

    /// <summary>
    /// Runs the .NET Framework 64-bit RegAsm.exe to (un)register the shell extension, which is still a
    /// .NET Framework 4.8 SharpShell COM server loaded by Explorer. Replaces SharpShell.Helpers.RegAsm so the
    /// .NET 10 application does not depend on SharpShell itself.
    /// </summary>
    public sealed class RegAsm
    {
        public string StandardOutput { get; private set; } = string.Empty;

        public string StandardError { get; private set; } = string.Empty;

        public static string RegAsmPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            @"Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe");

        public bool Register64(string assemblyPath, bool codeBase)
        {
            return this.Run($"{(codeBase ? "/codebase " : string.Empty)}\"{assemblyPath}\"");
        }

        public bool Unregister64(string assemblyPath)
        {
            return this.Run($"/u \"{assemblyPath}\"");
        }

        private bool Run(string arguments)
        {
            if (!File.Exists(RegAsmPath))
            {
                this.StandardError = $"RegAsm not found at {RegAsmPath} (.NET Framework 4.x is required for the shell extension).";
                return false;
            }

            var startInfo = new ProcessStartInfo(RegAsmPath, arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            using (Process process = Process.Start(startInfo))
            {
                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                this.StandardError = process.StandardError.ReadToEnd();
                this.StandardOutput = stdoutTask.Result;
                process.WaitForExit();
                return process.ExitCode == 0;
            }
        }
    }
}
