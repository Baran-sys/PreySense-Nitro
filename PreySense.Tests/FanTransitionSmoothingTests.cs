using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using PreySense.Core.Services;
using PreySense.Frontend.ViewModels;
using PreySense.Gpu;
using PreySense.Mode;

namespace PreySense.Tests;

[TestClass]
public class FanTransitionSmoothingTests
{
    private sealed class FakeTransitionHardware : IHardwareService
    {
        public List<string> Calls { get; } = new();
        public ThermalLimits Limits { get; set; } = new(92, 87);
        public byte CurrentPowerMode { get; set; } = 0x04;

        public event EventHandler<byte>? PowerModeChanged { add { } remove { } }

        public ThermalLimits GetThermalLimits() => Limits;
        public bool IsDustDefenderSupported() => false;
        public bool IsDustDefenderRunning() => false;
        public void InvalidateFanTargets() => Calls.Add("invalidate");

        public bool SetFanMode(byte cpuMode, byte gpuMode)
        {
            Calls.Add($"mode:{cpuMode}");
            return true;
        }

        public bool SetFanSpeeds(byte cpuPercentage, byte gpuPercentage)
        {
            Calls.Add($"speed:{cpuPercentage}/{gpuPercentage}");
            return true;
        }

        public bool SetPowerMode(byte mode)
        {
            CurrentPowerMode = mode;
            return true;
        }

        public bool TryGetPowerMode(out byte mode)
        {
            mode = CurrentPowerMode;
            return true;
        }

        public PowerSourceKind GetPowerSource() => PowerSourceKind.Ac;
        public int GetBatteryChargeLimit() => 1;
        public bool SetBatteryChargeLimit(int limitMode) => true;
        public int? GetGpuMuxMode() => 1;
        public bool SetGpuMuxMode(int muxMode) => true;
        public bool IsBiosDiscreteGpuActive => false;
        public bool IsDdsAvailable => false;
        public bool IsDdsSupported() => false;
        public DdsStatus? GetDdsStatus() => null;
        public bool HasDdsBlockers() => false;
        public (bool Success, string Message) SetDdsMode(DdsDisplayMode mode) => (false, "");
        public (bool Success, string Message) RestartDiscreteGpu() => (false, "");
        public void SetRgbStatic(byte zone, Color color) { }
        public void SetRgbAllZones(Color z1, Color z2, Color z3, Color z4) { }
        public void SetRgbAllZones(Color z1, Color z2, Color z3, Color z4, byte brightness) { }
        public void SetRgbHardwareEffect(int mode, byte r, byte g, byte b, byte brightness, byte speed, byte direction) { }
        public void SetRgbBrightness(byte brightness) { }
        public int? GetKeyboardBrightness() => 100;
        public void SetCoverLogoLighting(int mode, Color color, byte brightness, byte speed, bool enabled = true) { }
        public bool GetLcdOverdrive() => false;
        public bool SetLcdOverdrive(bool enable) => true;
        public bool GetBootSound() => false;
        public void SetBootSound(bool enable) { }
        public bool GetKbdBacklightTimeout() => false;
        public void SetKbdBacklightTimeout(bool enable) { }
        public void SetKbdBacklightTimeoutSeconds(int seconds) { }
        public int GetUsbChargingLevel() => 0;
        public void SetUsbChargingLevel(int percent) { }
        public bool GetBlueLightShield() => false;
        public int GetBlueLightShieldMode() => 0;
        public void SetBlueLightShield(bool enable) { }
        public void SetBlueLightShield(int mode) { }
        public int GetDisplayRefreshRate() => 165;
        public bool SetDisplayRefreshRate(int hz) => true;
        public List<int> GetSupportedRefreshRates() => [60, 165];
        public List<GpuProcessInfo> GetActiveGpuProcesses() => [];
        public bool KillProcess(uint pid) => false;
    }

