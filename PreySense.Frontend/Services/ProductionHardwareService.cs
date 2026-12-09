using System;
using System.Drawing;
using System.Linq;
using PreySense.Battery;
using PreySense.Core.Services;
using PreySense.Gpu;
using PreySense.Helpers;
using PreySense.Mode;
using PreySense.Rgb;

namespace PreySense.Frontend.Services
{
    public sealed class ProductionHardwareService : IHardwareService, ITelemetrySources, IExtendedLightingHardware, IDisposable
    {
        private readonly WmiController _wmi;
        private readonly Lazy<CustomLightingEffectsEngine> _lightingEngine;
        private readonly Lazy<int?> _memorySpeed = new(ReadMemorySpeed);
        private readonly BatteryPowerReader _batteryPowerReader = new();
        private readonly object _directEcGate = new();
        private PreySense.Core.Hardware.CompalDirectEcFanController? _directEcFans;
        private bool _directEcAttempted;
        private string? _directEcStatus;
        private int _kbdTimeoutSeconds;

        public event EventHandler<byte>? PowerModeChanged;

        public byte CurrentPowerMode
        {
            get
            {
                if (_wmi.TryGetPowerProfile(out byte mode))
                    return mode;
                return byte.MaxValue; // Unavailable, never claim a hardware mode.
            }
        }

        private NvidiaGpuControl Gpu => NvidiaGpuControl.Shared;
        public bool TryGetPowerMode(out byte mode) => _wmi.TryGetPowerProfile(out mode);
        public CustomLightingEffectsEngine LightingEngine => _lightingEngine.Value;
        public WmiController Wmi => _wmi;

        public ProductionHardwareService()
        {
            _wmi = new WmiController();
            _lightingEngine = new Lazy<CustomLightingEffectsEngine>(() =>
            {
                var engine = new CustomLightingEffectsEngine(_wmi);
                engine.SetIdleTimeoutSeconds(_kbdTimeoutSeconds);
                _wmi.AttachLightingEngine(engine);
                return engine;
            }, true);
            // Force attach before any WMI lighting path can lazy-create a second engine.
            _ = LightingEngine;
            // Hardwired Acer targets: probe HID/EC once at process start, never again.
            _ = _wmi.OemLighting.Discover();
            TelemetryCoordinator.ConfigureMetricSampler(SampleTelemetrySnapshot);
        }

        public PowerSourceKind GetPowerSource() => _wmi.ReadPowerSource();

        private TelemetrySnapshot SampleTelemetrySnapshot(TelemetryMetrics requested, bool fanOnly) =>
            TelemetryCollector.Read(requested, this, fanOnly);

        CpuTelemetrySnapshot? ITelemetrySources.ReadCpuUsage() => CpuUsageMonitor.GetSnapshot(aggregateOnly: true);
        int? ITelemetrySources.ReadCpuTemperature()
        {
            int? hybridTemp = PreySense.Core.Hardware.CpuDriverRuntime.TemperatureProvider.ReadPackageTemperature();
            if (hybridTemp is > 0 and <= 125)
                return hybridTemp;
            int wmiTemp = _wmi.CpuTemp;
            return wmiTemp is > 0 and <= 125 ? wmiTemp : null;
        }
        float? ITelemetrySources.ReadCpuVoltage() =>
            PreySense.Core.Hardware.CpuVendorHelper.IsAmd ? null : PreySense.Core.Hardware.CpuDriverRuntime.Telemetry?.ReadCoreVoltageVid();
        float? ITelemetrySources.ReadCpuPower() =>
            PreySense.Core.Hardware.CpuVendorHelper.IsAmd ? null : PreySense.Core.Hardware.CpuDriverRuntime.Telemetry?.ReadPackagePowerWatts();
        int? ITelemetrySources.ReadRamSpeed() => _memorySpeed.Value;
        string? ITelemetrySources.ReadDisplayGpuName() => DisplayManager.GetPrimaryDisplayGpuName();
        BatteryPowerReading? ITelemetrySources.ReadBatteryPower() => _batteryPowerReader.Read();
        NvidiaGpuControl.Metrics ITelemetrySources.ReadGpu(TelemetryMetrics metrics)
        {
            // Read Windows' cached power data before touching NVAPI/NVML or even
            // constructing the GPU client. Missing/asleep adapters remain asleep.
            if (DeviceHelper.GetDisplayDevicePowerState("VEN_10DE") != 1)
            {
                NvmlHelper.Shutdown();
                return default;
            }
            // When only GPU temperature is needed (MainWindow, FanController, SmartBoost),
            // read from Acer EC instead of polling NVAPI/NVML so NVIDIA RTD3 can transition
            // an idle dGPU back to D3cold instead of staying pinned awake at 10-15W.
            if ((metrics & ~TelemetryMetrics.GpuTemperature) == 0)
            {
                NvmlHelper.Shutdown();
                int ecGpuTemp = _wmi.GpuTemp;
                return ecGpuTemp is > 0 and <= 125
                    ? new NvidiaGpuControl.Metrics(true, ecGpuTemp, null, null, null, null, null, null, null)
                    : default;
            }
            return Gpu.ReadMetrics(metrics);
        }

