using System.Management;
using LibreHardwareMonitor.Hardware;

namespace WattMeter;

public sealed class SensorMonitor : IDisposable
{
    private readonly Computer _computer;
    private readonly bool _isElevated;
    private bool _lhmOpened;
    private string? _cachedCpuName;
    private string? _cachedIgpuName;
    private string? _cachedDgpuName;
    private double? _cachedFullCapacityWh;

    public SensorMonitor(bool isElevated)
    {
        _isElevated = isElevated;
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsBatteryEnabled = true
        };

        try
        {
            _computer.Open();
            _lhmOpened = true;
        }
        catch
        {
            _lhmOpened = false;
        }

        DetectStaticNames();
    }

    private void DetectStaticNames()
    {
        try
        {
            using var cpuSearcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
            foreach (ManagementObject obj in cpuSearcher.Get())
            {
                _cachedCpuName = obj["Name"]?.ToString()?.Trim();
                break;
            }
        }
        catch { }

        try
        {
            using var gpuSearcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            foreach (ManagementObject obj in gpuSearcher.Get())
            {
                string? name = obj["Name"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (IsLikelyDiscreteGpu(name))
                    _cachedDgpuName ??= name;
                else
                    _cachedIgpuName ??= name;
            }
        }
        catch { }

        _cachedFullCapacityWh = ReadBatteryFullCapacityWh();
    }

    public TelemetrySnapshot Read(AppSettings settings)
    {
        string cpuName = _cachedCpuName ?? "CPU";
        double? cpuPowerW = null;
        double? cpuTempC = null;
        double? cpuIntegratedGpuPowerW = null;

        string? igpuName = _cachedIgpuName;
        double? igpuPowerW = null;
        double? igpuTempC = null;

        string? dgpuName = _cachedDgpuName;
        double? dgpuPowerW = null;
        double? dgpuTempC = null;

        double? lhmBatteryChargePct = null;
        double? lhmBatterySignedW = null;

        if (_lhmOpened)
        {
            try
            {
                foreach (IHardware hw in _computer.Hardware)
                {
                    hw.Update();

                    switch (hw.HardwareType)
                    {
                        case HardwareType.Cpu:
                            cpuName = string.IsNullOrWhiteSpace(hw.Name) ? cpuName : hw.Name;
                            cpuPowerW = PickSensor(hw, SensorType.Power, "CPU Package", "Package", "CPU Cores");
                            cpuTempC = PickSensor(hw, SensorType.Temperature, "CPU Package", "Core (Tctl/Tdie)", "Core Max", "CPU Core", "Core Average")
                                       ?? MaxSensor(hw, SensorType.Temperature);
                            cpuIntegratedGpuPowerW = PickSensor(hw, SensorType.Power, "CPU Graphics", "GT", "iGPU");
                            break;

                        case HardwareType.GpuNvidia:
                            dgpuName = hw.Name;
                            dgpuPowerW = PickSensor(hw, SensorType.Power, "GPU Package", "GPU Power", "Total Board Power", "GPU Core");
                            dgpuTempC = PickSensor(hw, SensorType.Temperature, "GPU Core", "GPU Hot Spot", "GPU Temperature");
                            break;

                        case HardwareType.GpuIntel:
                        case HardwareType.GpuAmd:
                            bool isDiscrete = hw.HardwareType == HardwareType.GpuAmd
                                ? IsLikelyDiscreteAmd(hw.Name)
                                : IsLikelyDiscreteIntel(hw.Name);

                            double? gp = PickSensor(hw, SensorType.Power, "GPU Package", "GPU Power", "GPU Core", "GPU PPT", "Total Board Power");
                            double? gt = PickSensor(hw, SensorType.Temperature, "GPU Core", "GPU Temperature", "GPU VR", "GPU Hot Spot");

                            if (isDiscrete)
                            {
                                dgpuName = hw.Name;
                                dgpuPowerW = gp;
                                dgpuTempC = gt;
                            }
                            else
                            {
                                igpuName = hw.Name;
                                igpuPowerW = gp;
                                igpuTempC = gt;
                            }
                            break;

                        case HardwareType.Battery:
                            lhmBatteryChargePct ??= PickSensor(hw, SensorType.Level, "Charge Level");
                            double? chargeRate = PickSensor(hw, SensorType.Power, "Charge Rate");
                            double? dischargeRate = PickSensor(hw, SensorType.Power, "Discharge Rate");
                            if (chargeRate is > 0)
                                lhmBatterySignedW = chargeRate.Value;
                            else if (dischargeRate is > 0)
                                lhmBatterySignedW = -dischargeRate.Value;
                            break;
                    }
                }
            }
            catch
            {
                // Continue with WMI readings if any LHM hardware query throws.
            }
        }

        // Intel Core Ultra / mobile RAPL frequently exposes GT/iGPU power under the CPU node as "CPU Graphics".
        if (!igpuPowerW.HasValue && cpuIntegratedGpuPowerW.HasValue && !string.IsNullOrWhiteSpace(igpuName))
        {
            igpuPowerW = cpuIntegratedGpuPowerW;
        }

        var wmiBattery = ReadWmiBattery();
        bool hasBattery = wmiBattery.HasBattery || lhmBatteryChargePct.HasValue || lhmBatterySignedW.HasValue;

        double? batteryPct = wmiBattery.ChargePercent ?? lhmBatteryChargePct;
        double? batterySignedW = wmiBattery.HasBattery ? wmiBattery.SignedPowerW : lhmBatterySignedW;

        double? chargeRateW = batterySignedW is > 0 ? batterySignedW : null;
        double? dischargeRateW = batterySignedW is < 0 ? Math.Abs(batterySignedW.Value) : null;

        TimeSpan? eta = PowerCalculator.ComputeBatteryEta(
            wmiBattery.IsCharging,
            wmiBattery.IsDischarging,
            wmiBattery.RemainingWh,
            _cachedFullCapacityWh,
            chargeRateW,
            dischargeRateW);

        double? hwWallW = ReadHardwarePowerMeterW();

        var (wallW, wallEstimated, systemW) = PowerCalculator.ComputeWallAndSystemPower(
            wmiBattery.PowerOnline,
            cpuPowerW,
            dgpuPowerW,
            batterySignedW,
            hwWallW,
            settings.RestOfSystemWatts,
            settings.AdapterEfficiency);

        return new TelemetrySnapshot
        {
            Timestamp = DateTime.UtcNow,
            IsElevated = _isElevated,
            LibreHardwareActive = _lhmOpened && (cpuPowerW.HasValue || cpuTempC.HasValue || igpuTempC.HasValue || dgpuTempC.HasValue),
            CpuName = cpuName,
            CpuPowerW = cpuPowerW,
            CpuTempC = cpuTempC,
            IgpuName = igpuName,
            IgpuPowerW = igpuPowerW,
            IgpuTempC = igpuTempC,
            DgpuName = dgpuName,
            DgpuPowerW = dgpuPowerW,
            DgpuTempC = dgpuTempC,
            HasBattery = hasBattery,
            BatteryChargePercent = batteryPct,
            BatteryPowerW = batterySignedW,
            PowerOnline = wmiBattery.PowerOnline,
            IsCharging = wmiBattery.IsCharging,
            IsDischarging = wmiBattery.IsDischarging,
            BatteryVoltageV = wmiBattery.VoltageV,
            BatteryEta = eta,
            HardwareWallPowerW = hwWallW,
            WallPowerW = wallW,
            WallPowerIsEstimated = wallEstimated,
            TotalSystemPowerW = systemW
        };
    }

    private static double? PickSensor(IHardware hw, SensorType type, params string[] preferredNames)
    {
        var sensors = hw.Sensors.Where(s => s.SensorType == type && s.Value.HasValue).ToList();
        if (sensors.Count == 0) return null;

        foreach (string pref in preferredNames)
        {
            var exact = sensors.FirstOrDefault(s => s.Name.Equals(pref, StringComparison.OrdinalIgnoreCase));
            if (exact?.Value is float v1) return v1;
        }

        foreach (string pref in preferredNames)
        {
            var partial = sensors.FirstOrDefault(s => s.Name.Contains(pref, StringComparison.OrdinalIgnoreCase));
            if (partial?.Value is float v2) return v2;
        }

        return sensors[0].Value;
    }

    private static double? MaxSensor(IHardware hw, SensorType type)
    {
        float? max = null;
        foreach (var s in hw.Sensors)
        {
            if (s.SensorType == type && s.Value.HasValue)
            {
                if (!max.HasValue || s.Value.Value > max.Value)
                    max = s.Value.Value;
            }
        }
        return max;
    }

    private static bool IsLikelyDiscreteGpu(string name)
    {
        if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
            return IsLikelyDiscreteAmd(name);
        if (name.Contains("Intel", StringComparison.OrdinalIgnoreCase))
            return IsLikelyDiscreteIntel(name);
        return false;
    }

    private static bool IsLikelyDiscreteIntel(string name)
    {
        // Discrete Intel Arc cards use A3xx/A5xx/A7xx or B5xx/B7xx; B390/B370/140V/Graphics/UHD/Iris are integrated.
        return System.Text.RegularExpressions.Regex.IsMatch(
            name,
            @"\b(A3[1578]0|A5[58]0|A7[57]0|B5[78]0|B7[57]0)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private static bool IsLikelyDiscreteAmd(string name)
    {
        if (name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Radeon Pro", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private readonly record struct WmiBatteryInfo(
        bool HasBattery,
        bool? PowerOnline,
        bool? IsCharging,
        bool? IsDischarging,
        double? SignedPowerW,
        double? VoltageV,
        double? RemainingWh,
        double? ChargePercent);

    private static WmiBatteryInfo ReadWmiBattery()
    {
        bool hasBattery = false;
        bool? powerOnline = null;
        bool? charging = null;
        bool? discharging = null;
        double? signedW = null;
        double? voltageV = null;
        double? remainingWh = null;
        double? chargePct = null;

        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT PowerOnline, Charging, Discharging, ChargeRate, DischargeRate, Voltage, RemainingCapacity FROM BatteryStatus");
            foreach (ManagementObject obj in searcher.Get())
            {
                hasBattery = true;
                powerOnline = obj["PowerOnline"] as bool?;
                charging = obj["Charging"] as bool?;
                discharging = obj["Discharging"] as bool?;

                uint chargeRateMw = Convert.ToUInt32(obj["ChargeRate"] ?? 0);
                uint dischargeRateMw = Convert.ToUInt32(obj["DischargeRate"] ?? 0);
                uint voltageMv = Convert.ToUInt32(obj["Voltage"] ?? 0);
                uint remMwh = Convert.ToUInt32(obj["RemainingCapacity"] ?? 0);

                if (voltageMv > 0) voltageV = voltageMv / 1000.0;
                if (remMwh > 0) remainingWh = remMwh / 1000.0;

                if (charging == true && chargeRateMw > 0)
                    signedW = chargeRateMw / 1000.0;
                else if (discharging == true && dischargeRateMw > 0)
                    signedW = -(dischargeRateMw / 1000.0);
                else
                    signedW = 0.0;

                break;
            }
        }
        catch { }

        try
        {
            using var pctSearcher = new ManagementObjectSearcher("SELECT EstimatedChargeRemaining FROM Win32_Battery");
            foreach (ManagementObject obj in pctSearcher.Get())
            {
                hasBattery = true;
                if (obj["EstimatedChargeRemaining"] is not null)
                    chargePct = Convert.ToDouble(obj["EstimatedChargeRemaining"]);
                break;
            }
        }
        catch { }

        return new WmiBatteryInfo(hasBattery, powerOnline, charging, discharging, signedW, voltageV, remainingWh, chargePct);
    }

    private static double? ReadBatteryFullCapacityWh()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity");
            foreach (ManagementObject obj in searcher.Get())
            {
                uint fullMwh = Convert.ToUInt32(obj["FullChargedCapacity"] ?? 0);
                if (fullMwh > 0) return fullMwh / 1000.0;
            }
        }
        catch { }
        return null;
    }

    private static double? ReadHardwarePowerMeterW()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\CIMV2\\power", "SELECT CurrentReading, UnitType FROM Win32_PowerMeter");
            foreach (ManagementObject obj in searcher.Get())
            {
                object? raw = obj["CurrentReading"];
                if (raw is null) continue;
                double val = Convert.ToDouble(raw);
                if (val <= 0) continue;

                // Win32_PowerMeter UnitType: 0 = mW, 1 = W (default mW in ACPI PMI)
                uint unitType = obj["UnitType"] is not null ? Convert.ToUInt32(obj["UnitType"]) : 0;
                double watts = unitType == 1 ? val : val / 1000.0;
                if (watts is > 0.5 and < 500.0) return watts;
            }
        }
        catch { }
        return null;
    }

    public void Dispose()
    {
        if (_lhmOpened)
        {
            try { _computer.Close(); } catch { }
            _lhmOpened = false;
        }
    }
}
