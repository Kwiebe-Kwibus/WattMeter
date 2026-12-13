using System.Globalization;

namespace WattMeter;

public sealed record CustomSensorReading(
    string Id,
    string Label,
    string HardwareName,
    string SensorType,
    double? Value);

public sealed record TelemetrySnapshot
{
    public DateTime Timestamp { get; init; }
    public bool IsElevated { get; init; }
    public bool LibreHardwareActive { get; init; }

    public string CpuName { get; init; } = "CPU";
    public double? CpuPowerW { get; init; }
    public double? CpuTempC { get; init; }

    public string? IgpuName { get; init; }
    public double? IgpuPowerW { get; init; }
    public double? IgpuTempC { get; init; }

    public string? DgpuName { get; init; }
    public double? DgpuPowerW { get; init; }
    public double? DgpuTempC { get; init; }

    public bool HasBattery { get; init; }
    public double? BatteryChargePercent { get; init; }
    public double? BatteryPowerW { get; init; } // Signed: negative = drain, positive = gain
    public bool? PowerOnline { get; init; }
    public bool? IsCharging { get; init; }
    public bool? IsDischarging { get; init; }
    public double? BatteryVoltageV { get; init; }
    public TimeSpan? BatteryEta { get; init; }

    public double? HardwareWallPowerW { get; init; }
    public double? WallPowerW { get; init; }
    public bool WallPowerIsEstimated { get; init; }
    public double? TotalSystemPowerW { get; init; }

    public IReadOnlyList<CustomSensorReading> CustomSensors { get; init; } = [];
}

public static class PowerCalculator
{
    public static double ResolveRestOfSystemWatts(double? configuredWatts, bool hasBattery) =>
        configuredWatts.HasValue ? Math.Clamp(configuredWatts.Value, 0.0, 150.0) : (hasBattery ? 8.0 : 25.0);

    public static (double? WallPowerW, bool IsEstimated, double? TotalSystemPowerW) ComputeWallAndSystemPower(
        bool? powerOnline,
        double? cpuPackageW,
        double? dgpuW,
        double? batterySignedW,
        double? hardwareMeterW,
        double restOfSystemW,
        double adapterEfficiency)
    {
        double safeRest = Math.Max(0.0, restOfSystemW);
        double safeEff = Math.Clamp(adapterEfficiency, 0.50, 1.00);

        if (powerOnline == false)
        {
            double? systemDraw = batterySignedW is < 0
                ? Math.Abs(batterySignedW.Value)
                : (cpuPackageW.HasValue || dgpuW.HasValue ? (cpuPackageW ?? 0.0) + (dgpuW ?? 0.0) + safeRest : null);

            return (0.0, false, systemDraw);
        }

        if (powerOnline == true)
        {
            double chargeW = batterySignedW is > 0 ? batterySignedW.Value : 0.0;

            if (hardwareMeterW is > 0)
            {
                double sysFromMeter = Math.Max(0.0, hardwareMeterW.Value - chargeW);
                return (hardwareMeterW.Value, false, sysFromMeter);
            }

            if (cpuPackageW.HasValue || dgpuW.HasValue || chargeW > 0)
            {
                // Avoid double-counting iGPU: Intel/AMD CPU Package power already includes iGPU power.
                double dcSystem = (cpuPackageW ?? 0.0) + (dgpuW ?? 0.0) + safeRest;
                double wallEst = (dcSystem + chargeW) / safeEff;
                return (wallEst, true, dcSystem);
            }

            return (null, false, null);
        }

        // Desktop or unknown AC status (no battery): use hardware meter if present, else estimate CPU + dGPU + base.
        if (hardwareMeterW is > 0)
        {
            return (hardwareMeterW.Value, false, hardwareMeterW.Value);
        }

        if (cpuPackageW.HasValue || dgpuW.HasValue)
        {
            double dcSystem = (cpuPackageW ?? 0.0) + (dgpuW ?? 0.0) + safeRest;
            double wallEst = dcSystem / safeEff;
            return (wallEst, true, dcSystem);
        }

        return (null, false, null);
    }

