using System.Diagnostics;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace WattMeter;

public static class StartupManager
{
    private const string TaskName = "WattMeter";
    private static volatile bool _cachedAutostart;
    private static volatile bool _cacheInitialized;

    public static bool GetCachedAutostartEnabled() => _cachedAutostart;

    public static bool RefreshAutostartCache()
    {
        bool enabled = IsSilentAutostartEnabled();
        _cacheInitialized = true;
        return enabled;
    }

    public static bool IsCacheInitialized => _cacheInitialized;

    internal static bool IsCurrentProcessAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static string CreatePrivilegedTempDir()
    {
        string baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "WattMeter",
            "tmp");
        string runDir = Path.Combine(baseDir, Guid.NewGuid().ToString("N"));

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var flags = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl,
            flags,
            PropagationFlags.None,
            AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl,
            flags,
            PropagationFlags.None,
            AccessControlType.Allow));

        Directory.CreateDirectory(baseDir);
        FileSystemAclExtensions.CreateDirectory(security, runDir);
        return runDir;
    }

    private static bool RunSchtasks(string arguments, int timeoutMs, out int exitCode, out string stdout, out string stderr)
    {
        exitCode = -1;
        stdout = string.Empty;
        stderr = string.Empty;

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            if (proc is null) return false;

            Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> errTask = proc.StandardError.ReadToEndAsync();

            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return false;
            }

            Task.WaitAll([outTask, errTask], 1000);
            stdout = outTask.IsCompletedSuccessfully ? outTask.Result : string.Empty;
            stderr = errTask.IsCompletedSuccessfully ? errTask.Result : string.Empty;
            exitCode = proc.ExitCode;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSilentAutostartEnabled()
    {
        if (!RunSchtasks($"/Query /TN \"{TaskName}\"", 3000, out int exitCode, out _, out _))
            return _cachedAutostart;

        bool enabled = exitCode == 0;
        _cachedAutostart = enabled;
        _cacheInitialized = true;
        return enabled;
    }

    public static void RefreshExistingTaskIfNeeded(bool isElevated)
    {
        if (!isElevated) return;
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return;

        if (!RunSchtasks($"/Query /TN \"{TaskName}\" /XML", 3000, out int exitCode, out string xml, out _))
            return;

        bool exists = exitCode == 0;
        _cachedAutostart = exists;
        _cacheInitialized = true;
        if (!exists) return;

        string escapedExe = SecurityElement.Escape(exePath) ?? exePath;
        bool hasCurrentExe = xml.Contains(exePath, StringComparison.OrdinalIgnoreCase)
                          || xml.Contains(escapedExe, StringComparison.OrdinalIgnoreCase);
        bool allowsBattery = xml.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", StringComparison.OrdinalIgnoreCase)
                          && xml.Contains("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>", StringComparison.OrdinalIgnoreCase);
        bool noTimeLimit = xml.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", StringComparison.OrdinalIgnoreCase);

        if (!hasCurrentExe || !allowsBattery || !noTimeLimit)
        {
            SetSilentAutostart(true, out _);
        }
    }

    internal static string BuildTaskXml(string userId, string exePath)
    {
        string safeUser = SecurityElement.Escape(userId) ?? userId;
        string safeExe = SecurityElement.Escape(exePath) ?? exePath;

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{safeUser}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{safeUser}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>"{safeExe}"</Command>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    public static bool SetSilentAutostart(bool enable, out string error)
    {
        error = string.Empty;
        if (!IsCurrentProcessAdmin())
        {
            error = "Administrator privileges are required to update the scheduled startup task.";
            return false;
        }

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            error = "Unable to locate executable path.";
            return false;
        }

        string? privDir = null;
        try
        {
            string args;
            if (enable)
            {
                string userId = WindowsIdentity.GetCurrent().Name;
                privDir = CreatePrivilegedTempDir();
                string tempXml = Path.Combine(privDir, "task.xml");
                File.WriteAllText(tempXml, BuildTaskXml(userId, exePath), Encoding.Unicode);
                args = $"/Create /TN \"{TaskName}\" /XML \"{tempXml}\" /F";
            }
            else
            {
                args = $"/Delete /TN \"{TaskName}\" /F";
            }

            if (!RunSchtasks(args, 5000, out int exitCode, out _, out string stderr))
            {
                error = "Failed to launch or finish schtasks.exe.";
                return false;
            }
            if (exitCode != 0)
            {
                error = string.IsNullOrWhiteSpace(stderr)
                    ? "Administrator privileges are required to update the scheduled startup task."
                    : stderr.Trim();
                return false;
            }

            _cachedAutostart = enable;
            _cacheInitialized = true;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (privDir is not null)
            {
                try { if (Directory.Exists(privDir)) Directory.Delete(privDir, recursive: true); } catch { }
            }
        }
    }
}
