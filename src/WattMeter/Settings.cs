using System.Text.Json;
using System.Text.Json.Serialization;

namespace WattMeter;

public enum TrayDisplayMode
{
    SystemAndCpuTemp,
    BatteryAndCpuTemp,
    WallAndCpuTemp,
    CpuPowerAndTemp,
    GpuPowerAndTemp
}

public enum TrayMetric
{
    SystemWatts,
    BatteryWatts,
    WallWatts,
    CpuWatts,
    GpuWatts,
    IgpuWatts,
    DgpuWatts,
    CpuTemp,
    GpuTemp,
    BatteryPercent,
    None
}

public sealed class AppSettings
{
    public int PollIntervalMs { get; set; } = 2000;
    public bool SmoothingEnabled { get; set; } = true;
    public bool UseFahrenheit { get; set; } = false;
    public double AdapterEfficiency { get; set; } = 0.88;
    public double? RestOfSystemWatts { get; set; } = null;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TrayDisplayMode TrayMode { get; set; } = TrayDisplayMode.SystemAndCpuTemp;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TrayMetric? TrayTopMetric { get; set; } = null;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TrayMetric? TrayBottomMetric { get; set; } = null;

    public bool HideTrayUnits { get; set; } = false;
    public bool TransparentTrayIcon { get; set; } = true;

    public (TrayMetric Top, TrayMetric Bottom) GetEffectiveTrayMetrics()
    {
        if (TrayTopMetric.HasValue || TrayBottomMetric.HasValue)
            return (TrayTopMetric ?? TrayMetric.SystemWatts, TrayBottomMetric ?? TrayMetric.CpuTemp);

        return TrayMode switch
        {
            TrayDisplayMode.BatteryAndCpuTemp => (TrayMetric.BatteryWatts, TrayMetric.CpuTemp),
            TrayDisplayMode.WallAndCpuTemp => (TrayMetric.WallWatts, TrayMetric.CpuTemp),
            TrayDisplayMode.CpuPowerAndTemp => (TrayMetric.CpuWatts, TrayMetric.CpuTemp),
            TrayDisplayMode.GpuPowerAndTemp => (TrayMetric.GpuWatts, TrayMetric.GpuTemp),
            _ => (TrayMetric.SystemWatts, TrayMetric.CpuTemp)
        };
    }

    public void SetTrayPreset(TrayDisplayMode mode)
    {
        TrayMode = mode;
        TrayTopMetric = null;
        TrayBottomMetric = null;
    }

    public void SetTrayMetrics(TrayMetric top, TrayMetric bottom)
    {
        TrayTopMetric = top;
        TrayBottomMetric = bottom;
    }

    public double EffectiveRestOfSystemWatts(bool hasBattery) =>
        PowerCalculator.ResolveRestOfSystemWatts(RestOfSystemWatts, hasBattery);

    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WattMeter");

    public static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.Normalize();
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults if settings file is unreadable or corrupt.
        }

        var defaults = new AppSettings();
        defaults.Save();
        return defaults;
    }

    public void Normalize()
    {
        PollIntervalMs = PollIntervalMs is 1000 or 2000 or 5000 ? PollIntervalMs : 2000;
        AdapterEfficiency = Math.Clamp(AdapterEfficiency, 0.50, 1.00);
        if (RestOfSystemWatts.HasValue)
            RestOfSystemWatts = Math.Clamp(RestOfSystemWatts.Value, 0.0, 150.0);
    }

    public void Save()
    {
        try
        {
            Normalize();
            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // Non-fatal if %AppData% is temporarily read-only.
        }
    }
}
