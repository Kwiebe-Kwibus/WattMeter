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

public sealed class AppSettings
{
    public int PollIntervalMs { get; set; } = 2000;
    public bool SmoothingEnabled { get; set; } = true;
    public bool UseFahrenheit { get; set; } = false;
    public double AdapterEfficiency { get; set; } = 0.88;
    public double? RestOfSystemWatts { get; set; } = null;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TrayDisplayMode TrayMode { get; set; } = TrayDisplayMode.SystemAndCpuTemp;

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
