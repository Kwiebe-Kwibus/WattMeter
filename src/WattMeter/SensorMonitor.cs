using System.Diagnostics;
using System.Management;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;

namespace WattMeter;

public sealed class SensorMonitor : IDisposable
{
    private readonly Computer _computer;
    private readonly IntelMsrReader _intelMsr = new();
    private readonly IntelIgclReader _intelIgcl = new();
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
            if (isElevated && !PawnIo.IsInstalled)
            {
                EnsurePawnIoInstalled();
            }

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
            using var gpuSearcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_VideoController");
            foreach (ManagementObject obj in gpuSearcher.Get())
            {
                string? name = obj["Name"]?.ToString()?.Trim();
                string? pnpId = obj["PNPDeviceID"]?.ToString();
                if (string.IsNullOrWhiteSpace(name)) continue;

                // Ignore virtual/software display adapters (Parsec, RDP, Microsoft Basic Display, etc.)
                if (string.IsNullOrWhiteSpace(pnpId) || !pnpId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase))
                    continue;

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
                    foreach (IHardware sub in hw.SubHardware) sub.Update();

                    switch (hw.HardwareType)
                    {
                        case HardwareType.Cpu:
                            cpuName = string.IsNullOrWhiteSpace(hw.Name) ? cpuName : hw.Name;
                            cpuPowerW = PickSensor(hw, SensorType.Power,
                                "CPU Package", "Package", "PPT", "CPU Cores", "Cores (SMU)");
                            cpuTempC = PickSensor(hw, SensorType.Temperature,
                                "CPU Package", "Core (Tctl/Tdie)", "Tctl/Tdie", "CPU (Tctl/Tdie)",
                                "CCD1 (Tdie)", "Core Max", "CPU Core", "Core Average")
                                ?? MaxSensor(hw, SensorType.Temperature);
                            cpuIntegratedGpuPowerW = PickSensor(hw, SensorType.Power,
                                "CPU Graphics", "GFX", "Integrated Graphics", "iGPU", "GT");
                            break;

                        case HardwareType.GpuNvidia:
                            dgpuName = hw.Name;
                            dgpuPowerW = PickSensor(hw, SensorType.Power,
                                "GPU Package", "GPU Power", "Total Board Power", "GPU Core");
                            dgpuTempC = PickSensor(hw, SensorType.Temperature,
                                "GPU Core", "GPU Temperature", "GPU Hot Spot");
                            break;

                        case HardwareType.GpuIntel:
                        case HardwareType.GpuAmd:
                            bool isDiscrete = hw.HardwareType == HardwareType.GpuAmd
                                ? IsLikelyDiscreteAmd(hw.Name)
                                : IsLikelyDiscreteIntel(hw.Name);

                            double? gp = PickSensor(hw, SensorType.Power,
                                "GPU Package", "GPU Power", "GPU PPT", "GPU Core", "GPU SoC", "Total Board Power");
                            double? gt = PickSensor(hw, SensorType.Temperature,
                                "GPU Core", "GPU Edge", "GPU Temperature", "GPU Hot Spot", "GPU VR");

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
                            if (chargeRate is > 0 and < 500)
                                lhmBatterySignedW = chargeRate.Value;
                            else if (dischargeRate is > 0 and < 500)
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

        // Direct Intel MSR fallback for newer Intel CPUs (e.g., Core Ultra Panther Lake 0xCC) when LHM 0.9.6 lacks CPUID table entries.
        if (cpuName.Contains("Intel", StringComparison.OrdinalIgnoreCase) && (!cpuPowerW.HasValue || !cpuTempC.HasValue))
        {
            if (_intelMsr.TryRead(out double? msrPkgW, out double? msrPp1W, out double? msrTempC))
            {
                cpuPowerW ??= msrPkgW;
                cpuTempC ??= msrTempC;
                cpuIntegratedGpuPowerW ??= msrPp1W;
            }
        }

        // Direct Intel IGCL fallback for integrated Intel Arc/UHD GPUs (works even without elevation).
        if (!string.IsNullOrWhiteSpace(igpuName) && igpuName.Contains("Intel", StringComparison.OrdinalIgnoreCase) && (!igpuPowerW.HasValue || !igpuTempC.HasValue))
        {
            if (_intelIgcl.TryRead(out double? igclPowerW, out double? igclTempC))
            {
                igpuPowerW ??= igclPowerW;
                igpuTempC ??= igclTempC;
            }
        }

        // Intel Core Ultra & AMD Ryzen APU RAPL/SMU often expose iGPU power under the CPU node.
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
        double restWatts = settings.EffectiveRestOfSystemWatts(hasBattery);

        var (wallW, wallEstimated, systemW) = PowerCalculator.ComputeWallAndSystemPower(
            wmiBattery.PowerOnline,
            cpuPowerW,
            dgpuPowerW,
            batterySignedW,
            hwWallW,
            restWatts,
            settings.AdapterEfficiency);

        return new TelemetrySnapshot
        {
            Timestamp = DateTime.UtcNow,
            IsElevated = _isElevated,
            LibreHardwareActive = cpuPowerW.HasValue || cpuTempC.HasValue || igpuPowerW.HasValue || igpuTempC.HasValue || dgpuTempC.HasValue || dgpuPowerW.HasValue,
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

    private static IEnumerable<ISensor> EnumerateSensors(IHardware hw, SensorType type)
    {
        foreach (var s in hw.Sensors)
        {
            if (s.SensorType == type && s.Value.HasValue)
                yield return s;
        }
        foreach (var sub in hw.SubHardware)
        {
            foreach (var s in sub.Sensors)
            {
                if (s.SensorType == type && s.Value.HasValue)
                    yield return s;
            }
        }
    }

    private static double? PickSensor(IHardware hw, SensorType type, params string[] preferredNames)
    {
        var sensors = EnumerateSensors(hw, type).ToList();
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
        foreach (var s in EnumerateSensors(hw, type))
        {
            if (s.Value is float val && (!max.HasValue || val > max.Value))
                max = val;
        }
        return max;
    }

    internal static bool IsLikelyDiscreteGpu(string name)
    {
        if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
            return IsLikelyDiscreteAmd(name);
        if (name.Contains("Intel", StringComparison.OrdinalIgnoreCase))
            return IsLikelyDiscreteIntel(name);
        return false;
    }

    internal static bool IsLikelyDiscreteIntel(string name)
    {
        // Discrete Intel Arc cards use A3xx/A5xx/A7xx, B5xx/B7xx, or Arc Pro; B390/B370/140V/Graphics/UHD/Iris are integrated.
        return Regex.IsMatch(
            name,
            @"\b(A3[1578]0|A5[58]0|A7[57]0|B5[78]0|B7[57]0|Pro\s+[AB]\d+)\b",
            RegexOptions.IgnoreCase);
    }

    internal static bool IsLikelyDiscreteAmd(string name)
    {
        return Regex.IsMatch(
            name,
            @"\b(Radeon\s+(RX|Pro|VII|R9|R7|R5|HD)|Radeon\s+AI\s+PRO|FirePro|Vega\s+(56|64|Frontier))\b",
            RegexOptions.IgnoreCase);
    }

    internal static double? SanitizeAcpiMilliValue(uint rawValue, uint maxRealisticMilli)
    {
        // ACPI _BST reports 0xFFFFFFFF for unknown values.
        if (rawValue == 0 || rawValue >= 0xFFFFFF00 || rawValue > maxRealisticMilli)
            return null;
        return rawValue / 1000.0;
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

                double? chargeW = SanitizeAcpiMilliValue(Convert.ToUInt32(obj["ChargeRate"] ?? 0), 500_000);
                double? dischargeW = SanitizeAcpiMilliValue(Convert.ToUInt32(obj["DischargeRate"] ?? 0), 500_000);
                voltageV = SanitizeAcpiMilliValue(Convert.ToUInt32(obj["Voltage"] ?? 0), 50_000);
                remainingWh = SanitizeAcpiMilliValue(Convert.ToUInt32(obj["RemainingCapacity"] ?? 0), 500_000);

                if (charging == true && chargeW.HasValue)
                    signedW = chargeW.Value;
                else if (discharging == true && dischargeW.HasValue)
                    signedW = -dischargeW.Value;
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
                    chargePct = Math.Clamp(Convert.ToDouble(obj["EstimatedChargeRemaining"]), 0.0, 100.0);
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
                var fullWh = SanitizeAcpiMilliValue(Convert.ToUInt32(obj["FullChargedCapacity"] ?? 0), 500_000);
                if (fullWh.HasValue) return fullWh;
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

                uint unitType = obj["UnitType"] is not null ? Convert.ToUInt32(obj["UnitType"]) : 0;
                double watts = unitType == 1 ? val : val / 1000.0;
                if (watts is > 0.5 and < 2000.0) return watts;
            }
        }
        catch { }
        return null;
    }