        CpuClockSnapshot ITelemetrySources.ReadCpuClockSnapshot(TelemetryMetrics requested) => ReadDriverClocks(requested);

        private static CpuClockSnapshot ReadDriverClocks(TelemetryMetrics requested)
        {
            bool active = (requested & TelemetryMetrics.CpuClock) != 0;
            bool effective = (requested & TelemetryMetrics.CpuEffectiveClock) != 0;
            if (!active && !effective) return default;

            if (!PreySense.Core.Hardware.CpuVendorHelper.IsAmd)
            {
                var sample = PreySense.Core.Hardware.CpuDriverRuntime.Telemetry?.SampleTopologyClocks(includeEffective: effective);
                if (sample is { } clocks && (clocks.PCoreActiveMhz.HasValue || clocks.ECoreActiveMhz.HasValue))
                {
                    static int? Max(int? a, int? b) => a.HasValue && b.HasValue ? Math.Max(a.Value, b.Value) : a ?? b;
                    return new(active ? clocks.PCoreActiveMhz : null, active ? clocks.ECoreActiveMhz : null,
                        active ? Max(clocks.PCoreActiveMhz, clocks.ECoreActiveMhz) : null,
                        effective ? Max(clocks.PCoreEffectiveMhz, clocks.ECoreEffectiveMhz) : null);
                }
            }

            // Universal Native OS Fallback: works on AMD Ryzen (ANV16-41 etc.) & systems without kernel MSR driver
            var native = PreySense.Core.Hardware.NativeCpuInformation.SampleClocks();
            if (native is { } n && n.MaxCurrentMhz > 0)
            {
                return new(
                    PerformanceMhz: active ? n.MaxCurrentMhz : null,
                    EfficiencyMhz: null,
                    ActiveMhz: active ? n.MaxCurrentMhz : null,
                    EffectiveMhz: effective ? n.AverageCurrentMhz : null);
            }

            return default;
        }

        (int? Performance, int? Efficiency) ITelemetrySources.ReadCpuClocks()
        {
            var clocks = ReadDriverClocks(TelemetryMetrics.CpuClock);
            return (clocks.PerformanceMhz, clocks.EfficiencyMhz);
        }

        (int? ActiveMhz, int? EffectiveMhz) ITelemetrySources.ReadCpuActiveEffectiveClocks()
        {
            var clocks = ReadDriverClocks(TelemetryMetrics.CpuClock | TelemetryMetrics.CpuEffectiveClock);
            return (clocks.ActiveMhz, clocks.EffectiveMhz);
        }

