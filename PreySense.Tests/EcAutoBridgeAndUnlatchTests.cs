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
public class EcAutoBridgeAndUnlatchTests
{
    private sealed class FakeBridgeHardware : IHardwareService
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

        public bool SetQuietIdleBase(bool enable, byte userPowerMode, byte quietBaseMode = 0x01)
        {
            Calls.Add(enable
                ? $"quietIdle:true/{userPowerMode}/{quietBaseMode}"
                : $"quietIdle:false/{userPowerMode}");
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

    private static FanCalibrationData CreateAn51558Calibration()
    {
        var cal = new FanCalibrationData
        {
            RecommendedIdleEcMode = 0x00,
            QuietAutoCpuRpm = 2593,
            QuietAutoGpuRpm = 2857,
            BalancedAutoCpuRpm = 2727,
            BalancedAutoGpuRpm = 3191,
            Cpu = new SingleFanCalibration
            {
                MinQuietDuty = 1,
                MinQuietRpm = 4500,
                MinStableDuty = 1,
                MinStableRpm = 4500,
                MaxRpm = 7500,
                Points =
                [
                    new(0, 0),
                    new(1, 4500),
                    new(10, 4812),
                    new(20, 5143),
                    new(50, 5882),
                    new(100, 7500)
                ]
            },
            Gpu = new SingleFanCalibration
            {
                MinQuietDuty = 1,
                MinQuietRpm = 4950,
                MinStableDuty = 1,
                MinStableRpm = 4950,
                MaxRpm = 7317,
                Points =
                [
                    new(0, 0),
                    new(1, 4950),
                    new(20, 5454),
                    new(50, 6000),
                    new(100, 7317)
                ]
            }
        };
        cal.Normalize();
        return cal;
    }

    private static MainViewModel CreateVm(
        FakeBridgeHardware hw,
        FanCalibrationData? cal,
        Func<long> tickProvider,
        Func<DateTime> utcProvider)
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        SetField(vm, "_hw", hw);
        SetField(vm, "_fanControlGate", new object());
        SetField(vm, "_fanFollower", new FanCurveFollower());
        SetField(vm, "_ecAutoBridge", new EcAutoBridgePlanner());
        SetField(vm, "_resumeReapplyGate", new object());
        SetField(vm, "_activePowerMode", (byte)0x04);
        vm.FanWriteBackoffMs = [0, 0, 0];
        vm.FanRetryWait = _ => { };
        vm.FanTickMs = tickProvider;
        vm.FanUtcNow = utcProvider;
        vm.FanCalibrationProvider = () => cal;
        typeof(MainViewModel).GetMethod("ResetFanFollower", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, null);
        return vm;
    }

