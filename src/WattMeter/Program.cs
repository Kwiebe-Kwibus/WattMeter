using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace WattMeter;

internal static class Program
{
    private const string MutexName = "Local\\WattMeter_SingleInstance";
    private const string ShowEventName = "Local\\WattMeter_ShowFlyout";

    [STAThread]
    private static void Main(string[] args)
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out EventWaitHandle? existingSignal))
            {
                using (existingSignal)
                {
                    existingSignal.Set();
                }
                return;
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Elevated instance is already running in this session.
            return;
        }

        bool isElevated = IsAdministrator();
        bool skipElevate = args.Contains("--no-elevate", StringComparer.OrdinalIgnoreCase)
                        || args.Contains("--elevated-child", StringComparer.OrdinalIgnoreCase);

        if (!isElevated && !skipElevate && TryRelaunchElevated())
        {
            return;
        }

        using var mutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out EventWaitHandle? signal))
            {
                using (signal) { signal.Set(); }
            }
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayAppContext(isElevated));
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static bool TryRelaunchElevated()
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        try
        {
            Process.Start(new ProcessStartInfo(exePath, "--elevated-child")
            {
                Verb = "runas",
                UseShellExecute = true
            });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // User declined UAC; continue with WMI-only fallback.
            return false;
        }
        catch
        {
            return false;
        }
    }
}
