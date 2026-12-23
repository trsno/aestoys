using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace Aestoys.Services;

public static class Elevation
{
    public static bool IsElevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>
    /// Whether programs without administrator rights could replace aestoys.exe or a DLL next to it. Started
    /// with administrator rights from such a folder, it would hand those rights to any of them.
    /// </summary>
    public static bool FolderIsOpen(string folder)
    {
        try
        {
            const FileSystemRights Take = FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles;
            const FileSystemRights Write = Take | FileSystemRights.WriteData | FileSystemRights.AppendData;
            var dir = new DirectoryInfo(folder);
            if (Open(dir.GetAccessControl(), Write)) return true;
            if (dir.EnumerateFiles().Any(f => Open(f.GetAccessControl(), Write))) return true;
            for (var up = dir.Parent; up is not null; up = up.Parent)   // renaming a folder above replaces everything in it
                if (Open(up.GetAccessControl(), Take)) return true;
            return false;
        }
        catch (Exception e) { App.Log("folder permissions: " + e.Message); return true; }
    }

    private static bool Open(FileSystemSecurity acl, FileSystemRights rights)
    {
        // Administrators, SYSTEM, TrustedInstaller; the owner may always change the permissions.
        static bool Trusted(IdentityReference? sid) => sid?.Value is "S-1-5-32-544" or "S-1-5-18" or "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
        if (!Trusted(acl.GetOwner(typeof(SecurityIdentifier)))) return true;
        const int GenericWrite = 0x40000000, GenericAll = 0x10000000;
        return acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(r =>
            r.AccessControlType == AccessControlType.Allow && !Trusted(r.IdentityReference)
            && (r.PropagationFlags & PropagationFlags.InheritOnly) == 0   // (CREATOR OWNER: for what is made in it later)
            && ((r.FileSystemRights & rights) != 0 || ((int)r.FileSystemRights & (GenericWrite | GenericAll)) != 0));
    }

    /// <summary>Starts a new elevated copy of aestoys. Returns false if the UAC prompt was declined.</summary>
    public static bool RelaunchElevated(string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception) { return false; }
    }
}

/// <summary>
/// Normal mode uses the HKCU Run key. Administrator mode uses a scheduled task with
/// "highest privileges", because Windows will not auto-elevate programs from the Run key.
/// </summary>
public static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "aestoys";
    private const string TaskName = "aestoys";

    public static bool RunKeyExists
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(Name) is string;
        }
    }

    /// <summary>Applies the startup registration. Returns false if it could not be completed (e.g. UAC declined).</summary>
    public static bool Apply(bool enabled, bool admin, bool hadTask)
    {
        // Change the Run key only once the task change worked: if UAC is declined, startup stays as it
        // was instead of ending up with neither (or both) registered.
        if (enabled && admin)
        {
            if (!CreateTask()) return false;
            SetRunKey(false);
            return true;
        }
        if (hadTask && !TaskMissing(TaskName) && !DeleteTask()) return false;
        SetRunKey(enabled);
        return true;
    }

    /// <summary>aestoys was moved: the startup entry still names a file that's gone. (Another copy that
    /// exists, such as the installed one when this is a test build, keeps its entry.)</summary>
    public static void FixMovedPath()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        if (key?.GetValue(Name) is not string now || now.Split('"') is not ["", var exe, ..] || File.Exists(exe)) return;
        SetRunKey(true);
        App.Log($"startup entry: {exe} -> {Environment.ProcessPath}");
    }

    private static void SetRunKey(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) key.SetValue(Name, $"\"{Environment.ProcessPath}\" --tray");
        else key.DeleteValue(Name, false);
    }

    private static bool CreateTask()
    {
        string user = WindowsIdentity.GetCurrent().Name;
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Starts aestoys with administrator rights at sign-in.</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(Environment.ProcessPath)}</Command><Arguments>--tray</Arguments></Exec></Actions>
            </Task>
            """;
        Directory.CreateDirectory(AppSettings.Dir);
        string path = Path.Combine(AppSettings.Dir, "startup-task.xml");
        File.WriteAllText(path, xml, Encoding.Unicode);
        return Schtasks($"/Create /TN \"{TaskName}\" /XML \"{path}\" /F");
    }

    private static bool DeleteTask() => Schtasks($"/Delete /TN \"{TaskName}\" /F");

    /// <summary>Only when Task Scheduler says it isn't there (deleted by hand, or settings from another PC):
    /// there's nothing to delete then. Not when it can't be read.</summary>
    internal static bool TaskMissing(string name)
    {
        try
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
            service.Connect();
            service.GetFolder("\\").GetTask(name);
            return false;
        }
        catch (FileNotFoundException) { return true; }
        catch (Exception e) { App.Log("startup task: " + e.Message); return false; }
    }

    private static bool Schtasks(string args)
    {
        var psi = new ProcessStartInfo("schtasks.exe", args) { WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true };
        if (Elevation.IsElevated) psi.UseShellExecute = false;
        else { psi.UseShellExecute = true; psi.Verb = "runas"; }
        try
        {
            using var p = Process.Start(psi)!;
            return p.WaitForExit(15000) && p.ExitCode == 0;
        }
        catch (Win32Exception) { return false; }
    }
}
