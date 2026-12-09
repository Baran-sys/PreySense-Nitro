using System;
using System.Threading;
using System.Threading.Tasks;
using PreySense.Core.Configuration;
using PreySense.Core.Services;
using PreySense.Mode;

namespace PreySense.Frontend.ViewModels;

public partial class MainViewModel
{
    private static readonly int[] DefaultFanWriteBackoffMs = [200, 500, 1000];

    public string[] FanCurveModeNames { get; } = { "Eco", "Quiet", "Balanced", "Performance", "Turbo" };

    private readonly object _fanControlGate = new();
    private readonly FanCurveFollower _fanFollower = new();
    private EcAutoBridgePlanner? _ecAutoBridge = new();
    private FanCurveProfile? _runningFanProfile;
    private byte _runningFanProfileMode = 0xFF;
    private int? _sentCpuFan, _sentGpuFan;
    private bool _sentMaxFanMode, _fanOverrideActive, _autoFanModeApplied, _fanWriteInBackoff, _calibratingFans;
    private bool _fanSnapshotsSubscribed;
    private bool _quietIdleBaseEngaged;
    private byte _quietIdleBaseMode = 0x01;
    private bool _sentManualZero;
    private bool _sentCpuManualZero;
    private bool _sentGpuManualZero;
    private bool _directEcOverrideActive;
    private byte? _sentDirectEcCpuLevel;
    private byte? _sentDirectEcGpuLevel;

    public bool IsDirectEcFanControlSupported => _hw.IsDirectEcFanControlSupported;
    public bool IsDirectEcCandidateHardware => _hw.IsDirectEcCandidateHardware;
    public PreySense.Core.Hardware.CompalDirectEcProfile? ActiveDirectEcProfile => _hw.ActiveDirectEcProfile;

    internal int[]? FanWriteBackoffMs { get; set; }
    internal Action<int>? FanRetryWait { get; set; }
    internal Func<DateTime>? FanUtcNow { get; set; }
    internal Func<long>? FanTickMs { get; set; }
    internal Func<FanCalibrationData?>? FanCalibrationProvider { get; set; }
    private DateTime? _nextFanRetryUtc;

    private DateTime? _watchdogCpuDivergeStartUtc;
    private DateTime? _watchdogGpuDivergeStartUtc;
    private DateTime? _lastWatchdogRewriteUtc;
    private double _watchdogCpuRefTargetRpm = double.NaN;
    private double _watchdogGpuRefTargetRpm = double.NaN;

    private const int SensorLossFailsafeMisses = 3;
    private int _consecutiveCpuTempMisses;
    private bool _sensorLossFailsafeActive;
    private bool _autoAntiThrottleActive;
    private bool? _dustDefenderSupported;
    private bool _dustDefenderActive;
    private DateTime? _dustDefenderSinceUtc;
    private DateTime _nextDustDefenderCheckUtc;

    private int _lastKnownCpuRpm;
    private int _lastKnownGpuRpm;

    private bool _autoSoftReleaseActive;
    private DateTime _autoSoftReleaseStartUtc;
    private double _autoSoftReleaseCpuRpm;
    private double _autoSoftReleaseGpuRpm;
    private long _autoSoftReleaseLastMs;

    private bool _maxSoftRampActive;
    private DateTime _maxSoftRampStartUtc;
    private double _maxSoftRampCpuRpm;
    private double _maxSoftRampGpuRpm;
    private long _maxSoftRampLastMs;

    private double _autoAtFilteredCpuTemp = double.NaN;
    private double _autoAtFilteredGpuTemp = double.NaN;
    private double _autoAtCpuRpm = double.NaN;
    private double _autoAtGpuRpm = double.NaN;
    private long _autoAtLastMs;
    private long? _autoAtCpuDescentSinceMs;
    private long? _autoAtGpuDescentSinceMs;

    private DateTime? _overSpeedLatchStartUtc;
    private DateTime? _lastOverSpeedUnlatchUtc;
    private DateTime? _lastHighThermalDemandUtc;
    private bool _ecLatchReliefActive;
    private DateTime? _ecLatchReliefCoolSinceUtc;
    private int _atCpuHist0, _atCpuHist1, _atCpuHist2, _atCpuHistCount;
    private int _atGpuHist0, _atGpuHist1, _atGpuHist2, _atGpuHistCount;

    public bool IsSensorLossFailsafeActive
    {
        get { lock (_fanControlGate) return _sensorLossFailsafeActive; }
    }

    public bool IsDustDefenderActive
    {
        get { lock (_fanControlGate) return _dustDefenderActive; }
    }

    public event EventHandler<string>? FanNoticeRaised;

    private bool RequiresFanTemperatures
    {
        get
        {
            lock (_fanControlGate)
            {
                return !_calibratingFans &&
                    (_runningFanProfile?.ControlMode == FanControlMode.Custom
                     || _autoSoftReleaseActive
                     || _maxSoftRampActive
                     || (_runningFanProfile?.ControlMode == FanControlMode.Auto
                         && ((!_autoFanModeApplied && (_fanOverrideActive || _runningFanProfile.RampDownSeconds > 0))
                             || _smartBoost is { IsEnabled: true }
                             || _autoAntiThrottleActive))
                     || (_runningFanProfile?.ControlMode == FanControlMode.Max
                         && !_sentMaxFanMode
                         && _runningFanProfile.RampUpSeconds > 0)
                     || IsFanDiagnosticsLogEnabled
                     || _fanWriteInBackoff
                     || _fanFollower.EmergencyActive);
            }
        }
    }

    private void UpdateFanDemand()
    {
        lock (_fanControlGate)
        {
            bool required = !_disposed && RequiresFanTemperatures;
            if (required != _fanSnapshotsSubscribed)
            {
                if (required) TelemetryCoordinator.SnapshotAvailable += OnFanSnapshot;
                else TelemetryCoordinator.SnapshotAvailable -= OnFanSnapshot;
                _fanSnapshotsSubscribed = required;
            }
            TelemetryCoordinator.SetDemand(TelemetryDemand.FanController, required);
        }
    }

    private void OnFanSnapshot(TelemetrySnapshot snapshot)
    {
        if (!_disposed && _fanSnapshotsSubscribed)
            ProcessFanCurves(snapshot.ToHardwareTelemetry());
    }

    private void DisposeFanTelemetry()
    {
        lock (_fanControlGate)
        {
            TelemetryCoordinator.SnapshotAvailable -= OnFanSnapshot;
            _fanSnapshotsSubscribed = false;
            TelemetryCoordinator.SetDemand(TelemetryDemand.FanController, false);
        }
    }

    public int? AppliedCpuFanPercent
    {
        get { lock (_fanControlGate) return !_fanOverrideActive ? null : _sentMaxFanMode ? 100 : _sentCpuFan; }
    }
    public int? AppliedGpuFanPercent
    {
        get { lock (_fanControlGate) return !_fanOverrideActive ? null : _sentMaxFanMode ? 100 : _sentGpuFan; }
    }
    public FanCurveProfile LoadFanProfile(byte mode) => FanCurveStorage.Load(mode);
    public void SaveFanProfile(byte mode, FanCurveProfile profile)
    {
        FanCurveStorage.Save(mode, profile);
        lock (_fanControlGate)
        {
            if (_runningFanProfileMode == mode)
            {
                DisengageQuietIdleBaseIfEngaged(mode);
                ResetFanFollower();
            }
        }
        UpdateFanDemand();
        DiagnosticMessage = $"{ProfileManager.ModeToProfileName(mode)} fan settings saved.";
    }
    private void ResetAutoAntiThrottleState()
    {
        _autoAntiThrottleActive = false;
        _autoAtFilteredCpuTemp = double.NaN;
        _autoAtFilteredGpuTemp = double.NaN;
        _autoAtCpuRpm = double.NaN;
        _autoAtGpuRpm = double.NaN;
        _autoAtLastMs = 0;
        _autoAtCpuDescentSinceMs = null;
        _autoAtGpuDescentSinceMs = null;
    }

    private void ResetAutoSoftReleaseState()
    {
        _autoSoftReleaseActive = false;
        _autoSoftReleaseStartUtc = default;
        _autoSoftReleaseCpuRpm = 0.0;
        _autoSoftReleaseGpuRpm = 0.0;
        _autoSoftReleaseLastMs = 0;
    }

    private void ResetMaxSoftRampState()
    {
        _maxSoftRampActive = false;
        _maxSoftRampStartUtc = default;
        _maxSoftRampCpuRpm = 0.0;
        _maxSoftRampGpuRpm = 0.0;
        _maxSoftRampLastMs = 0;
    }

    private void ResetFanFollower()
    {
        if (_sentManualZero || _sentCpuManualZero || _sentGpuManualZero)
            _hw?.InvalidateFanTargets();
        _fanFollower.Reset();
        _runningFanProfile = null;
        _runningFanProfileMode = 0xFF;
        _sentCpuFan = _sentGpuFan = null;
        _sentManualZero = false;
        _sentCpuManualZero = false;
        _sentGpuManualZero = false;
        _sentMaxFanMode = false;
        _fanWriteInBackoff = false;
        _nextFanRetryUtc = null;
        _autoFanModeApplied = false;
        ResetAutoAntiThrottleState();
        ResetAutoSoftReleaseState();
        ResetMaxSoftRampState();
        _ecAutoBridge?.Reset();
        _overSpeedLatchStartUtc = null;
        _lastOverSpeedUnlatchUtc = null;
        _lastHighThermalDemandUtc = null;
        _ecLatchReliefActive = false;
        _ecLatchReliefCoolSinceUtc = null;
        _atCpuHist0 = _atCpuHist1 = _atCpuHist2 = _atCpuHistCount = 0;
        _atGpuHist0 = _atGpuHist1 = _atGpuHist2 = _atGpuHistCount = 0;
        _consecutiveCpuTempMisses = 0;
        _sensorLossFailsafeActive = false;
        ResetWatchdogState();
        // Keep override ownership & _lastKnown*Rpm until hardware successfully returns to Auto.
    }