        (int? Pl1Watts, int? Pl2Watts) ITelemetrySources.ReadCpuPowerLimits()
        {
            if (PreySense.Core.Hardware.CpuVendorHelper.IsAmd)
                return default;
            var snap = PreySense.Core.Hardware.CpuDriverRuntime.PowerLimits?.ReadMsrPowerLimits();
            if (snap is { Success: true } s)
            {
                return (s.Pl1Watts > 0 ? s.Pl1Watts : null, s.Pl2Watts > 0 ? s.Pl2Watts : null);
            }

            return default;
        }

        (int? Percent, int? UsedMb) ITelemetrySources.ReadRamUsage()
        {
            var memory = SystemMemoryMonitor.GetMemoryInfo();
            return (memory?.UsedPercent, memory?.UsedMb);
        }

        (int? Cpu, int? Gpu) ITelemetrySources.ReadFanRpms(bool cpu, bool gpu)
        {
            if (!cpu && !gpu)
                return (null, null);
            var (cpuRpm, gpuRpm) = _wmi.ReadExactFanRpms(readCpuRpm: cpu, readGpuRpm: gpu);
            return (cpu && cpuRpm >= 0 ? cpuRpm : null, gpu && gpuRpm >= 0 ? gpuRpm : null);
        }

        private static int? ReadMemorySpeed()
        {
            try
            {
                using var searcher = new System.Management.ManagementObjectSearcher("SELECT ConfiguredClockSpeed FROM Win32_PhysicalMemory");
                using var results = searcher.Get();
                foreach (System.Management.ManagementObject module in results)
                {
                    using (module)
                        if (module["ConfiguredClockSpeed"] is uint speed && speed > 0) return (int)speed;
                }
            }
            catch (System.Management.ManagementException) { }
            return null;
        }

        public bool EnableDiscreteGpu()
        {
            if (!DeviceHelper.SetDeviceState("VEN_10DE", true)) return false;
            NvidiaGpuControl.RestartNVService();
            NvidiaDdsService.Instance.Dispose();
            NvidiaGpuControl.Shared.RefreshDevice();
            return true;
        }

        public bool? IsDiscreteGpuDisabled => DeviceHelper.IsDisplayDeviceDisabled("VEN_10DE");
        public void RefreshGpuAdapter() => NvidiaGpuControl.Shared.RefreshDevice();

        public System.Collections.Generic.IReadOnlyList<byte> GetSupportedPowerModes() => _wmi.GetSupportedPowerModes();
        public bool TryGetLcdOverdrive(out bool enabled) => _wmi.TryGetLcdOverdrive(out enabled);

        public bool SetPowerMode(byte mode)
        {
            bool ok = _wmi.SetPowerMode(mode);
            if (ok)
            {
                PowerModeChanged?.Invoke(this, mode);
            }
            return ok;
        }

        public bool SetFanMode(byte cpuMode, byte gpuMode)
        {
            RestoreDirectEcFansToAuto();
            return _wmi.SetFanControl(cpuMode);
        }

        public bool SetFanSpeeds(byte cpuPercentage, byte gpuPercentage)
        {
            RestoreDirectEcFansToAuto();
            return _wmi.SetFanControl(2, cpuPercentage, gpuPercentage);
        }

        public bool SetFanSpeedsWithManualZero(byte cpuPercentage, byte gpuPercentage, bool cpuManualZero, bool gpuManualZero)
        {
            RestoreDirectEcFansToAuto();
            return _wmi.SetFanControl(2, cpuPercentage, gpuPercentage, cpuManualZero, gpuManualZero);
        }

        public bool TrySetManualZeroFans()
        {
            RestoreDirectEcFansToAuto();
            return _wmi.SetManualZeroFansWmi();
        }

        public bool SetQuietIdleBase(bool enable, byte userPowerMode, byte quietBaseMode = 0x01) =>
            _wmi.SetQuietIdleBase(enable, userPowerMode, quietBaseMode);

        public void InvalidateFanTargets() => _wmi.InvalidateFanTargets();

