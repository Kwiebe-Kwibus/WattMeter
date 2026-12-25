using System.Diagnostics;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.PawnIo;

namespace WattMeter;

internal sealed class IntelMsrReader : IDisposable
{
    private const uint MsrTemperatureTarget = 0x1A2;
    private const uint MsrPackageThermStatus = 0x1B1;
    private const uint MsrIa32ThermStatus = 0x19C;
    private const uint MsrRaplPowerUnit = 0x606;
    private const uint MsrPkgEnergyStatus = 0x611;
    private const uint MsrPp1EnergyStatus = 0x641;

    private IntelMsr? _msr;
    private double? _energyUnitJoules;
    private uint? _prevPkgEnergy;
    private uint? _prevPp1Energy;
    private long _prevTimestamp;
    private bool _disposed;

    public bool TryRead(out double? pkgPowerW, out double? pp1PowerW, out double? pkgTempC)
    {
        pkgPowerW = null;
        pp1PowerW = null;
        pkgTempC = null;

        if (_disposed || !PawnIo.IsInstalled)
            return false;

        try
        {
            _msr ??= new IntelMsr();

            if (!_energyUnitJoules.HasValue && _msr.ReadMsr(MsrRaplPowerUnit, out ulong unitRaw))
            {
                int esu = (int)((unitRaw >> 8) & 0x1F);
                _energyUnitJoules = 1.0 / (1 << Math.Clamp(esu, 1, 20));
            }

            // Temperature
            int tjMax = 100;
            if (_msr.ReadMsr(MsrTemperatureTarget, out ulong targetRaw))
            {
                int parsed = (int)((targetRaw >> 16) & 0xFF);
                if (parsed is >= 50 and <= 130) tjMax = parsed;
            }

            if (_msr.ReadMsr(MsrPackageThermStatus, out ulong pkgTherm) && (pkgTherm & (1UL << 31)) != 0)
            {
                int readout = (int)((pkgTherm >> 16) & 0x7F);
                pkgTempC = tjMax - readout;
            }
            else if (_msr.ReadMsr(MsrIa32ThermStatus, out ulong coreTherm) && (coreTherm & (1UL << 31)) != 0)
            {
                int readout = (int)((coreTherm >> 16) & 0x7F);
                pkgTempC = tjMax - readout;
            }

            // Energy delta -> Watts (non-blocking: first call captures baseline, subsequent ticks compute ΔE/Δt)
            if (_energyUnitJoules.HasValue)
            {
                long nowTs = Stopwatch.GetTimestamp();
                if (!_prevPkgEnergy.HasValue)
                {
                    if (_msr.ReadMsr(MsrPkgEnergyStatus, out ulong p0))
                        _prevPkgEnergy = (uint)(p0 & 0xFFFFFFFF);
                    if (_msr.ReadMsr(MsrPp1EnergyStatus, out ulong g0))
                        _prevPp1Energy = (uint)(g0 & 0xFFFFFFFF);
                    _prevTimestamp = nowTs;
                }
                else
                {
                    double dt = (double)(nowTs - _prevTimestamp) / Stopwatch.Frequency;
                    if (dt > 0.05)
                    {
                        if (_msr.ReadMsr(MsrPkgEnergyStatus, out ulong p1))
                        {
                            uint curr = (uint)(p1 & 0xFFFFFFFF);
                            pkgPowerW = ComputeSafeEnergyWatts(_prevPkgEnergy.Value, curr, _energyUnitJoules.Value, dt, maxRealisticWatts: 1000.0);
                            _prevPkgEnergy = curr;
                        }

                        if (_msr.ReadMsr(MsrPp1EnergyStatus, out ulong g1))
                        {
                            uint curr = (uint)(g1 & 0xFFFFFFFF);
                            if (_prevPp1Energy.HasValue)
                                pp1PowerW = ComputeSafeEnergyWatts(_prevPp1Energy.Value, curr, _energyUnitJoules.Value, dt, maxRealisticWatts: 500.0);
                            _prevPp1Energy = curr;
                        }

                        _prevTimestamp = nowTs;
                    }
                }
            }

            return pkgTempC.HasValue || pkgPowerW.HasValue || pp1PowerW.HasValue;
        }
        catch
        {
            return false;
        }
    }

    internal static double ComputeWrappedEnergyWatts(uint prevRaw, uint currRaw, double energyUnitJoules, double deltaSeconds)
    {
        uint deltaTicks = unchecked(currRaw - prevRaw);
        return deltaTicks * energyUnitJoules / deltaSeconds;
    }