    private void ResetWatchdogState()
    {
        _watchdogCpuDivergeStartUtc = null;
        _watchdogGpuDivergeStartUtc = null;
        _lastWatchdogRewriteUtc = null;
        _watchdogCpuRefTargetRpm = double.NaN;
        _watchdogGpuRefTargetRpm = double.NaN;
    }

    private bool ExecuteFanWriteWithRetry(Func<bool> writeAction)
    {
        if (writeAction())
            return true;

        int[] backoffs = FanWriteBackoffMs ?? DefaultFanWriteBackoffMs;
        Action<int> wait = FanRetryWait ?? Thread.Sleep;
        for (int i = 0; i < backoffs.Length; i++)
        {
            int delayMs = backoffs[i];
            if (delayMs > 0)
                wait(delayMs);
            if (_disposed)
                return false;
            _hw.InvalidateFanTargets();
            if (writeAction())
                return true;
        }
        return false;
    }

    private FanCalibrationData? ResolveFanCalibration()
    {
        if (FanCalibrationProvider != null)
            return FanCalibrationProvider();
        try
        {
            return ConfigurationService.Instance.GetCurrent().Fans.Calibration;
        }
        catch
        {
            return null;
        }
    }

    private void DisengageQuietIdleBaseIfEngaged(byte mode)
    {
        if (!_quietIdleBaseEngaged)
            return;

        byte restoreMode = mode is 0x00 or 0x01 or 0x04 or 0x05 or 0x06 ? mode : _runningFanProfileMode;
        if (restoreMode is not (0x00 or 0x01 or 0x04 or 0x05 or 0x06))
            restoreMode = 0x01;

        if (_hw.SetQuietIdleBase(false, restoreMode))
        {
            _quietIdleBaseEngaged = false;
            _quietIdleBaseMode = 0x01;
            _ecLatchReliefActive = false;
            _ecLatchReliefCoolSinceUtc = null;
        }
        else
            AppLogger.Log($"[SafeQuietIdle] Failed to restore native power mode 0x{restoreMode:X2}; will retry.");
    }

