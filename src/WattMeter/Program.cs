using System.ComponentModel;
using System.Diagnostics;

namespace WattMeter;

internal static class Program
{
    private const string MutexName = "Local\\WattMeter_SingleInstance";
    internal const string ShowEventName = "Local\\WattMeter_ShowFlyout";

    [STAThread]
    private static void Main(string[] args)
    {
        WaitForParentProcessIfRequested(args);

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

        bool isElevated = StartupManager.IsCurrentProcessAdmin();
        bool skipElevate = args.Contains("--no-elevate", StringComparer.OrdinalIgnoreCase)
                        || args.Contains("--elevated-child", StringComparer.OrdinalIgnoreCase);

        if (!isElevated && !skipElevate && TryRelaunchElevated())
        {
            return;
        }

        Mutex mutex;
        bool createdNew;
        try
        {
            mutex = new Mutex(true, MutexName, out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            // Another elevated instance is still starting up.
            return;
        }

        using (mutex)
        {
            if (!createdNew)
            {
                try
                {
                    if (EventWaitHandle.TryOpenExisting(ShowEventName, out EventWaitHandle? signal))
                    {
                        using (signal) { signal.Set(); }
                    }
                }
                catch (UnauthorizedAccessException) { }
                return;
            }

            ApplicationConfiguration.Initialize();
            Application.Run(new TrayAppContext(isElevated));
        }
    }

    private static void WaitForParentProcessIfRequested(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (!args[i].Equals("--wait-for-pid", StringComparison.OrdinalIgnoreCase))
                continue;

            if (int.TryParse(args[i + 1], out int parentPid) && parentPid > 0 && parentPid != Environment.ProcessId)
            {
                try
                {
                    using var parent = Process.GetProcessById(parentPid);
                    parent.WaitForExit(5000);
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }
            break;
        }
    }

    private static bool TryRelaunchElevated()
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        try
        {
            Process.Start(new ProcessStartInfo(exePath, $"--elevated-child --wait-for-pid {Environment.ProcessId}")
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
