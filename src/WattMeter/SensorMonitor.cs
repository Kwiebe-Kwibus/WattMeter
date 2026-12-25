using System.Diagnostics;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;

namespace WattMeter;

public sealed record DiscoveredSensorInfo(
    string Id,
    string Label,
    string HardwareName,
    string HardwareType,
    string SensorType,
    double? Value,
    bool IsTrackedByDefault = false,
    bool IsEstimated = false);

public sealed class SensorMonitor : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct SYSTEM_BATTERY_STATE
    {
        [MarshalAs(UnmanagedType.U1)] public bool AcOnLine;
        [MarshalAs(UnmanagedType.U1)] public bool BatteryPresent;
        [MarshalAs(UnmanagedType.U1)] public bool Charging;
        [MarshalAs(UnmanagedType.U1)] public bool Discharging;
        public byte Spare1, Spare2, Spare3;
        public byte BatteryTag;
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
    private bool _disposed;

    private string? _cachedCpuName;
    private string? _cachedIgpuName;
    private string? _cachedDgpuName;
    private bool _hasBattery;
    private bool? _hardwarePowerMeterAvailable;
    private double? _cachedFullCapacityWh;
    private double? _cachedBatteryVoltageV;
    private int _voltageSampleCounter;
    private bool _moboEnabled, _memEnabled, _storageEnabled, _netEnabled, _ctrlEnabled, _psuEnabled, _battEnabled;
    private bool _bindingsDirty;
    private List<CustomSensorConfig> _activeCustomList = [];
    private Dictionary<string, CustomSensorConfig> _activeCustomById = new(StringComparer.Ordinal);
    private List<BoundCustomSensor> _boundCustomSensors = [];
    private HashSet<IHardware> _customHardwareRoots = [];

    private readonly record struct BoundCustomSensor(
        IHardware RootHardware,
        ISensor Sensor,
        CustomSensorConfig Config,
        string DisplayHardwareName);

    public SensorMonitor(bool isElevated, AppSettings? initialSettings = null)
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
        if (initialSettings is not null)
            SyncActiveCustomSensors(initialSettings);
    }

    public void SyncActiveCustomSensors(AppSettings settings)
    {
        lock (_readLock)
        {
            if (_disposed) return;
            _activeCustomList = [.. settings.GetAllActiveCustomSensors()];
            _activeCustomById = _activeCustomList.ToDictionary(s => s.Id, StringComparer.Ordinal);
            ApplyLhmModuleFlagsLocked();
            _bindingsDirty = true;
        }
    }

    public IReadOnlyList<DiscoveredSensorInfo> DiscoverAllSensors(AppSettings settings)
    {
        var result = new List<DiscoveredSensorInfo>();
        TelemetrySnapshot snap;

        lock (_readLock)
        {
            if (_disposed) return [];
            _activeCustomList = [.. settings.GetAllActiveCustomSensors()];
            _activeCustomById = _activeCustomList.ToDictionary(s => s.Id, StringComparer.Ordinal);
            _bindingsDirty = true;
            snap = ReadCore(settings);

            if (_lhmOpened)
            {
                try
                {
                    _computer.IsCpuEnabled = true;
                    _computer.IsGpuEnabled = true;
                    _computer.IsMotherboardEnabled = true;
                    _computer.IsMemoryEnabled = true;
                    _computer.IsStorageEnabled = true;
                    _computer.IsNetworkEnabled = true;
                    _computer.IsControllerEnabled = true;
                    _computer.IsPsuEnabled = true;
                    _computer.IsBatteryEnabled = true;

                    // Two-pass update with a short pause so delta/rate sensors (Network Throughput, CPU Load, Disk Activity)
                    // populate live readings on first scan.
                    UpdateHardwareTree(_computer.Hardware);
                    Thread.Sleep(50);
                    UpdateHardwareTree(_computer.Hardware);

                    foreach (IHardware hw in _computer.Hardware)
                    {
                        try
                        {
                            string hwType = hw.HardwareType.ToString();
                            ForEachHardwareRecursive(hw, hw.Name, (node, displayName) => CollectSensors(node, displayName, hwType, result));
                        }
                        catch { }
                    }
                }
                finally
                {
                    ApplyLhmModuleFlagsLocked(force: true);
                    _bindingsDirty = true;
                }
            }
        }

        AddBuiltInDiscoveredSensors(snap, result);
        return result;
    }

    private static void UpdateHardwareTree(IEnumerable<IHardware> nodes)
    {
        foreach (IHardware hw in nodes)
        {
            try
            {
                hw.Update();
                if (hw.SubHardware.Length > 0)
                    UpdateHardwareTree(hw.SubHardware);
            }
            catch { }
        }
    }

    private static void ForEachHardwareRecursive(IHardware hw, string displayName, Action<IHardware, string> visitor)
    {
        visitor(hw, displayName);
        foreach (IHardware sub in hw.SubHardware)
            ForEachHardwareRecursive(sub, $"{displayName} · {sub.Name}", visitor);
    }

    private static void AddBuiltInDiscoveredSensors(TelemetrySnapshot s, List<DiscoveredSensorInfo> dest)
    {
        bool hasCpuPower = dest.Any(d => d.HardwareType == "Cpu" && d.SensorType == "Power");
        bool hasCpuTemp = dest.Any(d => d.HardwareType == "Cpu" && d.SensorType == "Temperature");
        string cpuHwName = dest.FirstOrDefault(d => d.HardwareType == "Cpu")?.HardwareName ?? s.CpuName;

        if (!hasCpuPower && s.CpuPowerW.HasValue)
            dest.Add(new("wattmeter/cpu/power", "CPU Package Power", cpuHwName, "Cpu", "Power", s.CpuPowerW, IsTrackedByDefault: true));
        if (!hasCpuTemp && s.CpuTempC.HasValue)
            dest.Add(new("wattmeter/cpu/temp", "CPU Package Temperature", cpuHwName, "Cpu", "Temperature", s.CpuTempC, IsTrackedByDefault: true));

        if (!string.IsNullOrWhiteSpace(s.IgpuName) || s.IgpuPowerW.HasValue || s.IgpuTempC.HasValue)
        {
            string igpuHw = dest.FirstOrDefault(d => d.HardwareType is "GpuIntel" or "GpuAmd" && !IsLikelyDiscreteGpu(d.HardwareName))?.HardwareName ?? s.IgpuName ?? "Integrated GPU";
            string igpuType = dest.FirstOrDefault(d => d.HardwareName == igpuHw)?.HardwareType ?? "GpuIntel";
            bool hasIgpuPower = dest.Any(d => d.HardwareName == igpuHw && d.SensorType == "Power");
            bool hasIgpuTemp = dest.Any(d => d.HardwareName == igpuHw && d.SensorType == "Temperature");

            if (!hasIgpuPower && s.IgpuPowerW.HasValue)
                dest.Add(new("wattmeter/igpu/power", "iGPU Power", igpuHw, igpuType, "Power", s.IgpuPowerW, IsTrackedByDefault: true));
            if (!hasIgpuTemp && s.IgpuTempC.HasValue)
                dest.Add(new("wattmeter/igpu/temp", "iGPU Temperature", igpuHw, igpuType, "Temperature", s.IgpuTempC, IsTrackedByDefault: true));
        }

        if (!string.IsNullOrWhiteSpace(s.DgpuName) || s.DgpuPowerW.HasValue || s.DgpuTempC.HasValue)
        {
            string dgpuHw = dest.FirstOrDefault(d => d.HardwareType is "GpuNvidia" or "GpuAmd" or "GpuIntel" && IsLikelyDiscreteGpu(d.HardwareName))?.HardwareName ?? s.DgpuName ?? "Discrete GPU";
            string dgpuType = dest.FirstOrDefault(d => d.HardwareName == dgpuHw)?.HardwareType ?? "GpuNvidia";
            bool hasDgpuPower = dest.Any(d => d.HardwareName == dgpuHw && d.SensorType == "Power");
            bool hasDgpuTemp = dest.Any(d => d.HardwareName == dgpuHw && d.SensorType == "Temperature");

            if (!hasDgpuPower && s.DgpuPowerW.HasValue)
                dest.Add(new("wattmeter/dgpu/power", "dGPU Power", dgpuHw, dgpuType, "Power", s.DgpuPowerW, IsTrackedByDefault: true));
            if (!hasDgpuTemp && s.DgpuTempC.HasValue)
                dest.Add(new("wattmeter/dgpu/temp", "dGPU Temperature", dgpuHw, dgpuType, "Temperature", s.DgpuTempC, IsTrackedByDefault: true));
        }

        if (s.HasBattery)
        {
            string batHw = dest.FirstOrDefault(d => d.HardwareType == "Battery")?.HardwareName ?? "Battery";
            dest.Add(new("wattmeter/battery/power", "Battery Drain / Gain", batHw, "Battery", "Power", s.BatteryPowerW, IsTrackedByDefault: true));
            dest.Add(new("wattmeter/battery/percent", "Battery Charge", batHw, "Battery", "Level", s.BatteryChargePercent, IsTrackedByDefault: true));
            if (s.BatteryVoltageV.HasValue)
                dest.Add(new("wattmeter/battery/voltage", "Battery Voltage", batHw, "Battery", "Voltage", s.BatteryVoltageV, IsTrackedByDefault: true));
        }

        bool systemEstimated = s.PowerOnline == false
            ? s.BatteryPowerW is not < 0
            : !s.HardwareWallPowerW.HasValue;
        dest.Add(new("wattmeter/system/power", "Total System Power", "System Power", "System", "Power", s.TotalSystemPowerW, IsTrackedByDefault: true, IsEstimated: systemEstimated));
        dest.Add(new("wattmeter/wall/power", "Wall Power", "System Power", "System", "Power", s.WallPowerW, IsTrackedByDefault: true, IsEstimated: s.WallPowerIsEstimated));
    }

    private static void CollectSensors(IHardware hw, string hwName, string hwType, List<DiscoveredSensorInfo> dest)
    {
        foreach (ISensor s in hw.Sensors)
        {
            string id = s.Identifier.ToString();
            double? val = s.Value is float f && !float.IsNaN(f) && !float.IsInfinity(f) ? f : null;
            dest.Add(new DiscoveredSensorInfo(id, s.Name, hwName, hwType, s.SensorType.ToString(), val));
        }
    }

    private void ApplyLhmModuleFlagsLocked(bool force = false)
    {
        if (!_lhmOpened) return;

        bool mobo = false, mem = false, storage = false, net = false, ctrl = false, psu = false, batt = false;
        foreach (var cfg in _activeCustomList)
        {
            string ht = cfg.HardwareType;
            string id = cfg.Id;
            if (ht.Equals("Motherboard", StringComparison.OrdinalIgnoreCase) || ht.Equals("SuperIO", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("/mainboard", StringComparison.OrdinalIgnoreCase) || id.StartsWith("/lpc", StringComparison.OrdinalIgnoreCase))
                mobo = true;
            else if (ht.Equals("Memory", StringComparison.OrdinalIgnoreCase) || id.StartsWith("/ram", StringComparison.OrdinalIgnoreCase))
                mem = true;
            else if (ht.Equals("Storage", StringComparison.OrdinalIgnoreCase) || id.StartsWith("/hdd", StringComparison.OrdinalIgnoreCase) || id.StartsWith("/nvme", StringComparison.OrdinalIgnoreCase))
                storage = true;
            else if (ht.Equals("Network", StringComparison.OrdinalIgnoreCase) || id.StartsWith("/nic", StringComparison.OrdinalIgnoreCase))
                net = true;
            else if (ht.Equals("Cooler", StringComparison.OrdinalIgnoreCase) || ht.Equals("EmbeddedController", StringComparison.OrdinalIgnoreCase) || id.StartsWith("/controller", StringComparison.OrdinalIgnoreCase))
                ctrl = true;
            else if (ht.Equals("Psu", StringComparison.OrdinalIgnoreCase) || id.StartsWith("/psu", StringComparison.OrdinalIgnoreCase))
                psu = true;
            else if (ht.Equals("Battery", StringComparison.OrdinalIgnoreCase) || id.StartsWith("/battery", StringComparison.OrdinalIgnoreCase))
                batt = true;
        }

        if (force || mobo != _moboEnabled) { _computer.IsMotherboardEnabled = mobo; _moboEnabled = mobo; }
        if (force || mem != _memEnabled) { _computer.IsMemoryEnabled = mem; _memEnabled = mem; }
        if (force || storage != _storageEnabled) { _computer.IsStorageEnabled = storage; _storageEnabled = storage; }
        if (force || net != _netEnabled) { _computer.IsNetworkEnabled = net; _netEnabled = net; }
        if (force || ctrl != _ctrlEnabled) { _computer.IsControllerEnabled = ctrl; _ctrlEnabled = ctrl; }
        if (force || psu != _psuEnabled) { _computer.IsPsuEnabled = psu; _psuEnabled = psu; }
        if (force || batt != _battEnabled) { _computer.IsBatteryEnabled = batt; _battEnabled = batt; }
    }

    private void RebuildCustomBindingsLocked()
    {
        _bindingsDirty = false;
        _boundCustomSensors.Clear();
        _customHardwareRoots.Clear();
        if (!_lhmOpened || _activeCustomList.Count == 0)
            return;

        foreach (IHardware root in _computer.Hardware)
        {
            try
            {
                ForEachHardwareRecursive(root, root.Name, (node, displayName) =>
                {
                    foreach (ISensor s in node.Sensors)
                    {
                        string id = s.Identifier.ToString();
                        if (_activeCustomById.TryGetValue(id, out var cfg))
                        {
                            _boundCustomSensors.Add(new BoundCustomSensor(root, s, cfg, displayName));
                            _customHardwareRoots.Add(root);
                        }
                    }
                });
            }
            catch { }
        }
    }

    private void DetectStaticCapabilities()
    {
        try
        {
            using var cpuSearcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
            using var cpuResults = cpuSearcher.Get();
            foreach (ManagementBaseObject obj in cpuResults)
            {
                using (obj)
                {
                    _cachedCpuName = obj["Name"]?.ToString()?.Trim();
                    break;
                }
            }
        }
        catch { }

        try
        {
            using var gpuSearcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_VideoController");
            using var gpuResults = gpuSearcher.Get();
            foreach (ManagementBaseObject obj in gpuResults)
            {
                using (obj)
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
        if (_disposed)
            return new TelemetrySnapshot { Timestamp = DateTime.UtcNow, IsElevated = _isElevated, CpuName = _cachedCpuName ?? "CPU" };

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

        bool hasCustom = _activeCustomList.Count > 0;
        if (hasCustom && _bindingsDirty)
            RebuildCustomBindingsLocked();

        Dictionary<string, CustomSensorReading>? customFound = hasCustom ? new Dictionary<string, CustomSensorReading>(_activeCustomList.Count, StringComparer.Ordinal) : null;

        if (_lhmOpened)
        {
            try
            {
                foreach (IHardware hw in _computer.Hardware)
                {
                    bool hwHasCustom = hasCustom && _customHardwareRoots.Contains(hw);
                    if (_lhmProbed && !hwHasCustom)
                    {
                        // Prune LHM nodes that yield zero power/temp telemetry (e.g. D3D-only iGPU or unsupported CPUID)
                        // so we don't burn CPU recalculating 16 core loads or D3D counters every tick.
                        if (hw.HardwareType == HardwareType.Cpu && !_lhmCpuProvidesTelemetry)
                            continue;
                        if (hw.HardwareType == HardwareType.GpuIntel && !_lhmIgpuProvidesTelemetry && !IsLikelyDiscreteIntel(hw.Name))
                            continue;
                        if (hw.HardwareType is not (HardwareType.Cpu or HardwareType.GpuNvidia or HardwareType.GpuIntel or HardwareType.GpuAmd))
                            continue;
                    }

                    hw.Update();
                    if (hwHasCustom && hw.SubHardware.Length > 0)
                        UpdateHardwareTree(hw.SubHardware);
                    else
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

        if (hasCustom && customFound is not null)
        {
            for (int i = 0; i < _boundCustomSensors.Count; i++)
            {
                BoundCustomSensor b = _boundCustomSensors[i];
                double? val = b.Sensor.Value is float f && !float.IsNaN(f) && !float.IsInfinity(f) ? f : null;
                string label = string.IsNullOrWhiteSpace(b.Config.Label) ? b.Sensor.Name : b.Config.Label;
                customFound[b.Config.Id] = new CustomSensorReading(b.Config.Id, label, b.DisplayHardwareName, b.Sensor.SensorType.ToString(), val);
            }
        }

        double? hwWallW = null;
        if (battery.PowerOnline != false && _hardwarePowerMeterAvailable != false)
        {
            hwWallW = ReadHardwarePowerMeterW(out bool meterFound);
            _hardwarePowerMeterAvailable = meterFound;
        }
        double restWatts = settings.EffectiveRestOfSystemWatts(_hasBattery);

        var (wallW, wallEstimated, systemW) = PowerCalculator.ComputeWallAndSystemPower(
            battery.PowerOnline,
            cpuPowerW,
            dgpuPowerW,
            battery.SignedPowerW,
            hwWallW,
            restWatts,
            settings.AdapterEfficiency);

        if (hasCustom && customFound is not null)
        {
            PopulateBuiltInCustomSensors(
                _activeCustomById, customFound,
                cpuName, cpuPowerW, cpuTempC,
                igpuName, igpuPowerW, igpuTempC,
                dgpuName, dgpuPowerW, dgpuTempC,
                battery.SignedPowerW, battery.ChargePercent, battery.VoltageV,
                systemW, wallW);
        }

        CustomSensorReading[] customReadings = hasCustom
            ? BuildCustomReadingList(_activeCustomList, customFound)
            : [];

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
            TotalSystemPowerW = systemW,
            CustomSensors = customReadings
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
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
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

    private static void PopulateBuiltInCustomSensors(
        Dictionary<string, CustomSensorConfig> activeById,
        Dictionary<string, CustomSensorReading> dest,
        string cpuName, double? cpuPowerW, double? cpuTempC,
        string? igpuName, double? igpuPowerW, double? igpuTempC,
        string? dgpuName, double? dgpuPowerW, double? dgpuTempC,
        double? battPowerW, double? battPct, double? battVoltageV,
        double? systemW, double? wallW)
    {
        void TryAdd(string id, string defaultLabel, string hwName, string sensorType, double? val)
        {
            if (activeById.TryGetValue(id, out var cfg))
            {
                string label = string.IsNullOrWhiteSpace(cfg.Label) ? defaultLabel : cfg.Label;
                dest[id] = new CustomSensorReading(id, label, hwName, sensorType, val);
            }
        }

        TryAdd("wattmeter/cpu/power", "CPU Package Power", cpuName, "Power", cpuPowerW);
        TryAdd("wattmeter/cpu/temp", "CPU Package Temperature", cpuName, "Temperature", cpuTempC);
        TryAdd("wattmeter/igpu/power", "iGPU Power", igpuName ?? "Integrated GPU", "Power", igpuPowerW);
        TryAdd("wattmeter/igpu/temp", "iGPU Temperature", igpuName ?? "Integrated GPU", "Temperature", igpuTempC);
        TryAdd("wattmeter/dgpu/power", "dGPU Power", dgpuName ?? "Discrete GPU", "Power", dgpuPowerW);
        TryAdd("wattmeter/dgpu/temp", "dGPU Temperature", dgpuName ?? "Discrete GPU", "Temperature", dgpuTempC);
        TryAdd("wattmeter/battery/power", "Battery Drain / Gain", "Battery", "Power", battPowerW);
        TryAdd("wattmeter/battery/percent", "Battery Charge", "Battery", "Level", battPct);
        TryAdd("wattmeter/battery/voltage", "Battery Voltage", "Battery", "Voltage", battVoltageV);
        TryAdd("wattmeter/system/power", "Total System Power", "System", "Power", systemW);
        TryAdd("wattmeter/wall/power", "Wall Power", "System", "Power", wallW);
    }

    private static CustomSensorReading[] BuildCustomReadingList(
        List<CustomSensorConfig> activeList,
        Dictionary<string, CustomSensorReading>? found)
    {
        var arr = new CustomSensorReading[activeList.Count];
        for (int i = 0; i < activeList.Count; i++)
        {
            CustomSensorConfig cfg = activeList[i];
            if (found is not null && found.TryGetValue(cfg.Id, out var reading))
                arr[i] = reading;
            else
                arr[i] = new CustomSensorReading(cfg.Id, cfg.Label, cfg.HardwareName, cfg.SensorType, null);
        }
        return arr;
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

    internal static double? PickSensor(IHardware hw, SensorType type, params string[] preferredNames)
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
                int partialRank = i + preferredNames.Length;
                if (partialRank < bestPrefIdx && s.Name.Contains(preferredNames[i], StringComparison.OrdinalIgnoreCase))
                {
                    bestPrefIdx = partialRank;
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
            @"\b(A3[1578]0M?|A5[3578]0M?|A7[357]0M?|B5[78]0M?|B7[57]0M?|Pro\s+[AB]\d+)\b",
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
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    var fullWh = SanitizeAcpiMilliValue(Convert.ToUInt32(obj["FullChargedCapacity"] ?? 0), 500_000);
                    if (fullWh.HasValue) return fullWh;
                }
            }
        }
        catch { }
        return null;
    }

    private static double? ReadHardwarePowerMeterW(out bool meterFound)
    {
        meterFound = false;
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\CIMV2\\power", "SELECT CurrentReading, UnitType FROM Win32_PowerMeter");
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    meterFound = true;
                    object? raw = obj["CurrentReading"];
                    if (raw is null) continue;
                    double val = Convert.ToDouble(raw);
                    if (val <= 0) continue;

                    uint unitType = obj["UnitType"] is not null ? Convert.ToUInt32(obj["UnitType"]) : 0;
                    double watts = unitType == 1 ? val : val / 1000.0;
                    if (watts is > 0.5 and < 2000.0) return watts;
                }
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

        string? privDir = null;
        try
        {
            privDir = StartupManager.CreatePrivilegedTempDir();
            string tempExe = Path.Combine(privDir, "PawnIO_setup.exe");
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
            if (privDir is not null)
            {
                try { if (Directory.Exists(privDir)) Directory.Delete(privDir, recursive: true); } catch { }
            }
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
        lock (_readLock)
        {
            if (_disposed) return;
            _disposed = true;
            _intelMsr.Dispose();
            _intelIgcl.Dispose();
            if (_lhmOpened)
            {
                try { _computer.Close(); } catch { }
                _lhmOpened = false;
            }
        }
    }
}