    private void ProcessFanCurves(HardwareTelemetry telemetry)
    {
        if (_disposed) return;
        lock (_fanControlGate)
        {
            if (_disposed || _calibratingFans) return;
            DateTime nowUtc = (FanUtcNow ?? (() => DateTime.UtcNow))();
            long nowMs = (FanTickMs ?? (() => Environment.TickCount64))();

            if (telemetry.CpuRpm > 0)
                _lastKnownCpuRpm = telemetry.CpuRpm;
            if (telemetry.GpuRpm > 0)
                _lastKnownGpuRpm = telemetry.GpuRpm;

            // Mode changes already invalidate this profile through the mode event/apply paths.
            // Avoid another ACPI query on every telemetry sample.
            byte mode = _runningFanProfileMode;
            if (_runningFanProfile == null && !_hw.TryGetPowerMode(out mode)) return;
            if (_runningFanProfileMode != mode || _runningFanProfile == null)
            {
                byte prevMode = _runningFanProfileMode;
                if (_quietIdleBaseEngaged)
                {
                    if (prevMode != 0xFF && prevMode != mode)
                    {
                        if (_hw.SetQuietIdleBase(false, mode))
                        {
                            _quietIdleBaseEngaged = false;
                            _quietIdleBaseMode = 0x01;
                        }
                    }
                    else
                    {
                        DisengageQuietIdleBaseIfEngaged(mode);
                    }
                }
                ResetFanFollower();
                _runningFanProfile = FanCurveStorage.Load(mode);
                _runningFanProfileMode = mode;
                _hw.InvalidateFanTargets();
            }

            FanCalibrationData? cal = ResolveFanCalibration();

            int gpuTemp = telemetry.GpuTemp is > 0 and <= 125 ? telemetry.GpuTemp : 0;
            bool hasValidTemp = FanCurveProfile.ValidTemperatures(telemetry.CpuTemp, telemetry.GpuTemp);
            bool emergencyBypass = _fanFollower.EmergencyActive
                || (hasValidTemp && (telemetry.CpuTemp >= 95 || (gpuTemp > 0 && gpuTemp >= 87)));

            if (_nextFanRetryUtc.HasValue)
            {
                if (!emergencyBypass && nowUtc < _nextFanRetryUtc.Value)
                {
                    LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
                    return;
                }
                _nextFanRetryUtc = null;
                _hw.InvalidateFanTargets();
            }

            if (!emergencyBypass && UpdateDustDefenderLock(nowUtc))
            {
                LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
                return;
            }

            if (hasValidTemp)
            {
                _consecutiveCpuTempMisses = 0;
                if (_sensorLossFailsafeActive)
                {
                    _sensorLossFailsafeActive = false;
                    _hw.InvalidateFanTargets();
                    _fanFollower.Reset();
                    _autoFanModeApplied = false;
                    _autoAntiThrottleActive = false;
                    AppLogger.Log("[FanControl] CPU temperature sensor recovered; resuming software fan control.");
                }
            }
            else if (_runningFanProfile.ControlMode == FanControlMode.Custom || _autoAntiThrottleActive)
            {
                if (++_consecutiveCpuTempMisses >= SensorLossFailsafeMisses && !_sensorLossFailsafeActive)
                {
                    EngageSensorLossFailsafe(mode, nowUtc);
                    LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
                    return;
                }
            }

            if (_sensorLossFailsafeActive)
            {
                LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
                return;
            }

            ThermalLimits limits = _hw.GetThermalLimits();

            if (_runningFanProfile.ControlMode == FanControlMode.Auto)
            {
                DisengageQuietIdleBaseIfEngaged(mode);
                ResetMaxSoftRampState();

                if (hasValidTemp)
                {
                    bool wasEmergency = _fanFollower.EmergencyActive;
                    _fanFollower.UpdateEmergencyState(telemetry.CpuTemp, gpuTemp);
                    if (wasEmergency != _fanFollower.EmergencyActive)
                        UpdateFanDemand();
                }

                if (_fanFollower.EmergencyActive)
                {
                    ResetAutoAntiThrottleState();
                    ResetAutoSoftReleaseState();
                    if (_sentCpuFan != 100 || _sentGpuFan != 100)
                    {
                        if (_sentManualZero || _sentCpuManualZero || _sentGpuManualZero)
                            _hw.InvalidateFanTargets();
                        _fanOverrideActive = true;
                        if (ExecuteFanWriteWithRetry(() => _hw.SetFanSpeeds(100, 100)))
                        {
                            if (_fanWriteInBackoff)
                                AppLogger.Log("[FanControl] Recovered Emergency fan override after backoff.");
                            _fanWriteInBackoff = false;
                            _sentCpuFan = 100;
                            _sentGpuFan = 100;
                            _sentManualZero = false;
                            _sentCpuManualZero = false;
                            _sentGpuManualZero = false;
                            _fanOverrideActive = true;
                            _autoFanModeApplied = _sentMaxFanMode = false;
                            UpdateFanDemand();
                        }
                        else
                        {
                            FanWriteFailed(nowUtc);
                        }
                    }
                    LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
                    return;
                }

                if (hasValidTemp && _smartBoost is { IsEnabled: true })
                {
                    if (TryStepSmoothAutoAntiThrottle(telemetry, gpuTemp, limits, cal, nowUtc, nowMs, mode))
                    {
                        LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
                        return;
                    }
                }
                else
                {
                    ResetAutoAntiThrottleState();
                }

                if (!_autoFanModeApplied)
                {
                    if (TryStepAutoSoftRelease(telemetry, cal, nowUtc, nowMs))
                    {
                        LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
                        return;
                    }

                    if (_sentManualZero || _sentCpuManualZero || _sentGpuManualZero)
                        _hw.InvalidateFanTargets();
                    if (!ExecuteFanWriteWithRetry(() => _hw.SetFanMode(0, 0)))
                    {
                        FanWriteFailed(nowUtc);
                        LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
                        return;
                    }
                    if (_fanWriteInBackoff)
                        AppLogger.Log("[FanControl] Recovered Auto fan mode after backoff.");
                    _fanWriteInBackoff = false;
                    _fanOverrideActive = false;
                    _autoFanModeApplied = true;
                    _sentCpuFan = _sentGpuFan = null;
                    _sentManualZero = false;
                    _sentCpuManualZero = false;
                    _sentGpuManualZero = false;
                    ResetAutoSoftReleaseState();
                    UpdateFanDemand();
                }
                else if (_fanWriteInBackoff)
                {
                    _fanWriteInBackoff = false;
                    UpdateFanDemand();
                }
                LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
                return;
            }
            if (_runningFanProfile.ControlMode == FanControlMode.Max)
            {
                DisengageQuietIdleBaseIfEngaged(mode);
                ResetAutoAntiThrottleState();
                ResetAutoSoftReleaseState();

                if (hasValidTemp)
                    _fanFollower.UpdateEmergencyState(telemetry.CpuTemp, gpuTemp);

                if (!_sentMaxFanMode)
                {
                    if (!_fanFollower.EmergencyActive && TryStepMaxSoftRamp(telemetry, cal, nowUtc, nowMs))
                    {
                        LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
                        return;
                    }

                    ResetMaxSoftRampState();
                    if (_sentManualZero || _sentCpuManualZero || _sentGpuManualZero)
                        _hw.InvalidateFanTargets();
                    _fanOverrideActive = true;
                    if (ExecuteFanWriteWithRetry(() => _hw.SetFanMode(1, 1)))
                    {
                        if (_fanWriteInBackoff)
                            AppLogger.Log("[FanControl] Recovered Max fan mode after backoff.");
                        _fanWriteInBackoff = false;
                        _sentMaxFanMode = _fanOverrideActive = true;
                        _autoFanModeApplied = false;
                        _sentCpuFan = _sentGpuFan = null;
                        _sentManualZero = false;
                        _sentCpuManualZero = false;
                        _sentGpuManualZero = false;
                        UpdateFanDemand();
                    }
                    else
                    {
                        FanWriteFailed(nowUtc);
                    }
                }
                LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
                return;
            }
            ResetAutoSoftReleaseState();
            ResetMaxSoftRampState();

            if (!hasValidTemp) return;
            bool useCustomSpikeFilter = _runningFanProfile.RampUpSeconds > 0;
            int atMedianCpu = useCustomSpikeFilter
                ? FanCurveFollower.PushMedian3(telemetry.CpuTemp, ref _atCpuHist0, ref _atCpuHist1, ref _atCpuHist2, ref _atCpuHistCount)
                : telemetry.CpuTemp;
            int atMedianGpu;
            if (gpuTemp > 0)
            {
                atMedianGpu = useCustomSpikeFilter
                    ? FanCurveFollower.PushMedian3(gpuTemp, ref _atGpuHist0, ref _atGpuHist1, ref _atGpuHist2, ref _atGpuHistCount)
                    : gpuTemp;
            }
            else
            {
                _atGpuHistCount = 0;
                atMedianGpu = 0;
            }

            int antiThrottleCpuTemp = telemetry.CpuTemp >= AntiThrottlePolicy.ComputeHardOverrideCpuTemp(limits.CpuLimitC)
                ? telemetry.CpuTemp
                : atMedianCpu;
            int antiThrottleGpuTemp = gpuTemp > 0 && gpuTemp >= AntiThrottlePolicy.ComputeHardOverrideGpuTemp(limits.GpuLimitC)
                ? gpuTemp
                : atMedianGpu;

            bool useDirectEc = _runningFanProfile.UseDirectEcFanControl && _hw.IsDirectEcFanControlSupported;
            var followerCal = useDirectEc
                ? PreySense.Core.Hardware.CompalDirectEcFanController.CreateLinearCalibration(
                    cal,
                    zeroRpmCapable: cal?.ManualZeroStopsFans ?? true)
                : cal;

            int smartBoostCpuFloor = 0;
            int smartBoostGpuFloor = 0;
            if (_smartBoost is { IsEnabled: true })
            {
                int minCpuRpm = FanCurveFollower.ResolveEffectiveMinRpm(_runningFanProfile.MinRpmFloor, followerCal?.Cpu);
                int maxCpuRpm = FanCurveProfile.GetMaxRpm(gpu: false, followerCal);
                int minGpuRpm = FanCurveFollower.ResolveEffectiveMinRpm(_runningFanProfile.MinRpmFloor, followerCal?.Gpu);
                int maxGpuRpm = FanCurveProfile.GetMaxRpm(gpu: true, followerCal);
                int tierFloor = _smartBoost.CurrentTier >= 2 ? Math.Min(4500, maxCpuRpm) : 0;
                smartBoostCpuFloor = Math.Max(tierFloor, AntiThrottlePolicy.ComputeCustomCpuTargetRpmFloor(antiThrottleCpuTemp, limits.CpuLimitC, minCpuRpm, maxCpuRpm));
                smartBoostGpuFloor = AntiThrottlePolicy.ComputeGpuTargetRpmFloor(antiThrottleGpuTemp, limits.GpuLimitC, minGpuRpm, maxGpuRpm);
            }

            var (cpu, gpu, _) = _fanFollower.EvaluateClosedLoop(
                telemetry.CpuTemp,
                gpuTemp,
                telemetry.CpuRpm,
                telemetry.GpuRpm,
                _runningFanProfile,
                followerCal,
                nowMs,
                minCpuRpmFloorOverride: smartBoostCpuFloor,
                minGpuRpmFloorOverride: smartBoostGpuFloor,
                thermalLimits: limits);

            bool bothFansEcAuto = _runningFanProfile.SafeQuietIdleBase
                && _runningFanProfile.UseEcAutoBelowMin
                && !_fanFollower.EmergencyActive
                && _fanFollower.LastCpuEcAuto
                && _fanFollower.LastGpuEcAuto
                && cpu == 0
                && gpu == 0;

            byte idleEcMode = cal is { IsCalibrated: true, HasIdleProbeData: true }
                ? cal.RecommendedIdleEcMode
                : (byte)0x01;
            if (idleEcMode is not (0x00 or 0x01 or 0x06))
                idleEcMode = 0x01;

            int hardOverrideCpuC = AntiThrottlePolicy.ComputeHardOverrideCpuTemp(limits.CpuLimitC);
            int hardOverrideGpuC = AntiThrottlePolicy.ComputeHardOverrideGpuTemp(limits.GpuLimitC);
            int effHardCpuTemp = useCustomSpikeFilter && _fanFollower.LastMedianCpuTemp > 0
                ? _fanFollower.LastMedianCpuTemp
                : telemetry.CpuTemp;
            int effHardGpuTemp = useCustomSpikeFilter && gpuTemp > 0 && _fanFollower.LastMedianGpuTemp > 0
                ? _fanFollower.LastMedianGpuTemp
                : gpuTemp;
            bool thermalHardDemand = _fanFollower.EmergencyActive
                || effHardCpuTemp >= hardOverrideCpuC
                || (effHardGpuTemp > 0 && effHardGpuTemp >= hardOverrideGpuC);
            bool highThermalDemand = thermalHardDemand
                || telemetry.CpuTemp >= hardOverrideCpuC
                || (gpuTemp > 0 && gpuTemp >= hardOverrideGpuC)
                || _fanFollower.LastTargetCpuRpm >= 5700.0
                || _fanFollower.LastTargetGpuRpm >= 5700.0;
            if (thermalHardDemand
                || telemetry.CpuTemp >= hardOverrideCpuC
                || (gpuTemp > 0 && gpuTemp >= hardOverrideGpuC))
                _lastHighThermalDemandUtc = nowUtc;

            if (_ecLatchReliefActive)
            {
                if (mode is not (0x04 or 0x05)
                    || !_runningFanProfile.SafeQuietIdleBase
                    || highThermalDemand
                    || gpuTemp >= 60
                    || effHardGpuTemp >= 60)
                {
                    _ecLatchReliefActive = false;
                    _ecLatchReliefCoolSinceUtc = null;
                }
                else if (telemetry.CpuTemp <= 66 && (gpuTemp <= 0 || gpuTemp <= 56))
                {
                    _ecLatchReliefCoolSinceUtc ??= nowUtc;
                    if ((nowUtc - _ecLatchReliefCoolSinceUtc.Value).TotalSeconds >= 10.0)
                    {
                        _ecLatchReliefActive = false;
                        _ecLatchReliefCoolSinceUtc = null;
                    }
                }
                else
                {
                    _ecLatchReliefCoolSinceUtc = null;
                }
            }

            bool quietIdleStateChanged = false;
            if (bothFansEcAuto && mode is 0x01 or 0x04 or 0x05)
            {
                int? cpuKnee = _runningFanProfile.CpuPoints is { Count: > 0 }
                    ? FanCurveFollower.GetFirstNonZeroPointTemp(_runningFanProfile.CpuPoints)
                    : null;
                int? gpuKnee = _runningFanProfile.GpuPoints is { Count: > 0 }
                    ? FanCurveFollower.GetFirstNonZeroPointTemp(_runningFanProfile.GpuPoints)
                    : null;
                if (!cpuKnee.HasValue && !gpuKnee.HasValue && _runningFanProfile.Stages is { Length: > 0 })
                {
                    var (mCpu, mGpu) = FanCurveProfile.MigrateFromLegacyStages(_runningFanProfile.Stages, cal);
                    cpuKnee = FanCurveFollower.GetFirstNonZeroPointTemp(mCpu);
                    gpuKnee = FanCurveFollower.GetFirstNonZeroPointTemp(mGpu);
                }

                int bridgeCpuTemp = useCustomSpikeFilter && _fanFollower.LastMedianCpuTemp > 0
                    ? _fanFollower.LastMedianCpuTemp
                    : telemetry.CpuTemp;
                int bridgeGpuTemp = useCustomSpikeFilter && gpuTemp > 0 && _fanFollower.LastMedianGpuTemp > 0
                    ? _fanFollower.LastMedianGpuTemp
                    : gpuTemp;

                byte? targetIdleBase = (_ecAutoBridge ??= new EcAutoBridgePlanner()).Evaluate(
                    mode,
                    idleEcMode,
                    bridgeCpuTemp,
                    bridgeGpuTemp,
                    cpuKnee,
                    gpuKnee,
                    _runningFanProfile.CooldownDwellSeconds,
                    _runningFanProfile.RampDownSeconds,
                    nowMs,
                    allowNativeBridge: !_ecLatchReliefActive);

                if (targetIdleBase is byte baseMode)
                {
                    if ((!_quietIdleBaseEngaged || _quietIdleBaseMode != baseMode)
                        && _hw.SetQuietIdleBase(true, mode, baseMode))
                    {
                        _quietIdleBaseEngaged = true;
                        _quietIdleBaseMode = baseMode;
                        quietIdleStateChanged = true;
                    }
                }
                else if (_quietIdleBaseEngaged)
                {
                    DisengageQuietIdleBaseIfEngaged(mode);
                    quietIdleStateChanged = !_quietIdleBaseEngaged;
                }
            }
            else
            {
                if (!bothFansEcAuto)
                {
                    if (_ecLatchReliefActive)
                        (_ecAutoBridge ??= new EcAutoBridgePlanner()).SeedFromBalancedLatchRelief();
                    else
                        (_ecAutoBridge ??= new EcAutoBridgePlanner()).SeedFromManualExit(nowMs);
                }
                else
                {
                    _ecAutoBridge?.Reset();
                }

                if (_quietIdleBaseEngaged && !_ecLatchReliefActive)
                {
                    DisengageQuietIdleBaseIfEngaged(mode);
                    quietIdleStateChanged = !_quietIdleBaseEngaged;
                }
            }

            // Opt-in 80-step Direct-EC PWM path (verified Compal AN515-58 EC 2.12 only; thermal/exit/suspend guarded).
            if (_runningFanProfile.UseDirectEcFanControl && _hw.IsDirectEcFanControlSupported)
            {
                bool directEcThermalEmergency = _fanFollower.EmergencyActive
                    || telemetry.CpuTemp >= PreySense.Core.Hardware.CompalDirectEcFanController.EmergencyCpuTempC
                    || (gpuTemp > 0 && gpuTemp >= 82);

                if (directEcThermalEmergency)
                {
                    if (_directEcOverrideActive)
                    {
                        AppLogger.Log($"[DirectEC] Thermal emergency guard (CPU {telemetry.CpuTemp}°C, GPU {gpuTemp}°C); restoring EC Auto.");
                        _hw.RestoreDirectEcFansToAuto();
                        _directEcOverrideActive = false;
                        _sentDirectEcCpuLevel = null;
                        _sentDirectEcGpuLevel = null;
                    }
                    // Fall through to standard WMI emergency cooling path below.
                }
                else
                {
                    bool allowZeroHere = _runningFanProfile.AllowZeroRpmSilentIdle
                        && _runningFanProfile.UseEcAutoBelowMin
                        && telemetry.CpuTemp > 0
                        && telemetry.CpuTemp < 65
                        && (gpuTemp <= 0 || gpuTemp < 58);

                    if (cpu == 0 && gpu == 0)
                    {
                        if (allowZeroHere)
                        {
                            ApplyDirectEcLevelsLocked(0, 0, mode, telemetry, cal, nowUtc);
                        }
                        else if (_directEcOverrideActive)
                        {
                            _hw.RestoreDirectEcFansToAuto();
                            _directEcOverrideActive = false;
                            _sentDirectEcCpuLevel = null;
                            _sentDirectEcGpuLevel = null;
                            _sentCpuFan = _sentGpuFan = null;
                        }
                        LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
                        return;
                    }

                    // Active cooling on at least one fan: because INIT=0 pauses EC auto for both fans,
                    // always assign both channels explicitly (0 only when opt-in 0 RPM is cool, else profile gentle floor).
                    var directProfile = _hw.ActiveDirectEcProfile;
                    byte maxDirectLevel = directProfile?.MaxDirectLevel ?? PreySense.Core.Hardware.CompalDirectEcFanController.MaxDirectLevel;
                    byte gentleQuietLevel = directProfile?.GentleTestLevel ?? 15;
                    byte targetCpuLvl = cpu > 0
                        ? PreySense.Core.Hardware.CompalDirectEcFanController.DutyPercentToLevel(cpu, maxDirectLevel)
                        : (allowZeroHere ? (byte)0 : gentleQuietLevel);
                    byte targetGpuLvl = gpu > 0
                        ? PreySense.Core.Hardware.CompalDirectEcFanController.DutyPercentToLevel(gpu, maxDirectLevel)
                        : (allowZeroHere ? (byte)0 : gentleQuietLevel);

                    ApplyDirectEcLevelsLocked(targetCpuLvl, targetGpuLvl, mode, telemetry, cal, nowUtc);
                    return;
                }
            }
            else if (_directEcOverrideActive)
            {
                _hw.RestoreDirectEcFansToAuto();
                _directEcOverrideActive = false;
                _sentDirectEcCpuLevel = null;
                _sentDirectEcGpuLevel = null;
            }

            bool canUseQuietSpinManualZero = _runningFanProfile.SafeQuietIdleBase
                && _runningFanProfile.UseEcAutoBelowMin
                && !_fanFollower.EmergencyActive
                && cal is { PreferManualZeroIdle: true };
            bool canUseTrueZeroRpm = _runningFanProfile.AllowZeroRpmSilentIdle
                && _runningFanProfile.UseEcAutoBelowMin
                && !_fanFollower.EmergencyActive
                && cal is { ManualZeroStopsFans: true }
                && telemetry.CpuTemp > 0
                && telemetry.CpuTemp < 55
                && (gpuTemp <= 0 || gpuTemp < 48);
            bool canUseManualZero = canUseQuietSpinManualZero || canUseTrueZeroRpm;
            bool wantManualZero = bothFansEcAuto && canUseManualZero;
            bool wantCpuManualZero = !wantManualZero
                && canUseManualZero
                && _fanFollower.LastCpuEcAuto
                && cpu == 0
                && gpu > 0
                && telemetry.CpuTemp < 75;
            bool wantGpuManualZero = !wantManualZero
                && canUseManualZero
                && _fanFollower.LastGpuEcAuto
                && gpu == 0
                && cpu > 0
                && telemetry.CpuTemp < 75
                && (gpuTemp <= 0 || gpuTemp < 55);

            bool forceOverSpeedUnlatch = !_fanFollower.EmergencyActive
                && !_sentManualZero
                && !wantManualZero
                && EvaluateOverSpeedLatchRelief(nowUtc, mode, cpu, gpu, bothFansEcAuto, telemetry, gpuTemp, cal, limits);

            bool forceWatchdogRewrite = !forceOverSpeedUnlatch && EvaluateWatchdog(
                nowUtc,
                _fanFollower.EmergencyActive,
                cpu,
                gpu,
                gpuTemp,
                _fanFollower.LastTargetCpuRpm,
                _fanFollower.LastTargetGpuRpm,
                telemetry.CpuRpm,
                telemetry.GpuRpm);

            if (!forceOverSpeedUnlatch
                && !forceWatchdogRewrite
                && !quietIdleStateChanged
                && _sentCpuFan == cpu
                && _sentGpuFan == gpu
                && _sentManualZero == wantManualZero
                && _sentCpuManualZero == wantCpuManualZero
                && _sentGpuManualZero == wantGpuManualZero)
            {
                LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
                return;
            }

            if (forceWatchdogRewrite)
            {
                AppLogger.Log($"[FanWatchdog] Sustained RPM divergence detected (CPU {telemetry.CpuRpm}/{_fanFollower.LastTargetCpuRpm:F0}, GPU {telemetry.GpuRpm}/{_fanFollower.LastTargetGpuRpm:F0}); invalidating and rewriting EC fan speeds ({cpu}/{gpu}%).");
                _hw.InvalidateFanTargets();
                _lastWatchdogRewriteUtc = nowUtc;
                _watchdogCpuDivergeStartUtc = null;
                _watchdogGpuDivergeStartUtc = null;
            }
            else if ((_sentManualZero && !wantManualZero)
                || (_sentCpuManualZero && !wantCpuManualZero)
                || (_sentGpuManualZero && !wantGpuManualZero))
            {
                _hw.InvalidateFanTargets();
            }

            _fanOverrideActive = true;
            if (ExecuteFanWriteWithRetry(() => wantManualZero
                ? _hw.TrySetManualZeroFans()
                : (wantCpuManualZero || wantGpuManualZero)
                    ? _hw.SetFanSpeedsWithManualZero((byte)cpu, (byte)gpu, wantCpuManualZero, wantGpuManualZero)
                    : _hw.SetFanSpeeds((byte)cpu, (byte)gpu)))
            {
                if (_fanWriteInBackoff)
                    AppLogger.Log("[FanControl] Recovered Custom fan control after backoff.");
                _fanWriteInBackoff = false;
                _sentCpuFan = cpu;
                _sentGpuFan = gpu;
                _sentManualZero = wantManualZero;
                _sentCpuManualZero = wantCpuManualZero;
                _sentGpuManualZero = wantGpuManualZero;
                _fanOverrideActive = true;
                _autoFanModeApplied = _sentMaxFanMode = false;
            }
            else
            {
                FanWriteFailed(nowUtc);
            }

            LogDiagnosticSample(mode, _runningFanProfile.ControlMode, telemetry, cal);
        }
    }

