using WattMeter;
using Xunit;

namespace WattMeter.Tests;

public sealed class PowerMathTests
{
    [Fact]
    public void WallPower_OnBattery_ReturnsZeroAndDischargeSystemPower()
    {
        var (wallW, isEst, sysW) = PowerCalculator.ComputeWallAndSystemPower(
            powerOnline: false,
            cpuPackageW: 12.0,
            dgpuW: null,
            batterySignedW: -18.5,
            hardwareMeterW: 25.0,
            restOfSystemW: 8.0,
            adapterEfficiency: 0.88);

        Assert.Equal(0.0, wallW);
        Assert.False(isEst);
        Assert.Equal(18.5, sysW);
    }

    [Fact]
    public void WallPower_PluggedInWithHardwareMeter_UsesHardwareMeterWithoutEstimation()
    {
        var (wallW, isEst, sysW) = PowerCalculator.ComputeWallAndSystemPower(
            powerOnline: true,
            cpuPackageW: 15.0,
            dgpuW: 25.0,
            batterySignedW: 20.0,
            hardwareMeterW: 68.0,
            restOfSystemW: 8.0,
            adapterEfficiency: 0.88);

        Assert.Equal(68.0, wallW);
        Assert.False(isEst);
        Assert.Equal(48.0, sysW);
    }

    [Fact]
    public void WallPower_PluggedInWithoutHardwareMeter_EstimatesWithoutDoubleCountingIgpu()
    {
        // CPU Package (20W, includes iGPU) + dGPU (30W) + Rest (8W) = 58W DC system
        // + Battery Charge (22W) = 80W DC total / 0.80 eff = 100W wall estimate
        var (wallW, isEst, sysW) = PowerCalculator.ComputeWallAndSystemPower(
            powerOnline: true,
            cpuPackageW: 20.0,
            dgpuW: 30.0,
            batterySignedW: 22.0,
            hardwareMeterW: 0.0,
            restOfSystemW: 8.0,
            adapterEfficiency: 0.80);

        Assert.True(isEst);
        Assert.Equal(58.0, sysW);
        Assert.NotNull(wallW);
        Assert.Equal(100.0, wallW!.Value, precision: 5);
    }

    [Fact]
    public void BatteryEta_DischargingAndCharging_ComputesExpectedDuration()
    {
        var dischargeEta = PowerCalculator.ComputeBatteryEta(
            isCharging: false,
            isDischarging: true,
            remainingWh: 45.0,
            fullWh: 60.0,
            chargeRateW: null,
            dischargeRateW: 15.0);

        Assert.Equal(TimeSpan.FromHours(3), dischargeEta);

        var chargeEta = PowerCalculator.ComputeBatteryEta(
            isCharging: true,
            isDischarging: false,
            remainingWh: 40.0,
            fullWh: 60.0,
            chargeRateW: 40.0,
            dischargeRateW: null);

        Assert.Equal(TimeSpan.FromMinutes(30), chargeEta);
    }

    [Fact]
    public void EmaSmoother_SmoothsWhenEnabledAndResetsOnNull()
    {
        var smoother = new EmaSmoother(0.5);

        Assert.Equal(10.0, smoother.Update(10.0, enabled: true));
        Assert.Equal(15.0, smoother.Update(20.0, enabled: true));
        Assert.Equal(20.0, smoother.Update(20.0, enabled: false));
        Assert.Null(smoother.Update(null, enabled: true));
        Assert.Equal(30.0, smoother.Update(30.0, enabled: true));
    }

    [Fact]
    public void MetricHistory_Maintains60SecondWindowAndSessionMinMaxAvg()
    {
        var history = new MetricHistory();
        var t0 = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);

        history.Add(t0, 10.0);
        history.Add(t0.AddSeconds(30), 20.0);
        history.Add(t0.AddSeconds(70), 30.0); // Drops t0 from 60s sparkline, keeps in session Min/Max/Avg

        Assert.Equal(2, history.Points.Count);
        Assert.Equal(10.0, history.Min);
        Assert.Equal(30.0, history.Max);
        Assert.Equal(20.0, history.Avg);

