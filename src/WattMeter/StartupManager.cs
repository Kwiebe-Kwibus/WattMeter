using System.Diagnostics;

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

    public static bool SetSilentAutostart(bool enable, out string error)
    {
        error = string.Empty;
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            error = "Unable to locate executable path.";
            return false;
        }

        string args = enable
            ? $"/Create /TN \"{TaskName}\" /TR \"\\\"{exePath}\\\"\" /SC ONLOGON /RL HIGHEST /F"
            : $"/Delete /TN \"{TaskName}\" /F";

        try
        {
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