    public static TimeSpan? ComputeBatteryEta(
        bool? isCharging,
        bool? isDischarging,
        double? remainingWh,
        double? fullWh,
        double? chargeRateW,
        double? dischargeRateW)
    {
        if (isDischarging == true && remainingWh is > 0 && dischargeRateW is > 0.2)
        {
            double hours = remainingWh.Value / dischargeRateW.Value;
            return hours is > 0 and < 48 ? TimeSpan.FromHours(hours) : null;
        }

        if (isCharging == true && remainingWh is >= 0 && fullWh is > 0 && chargeRateW is > 0.2)
        {
            double needed = fullWh.Value - remainingWh.Value;
            if (needed <= 0) return TimeSpan.Zero;
            double hours = needed / chargeRateW.Value;
            return hours is > 0 and < 24 ? TimeSpan.FromHours(hours) : null;
        }

        return null;
    }

    public static string FormatTemp(double? celsius, bool useFahrenheit)
    {
        if (!celsius.HasValue) return "N/A";
        double val = useFahrenheit ? celsius.Value * 9.0 / 5.0 + 32.0 : celsius.Value;
        string unit = useFahrenheit ? "°F" : "°C";
        return string.Create(CultureInfo.InvariantCulture, $"{val:F0}{unit}");
    }

    public static string FormatWatts(double? watts, bool estimated = false, bool signed = false)
    {
        if (!watts.HasValue) return "N/A";
        string prefix = estimated ? "~" : "";
        if (signed)
        {
            if (Math.Abs(watts.Value) < 0.05) return $"{prefix}0.0 W";
            string sign = watts.Value > 0 ? "+" : "-";
            return string.Create(CultureInfo.InvariantCulture, $"{prefix}{sign}{Math.Abs(watts.Value):F1} W");
        }
        return string.Create(CultureInfo.InvariantCulture, $"{prefix}{watts.Value:F1} W");
    }

    public static string FormatEta(TimeSpan? eta)
    {
        if (!eta.HasValue) return "";
        if (eta.Value.TotalMinutes < 1) return "<1m";
        int h = (int)eta.Value.TotalHours;
        int m = eta.Value.Minutes;
        return h > 0 ? $"{h}h {m:D2}m" : $"{m}m";
    }

    public static string FormatSensorValue(double? value, string sensorType, bool useFahrenheit, bool compact = false, bool hideUnits = false)
    {
        if (!value.HasValue) return compact ? "--" : "N/A";
        double v = value.Value;

        if (sensorType.Equals("Temperature", StringComparison.OrdinalIgnoreCase))
        {
            double disp = useFahrenheit ? v * 9.0 / 5.0 + 32.0 : v;
            string unit = hideUnits ? "" : (compact ? "°" : (useFahrenheit ? "°F" : "°C"));
            return string.Create(CultureInfo.InvariantCulture, $"{disp:F0}{unit}");
        }

        if (sensorType.Equals("Power", StringComparison.OrdinalIgnoreCase))
        {
            string unit = hideUnits ? "" : (compact ? "W" : " W");
            return compact
                ? string.Create(CultureInfo.InvariantCulture, $"{Math.Round(v):F0}{unit}")
                : string.Create(CultureInfo.InvariantCulture, $"{v:F1}{unit}");
        }

        if (sensorType.Equals("Load", StringComparison.OrdinalIgnoreCase) ||
            sensorType.Equals("Level", StringComparison.OrdinalIgnoreCase) ||
            sensorType.Equals("Control", StringComparison.OrdinalIgnoreCase))
        {
            string unit = hideUnits ? "" : "%";
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(v):F0}{unit}");
        }