        public bool TryReadExactFanRpms(out int cpuRpm, out int gpuRpm)
        {
            (cpuRpm, gpuRpm) = _wmi.ReadExactFanRpms();
            return cpuRpm >= 0 || gpuRpm >= 0;
        }

        public ThermalLimits GetThermalLimits()
        {
            int cpuLimit = PreySense.Core.Hardware.CpuDriverRuntime.TemperatureProvider.LastThrottleLimitCelsius
                ?? PreySense.Core.Hardware.CpuDriverRuntime.Telemetry?.LastThrottleLimitCelsius
                ?? (PreySense.Core.Hardware.CpuVendorHelper.IsAmd ? ThermalLimits.AmdCpuDefault : ThermalLimits.IntelCpuDefault);
            int gpuLimit = NvmlHelper.GetCachedGpuSlowdownTemp(allowLiveQuery: false) ?? ThermalLimits.GpuDefault;
            return new ThermalLimits(cpuLimit, gpuLimit);
        }

        public bool IsDustDefenderSupported() => _wmi.IsDustDefenderSupported();
        public bool IsDustDefenderRunning() => _wmi.IsDustDefenderRunning();
        public string BuildEcProbeReport() =>
            PreySense.Core.Diagnostics.EcProbeReportBuilder.FormatReport(_wmi.CollectEcProbeData());

        private PreySense.Core.Hardware.CompalDirectEcFanController? EnsureDirectEcController()
        {
            lock (_directEcGate)
            {
                if (_directEcAttempted)
                    return _directEcFans;
                _directEcAttempted = true;
                return TryInitializeDirectEcLocked(allowUnverifiedCandidate: false);
            }
        }

        private PreySense.Core.Hardware.CompalDirectEcFanController? TryInitializeDirectEcLocked(bool allowUnverifiedCandidate)
        {
            // Fast identity gate: never load the optional MMIO driver on non-Compal hardware.
            var candidate = PreySense.Core.Hardware.CompalDirectEcFanController.FindCandidateProfile(
                PreySense.Core.Hardware.AcerModel.ProductName,
                PreySense.Core.Hardware.AcerModel.BaseBoardProduct,
                PreySense.Core.Hardware.AcerModel.EcVersion);
            if (candidate is null)
            {
                _directEcStatus = "Laptop model/EC is not a verified Compal Direct-EC profile.";
                return null;
            }

            var mmioBackend = PreySense.Core.Hardware.CpuDriverRuntime.DirectEcMmioBackend;
            if (mmioBackend is null)
            {
                _directEcStatus = PreySense.Core.Hardware.CpuDriverRuntime.DirectEcMmioStatus;
                return null;
            }

            PreySense.Core.Configuration.DirectEcVerificationRecord? savedVerification = null;
            try
            {
                savedVerification = PreySense.Core.Configuration.ConfigurationService.Instance.GetCurrent().Fans.DirectEcVerification;
            }
            catch { }

            var qual = PreySense.Core.Hardware.CompalDirectEcFanController.TryCreate(
                mmioBackend,
                PreySense.Core.Hardware.AcerModel.ProductName,
                PreySense.Core.Hardware.AcerModel.BaseBoardProduct,
                PreySense.Core.Hardware.AcerModel.EcVersion,
                out var ctrl,
                savedVerification: savedVerification,
                biosVersion: PreySense.Core.Hardware.AcerModel.BiosVersion,
                allowUnverifiedCandidateForQualification: allowUnverifiedCandidate);

            _directEcStatus = qual.Reason;
            if (!allowUnverifiedCandidate)
            {
                _directEcFans = ctrl;
                if (ctrl is not null)
                {
                    AppLogger.Log($"[DirectEC] {qual.Reason}");
                    AppDomain.CurrentDomain.ProcessExit -= OnProcessExitRestoreDirectEc;
                    AppDomain.CurrentDomain.ProcessExit += OnProcessExitRestoreDirectEc;
                }
            }
            return ctrl;
        }