    private bool TryStepSmoothAutoAntiThrottle(
        HardwareTelemetry telemetry,
        int gpuTemp,
        ThermalLimits limits,
        FanCalibrationData? cal,
        DateTime nowUtc,
        long nowMs,
        byte mode)
    {
        if (_runningFanProfile == null)
            return false;

        double dtSec = _autoAtLastMs > 0 && nowMs > _autoAtLastMs
            ? Math.Clamp((nowMs - _autoAtLastMs) / 1000.0, 0.05, 5.0)
            : 1.0;
        _autoAtLastMs = nowMs;

        const double tauTempSec = 1.35;
        double alpha = 1.0 - Math.Exp(-dtSec / tauTempSec);

        if (double.IsNaN(_autoAtFilteredCpuTemp))
            _autoAtFilteredCpuTemp = telemetry.CpuTemp;
        else
            _autoAtFilteredCpuTemp += alpha * (telemetry.CpuTemp - _autoAtFilteredCpuTemp);

        if (telemetry.CpuTemp >= AntiThrottlePolicy.ComputeHardOverrideCpuTemp(limits.CpuLimitC))
            _autoAtFilteredCpuTemp = Math.Max(_autoAtFilteredCpuTemp, telemetry.CpuTemp);

        if (gpuTemp > 0)
        {
            if (double.IsNaN(_autoAtFilteredGpuTemp) || _autoAtFilteredGpuTemp <= 0.0)
                _autoAtFilteredGpuTemp = gpuTemp;
            else
                _autoAtFilteredGpuTemp += alpha * (gpuTemp - _autoAtFilteredGpuTemp);

            if (gpuTemp >= AntiThrottlePolicy.ComputeHardOverrideGpuTemp(limits.GpuLimitC))
                _autoAtFilteredGpuTemp = Math.Max(_autoAtFilteredGpuTemp, gpuTemp);
        }
        else
        {
            _autoAtFilteredGpuTemp = 0.0;
        }

        int effCpuTemp = (int)Math.Round(_autoAtFilteredCpuTemp, MidpointRounding.AwayFromZero);
        int effGpuTemp = gpuTemp > 0 ? (int)Math.Round(_autoAtFilteredGpuTemp, MidpointRounding.AwayFromZero) : 0;

        double cpuFrac = AntiThrottlePolicy.ComputeCpuBoostFraction(effCpuTemp, limits.CpuLimitC);
        double gpuFrac = AntiThrottlePolicy.ComputeGpuBoostFraction(effGpuTemp, limits.GpuLimitC);
        bool shouldEngage = cpuFrac > 0.0 || gpuFrac > 0.0;
        bool cpuHoldBand = _autoAntiThrottleActive && effCpuTemp > limits.CpuLimitC - 15;
        bool gpuHoldBand = _autoAntiThrottleActive && effGpuTemp > 0 && effGpuTemp > limits.GpuLimitC - 9;
        bool shouldHoldBand = cpuHoldBand || gpuHoldBand;

        if (!shouldEngage && !shouldHoldBand && !_autoAntiThrottleActive)
            return false;

        int minCpuRpm = FanCurveFollower.ResolveEffectiveMinRpm(_runningFanProfile.MinRpmFloor, cal?.Cpu);
        int maxCpuRpm = FanCurveProfile.GetMaxRpm(gpu: false, cal);
        int minGpuRpm = FanCurveFollower.ResolveEffectiveMinRpm(_runningFanProfile.MinRpmFloor, cal?.Gpu);
        int maxGpuRpm = FanCurveProfile.GetMaxRpm(gpu: true, cal);

        int desiredCpuRpm = (shouldEngage || shouldHoldBand)
            ? AntiThrottlePolicy.ComputeCpuTargetRpmFloor(effCpuTemp, limits.CpuLimitC, minCpuRpm, maxCpuRpm)
            : 0;
        if (cpuHoldBand)
            desiredCpuRpm = Math.Max(desiredCpuRpm, minCpuRpm);

        int desiredGpuRpm = (shouldEngage || shouldHoldBand)
            ? AntiThrottlePolicy.ComputeGpuTargetRpmFloor(effGpuTemp, limits.GpuLimitC, minGpuRpm, maxGpuRpm)
            : 0;
        if (gpuHoldBand)
            desiredGpuRpm = Math.Max(desiredGpuRpm, minGpuRpm);

        bool wasActive = _autoAntiThrottleActive;
        _autoAntiThrottleActive = true;

        int rampUp = Math.Max(1, _runningFanProfile.RampUpSeconds);
        int rampDown = Math.Max(1, _runningFanProfile.RampDownSeconds);
        int dwellSec = Math.Clamp(_runningFanProfile.CooldownDwellSeconds, 0, 10);

        if (!wasActive || double.IsNaN(_autoAtCpuRpm))
        {
            int seedCpu = telemetry.CpuRpm > 0 ? telemetry.CpuRpm : (_lastKnownCpuRpm > 0 ? _lastKnownCpuRpm : minCpuRpm);
            _autoAtCpuRpm = Math.Clamp(seedCpu, minCpuRpm, maxCpuRpm);
        }
        if (!wasActive || double.IsNaN(_autoAtGpuRpm))
        {
            int seedGpu = telemetry.GpuRpm > 0 ? telemetry.GpuRpm : (_lastKnownGpuRpm > 0 ? _lastKnownGpuRpm : minGpuRpm);
            _autoAtGpuRpm = Math.Clamp(seedGpu, minGpuRpm, maxGpuRpm);
        }

        double cpuTarget = desiredCpuRpm > 0 ? Math.Clamp(desiredCpuRpm, minCpuRpm, maxCpuRpm) : minCpuRpm;
        double gpuTarget = desiredGpuRpm > 0 ? Math.Clamp(desiredGpuRpm, minGpuRpm, maxGpuRpm) : minGpuRpm;

        bool cpuDone = StepAntiThrottleSingleAxis(ref _autoAtCpuRpm, ref _autoAtCpuDescentSinceMs, desiredCpuRpm, cpuTarget, minCpuRpm, dtSec, rampUp, rampDown, dwellSec, nowMs);
        bool gpuDone = StepAntiThrottleSingleAxis(ref _autoAtGpuRpm, ref _autoAtGpuDescentSinceMs, desiredGpuRpm, gpuTarget, minGpuRpm, dtSec, rampUp, rampDown, dwellSec, nowMs);

        if (!shouldEngage && !shouldHoldBand && cpuDone && gpuDone)
        {
            ResetAutoAntiThrottleState();
            return false;
        }

        int cpuDuty = (desiredCpuRpm > 0 || !cpuDone)
            ? FanCurveProfile.ConvertRpmToDuty((int)Math.Round(_autoAtCpuRpm, MidpointRounding.AwayFromZero), gpu: false, cal)
            : 0;
        int gpuDuty = (desiredGpuRpm > 0 || !gpuDone)
            ? FanCurveProfile.ConvertRpmToDuty((int)Math.Round(_autoAtGpuRpm, MidpointRounding.AwayFromZero), gpu: true, cal)
            : 0;

        if (cpuDuty <= 0 && gpuDuty <= 0)
        {
            ResetAutoAntiThrottleState();
            return false;
        }

        if (_sentCpuFan != cpuDuty || _sentGpuFan != gpuDuty || _autoFanModeApplied)
        {
            _fanOverrideActive = true;
            if (ExecuteFanWriteWithRetry(() => _hw.SetFanSpeeds((byte)cpuDuty, (byte)gpuDuty)))
            {
                _fanWriteInBackoff = false;
                _sentCpuFan = cpuDuty;
                _sentGpuFan = gpuDuty;
                _sentManualZero = false;
                _sentCpuManualZero = false;
                _sentGpuManualZero = false;
                _autoFanModeApplied = false;
                _sentMaxFanMode = false;
                UpdateFanDemand();
            }
            else
            {
                FanWriteFailed(nowUtc);
            }
        }
        return true;
    }

