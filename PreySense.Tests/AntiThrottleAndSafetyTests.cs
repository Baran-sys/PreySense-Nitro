using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using PreySense.Core.Services;
using PreySense.Frontend.ViewModels;
using PreySense.Gpu;
using PreySense.Mode;

namespace PreySense.Tests;

[TestClass]
public class AntiThrottleAndSafetyTests
{
    private sealed class FakeFanHardware : IHardwareService
    {
        public List<string> Calls { get; } = new();
        public ThermalLimits Limits { get; set; } = ThermalLimits.Default;
        public bool DustDefenderSupportedFlag { get; set; }
        public bool DustDefenderRunningFlag { get; set; }
        public byte CurrentPowerMode { get; set; } = 0x01;

        public event EventHandler<byte>? PowerModeChanged { add { } remove { } }

        public ThermalLimits GetThermalLimits() => Limits;
        public bool IsDustDefenderSupported() => DustDefenderSupportedFlag;
        public bool IsDustDefenderRunning() => DustDefenderRunningFlag;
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
            Calls.Add($"power:0x{mode:X2}");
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

    private static MainViewModel CreateVm(FakeFanHardware hardware)
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        SetField(vm, "_hw", hardware);
        SetField(vm, "_dispatcher", System.Windows.Threading.Dispatcher.CurrentDispatcher);
        SetField(vm, "_fanControlGate", new object());
        SetField(vm, "_fanFollower", new FanCurveFollower());
        SetField(vm, "_resumeReapplyGate", new object());
        SetField(vm, "_activePowerMode", (byte)0x01);
        vm.FanWriteBackoffMs = [0, 0, 0];
        return vm;
    }