        private void OnProcessExitRestoreDirectEc(object? sender, EventArgs e)
        {
            try { RestoreDirectEcFansToAuto(); }
            catch { }
            try { SetFanMode(0, 0); }
            catch { }
        }

        public bool IsDirectEcFanControlSupported => EnsureDirectEcController() is not null;

        public bool IsDirectEcCandidateHardware
        {
            get
            {
                if (IsDirectEcFanControlSupported)
                    return true;
                var candidate = PreySense.Core.Hardware.CompalDirectEcFanController.FindCandidateProfile(
                    PreySense.Core.Hardware.AcerModel.ProductName,
                    PreySense.Core.Hardware.AcerModel.BaseBoardProduct,
                    PreySense.Core.Hardware.AcerModel.EcVersion);
                if (candidate is null)
                    return false;
                return PreySense.Core.Hardware.CpuDriverRuntime.DirectEcMmioBackend is not null;
            }
        }

        public PreySense.Core.Hardware.CompalDirectEcProfile? ActiveDirectEcProfile =>
            EnsureDirectEcController()?.Profile
            ?? PreySense.Core.Hardware.CompalDirectEcFanController.FindCandidateProfile(
                PreySense.Core.Hardware.AcerModel.ProductName,
                PreySense.Core.Hardware.AcerModel.BaseBoardProduct,
                PreySense.Core.Hardware.AcerModel.EcVersion);

        public bool TrySetDirectEcFanLevels(byte? cpuLevel, byte? gpuLevel)
        {
            var ctrl = EnsureDirectEcController();
            if (ctrl is null)
                return false;
            if (!ctrl.TrySetDirectLevels(cpuLevel, gpuLevel, out string? err))
            {
                if (!string.IsNullOrWhiteSpace(err))
                    AppLogger.Log($"[DirectEC] SetDirectLevels({cpuLevel}, {gpuLevel}) failed: {err}");
                return false;
            }
            return true;
        }

        public bool RestoreDirectEcFansToAuto()
        {
            PreySense.Core.Hardware.CompalDirectEcFanController? ctrl;
            lock (_directEcGate) { ctrl = _directEcFans; }
            if (ctrl is null || !ctrl.IsOverrideActive)
                return true;
            bool ok = ctrl.RestoreAuto();
            if (!ok)
                AppLogger.Log("[DirectEC] Warning: RestoreAuto reported an MMIO error.");
            return ok;
        }