    private static bool StepAntiThrottleSingleAxis(
        ref double currentRpm,
        ref long? descentSinceMs,
        int desiredFloorRpm,
        double clampedTargetRpm,
        int minRpm,
        double dtSec,
        int rampUp,
        int rampDown,
        int dwellSec,
        long nowMs)
    {
        bool wantsDescent = desiredFloorRpm <= 0 || clampedTargetRpm < currentRpm - 15.0;
        if (wantsDescent && dwellSec > 0)
        {
            descentSinceMs ??= nowMs;
            if (nowMs - descentSinceMs.Value < dwellSec * 1000L)
                return false;
        }
        else if (!wantsDescent)
        {
            descentSinceMs = null;
        }

        currentRpm = FanCurveFollower.StepTransitionRpm(currentRpm, clampedTargetRpm, dtSec, rampUp, rampDown);
        return desiredFloorRpm <= 0 && currentRpm <= minRpm + 100.0;
    }

    private bool TryStepAutoSoftRelease(
        HardwareTelemetry telemetry,
        FanCalibrationData? cal,
        DateTime nowUtc,
        long nowMs)
    {
        if (_runningFanProfile == null || !_fanOverrideActive || _runningFanProfile.RampDownSeconds <= 0)
            return false;

        int minCpuRpm = FanCurveFollower.ResolveEffectiveMinRpm(_runningFanProfile.MinRpmFloor, cal?.Cpu);
        int minGpuRpm = FanCurveFollower.ResolveEffectiveMinRpm(_runningFanProfile.MinRpmFloor, cal?.Gpu);
        int autoBaseCpu = Math.Max(minCpuRpm, cal?.GetRecommendedIdleAutoRpm(false) is > 0 and int c ? c : 2300);
        int autoBaseGpu = Math.Max(minGpuRpm, cal?.GetRecommendedIdleAutoRpm(true) is > 0 and int g ? g : 2300);

        if (!_autoSoftReleaseActive)
        {
            int curCpu = telemetry.CpuRpm > 0 ? telemetry.CpuRpm : _lastKnownCpuRpm;
            int curGpu = telemetry.GpuRpm > 0 ? telemetry.GpuRpm : _lastKnownGpuRpm;
            if (curCpu <= 0 && curGpu <= 0)
                return false;
            if (curCpu <= autoBaseCpu + 350 && curGpu <= autoBaseGpu + 350)
                return false;

            _autoSoftReleaseActive = true;
            _autoSoftReleaseStartUtc = nowUtc;
            _autoSoftReleaseCpuRpm = curCpu > 0 ? curCpu : autoBaseCpu;
            _autoSoftReleaseGpuRpm = curGpu > 0 ? curGpu : autoBaseGpu;
            _autoSoftReleaseLastMs = nowMs;
            UpdateFanDemand();
        }

        if ((nowUtc - _autoSoftReleaseStartUtc).TotalSeconds >= 6.0)
        {
            ResetAutoSoftReleaseState();
            return false;
        }

        double dtSec = _autoSoftReleaseLastMs > 0 && nowMs > _autoSoftReleaseLastMs
            ? Math.Clamp((nowMs - _autoSoftReleaseLastMs) / 1000.0, 0.05, 5.0)
            : 1.0;
        _autoSoftReleaseLastMs = nowMs;

        int rampDown = Math.Max(1, _runningFanProfile.RampDownSeconds);
        _autoSoftReleaseCpuRpm = FanCurveFollower.StepTransitionRpm(_autoSoftReleaseCpuRpm, autoBaseCpu, dtSec, rampUpSeconds: 1, rampDownSeconds: rampDown);
        _autoSoftReleaseGpuRpm = FanCurveFollower.StepTransitionRpm(_autoSoftReleaseGpuRpm, autoBaseGpu, dtSec, rampUpSeconds: 1, rampDownSeconds: rampDown);

        if (_autoSoftReleaseCpuRpm <= autoBaseCpu + 150.0 && _autoSoftReleaseGpuRpm <= autoBaseGpu + 150.0)
        {
            ResetAutoSoftReleaseState();
            return false;
        }

        int cpuDuty = FanCurveProfile.ConvertRpmToDuty((int)Math.Round(_autoSoftReleaseCpuRpm, MidpointRounding.AwayFromZero), gpu: false, cal);
        int gpuDuty = FanCurveProfile.ConvertRpmToDuty((int)Math.Round(_autoSoftReleaseGpuRpm, MidpointRounding.AwayFromZero), gpu: true, cal);

        if (_sentCpuFan != cpuDuty || _sentGpuFan != gpuDuty)
        {
            _fanOverrideActive = true;
            if (ExecuteFanWriteWithRetry(() => _hw.SetFanSpeeds((byte)cpuDuty, (byte)gpuDuty)))
            {
                _fanWriteInBackoff = false;
                _sentCpuFan = cpuDuty;
                _sentGpuFan = gpuDuty;
                _sentManualZero = false;
                _sentCpuManualZero = false;
                _sentGpuManualZero = false;
                _sentMaxFanMode = false;
                _autoFanModeApplied = false;
            }
            else
            {
                FanWriteFailed(nowUtc);
            }
        }
        return true;
    }