    private static void SetField(object target, string field, object? value) =>
        target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);

    private static void InvokeNonPublic(MainViewModel vm, string method, params object[] args) =>
        typeof(MainViewModel).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, args);

    [TestMethod]
    public void AntiThrottlePolicy_ComputesCpuAndGpuBoostFractionsAcrossTccLimits()
    {
        // Standard Intel 100C limit: window 88..94C
        Assert.AreEqual(0.0, AntiThrottlePolicy.ComputeCpuBoostFraction(88, 100), 1e-6);
        Assert.AreEqual(0.5, AntiThrottlePolicy.ComputeCpuBoostFraction(91, 100), 1e-6);
        Assert.AreEqual(1.0, AntiThrottlePolicy.ComputeCpuBoostFraction(94, 100), 1e-6);

        // With 8C TCC offset (92C limit): window shifts to 80..86C
        Assert.AreEqual(0.0, AntiThrottlePolicy.ComputeCpuBoostFraction(80, 92), 1e-6);
        Assert.AreEqual(0.5, AntiThrottlePolicy.ComputeCpuBoostFraction(83, 92), 1e-6);
        Assert.AreEqual(1.0, AntiThrottlePolicy.ComputeCpuBoostFraction(86, 92), 1e-6);
        Assert.AreEqual(4100, AntiThrottlePolicy.ComputeCpuTargetRpmFloor(83, 92, 1800, 6400));

        // GPU 87C limit: window 81..87C
        Assert.AreEqual(0.0, AntiThrottlePolicy.ComputeGpuBoostFraction(81, 87), 1e-6);
        Assert.AreEqual(0.5, AntiThrottlePolicy.ComputeGpuBoostFraction(84, 87), 1e-6);
        Assert.AreEqual(1.0, AntiThrottlePolicy.ComputeGpuBoostFraction(87, 87), 1e-6);
        Assert.AreEqual(0, AntiThrottlePolicy.ComputeGpuTargetRpmFloor(0, 87, 1800, 6400));
    }

    [TestMethod]
    public void IntelCpuTemperature_DecodesTjMaxMinusTccOffset()
    {
        // TjMax = 100 (0x64 << 16), TCC offset = 8 (0x08 << 24) => limit = 92C
        ulong msrTarget = (100UL << 16) | (8UL << 24);
        Assert.AreEqual(92, IntelCpuTemperature.DecodeThrottleLimitCelsius(msrTarget));

        // TjMax = 105, TCC offset = 0 => limit = 105C
        ulong noOffset = 105UL << 16;
        Assert.AreEqual(105, IntelCpuTemperature.DecodeThrottleLimitCelsius(noOffset));

        // Implausible TjMax => null
        Assert.IsNull(IntelCpuTemperature.DecodeThrottleLimitCelsius(20UL << 16));
    }

    [TestMethod]
    public void SmartBoostController_ShiftsThresholdsWithLiveCpuLimit()
    {
        long nowMs = 1000;
        var applied = new List<int>();
        var sb = new SmartBoostController(m => applied.Add(m), () => nowMs);
        sb.SetBaseMode(2); // Aggressive

        // At 100C limit, soft=93C, moderate=96C, emergency=98C: 84C should NOT cut boost yet.
        sb.ProcessTelemetry(84, nowMs, cpuThrottleLimitC: 100);
        Assert.AreEqual(0, sb.CurrentTier);
        Assert.AreEqual(100, sb.ActiveCpuThrottleLimitCelsius);

        // At 92C limit (8C TCC offset), soft=85C, moderate=88C, emergency=90C
        nowMs += 1000;
        sb.ProcessTelemetry(85, nowMs, cpuThrottleLimitC: 92);
        Assert.AreEqual(1, sb.CurrentTier);

        nowMs += 1000;
        sb.ProcessTelemetry(90, nowMs, cpuThrottleLimitC: 92);
        Assert.AreEqual(3, sb.CurrentTier);
        Assert.AreEqual(0, applied[^1]);
    }

    [TestMethod]
    public void FanCurveFollower_CooldownDwellHoldsSpeedAndHardOverrideBypassesDwell()
    {
        var follower = new FanCurveFollower();
        var profile = new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 0,
            RampDownSeconds = 2,
            CooldownDwellSeconds = 3,
            HysteresisCelsius = 0,
            MinRpmFloor = 1800,
            UseEcAutoBelowMin = false,
            CpuPoints = [new(40, 1800), new(60, 2600), new(85, 5200), new(95, 6400)],
            GpuPoints = [new(40, 1800), new(85, 5200)]
        };

        // Start hot at 85C => target ~5200 RPM
        follower.EvaluateClosedLoop(85, 40, 5200, 1800, profile, nowMs: 1000);
        double hotTarget = follower.LastTargetCpuRpm;
        Assert.IsGreaterThan(4800.0, hotTarget);

        // Drop to 50C: during 3s dwell (t=2000, 3000, 4000), target RPM must hold steady
        follower.EvaluateClosedLoop(50, 40, (int)hotTarget, 1800, profile, nowMs: 2000);
        Assert.AreEqual(hotTarget, follower.LastTargetCpuRpm, 1.0);

        follower.EvaluateClosedLoop(50, 40, (int)hotTarget, 1800, profile, nowMs: 4000);
        Assert.AreEqual(hotTarget, follower.LastTargetCpuRpm, 1.0);

        // After 3s dwell expires (t=5500), target RPM starts ramping down
        follower.EvaluateClosedLoop(50, 40, (int)hotTarget, 1800, profile, nowMs: 5500);
        Assert.IsLessThan(hotTarget, follower.LastTargetCpuRpm);

        // Hard Thermal Override at >=93C (with 100C limit) bypasses ramp/EMA immediately
        follower.EvaluateClosedLoop(94, 40, 2500, 1800, profile, nowMs: 6500, thermalLimits: new ThermalLimits(100, 87));
        Assert.IsGreaterThan(5500.0, follower.LastTargetCpuRpm);
    }

    [TestMethod]
    public void FanCurveProfile_PreservesDefaultsAndCooldownDwellRoundTrip()
    {
        var def = FanCurveProfile.CreateDefault(1);
        Assert.AreEqual(2, def.RampUpSeconds);
        Assert.AreEqual(4, def.RampDownSeconds);
        Assert.AreEqual(3, def.CooldownDwellSeconds);

        def.CooldownDwellSeconds = 15; // should clamp to 10
        FanCurveStorage.Save(1, def);
        var loaded = FanCurveStorage.Load(1);
        Assert.AreEqual(10, loaded.CooldownDwellSeconds);
        Assert.AreEqual(2, loaded.RampUpSeconds);
        Assert.AreEqual(4, loaded.RampDownSeconds);
    }

    [TestMethod]
    public void SensorLossFailsafe_ReleasesToAutoAfterThreeMissesAndRecovers()
    {
        var hw = new FakeFanHardware();
        var vm = CreateVm(hw);
        string? raisedNotice = null;
        vm.FanNoticeRaised += (_, msg) => raisedNotice = msg;

        InvokeNonPublic(vm, "ResetFanFollower");
        SetField(vm, "_runningFanProfileMode", (byte)1);
        SetField(vm, "_runningFanProfile", new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 0,
            RampDownSeconds = 0,
            CpuPoints = [new(40, 2000), new(80, 5000)],
            GpuPoints = [new(40, 2000), new(80, 5000)]
        });

        var valid = new HardwareTelemetry(70, 50, 3500, 2500, 6400, 6400, 100f, true, 0);
        InvokeNonPublic(vm, "ProcessFanCurves", valid);
        Assert.IsFalse(vm.IsSensorLossFailsafeActive);

        var missing = valid with { CpuTemp = -1, GpuTemp = -1 };
        InvokeNonPublic(vm, "ProcessFanCurves", missing);
        InvokeNonPublic(vm, "ProcessFanCurves", missing);
        Assert.IsFalse(vm.IsSensorLossFailsafeActive);

        // 3rd consecutive missing sample triggers failsafe -> Auto
        InvokeNonPublic(vm, "ProcessFanCurves", missing);
        Assert.IsTrue(vm.IsSensorLossFailsafeActive);
        Assert.AreEqual("CPU temperature sensor lost; fans returned to firmware Auto.", raisedNotice);
        Assert.AreEqual("mode:0", hw.Calls[^1]);

        // Recovery when valid temperature returns
        InvokeNonPublic(vm, "ProcessFanCurves", valid);
        Assert.IsFalse(vm.IsSensorLossFailsafeActive);
        Assert.IsTrue(hw.Calls[^1].StartsWith("speed:", StringComparison.Ordinal));
    }

    [TestMethod]
    public void AutoModeSmartBoostAntiThrottle_EngagesNearLimitAndReleasesWithHysteresis()
    {
        var hw = new FakeFanHardware { Limits = new ThermalLimits(92, 87) };
        var vm = CreateVm(hw);
        var sb = new SmartBoostController(_ => { });
        sb.IsEnabled = true;
        SetField(vm, "_smartBoost", sb);

        long nowMs = 1000;
        vm.FanTickMs = () => nowMs;
        InvokeNonPublic(vm, "ResetFanFollower");
        SetField(vm, "_runningFanProfileMode", (byte)1);
        SetField(vm, "_runningFanProfile", new FanCurveProfile
        {
            ControlMode = FanControlMode.Auto,
            MinRpmFloor = 1800,
            RampUpSeconds = 1,
            RampDownSeconds = 1,
            CooldownDwellSeconds = 0
        });

        var cool = new HardwareTelemetry(60, 50, 2000, 2000, 6400, 6400, 100f, true, 0);
        InvokeNonPublic(vm, "ProcessFanCurves", cool);
        CollectionAssert.AreEqual(new[] { "mode:0" }, hw.Calls);

        // Near 92C limit (84C => boost fraction = 4/6) => EMA engages smoothly and overrides Auto
        hw.Calls.Clear();
        for (int i = 0; i < 3; i++)
        {
            nowMs += 1000;
            InvokeNonPublic(vm, "ProcessFanCurves", cool with { CpuTemp = 84 });
        }
        Assert.IsNotEmpty(hw.Calls);
        Assert.IsTrue(hw.Calls.TrueForAll(c => c.StartsWith("speed:", StringComparison.Ordinal)));

        // Drop to 76C (<= 92 - 15 = 77C) => exits hysteresis and ramps back to Auto
        hw.Calls.Clear();
        for (int i = 0; i < 10; i++)
        {
            nowMs += 1000;
            InvokeNonPublic(vm, "ProcessFanCurves", cool with { CpuTemp = 76 });
            if (hw.Calls.Contains("mode:0"))
                break;
        }
        Assert.AreEqual("mode:0", hw.Calls[^1]);
    }

    [TestMethod]
    public void DustDefenderLock_PausesFanWritesAndResumesWhenFinished()
    {
        var hw = new FakeFanHardware { DustDefenderSupportedFlag = true, DustDefenderRunningFlag = true };
        var vm = CreateVm(hw);
        DateTime now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        vm.FanUtcNow = () => now;

        InvokeNonPublic(vm, "ResetFanFollower");
        SetField(vm, "_runningFanProfileMode", (byte)1);
        SetField(vm, "_runningFanProfile", new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            CpuPoints = [new(40, 2200), new(80, 5200)],
            GpuPoints = [new(40, 2200), new(80, 5200)]
        });

        var sample = new HardwareTelemetry(70, 50, 3000, 2500, 6400, 6400, 100f, true, 0);
        InvokeNonPublic(vm, "ProcessFanCurves", sample);
        Assert.IsTrue(vm.IsDustDefenderActive);
        Assert.IsEmpty(hw.Calls);

        // Advance 6s and end Dust Defender => invalidates and applies fan speed
        now = now.AddSeconds(6);
        hw.DustDefenderRunningFlag = false;
        InvokeNonPublic(vm, "ProcessFanCurves", sample);
        Assert.IsFalse(vm.IsDustDefenderActive);
        Assert.Contains("invalidate", hw.Calls);
        Assert.IsTrue(hw.Calls.Exists(c => c.StartsWith("speed:", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task StaggeredResumeReapply_ReappliesTwiceAndCancelsOnDispose()
    {
        var hw = new FakeFanHardware();
        var vm = CreateVm(hw);
        SetField(vm, "_runningFanProfileMode", (byte)1);
        SetField(vm, "_runningFanProfile", new FanCurveProfile { ControlMode = FanControlMode.Auto });
        vm.ResumeReapplyDelaysMs = [15, 45];

        vm.ScheduleStaggeredResumeReapply();
        for (int i = 0; i < 40 && hw.Calls.FindAll(c => c == "power:0x01").Count < 2; i++)
            await Task.Delay(25);

        int powerReapplies = hw.Calls.FindAll(c => c == "power:0x01").Count;
        Assert.AreEqual(2, powerReapplies);

        // Cancellation test
        hw.Calls.Clear();
        vm.ResumeReapplyDelaysMs = [200, 400];
        vm.ScheduleStaggeredResumeReapply();
        vm.CancelPendingResumeReapply();
        await Task.Delay(250);
        Assert.IsEmpty(hw.Calls);
    }
}