    internal const string EmbeddedPawnIoResourceName = "WattMeter.PawnIO_setup.exe";
    internal const string ExpectedPawnIoSha256 = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";

    internal static bool EnsurePawnIoInstalled()
    {
        if (PawnIo.IsInstalled) return true;

        using Stream? resStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedPawnIoResourceName);
        if (resStream is null) return false;

        string tempExe = Path.Combine(Path.GetTempPath(), $"WattMeter-PawnIO-{Environment.ProcessId}.exe");
        try
        {
            using (var fs = new FileStream(tempExe, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                resStream.CopyTo(fs);
            }

            if (!VerifyFileSha256(tempExe, ExpectedPawnIoSha256))
                return false;

            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = tempExe,
                Arguments = "-install -silent",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            proc?.WaitForExit(30_000);
            return PawnIo.IsInstalled;
        }
        catch
        {
            return false;
        }
        finally
        {
            try { if (File.Exists(tempExe)) File.Delete(tempExe); } catch { }
        }
    }

    internal static bool VerifyFileSha256(string path, string expectedHex)
    {
        using var fs = File.OpenRead(path);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).Equals(expectedHex, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        _intelMsr.Dispose();
        _intelIgcl.Dispose();
        if (_lhmOpened)
        {
            try { _computer.Close(); } catch { }
            _lhmOpened = false;
        }
    }
}