        public async System.Threading.Tasks.Task<PreySense.Core.Hardware.DirectEcVerificationResult?> TryVerifyDirectEcAsync(
            IProgress<string>? progress = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            PreySense.Core.Hardware.CompalDirectEcFanController? activeCtrl = EnsureDirectEcController();
            PreySense.Core.Hardware.CompalDirectEcFanController? tempCtrl = null;
            PreySense.Core.Hardware.CompalDirectEcFanController? targetCtrl = activeCtrl;

            if (targetCtrl is null)
            {
                lock (_directEcGate)
                {
                    tempCtrl = TryInitializeDirectEcLocked(allowUnverifiedCandidate: true);
                }
                targetCtrl = tempCtrl;
            }

            if (targetCtrl is null)
                return null;

            try
            {
                // If a prior Direct-EC session or EC state left INIT=0, restore EC Auto first so Stage 1 starts clean.
                if (targetCtrl.TryReadSnapshot(out var preSnap, out _)
                    && preSnap is { AutoThermalControlEnabled: false })
                {
                    targetCtrl.RestoreAuto();
                    await System.Threading.Tasks.Task.Delay(1500, cancellationToken);
                }

                var result = await targetCtrl.RunQualificationAsync(
                    readWmiTelemetry: () =>
                    {
                        var (cpuRpm, gpuRpm) = _wmi.ReadExactFanRpms();
                        return (cpuRpm, gpuRpm, _wmi.CpuTemp);
                    },
                    progress: progress,
                    cancellationToken: cancellationToken);

                if (result.Passed)
                {
                    var record = new PreySense.Core.Configuration.DirectEcVerificationRecord
                    {
                        ProfileId = result.Profile.ProfileId,
                        ModelName = PreySense.Core.Hardware.AcerModel.ProductName,
                        BaseBoardProduct = PreySense.Core.Hardware.AcerModel.BaseBoardProduct,
                        BiosVersion = PreySense.Core.Hardware.AcerModel.BiosVersion,
                        EcVersion = PreySense.Core.Hardware.AcerModel.EcVersion,
                        MmioBase = result.MmioBase,
                        MaxDirectLevel = result.Profile.MaxDirectLevel,
                        ZeroRpmVerified = result.ZeroRpmVerified,
                        VerifiedAtUtc = DateTime.UtcNow
                    };

                    try
                    {
                        PreySense.Core.Configuration.ConfigurationService.Instance.Update(
                            cfg => cfg.Fans.DirectEcVerification = record);
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Log($"[DirectEC] Failed to persist verification fingerprint: {ex.Message}");
                    }

                    lock (_directEcGate)
                    {
                        if (_directEcFans is null && tempCtrl is not null)
                        {
                            _directEcFans = tempCtrl;
                            tempCtrl = null; // Ownership transferred to live service
                            _directEcAttempted = true;
                            _directEcStatus = result.Summary;
                            AppDomain.CurrentDomain.ProcessExit -= OnProcessExitRestoreDirectEc;
                            AppDomain.CurrentDomain.ProcessExit += OnProcessExitRestoreDirectEc;
                        }
                    }
                    AppLogger.Log($"[DirectEC] Live Stage 1+2 verification PASSED: {result.Summary}");
                }
                else
                {
                    AppLogger.Log($"[DirectEC] Live Stage 1+2 verification did not pass: {result.Summary}");
                }

                return result;
            }
            finally
            {
                tempCtrl?.Dispose();
            }
        }

        public async System.Threading.Tasks.Task<string> RunDirectEcSafeSelfTestAsync(System.Threading.CancellationToken cancellationToken = default)
        {
            var verify = await TryVerifyDirectEcAsync(progress: null, cancellationToken: cancellationToken);
            if (verify is null)
                return $"Direct-EC self-test unavailable: {_directEcStatus ?? "Hardware does not match any verified Compal ENE 8051 Direct-EC profile."}";
            return verify.DetailedReport;
        }

        public int GetBatteryChargeLimit()
        {
            return BatteryControl.GetBatteryLimit();
        }

        public bool SetBatteryChargeLimit(int limitMode)
        {
            return BatteryControl.SetBatteryLimit(_wmi, limitMode);
        }

        public int? GetGpuMuxMode()
        {
            return _wmi.GetGpuMuxModeWmi();
        }

        public bool SetGpuMuxMode(int muxMode)
        {
            if (muxMode == AcerWmi.GpuMux.Discrete)
            {
                bool hasDds = IsDdsAvailable && IsDdsSupported() && GetDdsStatus() is { IsSupported: true };
                bool blockedNoMuxModel = !hasDds && PreySense.Core.Hardware.AcerModel.IsKnownNoMuxModel(PreySense.Core.Hardware.AcerModel.ProductName);
                if (IsDiscreteGpuDisabled == true || blockedNoMuxModel || _wmi.GetGpuMuxModeWmi() is not (0 or 1 or 2))
                {
                    AppLogger.Log($"ProductionHardwareService.SetGpuMuxMode: Blocked Discrete GPU MUX request — hardware MUX is not supported on this device ({PreySense.Core.Hardware.AcerModel.ProductName}).");
                    return false;
                }
            }

            return _wmi.SetGpuMuxMode(muxMode);
        }

        public bool IsBiosDiscreteGpuActive
        {
            get
            {
                // BIOS dGPU only keeps the iGPU device node, but Windows reports it Off Line.
                return DeviceHelper.IsDiscreteGpuOnlyDisplay();
            }
        }