    private static void SetField(object target, string field, object? value) =>
        target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);

    private static void InvokeProcess(MainViewModel vm, HardwareTelemetry telemetry) =>
        typeof(MainViewModel)
            .GetMethod("ProcessFanCurves", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(vm, [telemetry]);

    private static HardwareTelemetry MakeTelemetry(int cpuTemp, int gpuTemp, int cpuRpm, int gpuRpm) =>
        new(cpuTemp, gpuTemp, cpuRpm, gpuRpm, 7500, 7317, 100f, true, 0);

    [TestMethod]
    public void EcAutoBridge_EscalatesQuietToBalancedToNativePerformance_OnAn51558Curve()
    {
        var planner = new EcAutoBridgePlanner();

        // 55C vs 78C knee -> margin 23C => Quiet Idle (0x00)
        Assert.AreEqual((byte)0x00, planner.Evaluate(0x04, 0x00, 55, 50, 78, 75, 4, 6, 1000));
        Assert.AreEqual(EcAutoBridgeStage.QuietIdle, planner.CurrentStage);

        // 66C vs 78C knee -> margin 12C (<=14) => Balanced Bridge (0x01)
        Assert.AreEqual((byte)0x01, planner.Evaluate(0x04, 0x00, 66, 55, 78, 75, 4, 6, 2000));
        Assert.AreEqual(EcAutoBridgeStage.BalancedBridge, planner.CurrentStage);

        // 73C vs 78C knee -> margin 5C (<=7) => Native Performance Auto (null)
        Assert.IsNull(planner.Evaluate(0x04, 0x00, 73, 60, 78, 75, 4, 6, 3000));
        Assert.AreEqual(EcAutoBridgeStage.NativeBridge, planner.CurrentStage);
    }

    [TestMethod]
    public void EcAutoBridge_ManualExit_StepsDownWithHysteresisAndDwell_WithoutOscillation()
    {
        var planner = new EcAutoBridgePlanner();
        planner.SeedFromManualExit(1000);
        Assert.AreEqual(EcAutoBridgeStage.NativeBridge, planner.CurrentStage);

        // Hovering at 68C (margin 10C) vs 69C (margin 9C): 68C triggers 4s dwell, 69C resets it?
        // Actually 68C is margin 10 (>= 7 + 3): starts 4s dwell; stay at 65C for 3s => still Stage 2 (null).
        Assert.IsNull(planner.Evaluate(0x04, 0x00, 65, 55, 78, 75, 4, 6, 2000));
        Assert.IsNull(planner.Evaluate(0x04, 0x00, 65, 55, 78, 75, 4, 6, 5000));
        Assert.AreEqual(EcAutoBridgeStage.NativeBridge, planner.CurrentStage);

        // After 4s dwell expires (2000 + 4000 = 6000) => steps down 1 stage to Balanced (0x01).
        Assert.AreEqual((byte)0x01, planner.Evaluate(0x04, 0x00, 65, 55, 78, 75, 4, 6, 6000));
        Assert.AreEqual(EcAutoBridgeStage.BalancedBridge, planner.CurrentStage);

        // Hovering at 62C (margin 16C < 14 + 3 = 17C) stays locked in Stage 1.
        Assert.AreEqual((byte)0x01, planner.Evaluate(0x04, 0x00, 62, 50, 78, 75, 4, 6, 12000));
        Assert.AreEqual(EcAutoBridgeStage.BalancedBridge, planner.CurrentStage);

        // Drop to 55C (margin 23C >= 17C): holds for 4s dwell then drops to Quiet (0x00).
        Assert.AreEqual((byte)0x01, planner.Evaluate(0x04, 0x00, 55, 48, 78, 75, 4, 6, 13000));
        Assert.AreEqual((byte)0x01, planner.Evaluate(0x04, 0x00, 55, 48, 78, 75, 4, 6, 16000));
        Assert.AreEqual((byte)0x00, planner.Evaluate(0x04, 0x00, 55, 48, 78, 75, 4, 6, 17000));
        Assert.AreEqual(EcAutoBridgeStage.QuietIdle, planner.CurrentStage);
    }

    [TestMethod]
    public void EcAutoExit_WithHighMinStableRpm_LandsOnMinGearFirstTickBeforeRamping()
    {
        var cal = CreateAn51558Calibration();
        var follower = new FanCurveFollower();
        var profile = new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 6,
            RampDownSeconds = 6,
            CooldownDwellSeconds = 4,
            HysteresisCelsius = 2,
            MinRpmFloor = 4000,
            UseEcAutoBelowMin = true,
            SafeQuietIdleBase = true,
            CpuPoints = [new(75, 0), new(78, 4500), new(82, 5150), new(90, 6700)],
            GpuPoints = [new(72, 0), new(75, 4950), new(83, 6400)]
        };

        // Start in EC Auto at 70C (below 78C knee).
        var (d0, _, _) = follower.EvaluateClosedLoop(70, 60, 2700, 3100, profile, cal, nowMs: 1000);
        Assert.AreEqual(0, d0);

        // Jump to 85C (exceeds knee + 7 => immediate exit from EC Auto), with SmartBoost floor 4703 RPM:
        // Tick 1 MUST land on MinStableRpm (4500 RPM) and stay in the min gear (<=10% duty), NOT jump straight to 4703 RPM.
        var (d1, _, _) = follower.EvaluateClosedLoop(85, 60, 2700, 3100, profile, cal, nowMs: 2000, minCpuRpmFloorOverride: 4703);
        Assert.AreEqual(4500.0, follower.LastTargetCpuRpm, 1.0);
        Assert.IsLessThanOrEqualTo(10, d1);

        // Tick 2 resumes smooth StepTargetRpm ramping toward 4703+ RPM.
        follower.EvaluateClosedLoop(85, 60, 4500, 3100, profile, cal, nowMs: 3000, minCpuRpmFloorOverride: 4703);
        Assert.IsGreaterThan(4500.0, follower.LastTargetCpuRpm);
        Assert.IsLessThanOrEqualTo(4710.0, follower.LastTargetCpuRpm);
    }

    [TestMethod]
    public void OverSpeedLatchRelief_PulsesAutoResetAndReappliesDuty_AfterFiveSecondsAndRespectsCooldown()
    {
        var cal = CreateAn51558Calibration();
        var hw = new FakeBridgeHardware { CurrentPowerMode = 0x04 };
        long tickMs = 1000;
        DateTime utc = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var vm = CreateVm(hw, cal, () => tickMs, () => utc);

        var profile = new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 0,
            RampDownSeconds = 0,
            CooldownDwellSeconds = 0,
            HysteresisCelsius = 0,
            MinRpmFloor = 4000,
            UseEcAutoBelowMin = true,
            SafeQuietIdleBase = true,
            CpuPoints = [new(75, 0), new(78, 4500), new(90, 7500)],
            GpuPoints = [new(72, 0), new(75, 4950), new(86, 7300)]
        };
        SetField(vm, "_runningFanProfile", profile);
        SetField(vm, "_runningFanProfileMode", (byte)0x04);

        // Enter active Custom at 78C CPU / 52C idle GPU -> target 4500 RPM (1% duty), but EC is latched at 6122 RPM!
        for (int s = 0; s < 5; s++)
        {
            InvokeProcess(vm, MakeTelemetry(78, 52, 6122, 3100));
            tickMs += 1000;
            utc = utc.AddSeconds(1);
        }
        Assert.DoesNotContain("mode:0", hw.Calls, "Should wait full 5s before pulsing Auto reset.");

        // At 5s elapsed -> engages Balanced EC base (0x01), pulses mode:0, invalidates targets, and rewrites speed:1/0.
        InvokeProcess(vm, MakeTelemetry(78, 52, 6122, 3100));
        int modeIdx = hw.Calls.LastIndexOf("mode:0");
        Assert.IsGreaterThanOrEqualTo(0, modeIdx, "Expected mode:0 pulse to unlatch EC over-speed.");
        Assert.Contains("quietIdle:true/4/1", hw.Calls, "Expected Balanced EC base (0x01) to clear Performance thermal floor.");
        Assert.Contains("invalidate", hw.Calls);
        Assert.IsTrue(hw.Calls[^1].StartsWith("speed:1/", StringComparison.Ordinal));

        // Within 15s cooldown, must NOT pulse mode:0 again even if RPM stays high.
        hw.Calls.Clear();
        for (int s = 0; s < 6; s++)
        {
            tickMs += 1000;
            utc = utc.AddSeconds(1);
            InvokeProcess(vm, MakeTelemetry(78, 52, 6122, 3100));
        }
        Assert.DoesNotContain("mode:0", hw.Calls);
    }

    [TestMethod]
    public void RuntimeIntegration_PerformanceCustomMode_UsesMultiStageEcAutoBridge()
    {
        var cal = CreateAn51558Calibration();
        var hw = new FakeBridgeHardware { CurrentPowerMode = 0x04 };
        long tickMs = 1000;
        DateTime utc = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var vm = CreateVm(hw, cal, () => tickMs, () => utc);

        var profile = new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 6,
            RampDownSeconds = 6,
            CooldownDwellSeconds = 4,
            HysteresisCelsius = 2,
            MinRpmFloor = 4000,
            UseEcAutoBelowMin = true,
            SafeQuietIdleBase = true,
            CpuPoints = [new(75, 0), new(78, 4500), new(82, 5150), new(90, 6700)],
            GpuPoints = [new(72, 0), new(75, 4950), new(83, 6400)]
        };
        SetField(vm, "_runningFanProfile", profile);
        SetField(vm, "_runningFanProfileMode", (byte)0x04);

        // 55C -> Quiet Idle (0x00)
        InvokeProcess(vm, MakeTelemetry(55, 50, 2593, 2857));
        Assert.Contains("quietIdle:true/4/0", hw.Calls);

        // Sustained 66C -> Balanced Bridge (0x01)
        hw.Calls.Clear();
        for (int i = 0; i < 4; i++)
        {
            tickMs += 1000;
            utc = utc.AddSeconds(1);
            InvokeProcess(vm, MakeTelemetry(66, 55, 2600, 2900));
        }
        Assert.Contains("quietIdle:true/4/1", hw.Calls);

        // Sustained 73C -> Native Performance Auto (disengages QuietIdleBase)
        hw.Calls.Clear();
        for (int i = 0; i < 4; i++)
        {
            tickMs += 1000;
            utc = utc.AddSeconds(1);
            InvokeProcess(vm, MakeTelemetry(73, 60, 3200, 3400));
        }
        Assert.Contains("quietIdle:false/4", hw.Calls);
    }

    [TestMethod]
    public void SpikeImmunity_SingleSecondPlus26CSpike_DoesNotExitEcAutoOrSwitchBridge()
    {
        var cal = CreateAn51558Calibration();
        var hw = new FakeBridgeHardware { CurrentPowerMode = 0x04 };
        long tickMs = 1000;
        DateTime utc = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var vm = CreateVm(hw, cal, () => tickMs, () => utc);

        var sb = new SmartBoostController(_ => { }, () => tickMs) { IsEnabled = true };
        SetField(vm, "_smartBoost", sb);

        var profile = new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 6,
            RampDownSeconds = 6,
            CooldownDwellSeconds = 4,
            HysteresisCelsius = 2,
            MinRpmFloor = 4000,
            UseEcAutoBelowMin = true,
            SafeQuietIdleBase = true,
            CpuPoints = [new(75, 0), new(78, 4500), new(82, 5150), new(90, 6700)],
            GpuPoints = [new(72, 0), new(75, 4950), new(83, 6400)]
        };
        SetField(vm, "_runningFanProfile", profile);
        SetField(vm, "_runningFanProfileMode", (byte)0x04);

        // Establish steady 58C idle in Quiet Idle (0x00)
        for (int i = 0; i < 3; i++)
        {
            InvokeProcess(vm, MakeTelemetry(58, 50, 2593, 2857));
            tickMs += 1000;
            utc = utc.AddSeconds(1);
        }
        hw.Calls.Clear();

        // 1-second +26C spike to 84C (below 87C HardOverride), then immediately back to 58C.
        InvokeProcess(vm, MakeTelemetry(84, 50, 2593, 2857));
        tickMs += 1000;
        utc = utc.AddSeconds(1);
        InvokeProcess(vm, MakeTelemetry(58, 50, 2593, 2857));

        Assert.AreEqual(0, vm.AppliedCpuFanPercent ?? 0, "1s CPU spike must NOT exit EC Auto.");
        Assert.DoesNotContain("quietIdle:false/4", hw.Calls, "1s CPU spike must NOT disengage QuietIdleBase.");
        Assert.DoesNotContain("quietIdle:true/4/1", hw.Calls, "1s CPU spike must NOT escalate bridge.");
    }

    [TestMethod]
    public void SpikeImmunity_SustainedLoadAndRawHardOverride_RespondCleanly()
    {
        var cal = CreateAn51558Calibration();
        var follower = new FanCurveFollower();
        var profile = new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 6,
            RampDownSeconds = 6,
            CooldownDwellSeconds = 4,
            HysteresisCelsius = 2,
            MinRpmFloor = 4000,
            UseEcAutoBelowMin = true,
            SafeQuietIdleBase = true,
            CpuPoints = [new(75, 0), new(78, 4500), new(82, 5150), new(90, 6700)],
            GpuPoints = [new(72, 0), new(75, 4950), new(83, 6400)]
        };

        // Steady 58C
        follower.EvaluateClosedLoop(58, 50, 2593, 2857, profile, cal, nowMs: 1000, thermalLimits: new ThermalLimits(92, 87));
        follower.EvaluateClosedLoop(58, 50, 2593, 2857, profile, cal, nowMs: 2000, thermalLimits: new ThermalLimits(92, 87));

        // 1 tick at 88C (>= 87C HardOverride) bypasses median immediately and exits EC Auto!
        var (dHard, _, _) = follower.EvaluateClosedLoop(88, 50, 2593, 2857, profile, cal, nowMs: 3000, thermalLimits: new ThermalLimits(92, 87));
        Assert.IsGreaterThan(0, dHard, "Raw >= HardOverride must bypass median immediately.");
    }

    [TestMethod]
    public void OverSpeedLatchRelief_EngagesBalancedEcBaseAtModerateDutyAndGpuMixedAutoLatch_HoldsUntilHighDemandOrCooldown()
    {
        var cal = CreateAn51558Calibration();
        var hw = new FakeBridgeHardware { CurrentPowerMode = 0x04 };
        long tickMs = 1000;
        DateTime utc = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var vm = CreateVm(hw, cal, () => tickMs, () => utc);

        var profile = new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 4,
            RampDownSeconds = 7,
            CooldownDwellSeconds = 3,
            HysteresisCelsius = 4,
            MinRpmFloor = 4500,
            UseEcAutoBelowMin = true,
            SafeQuietIdleBase = true,
            CpuPoints = [new(75, 0), new(78, 4500), new(82, 5150), new(86, 5900), new(90, 6700), new(94, 7500)],
            GpuPoints = [new(72, 0), new(75, 4950), new(79, 5600), new(83, 6400), new(86, 7300)]
        };
        SetField(vm, "_runningFanProfile", profile);
        SetField(vm, "_runningFanProfileMode", (byte)0x04);

        // Ramp into Custom at 80C CPU / 52C idle GPU (GPU in Auto/0%, CPU moderate duty ~11% -> target ~4900 RPM).
        // EC is latched at 6250 CPU / 6666 GPU, with a 1s 83C CPU spike mid-window.
        int[] cpuTemps = [80, 79, 83, 78, 77, 78];
        for (int s = 0; s < cpuTemps.Length; s++)
        {
            InvokeProcess(vm, MakeTelemetry(cpuTemps[s], 52, 6250, 6666));
            tickMs += 1000;
            utc = utc.AddSeconds(1);
        }

        Assert.Contains("quietIdle:true/4/1", hw.Calls, "Moderate duty + idle GPU MixedAuto 6666 RPM latch with 1s spike must engage Balanced EC base.");
        Assert.Contains("mode:0", hw.Calls);

        // Subsequent ticks at 78C CPU / 52C idle GPU (still in Custom) must keep 0x01 engaged without disengaging back to 0x04.
        hw.Calls.Clear();
        for (int s = 0; s < 4; s++)
        {
            InvokeProcess(vm, MakeTelemetry(78, 52, 4800, 3400));
            tickMs += 1000;
            utc = utc.AddSeconds(1);
        }
        Assert.DoesNotContain("quietIdle:false/4", hw.Calls, "Must hold Balanced EC base while still in active mid-load Custom cooling with idle GPU.");

        // Active 3D gaming (GPU >= 60C) immediately restores native Performance (0x04) so Acer EC does not cap CPU to 35W.
        InvokeProcess(vm, MakeTelemetry(78, 62, 4800, 3400));
        Assert.Contains("quietIdle:false/4", hw.Calls, "Active gaming GPU >= 60C must immediately restore native Performance mode.");
    }

    [TestMethod]
    public void OverSpeedLatchRelief_InNativeBridgeEcAuto_EngagesBalancedBaseAndCapsBridge()
    {
        var cal = CreateAn51558Calibration();
        var hw = new FakeBridgeHardware { CurrentPowerMode = 0x04 };
        long tickMs = 1000;
        DateTime utc = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var vm = CreateVm(hw, cal, () => tickMs, () => utc);

        var profile = new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 4,
            RampDownSeconds = 7,
            CooldownDwellSeconds = 3,
            HysteresisCelsius = 4,
            MinRpmFloor = 4500,
            UseEcAutoBelowMin = true,
            SafeQuietIdleBase = true,
            CpuPoints = [new(75, 0), new(78, 4500), new(82, 5150), new(86, 5900), new(90, 6700), new(94, 7500)],
            GpuPoints = [new(72, 0), new(75, 4950), new(79, 5600), new(83, 6400), new(86, 7300)]
        };
        SetField(vm, "_runningFanProfile", profile);
        SetField(vm, "_runningFanProfileMode", (byte)0x04);

        // Enter Stage 2 NativeBridge (0x04) at 74C CPU / 52C idle GPU (CPU below knee, margin <= 7C),
        // while EC Auto is latched at 6122 / 6666 RPM for 5+ seconds.
        for (int s = 0; s < 6; s++)
        {
            InvokeProcess(vm, MakeTelemetry(74, 52, 6122, 6666));
            tickMs += 1000;
            utc = utc.AddSeconds(1);
        }

        Assert.Contains("quietIdle:true/4/1", hw.Calls, "EC Auto latch in Stage 2 NativeBridge must engage Balanced EC base (0x01) when GPU is idle.");
        Assert.Contains("mode:0", hw.Calls);

        // Subsequent ticks at 74C / 52C must remain capped at BalancedBridge (0x01) and NOT re-enter 0x04.
        hw.Calls.Clear();
        for (int s = 0; s < 4; s++)
        {
            InvokeProcess(vm, MakeTelemetry(74, 52, 3296, 3658));
            tickMs += 1000;
            utc = utc.AddSeconds(1);
        }
        Assert.DoesNotContain("quietIdle:false/4", hw.Calls, "EcAutoBridge must remain capped at BalancedBridge while latch relief is active.");
    }

    [TestMethod]
    public void OverSpeedLatchRelief_ActiveGamingGpu_NeverEngagesBalancedEcBase()
    {
        var cal = CreateAn51558Calibration();
        var hw = new FakeBridgeHardware { CurrentPowerMode = 0x04 };
        long tickMs = 1000;
        DateTime utc = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var vm = CreateVm(hw, cal, () => tickMs, () => utc);

        var profile = new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 4,
            RampDownSeconds = 7,
            CooldownDwellSeconds = 3,
            HysteresisCelsius = 4,
            MinRpmFloor = 4500,
            UseEcAutoBelowMin = true,
            SafeQuietIdleBase = true,
            CpuPoints = [new(75, 0), new(78, 4500), new(82, 5150), new(86, 5900), new(90, 6700), new(94, 7500)],
            GpuPoints = [new(72, 0), new(75, 4950), new(79, 5600), new(83, 6400), new(86, 7300)]
        };
        SetField(vm, "_runningFanProfile", profile);
        SetField(vm, "_runningFanProfileMode", (byte)0x04);

        // Active gaming: 78C CPU / 67C GPU (even with EC latched at 6250 / 6666 RPM for 8s).
        for (int s = 0; s < 8; s++)
        {
            InvokeProcess(vm, MakeTelemetry(78, 67, 6250, 6666));
            tickMs += 1000;
            utc = utc.AddSeconds(1);
        }

        Assert.DoesNotContain("quietIdle:true/4/1", hw.Calls, "Active gaming (GPU 67C) must NEVER drop EC to Balanced (0x01) which throttles CPU to 35W.");
    }

    [TestMethod]
    public void CustomCurve_SmartBoostDoesNotOverrideUserBandsBelowThrottleCeiling()
    {
        Assert.AreEqual(0, AntiThrottlePolicy.ComputeCustomCpuTargetRpmFloor(83, 92, 4500, 7500));
        Assert.AreEqual(0, AntiThrottlePolicy.ComputeCustomCpuTargetRpmFloor(86, 92, 4500, 7500));
        Assert.AreEqual(6000, AntiThrottlePolicy.ComputeCustomCpuTargetRpmFloor(93, 92, 4500, 7500));
        Assert.AreEqual(7500, AntiThrottlePolicy.ComputeCustomCpuTargetRpmFloor(95, 92, 4500, 7500));

        var cal = CreateAn51558Calibration();
        var hw = new FakeBridgeHardware { CurrentPowerMode = 0x04, Limits = new ThermalLimits(92, 87) };
        long tickMs = 1000;
        DateTime utc = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var vm = CreateVm(hw, cal, () => tickMs, () => utc);

        var sb = new SmartBoostController(_ => { }, () => tickMs) { IsEnabled = true };
        SetField(vm, "_smartBoost", sb);

        var profile = new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 5,
            RampDownSeconds = 8,
            CooldownDwellSeconds = 4,
            HysteresisCelsius = 4,
            MinRpmFloor = 4500,
            UseEcAutoBelowMin = true,
            SafeQuietIdleBase = true,
            CpuPoints = [new(72, 0), new(75, 4500), new(84, 4500), new(87, 5600), new(89, 6000), new(93, 6000), new(95, 7500)],
            GpuPoints = [new(72, 0), new(75, 4950), new(80, 5600), new(84, 6200), new(87, 7300)]
        };
        SetField(vm, "_runningFanProfile", profile);
        SetField(vm, "_runningFanProfileMode", (byte)0x04);

        var follower = (FanCurveFollower)typeof(MainViewModel).GetField("_fanFollower", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;

        // Sustained 83C must stay on the user's ~4500 RPM band (not overridden to 6000+ RPM by SmartBoost).
        for (int s = 0; s < 6; s++)
        {
            InvokeProcess(vm, MakeTelemetry(83, 60, 4500, 3100));
            tickMs += 1000;
            utc = utc.AddSeconds(1);
        }
        Assert.AreEqual(4500.0, follower.LastTargetCpuRpm, 100.0, "83C should follow user's 4500 RPM band.");

        // Sustained 90C must follow the user's ~6000 RPM band (not overridden to 7500 RPM).
        for (int s = 0; s < 10; s++)
        {
            InvokeProcess(vm, MakeTelemetry(90, 60, (int)Math.Round(follower.LastTargetCpuRpm), 3100));
            tickMs += 1000;
            utc = utc.AddSeconds(1);
        }
        Assert.AreEqual(6000.0, follower.LastTargetCpuRpm, 150.0, "90C should follow user's 6000 RPM band.");
    }
}