    internal static double? ComputeSafeEnergyWatts(
        uint prevRaw,
        uint currRaw,
        double energyUnitJoules,
        double deltaSeconds,
        double maxRealisticWatts = 1000.0)
    {
        if (deltaSeconds <= 0.05 || deltaSeconds > 30.0)
            return null;

        double watts = ComputeWrappedEnergyWatts(prevRaw, currRaw, energyUnitJoules, deltaSeconds);
        if (double.IsNaN(watts) || double.IsInfinity(watts) || watts < 0.0 || watts > maxRealisticWatts)
            return null;

        return watts;
    }

    public void Dispose()
    {
        _disposed = true;
        try { _msr?.Close(); } catch { }
        _msr = null;
    }
}

internal sealed class IntelIgclReader : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ctl_init_args_t
    {
        public uint Size;
        public byte Version;
        public uint AppVersion;
        public uint flags;
        public uint SupportedVersion;
        public Guid ApplicationUID;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct ctl_data_value_t
    {
        [FieldOffset(0)] public byte data8;
        [FieldOffset(0)] public uint data32;
        [FieldOffset(0)] public ulong datau64;
        [FieldOffset(0)] public long data64;
        [FieldOffset(0)] public float datafloat;
        [FieldOffset(0)] public double datadouble;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ctl_oc_telemetry_item_t
    {
        [MarshalAs(UnmanagedType.U1)] public bool bSupported;
        public int units;
        public int type;
        public ctl_data_value_t value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ctl_psu_info_t
    {
        [MarshalAs(UnmanagedType.U1)] public bool bSupported;
        public int psuType;
        public ctl_oc_telemetry_item_t energyCounter;
        public ctl_oc_telemetry_item_t voltage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ctl_power_telemetry_t
    {
        public uint Size;
        public byte Version;
        public ctl_oc_telemetry_item_t timeStamp;
        public ctl_oc_telemetry_item_t gpuEnergyCounter;
        public ctl_oc_telemetry_item_t gpuVoltage;
        public ctl_oc_telemetry_item_t gpuCurrentClockFrequency;
        public ctl_oc_telemetry_item_t gpuCurrentTemperature;
        public ctl_oc_telemetry_item_t globalActivityCounter;
        public ctl_oc_telemetry_item_t renderComputeActivityCounter;
        public ctl_oc_telemetry_item_t mediaActivityCounter;
        [MarshalAs(UnmanagedType.U1)] public bool gpuPowerLimited;
        [MarshalAs(UnmanagedType.U1)] public bool gpuTemperatureLimited;
        [MarshalAs(UnmanagedType.U1)] public bool gpuCurrentLimited;
        [MarshalAs(UnmanagedType.U1)] public bool gpuVoltageLimited;
        [MarshalAs(UnmanagedType.U1)] public bool gpuUtilizationLimited;
        public ctl_oc_telemetry_item_t vramEnergyCounter;
        public ctl_oc_telemetry_item_t vramVoltage;
        public ctl_oc_telemetry_item_t vramCurrentClockFrequency;
        public ctl_oc_telemetry_item_t vramCurrentEffectiveFrequency;
        public ctl_oc_telemetry_item_t vramReadBandwidthCounter;
        public ctl_oc_telemetry_item_t vramWriteBandwidthCounter;
        public ctl_oc_telemetry_item_t vramCurrentTemperature;
        [MarshalAs(UnmanagedType.U1)] public bool vramPowerLimited;
        [MarshalAs(UnmanagedType.U1)] public bool vramTemperatureLimited;
        [MarshalAs(UnmanagedType.U1)] public bool vramCurrentLimited;
        [MarshalAs(UnmanagedType.U1)] public bool vramVoltageLimited;
        [MarshalAs(UnmanagedType.U1)] public bool vramUtilizationLimited;
        public ctl_oc_telemetry_item_t totalCardEnergyCounter;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 5)] public ctl_psu_info_t[] psu;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 5)] public ctl_oc_telemetry_item_t[] fanSpeed;
        public ctl_oc_telemetry_item_t gpuVrTemp;
        public ctl_oc_telemetry_item_t vramVrTemp;
        public ctl_oc_telemetry_item_t saVrTemp;
        public ctl_oc_telemetry_item_t gpuEffectiveClock;
        public ctl_oc_telemetry_item_t gpuOverVoltagePercent;
        public ctl_oc_telemetry_item_t gpuPowerPercent;
        public ctl_oc_telemetry_item_t gpuTemperaturePercent;
        public ctl_oc_telemetry_item_t vramReadBandwidth;
        public ctl_oc_telemetry_item_t vramWriteBandwidth;
    }

    [DllImport("ControlLib.dll")]
    private static extern int ctlInit(ref ctl_init_args_t args, out IntPtr api);

    [DllImport("ControlLib.dll")]
    private static extern int ctlClose(IntPtr api);

    [DllImport("ControlLib.dll")]
    private static extern int ctlEnumerateDevices(IntPtr api, ref uint count, [Out] IntPtr[]? handles);

    [DllImport("ControlLib.dll")]
    private static extern int ctlPowerTelemetryGet(IntPtr dev, ref ctl_power_telemetry_t tel);

    private IntPtr _apiHandle = IntPtr.Zero;
    private IntPtr _deviceHandle = IntPtr.Zero;
    private bool _initAttempted;
    private double? _prevEnergyJ;
    private double? _prevTimeS;

    public bool TryRead(out double? gpuPowerW, out double? gpuTempC)
    {
        gpuPowerW = null;
        gpuTempC = null;

        try
        {
            if (!_initAttempted)
            {
                _initAttempted = true;
                var args = new ctl_init_args_t
                {
                    Size = (uint)Marshal.SizeOf<ctl_init_args_t>(),
                    Version = 0,
                    AppVersion = 0x10001,
                    flags = 1,
                    SupportedVersion = 0x10001
                };

                if (ctlInit(ref args, out _apiHandle) != 0)
                {
                    _apiHandle = IntPtr.Zero;
                    return false;
                }

                uint count = 0;
                if (ctlEnumerateDevices(_apiHandle, ref count, null) == 0 && count > 0)
                {
                    var devs = new IntPtr[count];
                    if (ctlEnumerateDevices(_apiHandle, ref count, devs) == 0 && count > 0)
                        _deviceHandle = devs[0];
                }
            }

            if (_deviceHandle == IntPtr.Zero) return false;

            var tel = new ctl_power_telemetry_t { Size = (uint)Marshal.SizeOf<ctl_power_telemetry_t>(), Version = 1 };
            if (ctlPowerTelemetryGet(_deviceHandle, ref tel) != 0) return false;

            double? rawTemp = ReadItemValue(in tel.gpuCurrentTemperature);
            if (rawTemp is > 0 and < 150)
                gpuTempC = rawTemp;

            double? currE = ReadItemValue(in tel.gpuEnergyCounter);
            double? currT = ReadItemValue(in tel.timeStamp);
            if (currE.HasValue && currT.HasValue)
            {
                if (_prevEnergyJ.HasValue && _prevTimeS.HasValue)
                {
                    double dt = currT.Value - _prevTimeS.Value;
                    if (dt > 0.05 && dt <= 30.0 && currE.Value >= _prevEnergyJ.Value)
                    {
                        double watts = (currE.Value - _prevEnergyJ.Value) / dt;
                        if (watts is >= 0 and < 500) gpuPowerW = watts;
                    }
                }
                _prevEnergyJ = currE.Value;
                _prevTimeS = currT.Value;
            }

            return gpuPowerW.HasValue || gpuTempC.HasValue;
        }
        catch
        {
            return false;
        }
    }

    private static double? ReadItemValue(in ctl_oc_telemetry_item_t item) =>
        item.bSupported
            ? DecodeTelemetryValue(item.type, item.value.data32, item.value.datau64, item.value.data64, item.value.datafloat, item.value.datadouble)
            : null;

    internal static double? DecodeTelemetryValue(int dataType, uint data32, ulong datau64, long data64, float datafloat, double datadouble)
    {
        // ctl_data_type_t from igcl_api.h: 4=INT32, 5=UINT32, 6=INT64, 7=UINT64, 8=FLOAT, 9=DOUBLE.
        double? val = dataType switch
        {
            4 => unchecked((int)data32),
            5 => data32,
            6 => data64,
            7 => datau64,
            8 => datafloat,
            9 => datadouble,
            _ => null
        };
        return val.HasValue && !double.IsNaN(val.Value) && !double.IsInfinity(val.Value) ? val : null;
    }

    public void Dispose()
    {
        if (_apiHandle != IntPtr.Zero)
        {
            try { ctlClose(_apiHandle); } catch { }
            _apiHandle = IntPtr.Zero;
            _deviceHandle = IntPtr.Zero;
        }
    }
}