        public bool IsDdsAvailable => NvidiaDdsService.Instance.IsAvailable;
        public bool IsNvidiaGpuAwake() => DeviceHelper.GetDisplayDevicePowerState("VEN_10DE") == 1;
        public bool IsDdsSupported() => NvidiaDdsService.Instance.IsDdsSupported();
        public DdsStatus? GetDdsStatus() => NvidiaDdsService.Instance.GetStatus();
        public bool HasDdsBlockers() => NvidiaDdsService.Instance.HasBlockingApps();
        public (bool Success, string Message) SetDdsMode(DdsDisplayMode mode) => NvidiaDdsService.Instance.SetMode(mode);

        public (bool Success, string Message) RestartDiscreteGpu()
        {
            try
            {
                AppLogger.Log("RestartDiscreteGpu: Initiating reboot-free dGPU power cycle via Windows PnP...");

                var control = NvidiaGpuControl.Shared;
                if (control.IsValid)
                {
                    control.KillGPUApps();
                }

                if (!DeviceHelper.RestartDevice("VEN_10DE"))
                    return (false, "Windows could not restart the NVIDIA adapter.");
                NvidiaGpuControl.RestartNVService();
                System.Threading.Thread.Sleep(1500);
                NvidiaDdsService.Instance.Dispose();
                control.RefreshDevice();
                if (NvidiaDdsService.Instance.IsAvailable && NvidiaDdsService.Instance.IsDdsSupported())
                {
                    var (changed, detail) = NvidiaDdsService.Instance.SetMode(DdsDisplayMode.Automatic);
                    if (!changed) return (false, $"Adapter restarted; automatic display mode failed: {detail}");
                }

                return (true, "Discrete GPU successfully power-cycled and reinitialized without system reboot.");
            }
            catch (Exception ex)
            {
                AppLogger.Log($"RestartDiscreteGpu error: {ex.Message}");
                return (false, $"dGPU restart failed: {ex.Message}");
            }
        }

        public bool IsRgbAvailable => _wmi.IsEnekRgbAvailable || _wmi.OemLighting.HasKeyboard || _wmi.GetWmiObject() != null;

        public System.Collections.Generic.IReadOnlyList<LightingDeviceInfo> DiscoverLightingDevices(bool refresh = false) =>
            _wmi.OemLighting.Discover(refresh: refresh);

        public void ApplyLightingDevice(string deviceId, PreySense.Core.Configuration.DeviceLightingConfig settings)
        {
            if (_wmi.OemLighting.Discover().Any(d => d.Id == deviceId && d.Kind == "Keyboard") && _lightingEngine.IsValueCreated)
                LightingEngine.StopAndWait();
            // The view model already resolved the shared palette for the confirmed mode.
            // Reading firmware again here can return the previous mode during a transition.
            _wmi.OemLighting.Apply(deviceId, settings);
        }

        public void SetRgbStatic(byte zone, Color color)
        {
            LightingEngine.StopAndWait();
            int idx = Math.Clamp(zone - 1, 0, 3);
            Color[] colors = new Color[4];
            Array.Copy(_wmi.ZoneColors, colors, 4);
            colors[idx] = color;
            _wmi.SetZoneColors(colors, _wmi.Brightness);
        }

        public void SetRgbAllZones(Color z1, Color z2, Color z3, Color z4) =>
            SetRgbAllZones(z1, z2, z3, z4, _wmi.Brightness);

        public void SetRgbAllZones(Color z1, Color z2, Color z3, Color z4, byte brightness)
        {
            LightingEngine.StopAndWait();
            _wmi.SetZoneColors([z1, z2, z3, z4], brightness);
        }

        public void SetRgbHardwareEffect(int mode, byte r, byte g, byte b, byte brightness, byte speed, byte direction)
        {
            LightingEngine.StopAndWait();
            _wmi.SetRgbMode(mode, r, g, b, brightness, speed, direction);
        }

        public void SetRgbSpeed(byte speed)
        {
            LightingEngine.SetSpeed(speed);
            _wmi.SetSpeed(speed);
        }

