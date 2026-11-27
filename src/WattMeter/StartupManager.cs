using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace WattMeter;

public static class StartupManager
{
    private const string TaskName = "WattMeter";

    public static bool IsSilentAutostartEnabled()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{TaskName}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            proc?.WaitForExit(3000);
            return proc?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static void RefreshExistingTaskIfNeeded(bool isElevated)
    {
        if (!isElevated) return;
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return;

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{TaskName}\" /XML",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            if (proc is null) return;
            string xml = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);
            if (proc.ExitCode != 0) return;

            bool hasCurrentExe = xml.Contains(exePath, StringComparison.OrdinalIgnoreCase);
            bool allowsBattery = xml.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", StringComparison.OrdinalIgnoreCase)
                              && xml.Contains("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>", StringComparison.OrdinalIgnoreCase);
            bool noTimeLimit = xml.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", StringComparison.OrdinalIgnoreCase);

            if (!hasCurrentExe || !allowsBattery || !noTimeLimit)
            {
                SetSilentAutostart(true, out _);
            }
        }
        catch { }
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
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            error = "Unable to locate executable path.";
            return false;
        }

        string? tempXml = null;
        try
        {
            string args;
            if (enable)
            {
                string userId = WindowsIdentity.GetCurrent().Name;
                tempXml = Path.Combine(Path.GetTempPath(), $"WattMeter-task-{Environment.ProcessId}.xml");
                File.WriteAllText(tempXml, BuildTaskXml(userId, exePath), Encoding.Unicode);
                args = $"/Create /TN \"{TaskName}\" /XML \"{tempXml}\" /F";
            }
            else
            {
                args = $"/Delete /TN \"{TaskName}\" /F";
            }

            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            if (proc is null)
            {
                error = "Failed to launch schtasks.exe.";
                return false;
            }
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(5000);
            if (proc.ExitCode != 0)
            {
                error = string.IsNullOrWhiteSpace(stderr)
                    ? "Administrator privileges are required to update the scheduled startup task."
                    : stderr.Trim();
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (tempXml is not null)
            {
                try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { }
            }
        }
    }

    public static void OpenSettingsFile(AppSettings settings)
    {
        if (!File.Exists(AppSettings.SettingsPath))
            settings.Save();

        Process.Start(new ProcessStartInfo
        {
            FileName = AppSettings.SettingsPath,
            UseShellExecute = true
        });
    }
}
