using System.Diagnostics;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;

namespace WattMeter;

public sealed class SensorMonitor : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_BATTERY_STATE
    {
        [MarshalAs(UnmanagedType.U1)] public bool AcOnLine;
        [MarshalAs(UnmanagedType.U1)] public bool BatteryPresent;
        [MarshalAs(UnmanagedType.U1)] public bool Charging;
        [MarshalAs(UnmanagedType.U1)] public bool Discharging;
        public byte Spare1, Spare2, Spare3, Spare4;
        public uint Tag;
        public uint MaxCapacity;
        public uint RemainingCapacity;
        public int Rate;
        public uint EstimatedTime;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(
        int informationLevel,
        IntPtr inputBuffer,
        uint inputBufferLength,
        out SYSTEM_BATTERY_STATE outputBuffer,
        uint outputBufferLength);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    private readonly object _readLock = new();
    private readonly Computer _computer;
    private readonly IntelMsrReader _intelMsr = new();
    private readonly IntelIgclReader _intelIgcl = new();
    private readonly bool _isElevated;
    private bool _lhmOpened;
    private bool _lhmProbed;
    private bool _lhmCpuProvidesTelemetry;
    private bool _lhmIgpuProvidesTelemetry;

    private string? _cachedCpuName;
    private string? _cachedIgpuName;
    private string? _cachedDgpuName;
    private bool _hasBattery;
    private bool _hasHardwarePowerMeter;
    private double? _cachedFullCapacityWh;
    private double? _cachedBatteryVoltageV;
    private int _voltageSampleCounter;

    public SensorMonitor(bool isElevated)
    {
        _isElevated = isElevated;
        // Battery is read via fast Win32 CallNtPowerInformation / cached WMI instead of LHM polling.
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsBatteryEnabled = false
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

        DetectStaticCapabilities();
    }

    private void DetectStaticCapabilities()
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

        if (CallNtPowerInformation(5, IntPtr.Zero, 0, out var batState, (uint)Marshal.SizeOf<SYSTEM_BATTERY_STATE>()) == 0)
        {
            _hasBattery = batState.BatteryPresent;
        }
        else if (GetSystemPowerStatus(out var sps))
        {
            _hasBattery = (sps.BatteryFlag & 128) == 0;
        }

        if (_hasBattery)
            _cachedFullCapacityWh = ReadBatteryFullCapacityWh();

        _hasHardwarePowerMeter = ReadHardwarePowerMeterW().HasValue;
    }

    public TelemetrySnapshot Read(AppSettings settings)
    {
        lock (_readLock)
        {
            return ReadCore(settings);
        }
    }

    private TelemetrySnapshot ReadCore(AppSettings settings)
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

        if (_lhmOpened)
        {
            try
            {
                foreach (IHardware hw in _computer.Hardware)
                {
                    if (_lhmProbed)
                    {
                        // Prune LHM nodes that yield zero power/temp telemetry (e.g. D3D-only iGPU or unsupported CPUID)
                        // so we don't burn CPU recalculating 16 core loads or D3D counters every tick.
                        if (hw.HardwareType == HardwareType.Cpu && !_lhmCpuProvidesTelemetry)
                            continue;
                        if (hw.HardwareType == HardwareType.GpuIntel && !_lhmIgpuProvidesTelemetry && !IsLikelyDiscreteIntel(hw.Name))
                            continue;
                    }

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
                            if (!_lhmProbed)
                                _lhmCpuProvidesTelemetry = cpuPowerW.HasValue || cpuTempC.HasValue || cpuIntegratedGpuPowerW.HasValue;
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
                                if (!_lhmProbed && hw.HardwareType == HardwareType.GpuIntel)
                                    _lhmIgpuProvidesTelemetry = gp.HasValue || gt.HasValue;
                            }
                            break;
                    }
                }
                _lhmProbed = true;
            }
            catch
            {
                // Continue with fallback readers if any LHM hardware query throws.
            }
        }

        // Direct Intel MSR fallback for newer Intel CPUs (e.g., Core Ultra Panther Lake 0xCC).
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

        var battery = _hasBattery ? ReadBatteryFast() : default;
        double? chargeRateW = battery.SignedPowerW is > 0 ? battery.SignedPowerW : null;
        double? dischargeRateW = battery.SignedPowerW is < 0 ? Math.Abs(battery.SignedPowerW.Value) : null;

        TimeSpan? eta = _hasBattery
            ? PowerCalculator.ComputeBatteryEta(
                battery.IsCharging,
                battery.IsDischarging,
                battery.RemainingWh,
                _cachedFullCapacityWh,
                chargeRateW,
                dischargeRateW) ?? battery.OsEta
            : null;

        double? hwWallW = _hasHardwarePowerMeter ? ReadHardwarePowerMeterW() : null;
        double restWatts = settings.EffectiveRestOfSystemWatts(_hasBattery);

        var (wallW, wallEstimated, systemW) = PowerCalculator.ComputeWallAndSystemPower(
            battery.PowerOnline,
            cpuPowerW,
            dgpuPowerW,
            battery.SignedPowerW,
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
            HasBattery = _hasBattery,
            BatteryChargePercent = battery.ChargePercent,
            BatteryPowerW = battery.SignedPowerW,
            PowerOnline = battery.PowerOnline,
            IsCharging = battery.IsCharging,
            IsDischarging = battery.IsDischarging,
            BatteryVoltageV = battery.VoltageV,
            BatteryEta = eta,
            HardwareWallPowerW = hwWallW,
            WallPowerW = wallW,
            WallPowerIsEstimated = wallEstimated,
            TotalSystemPowerW = systemW
        };
    }

    private BatteryReading ReadBatteryFast()
    {
        bool? powerOnline = null;
        bool? charging = null;
        bool? discharging = null;
        double? signedW = null;
        double? remainingWh = null;
        double? chargePct = null;
        TimeSpan? osEta = null;

        if (GetSystemPowerStatus(out var sps))
        {
            if (sps.ACLineStatus is 0 or 1) powerOnline = sps.ACLineStatus == 1;
            if (sps.BatteryLifePercent <= 100) chargePct = sps.BatteryLifePercent;
            if (sps.BatteryLifeTime > 0 && sps.BatteryLifeTime < 48 * 3600)
                osEta = TimeSpan.FromSeconds(sps.BatteryLifeTime);
        }

        bool needWmiRate = false;
        if (CallNtPowerInformation(5, IntPtr.Zero, 0, out var st, (uint)Marshal.SizeOf<SYSTEM_BATTERY_STATE>()) == 0 && st.BatteryPresent)
        {
            powerOnline ??= st.AcOnLine;
            charging = st.Charging;
            discharging = st.Discharging;

            if (st.RemainingCapacity > 0 && st.RemainingCapacity < 500_000)
                remainingWh = st.RemainingCapacity / 1000.0;

            if (!st.Charging && !st.Discharging)
            {
                signedW = 0.0;
            }
            else if (st.Rate != -1 && st.Rate != int.MinValue && Math.Abs(st.Rate) < 500_000)
            {
                double watts = Math.Abs(st.Rate) / 1000.0;
                signedW = st.Charging ? watts : -watts;
            }
            else
            {
                needWmiRate = true;
            }
        }
        else
        {
            needWmiRate = true;
        }

        // Refresh WMI BatteryStatus only when rate isn't provided by Win32 syscall or periodically for voltage.
        if (needWmiRate || (_voltageSampleCounter++ % 15 == 0))
        {
            ReadWmiBatterySupplement(ref powerOnline, ref charging, ref discharging, ref signedW, ref remainingWh);
        }

        return new BatteryReading(powerOnline, charging, discharging, signedW, _cachedBatteryVoltageV, remainingWh, chargePct, osEta);
    }

    private void ReadWmiBatterySupplement(
        ref bool? powerOnline,
        ref bool? charging,
        ref bool? discharging,
        ref double? signedW,
        ref double? remainingWh)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT PowerOnline, Charging, Discharging, ChargeRate, DischargeRate, Voltage, RemainingCapacity FROM BatteryStatus");
            foreach (ManagementObject obj in searcher.Get())
            {
                powerOnline = obj["PowerOnline"] as bool? ?? powerOnline;
                charging = obj["Charging"] as bool? ?? charging;
                discharging = obj["Discharging"] as bool? ?? discharging;

                double? chargeW = SanitizeAcpiMilliValue(Convert.ToUInt32(obj["ChargeRate"] ?? 0), 500_000);
                double? dischargeW = SanitizeAcpiMilliValue(Convert.ToUInt32(obj["DischargeRate"] ?? 0), 500_000);
                double? voltageV = SanitizeAcpiMilliValue(Convert.ToUInt32(obj["Voltage"] ?? 0), 50_000);
                double? remWh = SanitizeAcpiMilliValue(Convert.ToUInt32(obj["RemainingCapacity"] ?? 0), 500_000);

                if (voltageV.HasValue) _cachedBatteryVoltageV = voltageV;
                if (remWh.HasValue) remainingWh = remWh;

                if (charging == true && chargeW.HasValue)
                    signedW = chargeW.Value;
                else if (discharging == true && dischargeW.HasValue)
                    signedW = -dischargeW.Value;
                else
                    signedW ??= 0.0;

                break;
            }
        }
        catch { }
    }

    private readonly record struct BatteryReading(
        bool? PowerOnline,
        bool? IsCharging,
        bool? IsDischarging,
        double? SignedPowerW,
        double? VoltageV,
        double? RemainingWh,
        double? ChargePercent,
        TimeSpan? OsEta);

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
        ISensor? first = null;
        ISensor? partial = null;
        int bestPrefIdx = int.MaxValue;

        foreach (var s in EnumerateSensors(hw, type))
        {
            first ??= s;
            for (int i = 0; i < preferredNames.Length; i++)
            {
                if (s.Name.Equals(preferredNames[i], StringComparison.OrdinalIgnoreCase))
                {
                    if (i == 0) return s.Value;
                    if (i < bestPrefIdx)
                    {
                        bestPrefIdx = i;
                        partial = s;
                    }
                    break;
                }
                if (i < bestPrefIdx && s.Name.Contains(preferredNames[i], StringComparison.OrdinalIgnoreCase))
                {
                    bestPrefIdx = i + preferredNames.Length;
                    partial = s;
                }
            }
        }

        return (partial ?? first)?.Value;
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
        if (rawValue == 0 || rawValue >= 0xFFFFFF00 || rawValue > maxRealisticMilli)
            return null;
        return rawValue / 1000.0;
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