    private bool TryStepMaxSoftRamp(
        HardwareTelemetry telemetry,
        FanCalibrationData? cal,
        DateTime nowUtc,
        long nowMs)
    {
        if (_runningFanProfile == null || _runningFanProfile.RampUpSeconds <= 0)
            return false;

        int maxCpuRpm = FanCurveProfile.GetMaxRpm(gpu: false, cal);
        int maxGpuRpm = FanCurveProfile.GetMaxRpm(gpu: true, cal);

        if (!_maxSoftRampActive)
        {
            int curCpu = telemetry.CpuRpm > 0 ? telemetry.CpuRpm : _lastKnownCpuRpm;
            int curGpu = telemetry.GpuRpm > 0 ? telemetry.GpuRpm : _lastKnownGpuRpm;
            if (curCpu <= 0 && curGpu <= 0)
                return false;
            if (curCpu >= maxCpuRpm - 400 && curGpu >= maxGpuRpm - 400)
                return false;

            _maxSoftRampActive = true;
            _maxSoftRampStartUtc = nowUtc;
            _maxSoftRampCpuRpm = curCpu > 0 ? curCpu : 2200;
            _maxSoftRampGpuRpm = curGpu > 0 ? curGpu : 2200;
            _maxSoftRampLastMs = nowMs;
            UpdateFanDemand();
        }

        if ((nowUtc - _maxSoftRampStartUtc).TotalSeconds >= 6.0)
        {
            ResetMaxSoftRampState();
            return false;
        }

        double dtSec = _maxSoftRampLastMs > 0 && nowMs > _maxSoftRampLastMs
            ? Math.Clamp((nowMs - _maxSoftRampLastMs) / 1000.0, 0.05, 5.0)
            : 1.0;
        _maxSoftRampLastMs = nowMs;

        int rampUp = Math.Max(1, _runningFanProfile.RampUpSeconds);
        _maxSoftRampCpuRpm = FanCurveFollower.StepTransitionRpm(_maxSoftRampCpuRpm, maxCpuRpm, dtSec, rampUpSeconds: rampUp, rampDownSeconds: 1);
        _maxSoftRampGpuRpm = FanCurveFollower.StepTransitionRpm(_maxSoftRampGpuRpm, maxGpuRpm, dtSec, rampUpSeconds: rampUp, rampDownSeconds: 1);

        int cpuDuty = FanCurveProfile.ConvertRpmToDuty((int)Math.Round(_maxSoftRampCpuRpm, MidpointRounding.AwayFromZero), gpu: false, cal);
        int gpuDuty = FanCurveProfile.ConvertRpmToDuty((int)Math.Round(_maxSoftRampGpuRpm, MidpointRounding.AwayFromZero), gpu: true, cal);

        if ((cpuDuty >= 95 && gpuDuty >= 95)
            || (_maxSoftRampCpuRpm >= maxCpuRpm - 150.0 && _maxSoftRampGpuRpm >= maxGpuRpm - 150.0))
        {
            ResetMaxSoftRampState();
            return false;
        }

        if (_sentCpuFan != cpuDuty || _sentGpuFan != gpuDuty)
        {
            _fanOverrideActive = true;
            if (ExecuteFanWriteWithRetry(() => _hw.SetFanSpeeds((byte)cpuDuty, (byte)gpuDuty)))
            {
                _fanWriteInBackoff = false;
                _sentCpuFan = cpuDuty;
                _sentGpuFan = gpuDuty;
                _sentManualZero = false;
                _sentCpuManualZero = false;
                _sentGpuManualZero = false;
                _autoFanModeApplied = false;
                _sentMaxFanMode = false;
            }
            else
            {
                FanWriteFailed(nowUtc);
            }
        }
        return true;
    }

    private bool EvaluateOverSpeedLatchRelief(
        DateTime nowUtc,
        byte mode,
        int cpuDuty,
        int gpuDuty,
        bool bothFansEcAuto,
        HardwareTelemetry telemetry,
        int gpuTemp,
        FanCalibrationData? cal,
        ThermalLimits limits)
    {
        _ = cal;
        _ = bothFansEcAuto;

        int hardOverrideCpuC = AntiThrottlePolicy.ComputeHardOverrideCpuTemp(limits.CpuLimitC);
        int hardOverrideGpuC = AntiThrottlePolicy.ComputeHardOverrideGpuTemp(limits.GpuLimitC);
        int effCpuTemp = _fanFollower.LastMedianCpuTemp > 0 ? _fanFollower.LastMedianCpuTemp : telemetry.CpuTemp;
        int effGpuTemp = gpuTemp > 0 && _fanFollower.LastMedianGpuTemp > 0 ? _fanFollower.LastMedianGpuTemp : gpuTemp;

        bool recentHighThermalDemand = _lastHighThermalDemandUtc.HasValue
            && (nowUtc - _lastHighThermalDemandUtc.Value).TotalSeconds < 30.0;

        bool thermallySafe = !recentHighThermalDemand
            && telemetry.CpuTemp <= Math.Min(hardOverrideCpuC - 3, 84)
            && (gpuTemp <= 0 || gpuTemp <= Math.Min(hardOverrideGpuC - 2, 68))
            && effCpuTemp <= Math.Min(hardOverrideCpuC - 5, 81)
            && (effGpuTemp <= 0 || effGpuTemp <= Math.Min(hardOverrideGpuC - 4, 66));

        bool cpuManualLatched = cpuDuty > 0
            && cpuDuty <= 45
            && _fanFollower.LastTargetCpuRpm > 0
            && _fanFollower.LastTargetCpuRpm < 5700.0
            && telemetry.CpuRpm > _fanFollower.LastTargetCpuRpm + 900
            && telemetry.CpuRpm < 9500;

        bool cpuAutoLatched = cpuDuty == 0
            && mode is 0x04 or 0x05
            && !_quietIdleBaseEngaged
            && telemetry.CpuRpm >= 5800
            && telemetry.CpuRpm < 9500;

        bool gpuManualLatched = gpuDuty > 0
            && gpuDuty <= 45
            && _fanFollower.LastTargetGpuRpm > 0
            && _fanFollower.LastTargetGpuRpm < 5700.0
            && telemetry.GpuRpm > _fanFollower.LastTargetGpuRpm + 900
            && telemetry.GpuRpm < 9500;

        bool gpuAutoLatched = gpuDuty == 0
            && mode is 0x04 or 0x05
            && !_quietIdleBaseEngaged
            && (gpuTemp <= 0 || gpuTemp <= 70)
            && telemetry.GpuRpm >= 5900
            && telemetry.GpuRpm < 9500;

        bool latchedHigh = thermallySafe && (cpuManualLatched || cpuAutoLatched || gpuManualLatched || gpuAutoLatched);

        if (!latchedHigh)
        {
            _overSpeedLatchStartUtc = null;
            return false;
        }

        _overSpeedLatchStartUtc ??= nowUtc;
        if ((nowUtc - _overSpeedLatchStartUtc.Value).TotalSeconds < 5.0)
            return false;

        if (_lastOverSpeedUnlatchUtc.HasValue && (nowUtc - _lastOverSpeedUnlatchUtc.Value).TotalSeconds < 15.0)
            return false;

        AppLogger.Log($"[FanControl] EC over-speed latch detected (CPU {telemetry.CpuRpm}/{_fanFollower.LastTargetCpuRpm:F0} RPM @{cpuDuty}%, GPU {telemetry.GpuRpm}/{_fanFollower.LastTargetGpuRpm:F0} RPM @{gpuDuty}%); engaging Balanced EC base + Auto reset.");
        if (mode is 0x04 or 0x05 && _runningFanProfile is { SafeQuietIdleBase: true })
        {
            if (_quietIdleBaseEngaged && _quietIdleBaseMode == 0x01)
            {
                _ecLatchReliefActive = true;
                _ecLatchReliefCoolSinceUtc = null;
            }
            else if (_hw.SetQuietIdleBase(true, mode, 0x01))
            {
                _quietIdleBaseEngaged = true;
                _quietIdleBaseMode = 0x01;
                _ecLatchReliefActive = true;
                _ecLatchReliefCoolSinceUtc = null;
                (_ecAutoBridge ??= new EcAutoBridgePlanner()).SeedFromBalancedLatchRelief();
            }
        }

        _hw.SetFanMode(0, 0);
        (FanRetryWait ?? Thread.Sleep)(150);
        _hw.InvalidateFanTargets();
        _lastOverSpeedUnlatchUtc = nowUtc;
        _overSpeedLatchStartUtc = null;
        return true;
    }