    private static MainViewModel CreateVm(FakeTransitionHardware hw, Func<long> tickProvider, Func<DateTime> utcProvider)
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        SetField(vm, "_hw", hw);
        SetField(vm, "_fanControlGate", new object());
        SetField(vm, "_fanFollower", new FanCurveFollower());
        SetField(vm, "_resumeReapplyGate", new object());
        SetField(vm, "_activePowerMode", (byte)0x04);
        vm.FanWriteBackoffMs = [0, 0, 0];
        vm.FanTickMs = tickProvider;
        vm.FanUtcNow = utcProvider;
        vm.FanCalibrationProvider = () => null;
        typeof(MainViewModel).GetMethod("ResetFanFollower", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, null);
        return vm;
    }

    private static void SetField(object target, string field, object? value) =>
        target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);

    private static void InvokeProcess(MainViewModel vm, HardwareTelemetry telemetry)
    {
        typeof(MainViewModel)
            .GetMethod("ProcessFanCurves", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(vm, [telemetry]);
    }

    private static void SetRunningProfile(MainViewModel vm, FanCurveProfile profile, byte mode = 0x04)
    {
        SetField(vm, "_runningFanProfile", profile);
        SetField(vm, "_runningFanProfileMode", mode);
    }

    private static HardwareTelemetry MakeTelemetry(int cpuTemp, int gpuTemp, int cpuRpm, int gpuRpm) =>
        new(cpuTemp, gpuTemp, cpuRpm, gpuRpm, 6400, 6400, 100f, true, 0);

    private static FanCurveProfile CreateCurveProfile(FanControlMode controlMode, int rampUp = 3, int rampDown = 4) => new()
    {
        ControlMode = controlMode,
        RampUpSeconds = rampUp,
        RampDownSeconds = rampDown,
        CooldownDwellSeconds = 3,
        HysteresisCelsius = 2,
        MinRpmFloor = 1800,
        UseEcAutoBelowMin = true,
        CpuPoints =
        [
            new(55, 0),
            new(65, 2500),
            new(75, 3800),
            new(85, 5000)
        ],
        GpuPoints =
        [
            new(50, 0),
            new(65, 2500),
            new(80, 5000)
        ]
    };

    [TestMethod]
    public void FirstSampleFromAuto_2500To5000Rpm_SeedsFromMeasuredRpmAndRampsSmoothly()
    {
        var follower = new FanCurveFollower();
        var profile = CreateCurveProfile(FanControlMode.Custom, rampUp: 3, rampDown: 4);

        follower.EvaluateClosedLoop(85, 50, 2500, 2500, profile, calibration: null, nowMs: 1000, thermalLimits: new ThermalLimits(92, 87));
        double firstTarget = follower.LastTargetCpuRpm;
        Assert.IsLessThanOrEqualTo(3100.0, firstTarget, $"Expected bumpless seed + <=600 RPM step, got {firstTarget:F0} RPM");

        double prev = firstTarget;
        for (int s = 2; s <= 7; s++)
        {
            follower.EvaluateClosedLoop(85, 50, (int)prev, 2500, profile, calibration: null, nowMs: s * 1000L, thermalLimits: new ThermalLimits(92, 87));
            double delta = follower.LastTargetCpuRpm - prev;
            Assert.IsLessThanOrEqualTo(600.01, delta, $"Tick {s}s jump {delta:F1} RPM exceeded 600 RPM/s");
            prev = follower.LastTargetCpuRpm;
        }
        Assert.AreEqual(5000.0, prev, 50.0);
    }

    [TestMethod]
    public void HardOverride_AtCpuLimit92_DoesNotTriggerAt82C_AndRampsControlledAt88C()
    {
        Assert.AreEqual(87, AntiThrottlePolicy.ComputeHardOverrideCpuTemp(92));

        var follower = new FanCurveFollower();
        var profile = CreateCurveProfile(FanControlMode.Custom, rampUp: 3, rampDown: 4);

        follower.EvaluateClosedLoop(65, 50, 2500, 2500, profile, calibration: null, nowMs: 1000, thermalLimits: new ThermalLimits(92, 87));
        follower.EvaluateClosedLoop(82, 50, 2500, 2500, profile, calibration: null, nowMs: 2000, thermalLimits: new ThermalLimits(92, 87));
        Assert.IsLessThanOrEqualTo(3150.0, follower.LastTargetCpuRpm);

        double before = follower.LastTargetCpuRpm;
        follower.EvaluateClosedLoop(88, 50, (int)before, 2500, profile, calibration: null, nowMs: 3000, thermalLimits: new ThermalLimits(92, 87));
        double step = follower.LastTargetCpuRpm - before;
        Assert.IsLessThanOrEqualTo(1200.01, step);
        Assert.IsLessThan(4800.0, follower.LastTargetCpuRpm);
    }

    [TestMethod]
    public void UncalibratedEcAutoExit_KickZoneSpike_BumpsRuntimeMinDuty()
    {
        var follower = new FanCurveFollower();
        var profile = CreateCurveProfile(FanControlMode.Custom, rampUp: 3, rampDown: 4);

        var (d0, _, _) = follower.EvaluateClosedLoop(50, 45, 2400, 2400, profile, calibration: null, nowMs: 1000);
        Assert.AreEqual(0, d0);

        // Sustained 66C ticks to confirm median-3 and pass AutoExitStreak == 2
        follower.EvaluateClosedLoop(66, 45, 2400, 2400, profile, calibration: null, nowMs: 2000);
        follower.EvaluateClosedLoop(66, 45, 2400, 2400, profile, calibration: null, nowMs: 3000);
        var (dExit, _, _) = follower.EvaluateClosedLoop(66, 45, 2400, 2400, profile, calibration: null, nowMs: 4000);
        Assert.IsGreaterThan(0, dExit);
        Assert.IsLessThanOrEqualTo(14, dExit);

        var (dRecovered, _, _) = follower.EvaluateClosedLoop(66, 45, 4900, 2400, profile, calibration: null, nowMs: 5000);
        Assert.IsTrue(follower.SlopeInversionTriggered);
        Assert.IsGreaterThanOrEqualTo(12, follower.RuntimeMinCpuDuty);
        Assert.IsGreaterThanOrEqualTo(follower.RuntimeMinCpuDuty, dRecovered);
    }

    [TestMethod]
    public void CustomToAuto_SoftRelease_RampsDownBeforeSendingMode0()
    {
        var hw = new FakeTransitionHardware();
        long tickMs = 1000;
        DateTime utc = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var vm = CreateVm(hw, () => tickMs, () => utc);

        SetRunningProfile(vm, CreateCurveProfile(FanControlMode.Custom, rampUp: 2, rampDown: 4));
        InvokeProcess(vm, MakeTelemetry(85, 70, 5000, 4800));
        Assert.IsTrue(hw.Calls.Exists(c => c.StartsWith("speed:")));
        hw.Calls.Clear();

        SetRunningProfile(vm, CreateCurveProfile(FanControlMode.Auto, rampUp: 2, rampDown: 4));
        tickMs += 1000;
        utc = utc.AddSeconds(1);
        InvokeProcess(vm, MakeTelemetry(55, 45, 4900, 4700));

        Assert.DoesNotContain("mode:0", hw.Calls, "Expected soft-release ramp before SetFanMode(0, 0).");
        Assert.IsTrue(hw.Calls.Exists(c => c.StartsWith("speed:")));

        for (int i = 0; i < 8; i++)
        {
            tickMs += 1000;
            utc = utc.AddSeconds(1);
            InvokeProcess(vm, MakeTelemetry(55, 45, 2500, 2500));
            if (hw.Calls.Contains("mode:0"))
                break;
        }

        Assert.Contains("mode:0", hw.Calls, "Expected SetFanMode(0, 0) once fans ramped down.");
    }

    [TestMethod]
    public void AutoToMax_SoftRamp_ClimbsBeforeSendingMode1()
    {
        var hw = new FakeTransitionHardware();
        long tickMs = 1000;
        DateTime utc = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var vm = CreateVm(hw, () => tickMs, () => utc);

        SetRunningProfile(vm, CreateCurveProfile(FanControlMode.Auto, rampUp: 3, rampDown: 4));
        InvokeProcess(vm, MakeTelemetry(50, 42, 2400, 2400));
        hw.Calls.Clear();

        SetRunningProfile(vm, CreateCurveProfile(FanControlMode.Max, rampUp: 3, rampDown: 4));
        tickMs += 1000;
        utc = utc.AddSeconds(1);
        InvokeProcess(vm, MakeTelemetry(50, 42, 2400, 2400));

        Assert.DoesNotContain("mode:1", hw.Calls, "Expected soft-ramp before SetFanMode(1, 1).");
        Assert.IsTrue(hw.Calls.Exists(c => c.StartsWith("speed:")));

        for (int i = 0; i < 8; i++)
        {
            tickMs += 1000;
            utc = utc.AddSeconds(1);
            InvokeProcess(vm, MakeTelemetry(50, 42, 6200, 6200));
            if (hw.Calls.Contains("mode:1"))
                break;
        }

        Assert.Contains("mode:1", hw.Calls, "Expected SetFanMode(1, 1) after soft-ramp completion.");
    }

    [TestMethod]
    public void AutoMode_SmartBoostAntiThrottle_RampsSmoothlyOnSpikeAndCooldown()
    {
        var hw = new FakeTransitionHardware();
        long tickMs = 1000;
        DateTime utc = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var vm = CreateVm(hw, () => tickMs, () => utc);

        var sb = new SmartBoostController(_ => { }, () => tickMs) { IsEnabled = true };
        SetField(vm, "_smartBoost", sb);

        SetRunningProfile(vm, CreateCurveProfile(FanControlMode.Auto, rampUp: 3, rampDown: 4));
        InvokeProcess(vm, MakeTelemetry(55, 45, 2400, 2400));
        Assert.AreEqual("mode:0", hw.Calls[^1]);
        hw.Calls.Clear();

        // Sudden spike to 85C (with CpuLimit = 92C): EMA filters 1s blip; sustained 85C engages smoothly without jumping to 100%.
        for (int i = 0; i < 3; i++)
        {
            tickMs += 1000;
            utc = utc.AddSeconds(1);
            InvokeProcess(vm, MakeTelemetry(85, 45, 2400, 2400));
        }
        Assert.IsNotNull(vm.AppliedCpuFanPercent);
        Assert.IsLessThan(50, vm.AppliedCpuFanPercent!.Value, $"Expected smooth initial ramp, got {vm.AppliedCpuFanPercent}%");

        // Cool back down to 55C: holds during CooldownDwell and ramps down before returning to mode:0.
        for (int i = 0; i < 12; i++)
        {
            tickMs += 1000;
            utc = utc.AddSeconds(1);
            InvokeProcess(vm, MakeTelemetry(55, 45, 2500, 2400));
            if (hw.Calls.Contains("mode:0"))
                break;
        }
        Assert.Contains("mode:0", hw.Calls, "Expected smooth return to EC Auto after Anti-Throttle cooldown.");
    }
}
