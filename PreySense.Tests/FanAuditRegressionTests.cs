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
public class FanAuditRegressionTests
{
    private sealed class FakeBridgeHardware : IHardwareService
    {
        public List<string> Calls { get; } = new();
        public ThermalLimits Limits { get; set; } = new(92, 87);
        public byte CurrentPowerMode { get; set; } = 0x04;
        public bool FailSetFanMode { get; set; }

        public event EventHandler<byte>? PowerModeChanged { add { } remove { } }

        public ThermalLimits GetThermalLimits() => Limits;
        public bool IsDustDefenderSupported() => false;
        public bool IsDustDefenderRunning() => false;
        public void InvalidateFanTargets() => Calls.Add("invalidate");

        public bool SetFanMode(byte cpuMode, byte gpuMode)
        {
            if (FailSetFanMode)
            {
                Calls.Add($"mode-fail:{cpuMode}");
                return false;
            }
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
                    new(55, 5882),
                    new(60, 6250),
                    new(65, 6250),
                    new(100, 7500)
                ]
            },
            Gpu = new SingleFanCalibration
            {
                MinQuietDuty = 1,
                MinQuietRpm = 4945,
                MinStableDuty = 1,
                MinStableRpm = 4945,
                MaxRpm = 7317,
                Points =
                [
                    new(0, 0),
                    new(1, 4945),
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
        Invoke(vm, "ResetFanFollower");
        return vm;
    }

    private static void SetField(object target, string field, object? value) =>
        target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);

    private static T GetField<T>(object target, string field) =>
        (T)target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;

    private static bool GetRequiresFanTemperatures(MainViewModel vm) =>
        (bool)typeof(MainViewModel)
            .GetProperty("RequiresFanTemperatures", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(vm)!;

    private static object? Invoke(MainViewModel vm, string method, params object?[] args) =>
        typeof(MainViewModel).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, args);

    private static HardwareTelemetry MakeTelemetry(int cpuTemp, int gpuTemp, int cpuRpm, int gpuRpm) =>
        new(cpuTemp, gpuTemp, cpuRpm, gpuRpm, 7500, 7317, 100f, true, 0);

    // 1. Finding #1: Mode-switch deadlock
    [TestMethod]
    public void RestoreFanMode_MaxWithRampUp_AndCustomToAutoWithRampDown_KeepTelemetryActiveAndApplyMode()
    {
        var cal = CreateAn51558Calibration();
        var hw = new FakeBridgeHardware { CurrentPowerMode = 0x04 };
        long tickMs = 1000;
        DateTime utc = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var vm = CreateVm(hw, cal, () => tickMs, () => utc);

        var original = FanCurveStorage.Load(0x04);
        try
        {
            // Part A: Switching to Max with RampUpSeconds > 0 keeps RequiresFanTemperatures == true and applies mode:1.
            var maxProfile = FanCurveProfile.CreateDefault(0x04);
            maxProfile.ControlMode = FanControlMode.Max;
            maxProfile.RampUpSeconds = 4;
            FanCurveStorage.Save(0x04, maxProfile);

            SetField(vm, "_lastKnownCpuRpm", 2600);
            SetField(vm, "_lastKnownGpuRpm", 2850);
            SetField(vm, "_sentMaxFanMode", false);

            Invoke(vm, "RestoreFanMode");
            Assert.IsTrue(GetRequiresFanTemperatures(vm), "Pending Max mode with RampUpSeconds > 0 must keep fan temperatures active.");

            for (int i = 0; i < 10 && !hw.Calls.Contains("mode:1"); i++)
            {
                tickMs += 1000;
                utc = utc.AddSeconds(1);
                Invoke(vm, "ProcessFanCurves", MakeTelemetry(60, 50, 2600 + i * 500, 2850 + i * 500));
            }
            CollectionAssert.Contains(hw.Calls, "mode:1");
            Assert.IsTrue(GetField<bool>(vm, "_sentMaxFanMode"));

            // Part B: Switching from Custom to Auto with RampDownSeconds > 0 and SmartBoost null keeps RequiresFanTemperatures == true and applies mode:0.
            hw.Calls.Clear();
            var autoProfile = FanCurveProfile.CreateDefault(0x04);
            autoProfile.ControlMode = FanControlMode.Auto;
            autoProfile.RampDownSeconds = 4;
            FanCurveStorage.Save(0x04, autoProfile);

            SetField(vm, "_runningFanProfileMode", (byte)0x04);
            SetField(vm, "_fanOverrideActive", true);
            SetField(vm, "_autoFanModeApplied", false);
            SetField(vm, "_sentMaxFanMode", false);
            SetField(vm, "_smartBoost", null);
            SetField(vm, "_lastKnownCpuRpm", 4500);
            SetField(vm, "_lastKnownGpuRpm", 4945);

            Invoke(vm, "RestoreFanMode");
            Assert.IsTrue(GetRequiresFanTemperatures(vm), "Pending Auto mode with RampDownSeconds > 0 must keep fan temperatures active.");

            for (int i = 0; i < 10 && !hw.Calls.Contains("mode:0"); i++)
            {
                tickMs += 1000;
                utc = utc.AddSeconds(1);
                Invoke(vm, "ProcessFanCurves", MakeTelemetry(55, 50, 4500, 4945));
            }
            CollectionAssert.Contains(hw.Calls, "mode:0");
            Assert.IsTrue(GetField<bool>(vm, "_autoFanModeApplied"));
        }
        finally
        {
            FanCurveStorage.Save(0x04, original);
        }
    }