        if (sensorType.Equals("Clock", StringComparison.OrdinalIgnoreCase))
        {
            if (compact && v >= 1000.0)
                return hideUnits
                    ? string.Create(CultureInfo.InvariantCulture, $"{v / 1000.0:F1}")
                    : string.Create(CultureInfo.InvariantCulture, $"{v / 1000.0:F1}G");
            string unit = hideUnits ? "" : (compact ? "M" : " MHz");
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(v):F0}{unit}");
        }

        if (sensorType.Equals("Fan", StringComparison.OrdinalIgnoreCase))
        {
            if (compact && v >= 1000.0)
                return hideUnits
                    ? string.Create(CultureInfo.InvariantCulture, $"{v / 1000.0:F1}")
                    : string.Create(CultureInfo.InvariantCulture, $"{v / 1000.0:F1}k");
            string unit = hideUnits ? "" : (compact ? "" : " RPM");
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(v):F0}{unit}");
        }

        if (sensorType.Equals("Voltage", StringComparison.OrdinalIgnoreCase))
        {
            string unit = hideUnits ? "" : (compact ? "V" : " V");
            return string.Create(CultureInfo.InvariantCulture, $"{v:F2}{unit}");
        }

        if (sensorType.Equals("Current", StringComparison.OrdinalIgnoreCase))
        {
            string unit = hideUnits ? "" : (compact ? "A" : " A");
            return string.Create(CultureInfo.InvariantCulture, $"{v:F1}{unit}");
        }

        if (sensorType.Equals("Data", StringComparison.OrdinalIgnoreCase))
        {
            string unit = hideUnits ? "" : (compact ? "G" : " GB");
            return string.Create(CultureInfo.InvariantCulture, $"{v:F1}{unit}");
        }

        if (sensorType.Equals("SmallData", StringComparison.OrdinalIgnoreCase))
        {
            string unit = hideUnits ? "" : (compact ? "M" : " MB");
            return string.Create(CultureInfo.InvariantCulture, $"{v:F0}{unit}");
        }

        if (sensorType.Equals("Throughput", StringComparison.OrdinalIgnoreCase))
        {
            // LHM reports Throughput in bytes/sec.
            if (v >= 1024.0 * 1024.0)
            {
                string unit = hideUnits ? "" : (compact ? "M" : " MB/s");
                return string.Create(CultureInfo.InvariantCulture, $"{v / (1024.0 * 1024.0):F1}{unit}");
            }
            if (v >= 1024.0)
            {
                string unit = hideUnits ? "" : (compact ? "K" : " KB/s");
                return string.Create(CultureInfo.InvariantCulture, $"{v / 1024.0:F0}{unit}");
            }
            string bUnit = hideUnits ? "" : (compact ? "B" : " B/s");
            return string.Create(CultureInfo.InvariantCulture, $"{v:F0}{bUnit}");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{v:F1}");
    }
}

public sealed class EmaSmoother
{
    private readonly double _alpha;
    private double? _current;

    public EmaSmoother(double alpha = 0.5)
    {
        _alpha = Math.Clamp(alpha, 0.05, 1.0);
    }

    public double? Update(double? sample, bool enabled)
    {
        if (!sample.HasValue)
        {
            _current = null;
            return null;
        }

        if (!enabled || !_current.HasValue)
        {
            _current = sample.Value;
            return _current;
        }

        _current = _alpha * sample.Value + (1.0 - _alpha) * _current.Value;
        return _current;
    }

    public void Reset() => _current = null;
}

public sealed class MetricHistory
{
    private readonly TimeSpan _window = TimeSpan.FromSeconds(60);
    private readonly List<(DateTime Time, double Value)> _points = [];
    private double? _min;
    private double? _max;
    private double _sum;
    private int _count;

    public double? Latest { get; private set; }
    public double? Min => _min;
    public double? Max => _max;
    public double? Avg => _count > 0 ? _sum / _count : null;

    public void Add(DateTime timestamp, double? value)
    {
        if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
            return;

        double v = value.Value;
        Latest = v;
        _min = _min.HasValue ? Math.Min(_min.Value, v) : v;
        _max = _max.HasValue ? Math.Max(_max.Value, v) : v;
        _sum += v;
        _count++;

        _points.Add((timestamp, v));
        DateTime cutoff = timestamp - _window;
        int removeCount = 0;
        while (removeCount < _points.Count && _points[removeCount].Time < cutoff)
        {
            removeCount++;
        }
        if (removeCount > 0)
        {
            _points.RemoveRange(0, removeCount);
        }
    }

    public IReadOnlyList<(DateTime Time, double Value)> Points => _points;

    public void ResetMinMaxAvg()
    {
        _min = Latest;
        _max = Latest;
        _sum = Latest ?? 0.0;
        _count = Latest.HasValue ? 1 : 0;
    }
}
