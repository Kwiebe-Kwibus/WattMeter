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
}