    private bool EvaluateWatchdog(
        DateTime nowUtc,
        bool emergencyActive,
        int cpuDuty,
        int gpuDuty,
        int gpuTemp,
        double targetCpuRpm,
        double targetGpuRpm,
        int measuredCpuRpm,
        int measuredGpuRpm)
    {
        bool hasActiveManualTargets = (_sentCpuFan.HasValue && _sentGpuFan.HasValue)
            || (_directEcOverrideActive && _sentDirectEcCpuLevel.HasValue && _sentDirectEcGpuLevel.HasValue);
        if (emergencyActive || !hasActiveManualTargets)
        {
            _watchdogCpuDivergeStartUtc = null;
            _watchdogGpuDivergeStartUtc = null;
            return false;
        }

        bool cpuDiverged = UpdateSensorWatchdog(
            nowUtc,
            active: cpuDuty > 0 && measuredCpuRpm >= 0,
            duty: cpuDuty,
            targetRpm: targetCpuRpm,
            measuredRpm: measuredCpuRpm,
            ref _watchdogCpuRefTargetRpm,
            ref _watchdogCpuDivergeStartUtc);

        bool gpuDiverged = UpdateSensorWatchdog(
            nowUtc,
            active: gpuDuty > 0 && measuredGpuRpm >= 0,
            duty: gpuDuty,
            targetRpm: targetGpuRpm,
            measuredRpm: measuredGpuRpm,
            ref _watchdogGpuRefTargetRpm,
            ref _watchdogGpuDivergeStartUtc);

        if (!cpuDiverged && !gpuDiverged)
            return false;

        if (_lastWatchdogRewriteUtc.HasValue && (nowUtc - _lastWatchdogRewriteUtc.Value).TotalSeconds < 15.0)
            return false;

        return true;
    }

    private static bool UpdateSensorWatchdog(
        DateTime nowUtc,
        bool active,
        int duty,
        double targetRpm,
        int measuredRpm,
        ref double refTargetRpm,
        ref DateTime? divergeStartUtc)
    {
        if (!active || targetRpm <= 0.0)
        {
            divergeStartUtc = null;
            refTargetRpm = targetRpm;
            return false;
        }

        if (double.IsNaN(refTargetRpm))
        {
            refTargetRpm = targetRpm;
        }
        else if (Math.Abs(targetRpm - refTargetRpm) >= 100.0)
        {
            refTargetRpm = targetRpm;
            divergeStartUtc = null;
            return false;
        }

        // Reject transient EC garbage tach readings (>9500 RPM) from triggering false rewrites.
        if (measuredRpm > 9500)
            return false;

        // If fan is physically stalled (0 RPM while commanded >= 20% duty), recover faster (5s).
        if (measuredRpm == 0 && duty >= 20)
        {
            divergeStartUtc ??= nowUtc;
            return (nowUtc - divergeStartUtc.Value).TotalSeconds >= 5.0;
        }

        // Do not thrash EC with repeated rewrites when duty is already saturated in the error direction
        // (e.g. physical fan tops out at 5500 RPM at 100% duty while target is 6200 RPM).
        if ((duty >= 100 && measuredRpm < targetRpm && measuredRpm > 0)
            || (duty <= 1 && measuredRpm > targetRpm))
        {
            divergeStartUtc = null;
            return false;
        }

        if (Math.Abs(measuredRpm - targetRpm) > 600.0)
        {
            divergeStartUtc ??= nowUtc;
            return (nowUtc - divergeStartUtc.Value).TotalSeconds >= 15.0;
        }

        divergeStartUtc = null;
        return false;
    }

    private void LogDiagnosticSample(byte mode, FanControlMode controlMode, HardwareTelemetry telemetry, FanCalibrationData? cal)
    {
        if (!FanDiagnosticLogger.Shared.Enabled || telemetry.CpuTemp <= 0)
            return;

        int cpuTargetRpm = _fanFollower.EmergencyActive || controlMode == FanControlMode.Max
            ? FanCurveProfile.GetMaxRpm(gpu: false, cal)
            : controlMode == FanControlMode.Custom
                ? (int)Math.Round(_fanFollower.LastTargetCpuRpm, MidpointRounding.AwayFromZero)
                : 0;
        int gpuTargetRpm = _fanFollower.EmergencyActive || controlMode == FanControlMode.Max
            ? FanCurveProfile.GetMaxRpm(gpu: true, cal)
            : controlMode == FanControlMode.Custom
                ? (int)Math.Round(_fanFollower.LastTargetGpuRpm, MidpointRounding.AwayFromZero)
                : 0;
        int sentCpu = controlMode == FanControlMode.Max ? 100
            : _fanFollower.EmergencyActive ? (_sentCpuFan ?? 100)
            : controlMode == FanControlMode.Auto ? 0 : (_sentCpuFan ?? 0);
        int sentGpu = controlMode == FanControlMode.Max ? 100
            : _fanFollower.EmergencyActive ? (_sentGpuFan ?? 100)
            : controlMode == FanControlMode.Auto ? 0 : (_sentGpuFan ?? 0);
        string ecState = controlMode switch
        {
            FanControlMode.Max => "Max",
            FanControlMode.Auto => _fanFollower.EmergencyActive ? "Custom" : "Auto",
            _ => (_fanFollower.LastCpuEcAuto || _fanFollower.LastGpuEcAuto) ? "MixedAuto" : "Custom"
        };

        FanDiagnosticLogger.Shared.Log(
            powerMode: ProfileManager.ModeToProfileName(mode),
            controlMode: controlMode.ToString(),
            cpuTempC: telemetry.CpuTemp,
            gpuTempC: telemetry.GpuTemp,
            cpuTargetRpm: cpuTargetRpm,
            gpuTargetRpm: gpuTargetRpm,
            sentCpuDuty: sentCpu,
            sentGpuDuty: sentGpu,
            measuredCpuRpm: telemetry.CpuRpm,
            measuredGpuRpm: telemetry.GpuRpm,
            ecState: ecState,
            emergencyActive: _fanFollower.EmergencyActive);
    }

    private bool UpdateDustDefenderLock(DateTime nowUtc)
    {
        if (!_dustDefenderSupported.HasValue)
            _dustDefenderSupported = _hw.IsDustDefenderSupported();

        if (!_dustDefenderSupported.Value)
            return false;

        if (!_dustDefenderActive && nowUtc < _nextDustDefenderCheckUtc)
            return false;

        if (_dustDefenderActive && _dustDefenderSinceUtc.HasValue && (nowUtc - _dustDefenderSinceUtc.Value).TotalMinutes >= 10.0)
        {
            _dustDefenderActive = false;
            _dustDefenderSinceUtc = null;
            _nextDustDefenderCheckUtc = nowUtc.AddSeconds(5);
            _hw.InvalidateFanTargets();
            _sentCpuFan = _sentGpuFan = null;
            _autoFanModeApplied = false;
            _sentMaxFanMode = false;
            AppLogger.Log("[DustDefender] 10-minute safety cap reached; resuming fan control.");
            return false;
        }

        if (nowUtc < _nextDustDefenderCheckUtc)
            return _dustDefenderActive;

        _nextDustDefenderCheckUtc = nowUtc.AddSeconds(5);
        bool running = false;
        try { running = _hw.IsDustDefenderRunning(); }
        catch { running = false; }

        if (running && !_dustDefenderActive)
        {
            _dustDefenderActive = true;
            _dustDefenderSinceUtc = nowUtc;
            AppLogger.Log("[DustDefender] Firmware reverse-spin active; pausing fan writes.");
        }
        else if (!running && _dustDefenderActive)
        {
            _dustDefenderActive = false;
            _dustDefenderSinceUtc = null;
            _hw.InvalidateFanTargets();
            _sentCpuFan = _sentGpuFan = null;
            _autoFanModeApplied = false;
            _sentMaxFanMode = false;
            AppLogger.Log("[DustDefender] Completed; resuming fan control.");
        }

        return _dustDefenderActive;
    }

    private void EngageSensorLossFailsafe(byte mode, DateTime nowUtc)
    {
        _autoAntiThrottleActive = false;
        _ecLatchReliefActive = false;
        _ecLatchReliefCoolSinceUtc = null;
        DisengageQuietIdleBaseIfEngaged(mode);
        _hw.InvalidateFanTargets();
        if (!ExecuteFanWriteWithRetry(() => _hw.SetFanMode(0, 0)))
        {
            FanWriteFailed(nowUtc);
            return;
        }
        _sensorLossFailsafeActive = true;
        _fanWriteInBackoff = false;
        _fanOverrideActive = false;
        _autoFanModeApplied = true;
        _sentMaxFanMode = false;
        _sentCpuFan = _sentGpuFan = null;
        _sentManualZero = false;
        _sentCpuManualZero = false;
        _sentGpuManualZero = false;
        UpdateFanDemand();

        const string notice = "CPU temperature sensor lost; fans returned to firmware Auto.";
        AppLogger.Log("[FanControl] " + notice);
        FanNoticeRaised?.Invoke(this, notice);
        Views.ModeToastWindow.ShowNotice(notice);
        _dispatcher?.InvokeAsync(() => DiagnosticMessage = notice);
    }

    private void FanWriteFailed(DateTime nowUtc)
    {
        _nextFanRetryUtc = nowUtc.AddSeconds(10);
        _fanWriteInBackoff = true;
        _sentCpuFan = _sentGpuFan = null;
        _sentManualZero = false;
        _sentCpuManualZero = false;
        _sentGpuManualZero = false;
        _sentMaxFanMode = false;
        _autoFanModeApplied = false;
        UpdateFanDemand();
        const string notice = "Fan control write failed. Retrying in 10s.";
        AppLogger.Log("[FanControl] All 3 WMI retries failed; backing off 10s before automatic recovery.");
        FanNoticeRaised?.Invoke(this, notice);
        Views.ModeToastWindow.ShowNotice(notice);
        _dispatcher?.InvokeAsync(() => DiagnosticMessage = notice);
    }

