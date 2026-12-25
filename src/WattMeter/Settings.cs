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
    Custom,
    None
}

public sealed class CustomSensorConfig
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string HardwareName { get; set; } = "";
    public string HardwareType { get; set; } = "";
    public string SensorType { get; set; } = "";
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
    public bool CondensedTrayFont { get; set; } = false;
    public bool ShowTrayMicroBar { get; set; } = false;
    public int ActiveFlyoutTab { get; set; } = 0;

    public string? TrayTopCustomSensorId { get; set; } = null;
    public string? TrayBottomCustomSensorId { get; set; } = null;
    public Dictionary<string, List<CustomSensorConfig>> PinnedSensorsByMachine { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<CustomSensorConfig> GetPinnedSensors() =>
        PinnedSensorsByMachine.TryGetValue(Environment.MachineName, out var list) ? list : [];

    public void SetPinnedSensors(IEnumerable<CustomSensorConfig> sensors) =>
        PinnedSensorsByMachine[Environment.MachineName] = [.. sensors];

    public IEnumerable<CustomSensorConfig> GetAllActiveCustomSensors()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in GetPinnedSensors())
        {
            if (!string.IsNullOrWhiteSpace(s.Id) && seen.Add(s.Id))
                yield return s;
        }
        if (TrayTopMetric == TrayMetric.Custom && !string.IsNullOrWhiteSpace(TrayTopCustomSensorId) && seen.Add(TrayTopCustomSensorId))
        {
            yield return new CustomSensorConfig { Id = TrayTopCustomSensorId, Label = TrayTopCustomSensorId };
        }
        if (TrayBottomMetric == TrayMetric.Custom && !string.IsNullOrWhiteSpace(TrayBottomCustomSensorId) && seen.Add(TrayBottomCustomSensorId))
        {
            yield return new CustomSensorConfig { Id = TrayBottomCustomSensorId, Label = TrayBottomCustomSensorId };
        }
    }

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

    public void SetTrayMetrics(TrayMetric top, TrayMetric bottom, string? topCustomId = null, string? bottomCustomId = null)
    {
        TrayTopMetric = top;
        TrayBottomMetric = bottom;
        TrayTopCustomSensorId = top == TrayMetric.Custom ? topCustomId : null;
        TrayBottomCustomSensorId = bottom == TrayMetric.Custom ? bottomCustomId : null;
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

    public static AppSettings Load() => LoadFrom(SettingsPath);

    internal static AppSettings LoadFrom(string path)
    {
        bool fileExists = File.Exists(path);
        if (fileExists)
        {
            try
            {
                var json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.Normalize();
                    return loaded;
                }
            }
            catch
            {
                // Preserve unreadable file for inspection instead of overwriting it with defaults.
                TryBackupCorruptFile(path);
                return new AppSettings();
            }

            TryBackupCorruptFile(path);
            return new AppSettings();
        }

        var defaults = new AppSettings();
        defaults.SaveTo(path);
        return defaults;
    }

    private static void TryBackupCorruptFile(string path)
    {
        try
        {
            string backupPath = path + ".corrupt";
            if (!File.Exists(backupPath))
                File.Copy(path, backupPath, overwrite: false);
        }
        catch
        {
            // Non-fatal if backup cannot be created.
        }
    }

    public void Normalize()
    {
        PollIntervalMs = PollIntervalMs is 1000 or 2000 or 5000 ? PollIntervalMs : 2000;
        AdapterEfficiency = Math.Clamp(AdapterEfficiency, 0.50, 1.00);
        if (RestOfSystemWatts.HasValue)
            RestOfSystemWatts = Math.Clamp(RestOfSystemWatts.Value, 0.0, 150.0);
        ActiveFlyoutTab = ActiveFlyoutTab is 0 or 1 ? ActiveFlyoutTab : 0;

        if (PinnedSensorsByMachine is null)
        {
            PinnedSensorsByMachine = new Dictionary<string, List<CustomSensorConfig>>(StringComparer.OrdinalIgnoreCase);
        }
        else if (PinnedSensorsByMachine.Comparer != StringComparer.OrdinalIgnoreCase)
        {
            var normalized = new Dictionary<string, List<CustomSensorConfig>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in PinnedSensorsByMachine)
                normalized[kv.Key] = kv.Value ?? [];
            PinnedSensorsByMachine = normalized;
        }
    }

    public void Save() => SaveTo(SettingsPath);

    private static readonly object SaveLock = new();
    private static readonly Dictionary<string, string> PendingSaves = new(StringComparer.OrdinalIgnoreCase);
    private static CancellationTokenSource? _pendingSaveCts;

    public void SaveDeferred() => SaveDeferredTo(SettingsPath);

    internal void SaveDeferredTo(string path)
    {
        string json;
        try
        {
            Normalize();
            json = JsonSerializer.Serialize(this, JsonOptions);
        }
        catch
        {
            return;
        }

        CancellationTokenSource cts;
        lock (SaveLock)
        {
            PendingSaves[path] = json;
            _pendingSaveCts?.Cancel();
            _pendingSaveCts?.Dispose();
            _pendingSaveCts = new CancellationTokenSource();
            cts = _pendingSaveCts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, cts.Token).ConfigureAwait(false);
                FlushPendingSaves();
            }
            catch (OperationCanceledException) { }
            catch { }
        });
    }

    public static void FlushPendingSaves()
    {
        List<KeyValuePair<string, string>> batch;
        lock (SaveLock)
        {
            if (PendingSaves.Count == 0) return;
            batch = [.. PendingSaves];
            PendingSaves.Clear();
            _pendingSaveCts?.Cancel();
            _pendingSaveCts?.Dispose();
            _pendingSaveCts = null;
        }

        foreach (var (path, json) in batch)
            WriteJsonAtomic(path, json);
    }

    internal void SaveTo(string path)
    {
        try
        {
            Normalize();
            string json = JsonSerializer.Serialize(this, JsonOptions);
            lock (SaveLock)
            {
                PendingSaves.Remove(path);
            }
            WriteJsonAtomic(path, json);
        }
        catch
        {
            // Non-fatal if %AppData% is temporarily read-only.
        }
    }

    private static void WriteJsonAtomic(string path, string json)
    {
        string tmp = $"{path}.tmp.{Environment.ProcessId}";
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // Non-fatal if target path is temporarily read-only.
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }
}