    // 2. Finding #2: Emergency during backoff & SensorLoss retry
    [TestMethod]
    public void EmergencyBypassesBackoff_AndSensorLossFailsafeFailureEntersRetryWithoutLatching()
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
            RampDownSeconds = 4,
            MinRpmFloor = 4500,
            UseEcAutoBelowMin = true,
            CpuPoints = [new(72, 0), new(75, 4500), new(90, 7500)],
            GpuPoints = [new(72, 0), new(75, 4945), new(85, 7317)]
        };

        SetField(vm, "_runningFanProfileMode", (byte)0x04);
        SetField(vm, "_runningFanProfile", profile);

        // CPU 95C during active backoff must bypass backoff and immediately apply 100/100.
        SetField(vm, "_nextFanRetryUtc", (DateTime?)utc.AddSeconds(10));
        SetField(vm, "_fanWriteInBackoff", true);
        Invoke(vm, "ProcessFanCurves", MakeTelemetry(95, 50, 3000, 3000));
        CollectionAssert.Contains(hw.Calls, "speed:100/100");

        // GPU 87C during active backoff must also bypass backoff and immediately apply 100/100.
        hw.Calls.Clear();
        Invoke(vm, "ResetFanFollower");
        SetField(vm, "_sentCpuFan", null);
        SetField(vm, "_sentGpuFan", null);
        SetField(vm, "_nextFanRetryUtc", (DateTime?)utc.AddSeconds(10));
        SetField(vm, "_fanWriteInBackoff", true);
        tickMs += 1000;
        Invoke(vm, "ProcessFanCurves", MakeTelemetry(60, 87, 3000, 3000));
        CollectionAssert.Contains(hw.Calls, "speed:100/100");

        // EngageSensorLossFailsafe when SetFanMode(0, 0) fails must NOT latch _sensorLossFailsafeActive and must enter backoff.
        hw.Calls.Clear();
        hw.FailSetFanMode = true;
        SetField(vm, "_nextFanRetryUtc", null);
        SetField(vm, "_fanWriteInBackoff", false);
        Invoke(vm, "EngageSensorLossFailsafe", (byte)0x04, utc);

        Assert.IsFalse(vm.IsSensorLossFailsafeActive);
        Assert.IsTrue(GetField<bool>(vm, "_fanWriteInBackoff"));
        Assert.IsNotNull(GetField<DateTime?>(vm, "_nextFanRetryUtc"));
    }

    // 3. Finding #3: Custom-mode 1s spike immunity
    [TestMethod]
    public void CustomMode_Sustained84C_WithSingle1s86CSpike_DoesNotRampToward5600Rpm()
    {
        var cal = CreateAn51558Calibration();
        var follower = new FanCurveFollower();
        var profile = new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 6,
            RampDownSeconds = 6,
            CooldownDwellSeconds = 4,
            HysteresisCelsius = 4,
            MinRpmFloor = 4500,
            UseEcAutoBelowMin = true,
            CpuPoints = [new(72, 0), new(75, 4500), new(84, 4500), new(86, 5600), new(92, 7500)],
            GpuPoints = [new(72, 0), new(75, 4945), new(86, 6400)]
        };

        long nowMs = 1000;
        for (int i = 0; i < 6; i++)
        {
            follower.EvaluateClosedLoop(84, 60, 4500, 4945, profile, cal, nowMs: nowMs);
            nowMs += 1000;
        }
        Assert.AreEqual(4500.0, follower.LastTargetCpuRpm, 25.0);

        // Single 1s 86C spike then back to 84C
        follower.EvaluateClosedLoop(86, 60, 4500, 4945, profile, cal, nowMs: nowMs);
        nowMs += 1000;
        follower.EvaluateClosedLoop(84, 60, 4500, 4945, profile, cal, nowMs: nowMs);

        Assert.IsLessThan(4600.0, follower.LastTargetCpuRpm,
            $"Single 1s 86C spike must not ramp target toward 5600 RPM (got {follower.LastTargetCpuRpm:F0}).");
    }

    // 4. Finding #4: EC Auto 73-74C hold & 75C exit
    [TestMethod]
    public void EcAutoBelowMin_Holds73And74C_AndExitsTo4500RpmAtSustained75C()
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
            MinRpmFloor = 4500,
            UseEcAutoBelowMin = true,
            CpuPoints = [new(72, 0), new(75, 4500), new(85, 6000)],
            GpuPoints = [new(72, 0), new(75, 4945), new(85, 6400)]
        };

        long nowMs = 1000;
        var (d0, _, _) = follower.EvaluateClosedLoop(70, 55, 2593, 2857, profile, cal, nowMs: nowMs);
        Assert.AreEqual(0, d0);

        for (int i = 0; i < 5; i++)
        {
            nowMs += 1000;
            var (d73, _, _) = follower.EvaluateClosedLoop(73, 55, 2593, 2857, profile, cal, nowMs: nowMs);
            Assert.AreEqual(0, d73, "73C must remain in EC Auto (0%).");
        }

        for (int i = 0; i < 5; i++)
        {
            nowMs += 1000;
            var (d74, _, _) = follower.EvaluateClosedLoop(74, 55, 2593, 2857, profile, cal, nowMs: nowMs);
            Assert.AreEqual(0, d74, "74C must remain in EC Auto (0%).");
        }

        int d75 = 0;
        for (int i = 0; i < 8; i++)
        {
            nowMs += 1000;
            (d75, _, _) = follower.EvaluateClosedLoop(75, 55, 2593, 2857, profile, cal, nowMs: nowMs);
            if (d75 > 0)
                break;
        }
        Assert.IsGreaterThan(0, d75, "Sustained 75C must exit EC Auto.");
        Assert.AreEqual(4500.0, follower.LastTargetCpuRpm, 25.0);
    }

    // 5. Finding #6: Auto Anti-Throttle hold band
    [TestMethod]
    public void AutoAntiThrottle_EngagesAt82C_HoldsAt79C_AndReleasesAt77C()
    {
        var cal = CreateAn51558Calibration();
        var hw = new FakeBridgeHardware { CurrentPowerMode = 0x04, Limits = new ThermalLimits(92, 87) };
        long tickMs = 1000;
        DateTime utc = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var vm = CreateVm(hw, cal, () => tickMs, () => utc);

        var sb = new SmartBoostController(_ => { }, () => tickMs) { IsEnabled = true };
        SetField(vm, "_smartBoost", sb);
        SetField(vm, "_runningFanProfileMode", (byte)0x04);
        SetField(vm, "_runningFanProfile", new FanCurveProfile
        {
            ControlMode = FanControlMode.Auto,
            RampUpSeconds = 2,
            RampDownSeconds = 2,
            CooldownDwellSeconds = 2,
            MinRpmFloor = 4500
        });

        // Engage at 82C (CpuLimitC = 92 => window 80..86C)
        for (int i = 0; i < 4; i++)
        {
            tickMs += 1000;
            utc = utc.AddSeconds(1);
            Invoke(vm, "ProcessFanCurves", MakeTelemetry(82, 55, 4500, 4945));
        }
        Assert.IsTrue(GetField<bool>(vm, "_autoAntiThrottleActive"));
        Assert.IsFalse(GetField<bool>(vm, "_autoFanModeApplied"));

        // Hover at 79C (78-80C hold band for CpuLimitC = 92) -> must keep manual floor active, not drop to mode:0
        hw.Calls.Clear();
        for (int i = 0; i < 8; i++)
        {
            tickMs += 1000;
            utc = utc.AddSeconds(1);
            Invoke(vm, "ProcessFanCurves", MakeTelemetry(79, 55, 4500, 4945));
        }
        Assert.IsTrue(GetField<bool>(vm, "_autoAntiThrottleActive"), "79C is inside 78-80C hold band and must keep manual floor active.");
        CollectionAssert.DoesNotContain(hw.Calls, "mode:0");

        // Drop to <= 77C -> must release back to mode:0 after dwell/ramp
        for (int i = 0; i < 12 && !hw.Calls.Contains("mode:0"); i++)
        {
            tickMs += 1000;
            utc = utc.AddSeconds(1);
            Invoke(vm, "ProcessFanCurves", MakeTelemetry(76, 55, 4500, 4945));
        }
        Assert.IsFalse(GetField<bool>(vm, "_autoAntiThrottleActive"));
        CollectionAssert.Contains(hw.Calls, "mode:0");
    }

    // 6. Finding #7: Sleeping dGPU (gpuTemp <= 0) at 84C CPU
    [TestMethod]
    public void SleepingDgpu_At84CCpu_DoesNotTripGpuHardOverrideOrJumpTo6200Rpm()
    {
        var cal = CreateAn51558Calibration();
        var follower = new FanCurveFollower();
        var profile = new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 0,
            RampDownSeconds = 0,
            CooldownDwellSeconds = 0,
            HysteresisCelsius = 0,
            MinRpmFloor = 4500,
            UseEcAutoBelowMin = true,
            CpuPoints = [new(72, 0), new(75, 4500), new(85, 5200), new(92, 7500)],
            GpuPoints = [new(72, 0), new(75, 4945), new(84, 6200), new(87, 7317)]
        };

        follower.EvaluateClosedLoop(84, 0, 4500, 4945, profile, cal, nowMs: 1000);
        Assert.IsLessThan(5800.0, follower.LastTargetGpuRpm,
            $"Sleeping dGPU (gpuTemp=0) at 84C CPU must not trip GPU HardOverride or jump to 6200 RPM (got {follower.LastTargetGpuRpm:F0}).");
    }

    // 7. Finding #8: Soft-release no 6s stall on AN515-58
    [TestMethod]
    public void CustomToAuto_An51558_From4500Rpm_HandsOffToMode0ImmediatelyWithout6sOf1PercentWrites()
    {
        var cal = CreateAn51558Calibration();
        var hw = new FakeBridgeHardware { CurrentPowerMode = 0x04 };
        long tickMs = 1000;
        DateTime utc = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var vm = CreateVm(hw, cal, () => tickMs, () => utc);

        SetField(vm, "_fanOverrideActive", true);
        SetField(vm, "_runningFanProfileMode", (byte)0x04);
        SetField(vm, "_runningFanProfile", new FanCurveProfile
        {
            ControlMode = FanControlMode.Auto,
            RampDownSeconds = 6
        });
        SetField(vm, "_autoFanModeApplied", false);

        Invoke(vm, "ProcessFanCurves", MakeTelemetry(55, 50, 4500, 4945));

        CollectionAssert.Contains(hw.Calls, "mode:0");
        CollectionAssert.DoesNotContain(hw.Calls, "speed:1/1");
        Assert.IsTrue(GetField<bool>(vm, "_autoFanModeApplied"));
    }

    // 8. Finding #9: Calibration plateau >30% duty
    [TestMethod]
    public void CalibratedGearPlateau_Above30Percent_HoldsDutyWithoutPiHunting()
    {
        var cal = CreateAn51558Calibration();
        var follower = new FanCurveFollower();
        var profile = new FanCurveProfile
        {
            ControlMode = FanControlMode.Custom,
            RampUpSeconds = 0,
            RampDownSeconds = 0,
            CooldownDwellSeconds = 0,
            HysteresisCelsius = 0,
            MinRpmFloor = 4500,
            UseEcAutoBelowMin = false,
            CpuPoints = [new(40, 4500), new(80, 5882), new(95, 7500)],
            GpuPoints = [new(40, 4945), new(80, 6000), new(95, 7317)]
        };

        var duties = new List<int>();
        long nowMs = 1000;
        for (int i = 0; i < 6; i++)
        {
            var (cpuDuty, _, _) = follower.EvaluateClosedLoop(80, 60, 5882, 6000, profile, cal, nowMs: nowMs);
            duties.Add(cpuDuty);
            nowMs += 1000;
        }

        Assert.IsTrue(duties[0] is >= 50 and <= 55, $"Expected duty on 50-55% plateau, got {duties[0]}%.");
        for (int i = 1; i < duties.Count; i++)
            Assert.AreEqual(duties[0], duties[i], "Calibrated gear plateau must hold steady without PI hunting.");
    }

    // 9. Finding #11: _ecLatchReliefActive when 0x01 already engaged
    [TestMethod]
    public void EvaluateOverSpeedLatchRelief_WhenQuietIdle0x01AlreadyEngaged_SetsEcLatchReliefActiveAndKeeps0x01OnMidLoad()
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
            MinRpmFloor = 4500,
            UseEcAutoBelowMin = true,
            SafeQuietIdleBase = true,
            CpuPoints = [new(72, 0), new(75, 4500), new(90, 7500)],
            GpuPoints = [new(72, 0), new(75, 4945), new(88, 7317)]
        };

        SetField(vm, "_runningFanProfileMode", (byte)0x04);
        SetField(vm, "_runningFanProfile", profile);
        SetField(vm, "_quietIdleBaseEngaged", true);
        SetField(vm, "_quietIdleBaseMode", (byte)0x01);
        SetField(vm, "_ecLatchReliefActive", false);

        var follower = GetField<FanCurveFollower>(vm, "_fanFollower");
        follower.EvaluateClosedLoop(76, 52, 4500, 4945, profile, cal, nowMs: tickMs);

        var latchedTelemetry = MakeTelemetry(76, 52, 6200, 4945);
        Invoke(vm, "EvaluateOverSpeedLatchRelief", utc, (byte)0x04, 10, 10, false, latchedTelemetry, 52, cal, hw.Limits);
        bool triggered = (bool)Invoke(vm, "EvaluateOverSpeedLatchRelief", utc.AddSeconds(6), (byte)0x04, 10, 10, false, latchedTelemetry, 52, cal, hw.Limits)!;

        Assert.IsTrue(triggered);
        Assert.IsTrue(GetField<bool>(vm, "_ecLatchReliefActive"), "_ecLatchReliefActive must become true even when 0x01 was already engaged.");

        // Subsequent mid-load ticks must NOT disengage 0x01.
        hw.Calls.Clear();
        for (int i = 0; i < 4; i++)
        {
            tickMs += 1000;
            utc = utc.AddSeconds(7 + i);
            Invoke(vm, "ProcessFanCurves", MakeTelemetry(68, 55, 4500, 4945));
        }

        Assert.IsTrue(GetField<bool>(vm, "_quietIdleBaseEngaged"));
        CollectionAssert.DoesNotContain(hw.Calls, "quietIdle:false/4");
    }
}