        history.ResetMinMaxAvg();
        Assert.Equal(30.0, history.Min);
        Assert.Equal(30.0, history.Max);
        Assert.Equal(30.0, history.Avg);
    }

    [Fact]
    public void Formatters_FormatTempWattsAndEta()
    {
        Assert.Equal("50°C", PowerCalculator.FormatTemp(50.0, useFahrenheit: false));
        Assert.Equal("122°F", PowerCalculator.FormatTemp(50.0, useFahrenheit: true));
        Assert.Equal("~42.5 W", PowerCalculator.FormatWatts(42.5, estimated: true));
        Assert.Equal("-14.2 W", PowerCalculator.FormatWatts(-14.2, signed: true));
        Assert.Equal("+35.0 W", PowerCalculator.FormatWatts(35.0, signed: true));
        Assert.Equal("2h 15m", PowerCalculator.FormatEta(TimeSpan.FromMinutes(135)));
    }

    [Fact]
    public void Desktop_RyzenPlusNvidia_UsesDesktopRestBaseAndEstimatesWallPower()
    {
        double rest = PowerCalculator.ResolveRestOfSystemWatts(null, hasBattery: false);
        Assert.Equal(25.0, rest);
        Assert.Equal(8.0, PowerCalculator.ResolveRestOfSystemWatts(null, hasBattery: true));

        // Ryzen CPU (65W) + NVIDIA dGPU (210W) + Desktop base (25W) = 300W DC / 0.88 = ~340.9W Wall
        var (wallW, isEst, sysW) = PowerCalculator.ComputeWallAndSystemPower(
            powerOnline: null,
            cpuPackageW: 65.0,
            dgpuW: 210.0,
            batterySignedW: null,
            hardwareMeterW: null,
            restOfSystemW: rest,
            adapterEfficiency: 0.88);

        Assert.True(isEst);
        Assert.Equal(300.0, sysW);
        Assert.NotNull(wallW);
        Assert.Equal(300.0 / 0.88, wallW!.Value, precision: 4);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4080", true)]
    [InlineData("AMD Radeon RX 7900 XTX", true)]
    [InlineData("Intel(R) Arc(TM) B580 Graphics", true)]
    [InlineData("Intel(R) Arc(TM) B390 GPU", false)]
    [InlineData("AMD Radeon(TM) Graphics", false)]
    [InlineData("AMD Radeon 780M Graphics", false)]
    [InlineData("Intel(R) UHD Graphics", false)]
    public void GpuClassifier_DistinguishesIntegratedFromDiscrete(string gpuName, bool expectedDiscrete)
    {
        Assert.Equal(expectedDiscrete, SensorMonitor.IsLikelyDiscreteGpu(gpuName));
    }

    [Fact]
    public void AcpiSentinelSanitizer_RejectsUnknownMaxUintAndOutOfRangeValues()
    {
        Assert.Null(SensorMonitor.SanitizeAcpiMilliValue(0xFFFFFFFF, 500_000));
        Assert.Null(SensorMonitor.SanitizeAcpiMilliValue(0, 500_000));
        Assert.Null(SensorMonitor.SanitizeAcpiMilliValue(900_000, 500_000));
        Assert.Equal(15.25, SensorMonitor.SanitizeAcpiMilliValue(15_250, 500_000));
    }

    [Fact]
    public void BundledPawnIoInstaller_IsEmbeddedAndMatchesSha256()
    {
        var asm = typeof(SensorMonitor).Assembly;
        using Stream? stream = asm.GetManifestResourceStream(SensorMonitor.EmbeddedPawnIoResourceName);
        Assert.NotNull(stream);

        byte[] hash = System.Security.Cryptography.SHA256.HashData(stream!);
        Assert.Equal(SensorMonitor.ExpectedPawnIoSha256, Convert.ToHexString(hash));
    }

    [Fact]
    public void IntelMsrEnergyWrapAround_ComputesCorrectWatts()
    {
        // Counter wrapped past uint.MaxValue by 1000 ticks at 1/16384 J per tick over 2.0s
        uint prev = uint.MaxValue - 500;
        uint curr = 499;
        double energyUnit = 1.0 / 16384.0;
        double watts = IntelMsrReader.ComputeWrappedEnergyWatts(prev, curr, energyUnit, 2.0);
        Assert.Equal(1000 * energyUnit / 2.0, watts, precision: 6);
    }

    [Fact]
    public void AppVersion_Reflects0132()
    {
        Assert.Equal("0.13.4", FlyoutForm.AppVersion);
    }

    [Fact]
    public void SystemBatteryState_MatchesWin32AbiLayout()
    {
        Assert.Equal(32, System.Runtime.InteropServices.Marshal.SizeOf<SensorMonitor.SYSTEM_BATTERY_STATE>());
        Assert.Equal(8, (int)System.Runtime.InteropServices.Marshal.OffsetOf<SensorMonitor.SYSTEM_BATTERY_STATE>(nameof(SensorMonitor.SYSTEM_BATTERY_STATE.MaxCapacity)));
        Assert.Equal(12, (int)System.Runtime.InteropServices.Marshal.OffsetOf<SensorMonitor.SYSTEM_BATTERY_STATE>(nameof(SensorMonitor.SYSTEM_BATTERY_STATE.RemainingCapacity)));
        Assert.Equal(16, (int)System.Runtime.InteropServices.Marshal.OffsetOf<SensorMonitor.SYSTEM_BATTERY_STATE>(nameof(SensorMonitor.SYSTEM_BATTERY_STATE.Rate)));
        Assert.Equal(20, (int)System.Runtime.InteropServices.Marshal.OffsetOf<SensorMonitor.SYSTEM_BATTERY_STATE>(nameof(SensorMonitor.SYSTEM_BATTERY_STATE.EstimatedTime)));
    }

    [Fact]
    public void StartupTaskXml_AllowsBatteryAndUnlimitedExecution()
    {
        string xml = StartupManager.BuildTaskXml(@"PC\User&Name", @"C:\Apps\WattMeter\WattMeter-slim.exe");
        var doc = System.Xml.Linq.XDocument.Parse(xml);

        Assert.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", xml);
        Assert.Contains("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>", xml);
        Assert.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", xml);
        Assert.Contains("<RunLevel>HighestAvailable</RunLevel>", xml);
        Assert.Contains("<LogonType>InteractiveToken</LogonType>", xml);
        Assert.Contains("User&amp;Name", xml);
        Assert.NotNull(doc.Root);
    }

    [Fact]
    public void FlyoutForm_RendersRepeatedlyWithActionButtonsWithoutGdiErrors()
    {
        using var form = new FlyoutForm(new AppSettings(), () => { }, () => false);
        _ = form.Handle;

        var histories = new Dictionary<string, MetricHistory>
        {
            ["cpuW"] = new(),
            ["cpuC"] = new(),
            ["igpuW"] = new(),
            ["igpuC"] = new(),
            ["dgpuW"] = new(),
            ["dgpuC"] = new(),
            ["battW"] = new(),
            ["wallW"] = new()
        };
        var t0 = DateTime.UtcNow;
        var snap = new TelemetrySnapshot
        {
            Timestamp = t0,
            IsElevated = false,
            LibreHardwareActive = false,
            CpuName = "Intel Core Ultra X7 358H",
            CpuPowerW = 14.0,
            CpuTempC = 65.0,
            HasBattery = true,
            BatteryChargePercent = 78,
            BatteryPowerW = 0.0,
            PowerOnline = true,
            WallPowerW = 22.6,
            WallPowerIsEstimated = true
        };
        histories["cpuW"].Add(t0, 14.0);
        histories["wallW"].Add(t0, 22.6);

        form.UpdateData(snap, new AppSettings(), histories);
        form.UpdateData(snap with { CpuPowerW = 16.5 }, new AppSettings(), histories);

        using var bmp = new System.Drawing.Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
        Assert.True(bmp.Width > 300);
    }

    [Fact]
    public void TrayIconRenderer_InkBoundsFillsFrameAndSupportsMultiRes()
    {
        using var bmp = new System.Drawing.Bitmap(32, 32);
        using var g = System.Drawing.Graphics.FromImage(bmp);

        var bounds = TrayIconRenderer.DrawInkCenteredText(
            g,
            "17",
            System.Drawing.Color.White,
            new System.Drawing.RectangleF(1f, 1f, 30f, 30f),
            outlineColor: System.Drawing.Color.Black,
            iconSize: 32);
        Assert.True(bounds.Height >= 20f || bounds.Width >= 24f, $"Expected ink bounds to fill tray box, got {bounds}");

        using var renderer = new TrayIconRenderer();
        var settings = new AppSettings { TransparentTrayIcon = true, HideTrayUnits = true };
        settings.SetTrayMetrics(TrayMetric.SystemWatts, TrayMetric.None);
        var snap = new TelemetrySnapshot { TotalSystemPowerW = 17.2 };
        using var icon = renderer.Render(snap, settings);
        Assert.Equal(32, icon.Width);
        Assert.Equal(32, icon.Height);

        Assert.Equal(("17", AppleTheme.TextPrimary),
            TrayIconRenderer.FormatMetric(snap, settings, TrayMetric.SystemWatts, hideUnits: true));
        Assert.Equal(("17W", AppleTheme.TextPrimary),
            TrayIconRenderer.FormatMetric(snap, settings, TrayMetric.SystemWatts, hideUnits: false));
    }

    [Fact]
    public void Settings_SupportsCustomTopBottomTrayMetricsAndLegacyPresets()
    {
        var s = new AppSettings { TrayMode = TrayDisplayMode.WallAndCpuTemp };
        Assert.Equal((TrayMetric.WallWatts, TrayMetric.CpuTemp), s.GetEffectiveTrayMetrics());

        s.SetTrayMetrics(TrayMetric.CpuWatts, TrayMetric.BatteryPercent);
        Assert.Equal((TrayMetric.CpuWatts, TrayMetric.BatteryPercent), s.GetEffectiveTrayMetrics());

        s.SetTrayPreset(TrayDisplayMode.GpuPowerAndTemp);
        Assert.Equal((TrayMetric.GpuWatts, TrayMetric.GpuTemp), s.GetEffectiveTrayMetrics());
    }

    [Fact]
    public void FlyoutDeactivateDebounce_PreventsImmediateReopenOnTrayClick()
    {
        var t0 = new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc);
        Assert.True(FlyoutForm.ShouldSuppressToggleAfterDeactivate(t0, t0.AddMilliseconds(80)));
        Assert.False(FlyoutForm.ShouldSuppressToggleAfterDeactivate(t0, t0.AddMilliseconds(400)));
    }

    [Fact]
    public void TrayIconRenderer_FitsVariousStringsAcross16And32PxFrames()
    {
        using var renderer = new TrayIconRenderer();
        foreach (string label in new[] { "24W", "125W", "-18W", "+45W", "72°", "105°" })
        {
            using var frame16 = TrayIconRenderer.RenderFrame(
                16, TrayMetric.SystemWatts, TrayMetric.CpuTemp,
                label, System.Drawing.Color.White, "72°", System.Drawing.Color.LightGreen,
                System.Drawing.Color.Gray, transparentBg: true, lightTaskbar: false);
            Assert.Equal(16, frame16.Width);

            using var frame32 = TrayIconRenderer.RenderFrame(
                32, TrayMetric.SystemWatts, TrayMetric.None,
                label, System.Drawing.Color.White, "", System.Drawing.Color.Transparent,
                System.Drawing.Color.Gray, transparentBg: true, lightTaskbar: false);
            Assert.Equal(32, frame32.Width);
        }
    }

    [Fact]
    public void FormatSensorValue_HandlesDiverseSensorTypesAndCompactTrayMode()
    {
        Assert.Equal("65°C", PowerCalculator.FormatSensorValue(65.2, "Temperature", useFahrenheit: false));
        Assert.Equal("149°", PowerCalculator.FormatSensorValue(65.0, "Temperature", useFahrenheit: true, compact: true));
        Assert.Equal("1450 RPM", PowerCalculator.FormatSensorValue(1450, "Fan", useFahrenheit: false));
        Assert.Equal("1.5k", PowerCalculator.FormatSensorValue(1500, "Fan", useFahrenheit: false, compact: true));
        Assert.Equal("4.2G", PowerCalculator.FormatSensorValue(4200, "Clock", useFahrenheit: false, compact: true));
        Assert.Equal("2.5 MB/s", PowerCalculator.FormatSensorValue(2.5 * 1024 * 1024, "Throughput", useFahrenheit: false));
        Assert.Equal("1.24 V", PowerCalculator.FormatSensorValue(1.238, "Voltage", useFahrenheit: false));
        Assert.Equal("N/A", PowerCalculator.FormatSensorValue(null, "Fan", useFahrenheit: false));
    }

    [Fact]
    public void TrayIconRenderer_FormatsCustomSensorMetric()
    {
        var snap = new TelemetrySnapshot
        {
            CustomSensors = [new CustomSensorReading("/lpc/0/fan/0", "CPU Fan", "Mainboard", "Fan", 1600)]
        };
        var settings = new AppSettings();
        settings.SetTrayMetrics(TrayMetric.Custom, TrayMetric.None, "/lpc/0/fan/0", null);

        var (text, _) = TrayIconRenderer.FormatMetric(snap, settings, TrayMetric.Custom, hideUnits: false, "/lpc/0/fan/0");
        Assert.Equal("1.6k", text);
    }

    [Fact]
    public void Settings_PinnedSensorsAreMachineScopedAndDeduplicated()
    {
        var s = new AppSettings();
        s.SetPinnedSensors([new CustomSensorConfig { Id = "/nvme/0/temperature/0", Label = "SSD Temp", HardwareType = "Storage" }]);
        s.SetTrayMetrics(TrayMetric.Custom, TrayMetric.CpuTemp, "/nvme/0/temperature/0", null);

        Assert.Single(s.GetPinnedSensors());
        Assert.Single(s.GetAllActiveCustomSensors());

        s.ActiveFlyoutTab = 1;
        s.Normalize();
        Assert.Equal(1, s.ActiveFlyoutTab);

        s.ActiveFlyoutTab = 99;
        s.Normalize();
        Assert.Equal(0, s.ActiveFlyoutTab);
    }

    [Fact]
    public void ComputeSparklineWidth_ExpandsDynamicallyWithoutOverlap()
    {
        float shortStatW = TelemetryCardRenderer.ComputeSparklineWidth(368f, 120f, 1.0f);
        float longStatW = TelemetryCardRenderer.ComputeSparklineWidth(368f, 210f, 1.0f);
        float hugeStatW = TelemetryCardRenderer.ComputeSparklineWidth(368f, 340f, 1.0f);

        Assert.True(shortStatW > longStatW);
        Assert.True(shortStatW + 120f + 14f <= 368f);
        Assert.True(longStatW + 210f + 14f <= 368f);
        Assert.Equal(72f, hugeStatW);

        // Scales proportionally on 150% DPI
        float hidpiShortW = TelemetryCardRenderer.ComputeSparklineWidth(368f * 1.5f, 120f * 1.5f, 1.5f);
        Assert.Equal(shortStatW * 1.5f, hidpiShortW, precision: 2);
    }

    [Fact]
    public void AppleTheme_EasingCurvesAndTokensMatchSpec()
    {
        Assert.Equal(0.0, AppleTheme.EaseOutBack(0.0, 0.55), precision: 5);
        Assert.Equal(1.0, AppleTheme.EaseOutBack(1.0, 0.55), precision: 5);
        Assert.True(AppleTheme.EaseOutBack(0.7, 0.55) > 1.0);

        using var empty = AppleTheme.RoundedRect(System.Drawing.RectangleF.Empty, 12f);
        using var tiny = AppleTheme.RoundedRect(new System.Drawing.RectangleF(0, 0, 4, 4), 20f);
        Assert.Equal(0, empty.PointCount);
        Assert.True(tiny.PointCount > 0);

        Assert.Equal(System.Drawing.Color.FromArgb(0x14, 0x14, 0x16), AppleTheme.BgWindow);
        Assert.Equal(System.Drawing.Color.FromArgb(0x22, 0x22, 0x26), AppleTheme.BgCard);
        Assert.Equal(System.Drawing.Color.FromArgb(0x0A, 0x84, 0xFF), AppleTheme.AccentBlue);
        Assert.Equal(System.Drawing.Color.FromArgb(0x30, 0xD1, 0x58), AppleTheme.AccentGreen);
    }

    [Fact]
    public void AppleStepper_ClampsAndStepsValue()
    {
        using var stepper = new AppleStepper { Minimum = 50, Maximum = 100, Step = 5, Value = 88 };
        Assert.Equal(88, stepper.Value);

        stepper.Value = 120;
        Assert.Equal(100, stepper.Value);

        stepper.Value = 10;
        Assert.Equal(50, stepper.Value);
    }

    [Fact]
    public void FlyoutForm_RendersAllThreeTabsWithoutGdiErrors()
    {
        using var form = new FlyoutForm(new AppSettings(), () => { }, () => false);
        _ = form.Handle;
        for (int tab = 0; tab <= 2; tab++)
        {
            form.SwitchTab(tab);
            using var bmp = new System.Drawing.Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
            Assert.Equal(form.Width, bmp.Width);
        }
    }

    [Fact]
    public void IntelIgcl_DecodeTelemetryValue_HandlesDoubleFloatAndIntegers()
    {
        Assert.Equal(64.5, IntelIgclReader.DecodeTelemetryValue(9, 0, 0, 0, 0f, 64.5));
        Assert.Equal(52.25, IntelIgclReader.DecodeTelemetryValue(8, 0, 0, 0, 52.25f, 0.0)!.Value, precision: 4);
        Assert.Equal(42u, IntelIgclReader.DecodeTelemetryValue(5, 42u, 0, 0, 0f, 0.0));
        Assert.Equal(-15.0, IntelIgclReader.DecodeTelemetryValue(4, unchecked((uint)-15), 0, 0, 0f, 0.0));
        Assert.Null(IntelIgclReader.DecodeTelemetryValue(99, 0, 0, 0, 0f, 0.0));
        Assert.Null(IntelIgclReader.DecodeTelemetryValue(9, 0, 0, 0, 0f, double.NaN));
    }

    [Fact]
    public void IntelMsr_ComputeSafeEnergyWatts_RejectsSleepGapAndUnrealisticSpike()
    {
        double unit = 1.0 / 16384.0;
        double? normal = IntelMsrReader.ComputeSafeEnergyWatts(1000, 1000 + 16384 * 20, unit, 2.0, 1000.0);
        Assert.NotNull(normal);
        Assert.Equal(10.0, normal!.Value, precision: 4);

        Assert.Null(IntelMsrReader.ComputeSafeEnergyWatts(1000, 2000, unit, 45.0, 1000.0));
        // Simulates MSR counter reset after sleep causing unsigned wrap into thousands of watts.
        Assert.Null(IntelMsrReader.ComputeSafeEnergyWatts(500_000_000, 100, unit, 2.0, 1000.0));
    }

    [Fact]
    public void PickSensor_PrefersHigherPriorityPartialMatchOverLaterLowerPriorityMatch()
    {
        var hw = new FakeHardware("Test CPU", LibreHardwareMonitor.Hardware.HardwareType.Cpu);
        hw.Sensors =
        [
            new FakeSensor(hw, "Package Power", LibreHardwareMonitor.Hardware.SensorType.Power, 18.0f, 0),
            new FakeSensor(hw, "CPU Cores Power", LibreHardwareMonitor.Hardware.SensorType.Power, 12.0f, 1)
        ];

        double? picked = SensorMonitor.PickSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Power, "CPU Package", "Package", "PPT", "CPU Cores");
        Assert.Equal(18.0, picked);

        hw.Sensors =
        [
            new FakeSensor(hw, "Package Power", LibreHardwareMonitor.Hardware.SensorType.Power, 18.0f, 0),
            new FakeSensor(hw, "PPT", LibreHardwareMonitor.Hardware.SensorType.Power, 22.0f, 1)
        ];
        Assert.Equal(22.0, SensorMonitor.PickSensor(hw, LibreHardwareMonitor.Hardware.SensorType.Power, "CPU Package", "Package", "PPT", "CPU Cores"));
    }

    [Fact]
    public void TrayIconRenderer_MissingGpuOrCustomTemp_DoesNotFallbackToBatteryPercent()
    {
        var snap = new TelemetrySnapshot
        {
            IsElevated = false,
            HasBattery = true,
            BatteryChargePercent = 85,
            CpuTempC = null,
            IgpuTempC = null,
            DgpuTempC = null,
            CustomSensors = [new CustomSensorReading("/nvme/0/temperature/0", "SSD Temp", "NVMe", "Temperature", null)]
        };
        var settings = new AppSettings();

        var (gpuText, _) = TrayIconRenderer.FormatMetric(snap, settings, TrayMetric.GpuTemp);
        var (customText, _) = TrayIconRenderer.FormatMetric(snap, settings, TrayMetric.Custom, customSensorId: "/nvme/0/temperature/0");
        var (cpuText, _) = TrayIconRenderer.FormatMetric(snap, settings, TrayMetric.CpuTemp);

        Assert.Equal("--", gpuText);
        Assert.Equal("--", customText);
        Assert.Equal("85%", cpuText);
    }

    [Fact]
    public void Settings_JsonRoundTrip_PreservesCaseInsensitiveMachineMapAndHandlesNull()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"WattMeter-SettingsTest-{Guid.NewGuid():N}");
        string path = Path.Combine(tempDir, "settings.json");
        try
        {
            var s = new AppSettings();
            s.SetPinnedSensors([new CustomSensorConfig { Id = "/ram/0/load/0", Label = "Memory Load", HardwareType = "Memory" }]);
            s.SaveTo(path);

            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp.*"));
            var loaded = AppSettings.LoadFrom(path);
            Assert.True(loaded.PinnedSensorsByMachine.ContainsKey(Environment.MachineName.ToLowerInvariant()));
            Assert.Single(loaded.GetPinnedSensors());

            File.WriteAllText(path, """{ "PinnedSensorsByMachine": null }""");
            var nullMap = AppSettings.LoadFrom(path);
            Assert.NotNull(nullMap.PinnedSensorsByMachine);
            Assert.Empty(nullMap.GetPinnedSensors());
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("Intel(R) Arc(TM) A770M Graphics", true)]
    [InlineData("Intel(R) Arc(TM) A370M Graphics", true)]
    [InlineData("Intel(R) Arc(TM) B390 GPU", false)]
    public void GpuClassifier_RecognizesMobileDiscreteIntelArcGpus(string gpuName, bool expectedDiscrete)
    {
        Assert.Equal(expectedDiscrete, SensorMonitor.IsLikelyDiscreteGpu(gpuName));
    }

    private sealed class FakeHardware(string name, LibreHardwareMonitor.Hardware.HardwareType hardwareType) : LibreHardwareMonitor.Hardware.IHardware
    {
        public LibreHardwareMonitor.Hardware.HardwareType HardwareType { get; } = hardwareType;
        public LibreHardwareMonitor.Hardware.Identifier Identifier { get; } = new("fake", "0");
        public string Name { get; set; } = name;
        public LibreHardwareMonitor.Hardware.IHardware? Parent => null;
        public IDictionary<string, string> Properties { get; } = new Dictionary<string, string>();
        public LibreHardwareMonitor.Hardware.ISensor[] Sensors { get; set; } = [];
        public LibreHardwareMonitor.Hardware.IHardware[] SubHardware { get; set; } = [];
        public event LibreHardwareMonitor.Hardware.SensorEventHandler? SensorAdded { add { } remove { } }
        public event LibreHardwareMonitor.Hardware.SensorEventHandler? SensorRemoved { add { } remove { } }
        public string GetReport() => "";
        public void Update() { }
        public void Accept(LibreHardwareMonitor.Hardware.IVisitor visitor) { }
        public void Traverse(LibreHardwareMonitor.Hardware.IVisitor visitor) { }
    }

    private sealed class FakeSensor(
        LibreHardwareMonitor.Hardware.IHardware hardware,
        string name,
        LibreHardwareMonitor.Hardware.SensorType sensorType,
        float? value,
        int index) : LibreHardwareMonitor.Hardware.ISensor
    {
        public LibreHardwareMonitor.Hardware.IControl? Control => null;
        public LibreHardwareMonitor.Hardware.IHardware Hardware { get; } = hardware;
        public LibreHardwareMonitor.Hardware.Identifier Identifier { get; } = new("fake", "0", sensorType.ToString().ToLowerInvariant(), index.ToString());
        public int Index { get; } = index;
        public bool IsDefaultHidden => false;
        public float? Max => value;
        public float? Min => value;
        public string Name { get; set; } = name;
        public IReadOnlyList<LibreHardwareMonitor.Hardware.IParameter> Parameters => [];
        public LibreHardwareMonitor.Hardware.SensorType SensorType { get; } = sensorType;
        public float? Value => value;
        public IEnumerable<LibreHardwareMonitor.Hardware.SensorValue> Values => [];
        public TimeSpan ValuesTimeWindow { get; set; } = TimeSpan.Zero;
        public void ClearValues() { }
        public void ResetMax() { }
        public void ResetMin() { }
        public void Accept(LibreHardwareMonitor.Hardware.IVisitor visitor) { }
        public void Traverse(LibreHardwareMonitor.Hardware.IVisitor visitor) { }
    }

    [Fact]
    public void SparklineScrub_FindNearestSparkPoint_ReturnsExactPointAndAge()
    {
        var t0 = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
        var pts = new List<(DateTime Time, double Value)>
        {
            (t0, 10.0),
            (t0.AddSeconds(30), 25.0),
            (t0.AddSeconds(60), 40.0)
        };

        var start = TelemetryCardRenderer.FindNearestSparkPoint(pts, 0f);
        var mid = TelemetryCardRenderer.FindNearestSparkPoint(pts, 0.5f);
        var end = TelemetryCardRenderer.FindNearestSparkPoint(pts, 1f);

        Assert.NotNull(start);
        Assert.Equal(10.0, start!.Value.Value);
        Assert.Equal(60.0, start.Value.AgeSeconds, precision: 2);

        Assert.NotNull(mid);
        Assert.Equal(25.0, mid!.Value.Value);
        Assert.Equal(30.0, mid.Value.AgeSeconds, precision: 2);

        Assert.NotNull(end);
        Assert.Equal(40.0, end!.Value.Value);
        Assert.Equal(0.0, end.Value.AgeSeconds, precision: 2);
    }

    [Fact]
    public void TrayIconRenderer_CondensedFontAndMicroBar_RendersAcrossSizesWithoutErrors()
    {
        using var renderer = new TrayIconRenderer();
        var settings = new AppSettings
        {
            TransparentTrayIcon = true,
            CondensedTrayFont = true,
            ShowTrayMicroBar = true
        };
        settings.SetTrayMetrics(TrayMetric.SystemWatts, TrayMetric.None);

        var snap = new TelemetrySnapshot
        {
            TotalSystemPowerW = 145.0,
            CpuTempC = 76.0,
            HasBattery = true,
            BatteryChargePercent = 82
        };

        Assert.True(renderer.TryCreateRenderKey(snap, settings, out var key));
        byte[] icoBytes = TrayIconRenderer.BuildMultiSizeIconBytes(key);
        Assert.True(icoBytes.Length > 100);
        using var icon = renderer.CommitIconBytes(key, icoBytes, out var prev);
        Assert.Null(prev);
        Assert.Equal(32, icon.Width);
        Assert.False(renderer.TryCreateRenderKey(snap, settings, out _));

        using var preview = TrayIconRenderer.RenderPreviewBitmap(snap, settings, 40, lightTaskbar: false);
        Assert.Equal(40, preview.Width);
    }

    [Fact]
    public void Settings_DeferredSaveAndNewTrayFlags_PersistAndFlushCleanly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"WattMeter-DeferredTest-{Guid.NewGuid():N}");
        string path = Path.Combine(tempDir, "settings.json");
        try
        {
            var s = new AppSettings
            {
                CondensedTrayFont = true,
                ShowTrayMicroBar = true
            };
            s.SaveDeferredTo(path);
            AppSettings.FlushPendingSaves();

            Assert.True(File.Exists(path));
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp.*"));

            var loaded = AppSettings.LoadFrom(path);
            Assert.True(loaded.CondensedTrayFont);
            Assert.True(loaded.ShowTrayMicroBar);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AppleTheme_EaseOutCubicAndFlyoutHeroRender_SucceedsWithoutGdiErrors()
    {
        Assert.Equal(0.0, AppleTheme.EaseOutCubic(0.0), precision: 5);
        Assert.Equal(1.0, AppleTheme.EaseOutCubic(1.0), precision: 5);
        Assert.True(AppleTheme.EaseOutCubic(0.5) > 0.5);

        var settings = new AppSettings();
        settings.SetPinnedSensors([new CustomSensorConfig { Id = "/ram/0/load/0", Label = "RAM Load", HardwareName = "Memory", SensorType = "Load" }]);

        using var form = new FlyoutForm(settings, () => { }, () => false);
        _ = form.Handle;

        var t0 = DateTime.UtcNow;
        var histories = new Dictionary<string, MetricHistory>
        {
            ["cpuW"] = new(),
            ["cpuC"] = new(),
            ["igpuW"] = new(),
            ["igpuC"] = new(),
            ["dgpuW"] = new(),
            ["dgpuC"] = new(),
            ["battW"] = new(),
            ["wallW"] = new(),
            ["sysW"] = new(),
            ["custom:/ram/0/load/0"] = new()
        };
        histories["wallW"].Add(t0.AddSeconds(-20), 28.0);
        histories["wallW"].Add(t0, 34.5);
        histories["cpuW"].Add(t0.AddSeconds(-20), 16.0);
        histories["cpuW"].Add(t0, 19.2);
        histories["custom:/ram/0/load/0"].Add(t0, 52.0);

        var snap = new TelemetrySnapshot
        {
            Timestamp = t0,
            IsElevated = true,
            LibreHardwareActive = true,
            CpuName = "Test CPU",
            CpuPowerW = 19.2,
            CpuTempC = 68.0,
            HasBattery = true,
            BatteryChargePercent = 90,
            BatteryPowerW = 5.0,
            PowerOnline = true,
            WallPowerW = 34.5,
            WallPowerIsEstimated = true,
            TotalSystemPowerW = 27.2,
            CustomSensors = [new CustomSensorReading("/ram/0/load/0", "RAM Load", "Memory", "Load", 52.0)]
        };

        form.UpdateData(snap, settings, histories);
        for (int tab = 0; tab <= 2; tab++)
        {
            form.SwitchTab(tab);
            using var bmp = new System.Drawing.Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
            Assert.Equal(form.Width, bmp.Width);
        }
    }

    [Fact]
    public void SettingsPanel_UsesClipChildrenOpaqueCardChildrenAndScrollsCleanly()
    {
        const int WS_CLIPCHILDREN = 0x02000000;
        var cpProp = typeof(System.Windows.Forms.Control).GetProperty(
            "CreateParams",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var wheelMethod = typeof(System.Windows.Forms.Control).GetMethod(
            "OnMouseWheel",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        using var settingsPanel = new SettingsPanel(new AppSettings(), false, () => { }, () => { }, () => false, _ => { })
        {
            Size = new System.Drawing.Size(394, 400)
        };
        using var pickerPanel = new SensorPickerPanel(new AppSettings(), () => [], () => { })
        {
            Size = new System.Drawing.Size(394, 400)
        };

        _ = settingsPanel.Handle;
        _ = pickerPanel.Handle;

        var settingsCp = (System.Windows.Forms.CreateParams)cpProp.GetValue(settingsPanel)!;
        var pickerCp = (System.Windows.Forms.CreateParams)cpProp.GetValue(pickerPanel)!;
        Assert.True((settingsCp.Style & WS_CLIPCHILDREN) != 0);
        Assert.True((pickerCp.Style & WS_CLIPCHILDREN) != 0);

        Assert.NotEmpty(settingsPanel.Controls);
        foreach (System.Windows.Forms.Control child in settingsPanel.Controls)
            Assert.Equal(AppleTheme.BgCard, child.BackColor);

        int[] deltas = [-240, 240, -480, 480];
        foreach (int delta in deltas)
        {
            wheelMethod.Invoke(settingsPanel, [new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.None, 0, 100, 100, delta)]);
            using var bmp = new System.Drawing.Bitmap(settingsPanel.Width, settingsPanel.Height);
            settingsPanel.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, settingsPanel.Width, settingsPanel.Height));
            Assert.Equal(settingsPanel.Width, bmp.Width);
        }
    }

    [Fact]
    public void AppleToggleSwitch_DisablesDoubleClickAndTogglesRapidly()
    {
        var getStyleMethod = typeof(System.Windows.Forms.Control).GetMethod(
            "GetStyle",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var downMethod = typeof(System.Windows.Forms.Control).GetMethod(
            "OnMouseDown",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var upMethod = typeof(System.Windows.Forms.Control).GetMethod(
            "OnMouseUp",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        System.Windows.Forms.Control[] controls =
        [
            new AppleToggleSwitch { Size = new System.Drawing.Size(42, 24) },
            new AppleButton(),
            new AppleSegmentedControl(),
            new AppleStepper(),
            new AppleDropdown()
        ];

        try
        {
            foreach (var c in controls)
            {
                bool dblClick = (bool)getStyleMethod.Invoke(c, [System.Windows.Forms.ControlStyles.StandardDoubleClick])!;
                Assert.False(dblClick, $"{c.GetType().Name} should disable StandardDoubleClick");
            }

            var toggle = (AppleToggleSwitch)controls[0];
            var clickArgs = new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 1, 20, 12, 0);
            bool[] expected = [true, false, true, false];
            foreach (bool exp in expected)
            {
                downMethod.Invoke(toggle, [clickArgs]);
                upMethod.Invoke(toggle, [clickArgs]);
                Assert.Equal(exp, toggle.Checked);
            }
        }
        finally
        {
            foreach (var c in controls) c.Dispose();
        }

        var snap = new TelemetrySnapshot { CpuPowerW = 145.0, CpuTempC = 72.0, TotalSystemPowerW = 185.0 };
        var normalSettings = new AppSettings { CondensedTrayFont = false };
        var narrowSettings = new AppSettings { CondensedTrayFont = true };
        using var normalBmp = TrayIconRenderer.RenderPreviewBitmap(snap, normalSettings, 40, lightTaskbar: false);
        using var narrowBmp = TrayIconRenderer.RenderPreviewBitmap(snap, narrowSettings, 40, lightTaskbar: false);
        Assert.Equal(40, normalBmp.Width);
        Assert.Equal(40, narrowBmp.Width);
    }

    [Fact]
    public void AppleTheme_CreateToolTip_ConfiguresShortAutoPopAndDisposesCleanly()
    {
        using var tip = AppleTheme.CreateToolTip(3000);
        Assert.Equal(3000, tip.AutoPopDelay);
        Assert.Equal(450, tip.InitialDelay);
        Assert.Equal(200, tip.ReshowDelay);

        using var settingsPanel = new SettingsPanel(new AppSettings(), false, () => { }, () => { }, () => false, _ => { })
        {
            Size = new System.Drawing.Size(394, 400)
        };
        _ = settingsPanel.Handle;
        settingsPanel.HideTooltips();
    }

    [Fact]
    public void TelemetryCardRenderer_DrawMetricRow_AnimatesTopRightRemoveButtonWithoutErrors()
    {
        using var bmp = new System.Drawing.Bitmap(396, 100);
        using var g = System.Drawing.Graphics.FromImage(bmp);

        TelemetryCardRenderer.DrawMetricRow(
            g, 1f, 396, 10f, 76f, false,
            "RAM Load", "Memory · Data", "25.9 GB", null, AppleTheme.AccentBlue,
            null, AppleTheme.AccentBlue, null, null,
            out _, out var restRemoveRect, removeProgress: 0f, removeHovered: false);
        Assert.True(restRemoveRect.IsEmpty);

        TelemetryCardRenderer.DrawMetricRow(
            g, 1f, 396, 10f, 76f, true,
            "RAM Load", "Memory · Data", "25.9 GB", null, AppleTheme.AccentBlue,
            null, AppleTheme.AccentBlue, null, null,
            out _, out var midRemoveRect, removeProgress: 0.5f, removeHovered: false);
        Assert.False(midRemoveRect.IsEmpty);
        Assert.True(midRemoveRect.Top < 20f);

        TelemetryCardRenderer.DrawMetricRow(
            g, 1f, 396, 10f, 76f, true,
            "RAM Load", "Memory · Data", "25.9 GB", null, AppleTheme.AccentBlue,
            null, AppleTheme.AccentBlue, null, null,
            out _, out var fullRemoveRect, removeProgress: 1f, removeHovered: true);
        Assert.False(fullRemoveRect.IsEmpty);
        Assert.True(fullRemoveRect.Right <= 396 - 26 + 1);
        Assert.True(fullRemoveRect.Top < 20f);
    }
}