    private void RestoreFanMode()
    {
        if (_fanControlGate == null || _fanFollower == null)
            return;

        lock (_fanControlGate)
        {
            byte prevMode = _runningFanProfileMode;
            ResetFanFollower();
            if (!_hw.TryGetPowerMode(out byte mode))
            {
                DisengageQuietIdleBaseIfEngaged(prevMode);
                _fanWriteInBackoff = true;
                return;
            }
            if (_quietIdleBaseEngaged)
            {
                if (prevMode != 0xFF && prevMode != mode)
                {
                    if (_hw.SetQuietIdleBase(false, mode))
                    {
                        _quietIdleBaseEngaged = false;
                        _quietIdleBaseMode = 0x01;
                    }
                }
                else
                {
                    DisengageQuietIdleBaseIfEngaged(mode);
                }
            }
            _runningFanProfile = FanCurveStorage.Load(mode);
            _runningFanProfileMode = mode;
            _hw.InvalidateFanTargets();
            if (_runningFanProfile.ControlMode != FanControlMode.Custom)
            {
                bool hasTachHistory = _lastKnownCpuRpm > 0 || _lastKnownGpuRpm > 0;
                bool expectSoftAutoRelease = _runningFanProfile.ControlMode == FanControlMode.Auto
                    && _fanOverrideActive
                    && _runningFanProfile.RampDownSeconds > 0
                    && hasTachHistory;
                bool expectSoftMaxRamp = _runningFanProfile.ControlMode == FanControlMode.Max
                    && _runningFanProfile.RampUpSeconds > 0
                    && hasTachHistory;

                UpdateFanDemand();
                if (!expectSoftAutoRelease && !expectSoftMaxRamp)
                    ProcessFanCurves(default);
                return;
            }
            UpdateFanDemand();
            // Custom fan control waits for the next shared sample.
        }
    }

    internal void ReleaseCustomFans()
    {
        lock (_fanControlGate)
        {
            _ecLatchReliefActive = false;
            _ecLatchReliefCoolSinceUtc = null;
            DisengageQuietIdleBaseIfEngaged(_runningFanProfileMode);
            if (_directEcOverrideActive)
            {
                _hw.RestoreDirectEcFansToAuto();
                _directEcOverrideActive = false;
                _sentDirectEcCpuLevel = null;
                _sentDirectEcGpuLevel = null;
            }
            if (!_fanOverrideActive) return;
            try
            {
                if (_sentManualZero || _sentCpuManualZero || _sentGpuManualZero)
                    _hw.InvalidateFanTargets();
                _autoFanModeApplied = _hw.SetFanMode(0, 0);
                if (_autoFanModeApplied)
                {
                    _fanOverrideActive = _sentMaxFanMode = false;
                    _sentCpuFan = _sentGpuFan = null;
                    _sentManualZero = false;
                    _sentCpuManualZero = false;
                    _sentGpuManualZero = false;
                }
            }
            catch (Exception ex) { AppLogger.Log($"Could not return fans to Auto: {ex.Message}"); }
        }
    }

    private void ApplyDirectEcLevelsLocked(
        byte cpuLevel,
        byte gpuLevel,
        byte mode,
        HardwareTelemetry telemetry,
        FanCalibrationData? cal,
        DateTime nowUtc)
    {
        if (_directEcOverrideActive
            && _sentDirectEcCpuLevel == cpuLevel
            && _sentDirectEcGpuLevel == gpuLevel)
        {
            LogDiagnosticSample(mode, _runningFanProfile!.ControlMode, telemetry, cal);
            return;
        }

        _fanOverrideActive = true;
        if (_hw.TrySetDirectEcFanLevels(cpuLevel, gpuLevel))
        {
            _fanWriteInBackoff = false;
            _directEcOverrideActive = true;
            _sentDirectEcCpuLevel = cpuLevel;
            _sentDirectEcGpuLevel = gpuLevel;
            _sentCpuFan = null;
            _sentGpuFan = null;
            _sentManualZero = false;
            _sentCpuManualZero = false;
            _sentGpuManualZero = false;
            _autoFanModeApplied = _sentMaxFanMode = false;
        }
        else
        {
            _hw.RestoreDirectEcFansToAuto();
            _directEcOverrideActive = false;
            _sentDirectEcCpuLevel = null;
            _sentDirectEcGpuLevel = null;
            FanWriteFailed(nowUtc);
        }

        LogDiagnosticSample(mode, _runningFanProfile!.ControlMode, telemetry, cal);
    }

    public async Task ApplyFanProfileAsync()
    {
        await Task.Run(RestoreFanMode);
        lock (_fanControlGate)
        {
            if (_runningFanProfile == null || _fanWriteInBackoff)
                throw new InvalidOperationException("Fan settings could not be applied.");
        }
        DiagnosticMessage = "Fan settings saved; following the selected mode.";
    }

    public async Task<FanCalibrationResult> RunFanCalibrationAsync(
        IProgress<FanCalibrationProgress>? progress = null,
        System.Threading.CancellationToken cancellationToken = default,
        IProgress<string>? statusProgress = null)
    {
        bool restoredDirectEc = false;
        lock (_fanControlGate)
        {
            if (_calibratingFans)
                return new FanCalibrationResult(false, FanCalibrationStatus.Cancelled, null, "Fan calibration is already running.");
            if (_directEcOverrideActive || _hw.IsDirectEcFanControlSupported)
            {
                _hw.RestoreDirectEcFansToAuto();
                restoredDirectEc = true;
                _directEcOverrideActive = false;
                _sentDirectEcCpuLevel = null;
                _sentDirectEcGpuLevel = null;
            }
            DisengageQuietIdleBaseIfEngaged(_runningFanProfileMode);
            _calibratingFans = true;
            UpdateFanDemand();
        }

        if (restoredDirectEc)
        {
            // Give EC fans a brief window to settle after leaving Direct-EC (e.g. 0 RPM -> Auto)
            // so Stage 1 WMI↔MMIO RPM cross-check doesn't sample mid-spinup transient deltas.
            try { await Task.Delay(2500, cancellationToken); }
            catch (OperationCanceledException)
            {
                lock (_fanControlGate) { _calibratingFans = false; }
                return new FanCalibrationResult(false, FanCalibrationStatus.Cancelled, null, "Fan calibration cancelled.");
            }
        }

        byte originalPowerMode = _hw.TryGetPowerMode(out byte currentMode) && ProfileManager.IsSupportedMode(currentMode)
            ? currentMode
            : (ProfileManager.IsSupportedMode(ActivePowerMode) ? ActivePowerMode : (byte)0x01);

        try
        {
            // One-click best-capability verification:
            // On offline-verified Compal ENE 8051 candidates, run safe Stage 1 (WMI↔MMIO parity) +
            // Stage 2 (thermal-guarded micro-test + Auto restore). If verified, automatically enable
            // N-step Direct-EC PWM and save linear calibration so zero extra manual steps are needed.
            if (_hw.IsDirectEcCandidateHardware)
            {
                statusProgress?.Report("Verifying Compal Direct-EC PWM capability...");
                var ecVerify = await _hw.TryVerifyDirectEcAsync(statusProgress, cancellationToken);
                if (cancellationToken.IsCancellationRequested)
                {
                    DiagnosticMessage = "Fan verification cancelled.";
                    return new FanCalibrationResult(false, FanCalibrationStatus.Cancelled, null, "Fan verification cancelled.");
                }

                if (ecVerify is { Passed: true })
                {
                    FanCalibrationData? existingCal = ResolveFanCalibration();
                    var directCal = PreySense.Core.Hardware.CompalDirectEcFanController.CreateLinearCalibration(
                        existingCal,
                        zeroRpmCapable: ecVerify.ZeroRpmVerified);

                    await Task.Run(() => ConfigurationService.Instance.Update(cfg =>
                    {
                        cfg.Fans.Calibration = directCal;
                        SetDirectEcFlagAcrossModes(cfg.Fans, enabled: true);
                    }));

                    DiagnosticMessage = ecVerify.Summary;
                    return new FanCalibrationResult(true, FanCalibrationStatus.Succeeded, directCal, ecVerify.Summary);
                }

                if (ecVerify is not null)
                {
                    AppLogger.Log($"[DirectEC] Verification fallback to standard WMI calibration: {ecVerify.Summary}");
                    statusProgress?.Report("Direct-EC not verified on this firmware; continuing with standard WMI calibration...");
                }
            }

            var service = new FanCalibrationService(
                _hw,
                ReadCalibrationTemperatures,
                () =>
                {
                    _hw.SetPowerMode(originalPowerMode);
                    _hw.InvalidateFanTargets();
                    _hw.SetFanMode(0, 0);
                });

            var result = await service.RunAsync(progress, cancellationToken);
            if (result.Success && result.Data != null)
            {
                bool directEcSupported = _hw.IsDirectEcFanControlSupported;
                await Task.Run(() => ConfigurationService.Instance.Update(cfg =>
                {
                    cfg.Fans.Calibration = result.Data;
                    if (!directEcSupported)
                        SetDirectEcFlagAcrossModes(cfg.Fans, enabled: false);
                }));
                DiagnosticMessage = "Fan calibration completed and saved.";
            }
            else
            {
                DiagnosticMessage = result.Message;
            }
            return result;
        }
        finally
        {
            lock (_fanControlGate)
            {
                _calibratingFans = false;
            }
            await Task.Run(RestoreFanMode);
        }
    }

    private static void SetDirectEcFlagAcrossModes(FanConfig fans, bool enabled)
    {
        fans.Eco.UseDirectEcFanControl = enabled;
        fans.Quiet.UseDirectEcFanControl = enabled;
        fans.Balanced.UseDirectEcFanControl = enabled;
        fans.Performance.UseDirectEcFanControl = enabled;
        fans.Turbo.UseDirectEcFanControl = enabled;
    }

    private (int CpuTempC, int GpuTempC) ReadCalibrationTemperatures()
    {
        if (_hw is ITelemetrySources sources)
        {
            var snap = TelemetryCollector.Read(TelemetryMetrics.Temperatures, sources, fanOnly: true);
            return (snap.CpuTemp ?? -1, snap.GpuTemp ?? -1);
        }
        if (_hw is MockHardwareService mock)
        {
            var t = mock.GetCurrentTelemetry();
            return (t.CpuTemp, t.GpuTemp);
        }
        return (-1, -1);
    }
}