        public void SetRgbBrightness(byte brightness)
        {
            byte scaled = (byte)Math.Clamp((int)brightness, 0, 100);
            LightingEngine.SetBrightness(scaled);
            if (LightingEngine.IsRunning)
                _wmi.NoteBrightness(scaled);
            else
                _wmi.SetBrightness(scaled);
        }

        public int? GetKeyboardBrightness() => _wmi.GetKeyboardBrightness();

        public bool IsCoverLightingAvailable => _wmi.IsCoverLogoHidAvailable;
        public void SetCoverLogoLighting(int mode, Color color, byte brightness, byte speed, bool enabled = true)
        {
            _wmi.SetLogoLighting(mode, color.R, color.G, color.B, brightness, speed, enabled);
        }

        // WMI / platform system controls
        private bool _lcdOverdrive;
        public bool GetLcdOverdrive() => _lcdOverdrive;
        public bool SetLcdOverdrive(bool enable)
        {
            bool ok = _wmi.SetLcdOverdrive(enable);
            if (ok) _lcdOverdrive = enable;
            return ok;
        }

        public bool GetBootSound() => _wmi.GetBootSound();
        public void SetBootSound(bool enable) => _wmi.SetBootSound(enable);

        public bool GetKbdBacklightTimeout() => _wmi.GetLedTimeout();
        public void SetKbdBacklightTimeout(bool enable) => SetKbdBacklightTimeoutSeconds(enable ? 30 : 0);
        public void SetKbdBacklightTimeoutSeconds(int seconds)
        {
            _kbdTimeoutSeconds = Math.Max(0, seconds);
            bool softwareOwnsTimeout = _lightingEngine.IsValueCreated && LightingEngine.IsRunning && _kbdTimeoutSeconds > 0;
            // Animation frames reset the EC idle timer. While a software effect is running, keep the hardware timeout off.
            _wmi.SetLedTimeoutSeconds(softwareOwnsTimeout ? 0 : _kbdTimeoutSeconds);
            if (_lightingEngine.IsValueCreated)
                LightingEngine.SetIdleTimeoutSeconds(_kbdTimeoutSeconds);
        }

        public int GetUsbChargingLevel() => _wmi.GetUsbChargingLevel();
        public void SetUsbChargingLevel(int percent) => _wmi.SetUsbChargingLevel(percent);

        private int _blueLightShieldMode = 0;
        public bool GetBlueLightShield() => _blueLightShieldMode > 0;
        public int GetBlueLightShieldMode() => _blueLightShieldMode;
        public void SetBlueLightShield(bool enable) => SetBlueLightShield(enable ? 1 : 0);
        public void SetBlueLightShield(int mode)
        {
            _blueLightShieldMode = mode;
            DisplayManager.SetBlueLightShield(mode);
        }

        public int GetDisplayRefreshRate() => DisplayManager.GetCurrentRefreshRate();
        public bool SetDisplayRefreshRate(int hz) => DisplayManager.SetRefreshRate(hz);
        public System.Collections.Generic.List<int> GetSupportedRefreshRates() => DisplayManager.GetSupportedRefreshRates();

        public System.Collections.Generic.List<Gpu.GpuProcessInfo> GetActiveGpuProcesses() => Gpu.GetGpuProcesses();

        public bool KillProcess(uint pid)
        {
            try
            {
                using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
                proc.Kill();
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Log($"ProductionHardwareService: Failed to kill PID {pid}: {ex.Message}");
                return false;
            }
        }

        public void Dispose()
        {
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExitRestoreDirectEc;
            lock (_directEcGate)
            {
                _directEcFans?.Dispose();
                _directEcFans = null;
            }
            if (_lightingEngine.IsValueCreated)
                _lightingEngine.Value.Dispose();
            _batteryPowerReader.Dispose();
            _wmi.Dispose();
            TelemetryCoordinator.Reset();
            GC.SuppressFinalize(this);
        }
    }
}
