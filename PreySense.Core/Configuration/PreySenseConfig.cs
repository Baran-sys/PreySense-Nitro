using System;
using System.Linq;
using System.Text.Json.Serialization;
using PreySense.Mode;

namespace PreySense.Core.Configuration
{
    /// <summary>
    /// Root configuration model persisted to preysense.json.
    /// Units:
    /// - Power limits: Watts (W)
    /// - Time windows (Tau): Seconds (s)
    /// - Temperatures: Degrees Celsius (°C)
    /// - Fan Speeds / Percentages / Brightness / Opacity: Percent (0-100%)
    /// </summary>
    public sealed class PreySenseConfig
    {
        /// <summary>Preserves unrecognized settings when a newer file is edited by this build.</summary>
        [JsonExtensionData]
        public Dictionary<string, System.Text.Json.JsonElement>? AdditionalSettings { get; set; }

        public const int CurrentSchemaVersion = 2;

        /// <summary>Schema version of the configuration file.</summary>
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        /// <summary>Application preferences such as language, theme, startup, and debloating.</summary>
        public GeneralConfig General { get; set; } = new();

        /// <summary>Display settings including auto refresh rate.</summary>
        public DisplayConfig Display { get; set; } = new();

        /// <summary>Battery charge limit and USB charging settings.</summary>
        public BatteryConfig Battery { get; set; } = new();

        /// <summary>Session defaults such as active power mode and AC/Battery mode preferences.</summary>
        public SessionConfig Session { get; set; } = new();

        /// <summary>Hardware tuning profiles (CPU limits, GPU limits, and offsets) keyed by mode name.</summary>
        public TuningConfig Tuning { get; set; } = new();

        /// <summary>Per-mode custom fan curve settings.</summary>
        public FanConfig Fans { get; set; } = new();

        /// <summary>RGB Keyboard and Cover lighting configuration.</summary>
        public LightingConfig Lighting { get; set; } = new();

        /// <summary>On-Screen Display (OSD) overlay layout and metric preferences.</summary>
        public OverlayConfig Overlay { get; set; } = new();

        /// <summary>Opt-in game detection and executable-to-operating-mode profiles.</summary>
        public GamesConfig Games { get; set; } = new();
    }

    public sealed class GamesConfig
    {
        public bool Enabled { get; set; } = false;
        public List<GameProfile> Profiles { get; set; } = new();
    }

    public sealed class GeneralConfig
    {
        /// <summary>UI Language code (e.g., 'en-US', 'zh-CN', 'hi-IN', 'es-ES', 'fr-FR').</summary>
        public string Language { get; set; } = "en-US";

        /// <summary>True for light theme, false for dark theme.</summary>
        public bool LightTheme { get; set; } = false;

        /// <summary>Whether Acer OEM background services are debloated (stopped and disabled).</summary>
        public bool AcerServicesDebloated { get; set; } = true;

        /// <summary>Whether hardware tuning controls are enabled.</summary>
        public bool HardwareTuningEnabled { get; set; } = false;

        /// <summary>Whether the system tray icon is disabled (hidden).</summary>
        public bool DisableTrayIcon { get; set; } = false;

        /// <summary>Whether liquid glass (DWM acrylic blur) effect is enabled on application windows.</summary>
        public bool GlassEffect { get; set; } = false;

        /// <summary>Whether dynamic CPU thermal throttle prevention (Smart Boost) is enabled.</summary>
        public bool SmartBoostEnabled { get; set; } = true;

        /// <summary>Whether fan profile edits are synced across all performance modes.</summary>
        public bool SyncAllFanModes { get; set; } = false;

        /// <summary>Whether tuning edits are synced across all performance modes.</summary>
        public bool SyncAllTuningModes { get; set; } = false;

        /// <summary>Whether fan control diagnostic CSV logging (fanlog.csv) is enabled.</summary>
        public bool FanDiagnosticsLogEnabled { get; set; } = false;
    }

    public sealed class DisplayConfig
    {
        /// <summary>Automatically lower refresh rate when on battery.</summary>
        public bool AutoRefreshRate { get; set; } = false;
    }

    public sealed class BatteryConfig
    {
        /// <summary>Power-off USB charging battery cutoff: 0 disables; 10, 20 or 30 percent.</summary>
        public int UsbPowerOffChargingCutoffPercent { get; set; } = 0;

        /// <summary>80% battery charge limiter enabled.</summary>
        public bool ChargeLimitEnabled { get; set; } = true;

        /// <summary>Automatically engage Windows Energy Saver when on battery.</summary>
        public bool BatteryEnergySaver { get; set; } = false;
    }

    public sealed class SessionConfig
    {
        /// <summary>Active power mode (0 = Quiet, 1 = Balanced, 4 = Performance, 5 = Turbo, 6 = Eco).</summary>
        public byte ActivePowerMode { get; set; } = 1;

        /// <summary>Preferred power mode when connected to AC power.</summary>
        public byte AcPowerMode { get; set; } = 1;


        /// <summary>Preferred power mode when running on battery.</summary>
        public byte BatteryPowerMode { get; set; } = 6;

        /// <summary>Preferred GPU mode index: 0 = Integrated, 1 = Dynamic/Optimus, 2 = Discrete.</summary>
        public int GpuModePreference { get; set; } = 1;
    }

    public sealed class TuningConfig
    {
        /// <summary>Preserves unrecognized settings when a newer file is edited by this build.</summary>
        [JsonExtensionData]
        public Dictionary<string, System.Text.Json.JsonElement>? AdditionalSettings { get; set; }

        [JsonPropertyOrder(0)]
        public bool ApplyProchotOffset { get; set; }
        [JsonPropertyOrder(1)]
        public int? ProchotOffsetCelsius { get; set; }
        /// <summary>Master toggle: Enable CPU Power Limit Control across all performance modes.</summary>
        [JsonPropertyOrder(2)]
        public bool EnableCpuPowerLimitControl { get; set; } = true;
        /// <summary>Master toggle: Enable GPU Power Limit Control across all performance modes.</summary>
        [JsonPropertyOrder(3)]
        public bool EnableGpuPowerLimitControl { get; set; } = true;
        /// <summary>Master toggle: Enable GPU Overclocking across all performance modes.</summary>
        [JsonPropertyOrder(4)]
        public bool EnableGpuOverclockingControl { get; set; } = true;
        /// <summary>Apply each selected mode's CPU boost policy on every mode change.</summary>
        public bool EnableCpuBoostTuningControl { get; set; } = true;
        [JsonPropertyOrder(9)]
        public int? FactoryProchotOffsetCelsius { get; set; }
        [JsonPropertyOrder(10)]
        public bool? FactoryProchotOffsetLocked { get; set; }
        /// <summary>Package TjMax (°C) captured during calibration from MSR 0x1A2.</summary>
        [JsonPropertyOrder(11)]
        public int? FactoryTjMaxCelsius { get; set; }

        /// <summary>Hardware default power limit in Watts detected via NVML or factory calibration.</summary>
        [JsonPropertyOrder(8)]
        public int? GpuBasePowerWatts { get; set; }

        /// <summary>Global static CPU PL1 from MSR 0x610 at calibration (RAPL package floor).</summary>
        [JsonPropertyOrder(12)]
        public int? FactoryStaticCpuPl1Watts { get; set; }

        /// <summary>Global static CPU PL2 from MSR 0x610 at calibration (RAPL package floor).</summary>
        [JsonPropertyOrder(13)]
        public int? FactoryStaticCpuPl2Watts { get; set; }

        /// <summary>Driver-read factory profiles, saved only after all five modes were captured.</summary>
        [JsonPropertyOrder(14)]
        public Dictionary<string, ModeTuningConfig> FactoryDefaults { get; set; } = new();

        /// <summary>
        /// True when all five modes have valid CPU factory limits. GPU ERM4 fields may be
        /// absent on SKUs without an Acer profile table (CPU/PROCHOT tuning still works).
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasFactoryDefaults => new[] { "Eco", "Quiet", "Balanced", "Performance", "Turbo" }
            .All(name => FactoryDefaults != null && FactoryDefaults.TryGetValue(name, out var profile)
                && profile != null && HasValidFactoryCpu(profile) && HasValidFactoryGpuOrNone(profile));

        /// <summary>True when factory capture included ERM4 GPU offsets for every mode.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasFactoryGpuProfiles => HasFactoryDefaults
            && FactoryDefaults.Values.All(p => p.HasGpuLimitValues);

        private static bool HasValidFactoryCpu(ModeTuningConfig profile)
        {
            if (Hardware.CpuVendorHelper.IsAmd)
                return true;

            return profile.CpuPl1Watts is >= 5 and <= 300
                && profile.CpuPl2Watts is >= 5 and <= 300 && profile.CpuPl2Watts >= profile.CpuPl1Watts
                && profile.TauSeconds is >= 0 and <= 449;
        }

        private static bool HasValidFactoryGpuOrNone(ModeTuningConfig profile)
        {
            bool any = profile.GpuDeltaWatts.HasValue || profile.GpuDynamicBoostWatts.HasValue
                || profile.PlatformPowerOffsetWatts.HasValue;
            if (!any) return true;
            return profile.GpuDeltaWatts is >= 0 and <= Hardware.DriverFactoryCalibration.MaxGpuDeltaWatts
                && profile.GpuDeltaWatts % 5 == 0
                && profile.GpuDynamicBoostWatts is int db
                && Hardware.DriverFactoryCalibration.IsLegalGpuDynamicBoost(db)
                && profile.PlatformPowerOffsetWatts is >= 0 and <= 100 && profile.PlatformPowerOffsetWatts % 5 == 0;
        }

        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasFactoryStaticCpuLimits
        {
            get
            {
                if (Hardware.CpuVendorHelper.IsAmd)
                    return true;

                return FactoryStaticCpuPl1Watts is >= 5 and <= 300
                    && FactoryStaticCpuPl2Watts is >= 5 and <= 300
                    && FactoryStaticCpuPl2Watts >= FactoryStaticCpuPl1Watts;
            }
        }

        [JsonPropertyOrder(2)]
        public ModeTuningConfig Quiet { get; set; } = new();

        [JsonPropertyOrder(3)]
        public ModeTuningConfig Eco { get; set; } = new();

        [JsonPropertyOrder(4)]
        public ModeTuningConfig Balanced { get; set; } = new();

        [JsonPropertyOrder(5)]
        public ModeTuningConfig Performance { get; set; } = new();

        [JsonPropertyOrder(6)]
        public ModeTuningConfig Turbo { get; set; } = new();
    }

    public sealed class ModeTuningConfig
    {
        /// <summary>Preserves unrecognized settings when a newer file is edited by this build.</summary>
        [JsonExtensionData]
        public Dictionary<string, System.Text.Json.JsonElement>? AdditionalSettings { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasCpuLimitValues => CpuPl1Watts.HasValue && CpuPl2Watts.HasValue && TauSeconds.HasValue;

        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasGpuLimitValues => GpuDeltaWatts.HasValue && GpuDynamicBoostWatts.HasValue
            && PlatformPowerOffsetWatts.HasValue;

        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasGpuClockValues => GpuCoreClockOffsetMhz.HasValue && GpuMemoryClockOffsetMhz.HasValue;

        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasGpuClockLockValues => GpuFrequencyCeilingMhz.HasValue || GpuClockLockWatts.HasValue;

        /// <summary>True when at least one apply flag is on and that side has complete values.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasValues =>
            (ApplyCpuLimits || ApplyGpuLimits || ApplyGpuClockOffsets || ApplyGpuClockLock)
            && (!ApplyCpuLimits || HasCpuLimitValues)
            && (!ApplyGpuLimits || HasGpuLimitValues)
            && (!ApplyGpuClockOffsets || HasGpuClockValues)
            && (!ApplyGpuClockLock || HasGpuClockLockValues);

        /// <summary>Windows PERFBOOSTMODE 0–6 from <see cref="CpuBoostMode"/>, or legacy on/off <see cref="CpuBoost"/>.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public int? EffectiveCpuBoostMode =>
            CpuBoostMode is >= 0 and <= 6 ? CpuBoostMode
            : CpuBoost == true ? 1
            : CpuBoost == false ? 0
            : null;

        /// <summary>CPU Long-term power limit (PL1) in Watts.</summary>
        [JsonPropertyOrder(1)]
        public int? CpuPl1Watts { get; set; }

        /// <summary>CPU Short-term burst power limit (PL2) in Watts.</summary>
        [JsonPropertyOrder(2)]
        public int? CpuPl2Watts { get; set; }

        /// <summary>CPU Tau burst duration in seconds (0-449).</summary>
        [JsonPropertyName("CpuTurboTimeLimitSeconds")]
        [JsonPropertyOrder(3)]
        public int? TauSeconds { get; set; }

        /// <summary>Legacy on/off boost flag. Prefer <see cref="CpuBoostMode"/>.</summary>
        [JsonPropertyOrder(5)]
        public bool? CpuBoost { get; set; }

        /// <summary>Per-mode Windows PERFBOOSTMODE (0 Disabled … 6 Efficient Aggressive At Guaranteed).</summary>
        [JsonPropertyOrder(4)]
        public int? CpuBoostMode { get; set; }

        /// <summary>Nominal GPU power reference from a verified baseline and offsets; not an enforced limit.</summary>
        [JsonPropertyName("GpuNominalPowerWatts")]
        [JsonPropertyOrder(10)]
        public int? GpuWatts { get; set; }


        /// <summary>GPU NVPCF base offset in Watts.</summary>
        [JsonPropertyName("GpuPowerOffsetWatts")]
        [JsonPropertyOrder(7)]
        public int? GpuDeltaWatts { get; set; }

        /// <summary>GPU NVPCF dynamic boost offset in Watts.</summary>
        [JsonPropertyOrder(8)]
        public int? GpuDynamicBoostWatts { get; set; }

        /// <summary>ERM4 platform power offset (CP) in Watts.</summary>
        [JsonPropertyOrder(9)]
        public int? PlatformPowerOffsetWatts { get; set; }

        /// <summary>Apply CPU limits flag for this profile.</summary>
        [JsonPropertyOrder(0)]
        public bool ApplyCpuLimits { get; set; } = false;

        /// <summary>Apply the selected Windows CPU boost policy independently of power limits.</summary>
        public bool ApplyCpuBoost { get; set; }

        /// <summary>Apply GPU limits flag for this profile.</summary>
        [JsonPropertyOrder(6)]
        public bool ApplyGpuLimits { get; set; } = false;

        /// <summary>Optional runtime GPU power limit target in Watts.</summary>
        public int? GpuRuntimeLimitWatts { get; set; }

        /// <summary>GPU core clock offset in MHz (-200..+250).</summary>
        [JsonPropertyOrder(11)]
        public int? GpuCoreClockOffsetMhz { get; set; }

        /// <summary>GPU memory clock offset in MHz (-500..+1000).</summary>
        [JsonPropertyOrder(12)]
        public int? GpuMemoryClockOffsetMhz { get; set; }

        /// <summary>Apply GPU clock offsets flag for this profile.</summary>
        [JsonPropertyOrder(13)]
        public bool ApplyGpuClockOffsets { get; set; } = false;

        /// <summary>Target GPU power limit in Watts for frequency ceiling fallback.</summary>
        [JsonPropertyOrder(14)]
        public int? GpuClockLockWatts { get; set; }

        /// <summary>GPU core clock frequency ceiling in MHz for systems without ERM4.</summary>
        [JsonPropertyOrder(15)]
        public int? GpuFrequencyCeilingMhz { get; set; }

        /// <summary>Apply GPU frequency ceiling / power lock fallback flag.</summary>
        [JsonPropertyOrder(16)]
        public bool ApplyGpuClockLock { get; set; } = false;

        /// <summary>Copies all tuning values and apply flags from another profile.</summary>
        public void CopyFrom(ModeTuningConfig source)
        {
            ApplyCpuLimits = source.ApplyCpuLimits;
            CpuPl1Watts = source.CpuPl1Watts;
            CpuPl2Watts = source.CpuPl2Watts;
            TauSeconds = source.TauSeconds;
            CpuBoostMode = source.CpuBoostMode;
            CpuBoost = source.CpuBoost;
            ApplyCpuBoost = source.ApplyCpuBoost;
            ApplyGpuLimits = source.ApplyGpuLimits;
            GpuDeltaWatts = source.GpuDeltaWatts;
            GpuDynamicBoostWatts = source.GpuDynamicBoostWatts;
            PlatformPowerOffsetWatts = source.PlatformPowerOffsetWatts;
            GpuWatts = source.GpuWatts;
            GpuRuntimeLimitWatts = source.GpuRuntimeLimitWatts;
            GpuCoreClockOffsetMhz = source.GpuCoreClockOffsetMhz;
            GpuMemoryClockOffsetMhz = source.GpuMemoryClockOffsetMhz;
            ApplyGpuClockOffsets = source.ApplyGpuClockOffsets;
            GpuClockLockWatts = source.GpuClockLockWatts;
            GpuFrequencyCeilingMhz = source.GpuFrequencyCeilingMhz;
            ApplyGpuClockLock = source.ApplyGpuClockLock;
        }
    }

    public sealed class FanConfig
    {
        public string FirmwareFanModeOverride { get; set; } = "Auto";
        public FanCalibrationData? Calibration { get; set; }
        public DirectEcVerificationRecord? DirectEcVerification { get; set; }
        public ModeFanCurveConfig Quiet { get; set; } = ModeFanCurveConfig.CreateDefaultQuiet();
        public ModeFanCurveConfig Eco { get; set; } = ModeFanCurveConfig.CreateDefaultEco();
        public ModeFanCurveConfig Balanced { get; set; } = ModeFanCurveConfig.CreateDefaultBalanced();
        public ModeFanCurveConfig Performance { get; set; } = ModeFanCurveConfig.CreateDefaultPerformance();
        public ModeFanCurveConfig Turbo { get; set; } = ModeFanCurveConfig.CreateDefaultTurbo();
    }

    /// <summary>
    /// Hardware- and firmware-fingerprint-bound verification record for Compal Direct-EC PWM control.
    /// Automatically invalidates if the laptop's model, baseboard, BIOS version, EC version, or DSDT MMIO base changes.
    /// </summary>
    public sealed class DirectEcVerificationRecord
    {
        public string ProfileId { get; set; } = string.Empty;
        public string ModelName { get; set; } = string.Empty;
        public string BaseBoardProduct { get; set; } = string.Empty;
        public string BiosVersion { get; set; } = string.Empty;
        public string EcVersion { get; set; } = string.Empty;
        public ulong MmioBase { get; set; }
        public byte MaxDirectLevel { get; set; }
        public bool ZeroRpmVerified { get; set; }
        public DateTime VerifiedAtUtc { get; set; }

        public bool Matches(
            string? modelName,
            string? baseBoardProduct,
            string? biosVersion,
            string? ecVersion,
            ulong mmioBase,
            string profileId)
        {
            if (string.IsNullOrWhiteSpace(ProfileId)
                || string.IsNullOrWhiteSpace(ModelName)
                || string.IsNullOrWhiteSpace(EcVersion)
                || MmioBase == 0)
            {
                return false;
            }

            if (!string.Equals(ProfileId, profileId, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.Equals(ModelName.Trim(), (modelName ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.Equals(BaseBoardProduct.Trim(), (baseBoardProduct ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.Equals(BiosVersion.Trim(), (biosVersion ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.Equals(EcVersion.Trim(), (ecVersion ?? string.Empty).Trim(), StringComparison.Ordinal))
                return false;
            return MmioBase == mmioBase;
        }
    }

    /// <summary>Persisted fan stage: separate CPU/GPU trip °C and duties. No fall/RPM fields.</summary>
    public sealed class FanStageConfig
    {
        public int? CpuTempC { get; set; }
        public int? GpuTempC { get; set; }
        public int? CpuDutyPercent { get; set; }
        public int? GpuDutyPercent { get; set; }

        // Legacy fields — read for migration only; omitted when writing defaults (0).
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int? DutyPercent { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int CpuRiseC { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int CpuFallC { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int GpuRiseC { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int GpuFallC { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int CpuTargetRpm { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int GpuTargetRpm { get; set; }

        public FanStageConfig() { }

        public FanStageConfig(Mode.FanStage stage)
        {
            CpuTempC = stage.CpuRiseC;
            GpuTempC = stage.GpuRiseC;
            CpuDutyPercent = stage.CpuDutyPercent;
            GpuDutyPercent = stage.GpuDutyPercent;
        }

        public Mode.FanStage ToFanStage()
        {
            int cpuTemp = CpuTempC ?? (CpuRiseC != 0 ? CpuRiseC : Mode.FanStage.DisabledTripCelsius);
            int gpuTemp = GpuTempC ?? (GpuRiseC != 0 ? GpuRiseC : Mode.FanStage.DisabledTripCelsius);
            int cpuDuty = CpuDutyPercent
                ?? DutyPercent
                ?? Mode.FanStage.RpmToDuty(CpuTargetRpm, Mode.FanStage.CpuMaxRpm);
            int gpuDuty = GpuDutyPercent
                ?? DutyPercent
                ?? Mode.FanStage.RpmToDuty(GpuTargetRpm, Mode.FanStage.GpuMaxRpm);

            var stage = new Mode.FanStage { CpuRiseC = cpuTemp, GpuRiseC = gpuTemp };
            stage.SetDuty(gpu: false, cpuDuty);
            stage.SetDuty(gpu: true, gpuDuty);
            stage.Normalize();
            return stage;
        }
    }

    public sealed class ModeFanCurveConfig
    {
        /// <summary>Fan control mode: 0 = Auto, 1 = Max, 2 = Custom.</summary>
        public int ControlMode { get; set; } = 0;

        /// <summary>Shared delay before accepting a fan speed ramp-up (0-10s).</summary>
        public int RampUpSeconds { get; set; } = 2;

        /// <summary>Delay before accepting a fan speed ramp-down (0-10s).</summary>
        public int RampDownSeconds { get; set; } = 4;

        /// <summary>Hold time before starting fan ramp-down after temperature drops (0-10s).</summary>
        public int CooldownDwellSeconds { get; set; } = 3;

        /// <summary>Temperature hysteresis deadband in Celsius (0-5C).</summary>
        public int HysteresisCelsius { get; set; } = 2;

        /// <summary>Separate idle Start/Stop hysteresis (°C below first active curve knee before returning to silent idle/0 RPM; 0 = inherit Hysteresis).</summary>
        public int IdleStopHysteresisCelsius { get; set; } = 0;

        /// <summary>Minimum physical RPM floor before zero-RPM or EC Auto cutoff.</summary>
        public int MinRpmFloor { get; set; } = 1800;

        /// <summary>Whether to fall back to EC Auto below minimum RPM floor.</summary>
        public bool UseEcAutoBelowMin { get; set; } = true;

        /// <summary>Whether Performance/Turbo modes may switch to Quiet EC Auto when both CPU and GPU are idle below the minimum RPM floor.</summary>
        public bool SafeQuietIdleBase { get; set; } = true;

        /// <summary>Opt-in true 0 RPM silent idle on Nitro/Predator hardware where calibration verified Manual 0% stops fans.</summary>
        public bool AllowZeroRpmSilentIdle { get; set; } = false;
        /// <summary>Opt-in 80-step Direct-EC PWM control on verified Compal AN515-58 EC 2.12 hardware (bypasses WMI 10% gears &amp; kick-zone).</summary>
        public bool UseDirectEcFanControl { get; set; } = false;
        /// <summary>Opt-in asymmetric acoustic cross-cooling for shared-heatpipe laptops.</summary>
        public bool AcousticFanBalancing { get; set; } = false;

        /// <summary>RPM-native CPU fan curve points.</summary>
        public List<FanCurvePoint>? Cpu { get; set; }

        /// <summary>RPM-native GPU fan curve points.</summary>
        public List<FanCurvePoint>? Gpu { get; set; }

        private FanStageConfig[]? _stages;

        /// <summary>Legacy stage table kept for migration and backwards compatibility; omitted when null.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public FanStageConfig[]? Stages
        {
            get => _stages;
            set
            {
                if (value is not { Length: > 0 }) { _stages = value; return; }
                int count = Math.Min(value.Length, FanCurveProfile.StageCount);
                for (int i = 0; i < count - 1; i++)
                {
                    var stage = value[i]?.ToFanStage();
                    if (stage is not null && !stage.HasActiveRise(false) && !stage.HasActiveRise(true))
                    {
                        count = i + 1;
                        break;
                    }
                }
                _stages = value.Length == count ? value : value[..count];
            }
        }

        public static ModeFanCurveConfig CreateDefaultQuiet() => FromProfile(FanCurveProfile.CreateDefault(0));
        public static ModeFanCurveConfig CreateDefaultEco() => FromProfile(FanCurveProfile.CreateDefault(6));
        public static ModeFanCurveConfig CreateDefaultBalanced() => FromProfile(FanCurveProfile.CreateDefault(1));
        public static ModeFanCurveConfig CreateDefaultPerformance() => FromProfile(FanCurveProfile.CreateDefault(4));
        public static ModeFanCurveConfig CreateDefaultTurbo() => FromProfile(FanCurveProfile.CreateDefault(5));

        private static ModeFanCurveConfig FromProfile(FanCurveProfile profile) => new()
        {
            ControlMode = (int)profile.ControlMode,
            RampUpSeconds = profile.RampUpSeconds,
            RampDownSeconds = profile.RampDownSeconds,
            CooldownDwellSeconds = profile.CooldownDwellSeconds,
            HysteresisCelsius = profile.HysteresisCelsius,
            IdleStopHysteresisCelsius = profile.IdleStopHysteresisCelsius,
            MinRpmFloor = profile.MinRpmFloor,
            UseEcAutoBelowMin = profile.UseEcAutoBelowMin,
            SafeQuietIdleBase = profile.SafeQuietIdleBase,
            AllowZeroRpmSilentIdle = profile.AllowZeroRpmSilentIdle,
            UseDirectEcFanControl = profile.UseDirectEcFanControl,
            AcousticFanBalancing = profile.AcousticFanBalancing,
            Cpu = profile.CpuPoints.Select(p => p.Copy()).ToList(),
            Gpu = profile.GpuPoints.Select(p => p.Copy()).ToList(),
            Stages = null
        };
    }

    public sealed class LightingConfig
    {
        public int ModeBrightness { get; set; } = 100;
        /// <summary>Shared color overrides for Mode lighting on every device; hex operating-mode keys.</summary>
        public Dictionary<string, string> PowerModeColors { get; set; } = new();
        public KeyboardLightingConfig Keyboard { get; set; } = new();
        public CoverLightingConfig Cover { get; set; } = new();
        public Dictionary<string, DeviceLightingConfig> Devices { get; set; } = new();
    }

    /// <summary>Explicit settings for a detected device; discovery never creates profiles.</summary>
    public sealed class DeviceLightingConfig
    {
        public int Mode { get; set; } = PreySense.Rgb.ModeKeyLighting.FollowOperatingMode;
        public int Brightness { get; set; } = 100;
        public int Speed { get; set; } = 50;
        /// <summary>Exact native animation level selected in the UI; null uses the existing normalized Speed.</summary>
        public int? AnimationSpeedLevel { get; set; }
        /// <summary>Native effect direction selected from the device's advertised options.</summary>
        public int? Direction { get; set; }
        public string ColorHex { get; set; } = "#00AEC7";
        public bool IndividualColors { get; set; }
        public bool SyncLeds { get; set; }
        public bool RandomColors { get; set; }
        public Dictionary<int, string> LedColors { get; set; } = new();
        /// <summary>Per Acer operating-mode colors for Mode Key "Mode" lighting (keys are hex mode bytes, e.g. "05").</summary>
        public Dictionary<string, string> PowerModeColors { get; set; } = new();
        /// <summary>When true (Mode Key / Turbo Key), follow the keyboard color and brightness.</summary>
        public bool SyncWithKeyboard { get; set; }
    }

    public sealed class KeyboardLightingConfig
    {
        public int? Direction { get; set; }
        public Dictionary<string, string> PowerModeColors { get; set; } = new();
        public int Brightness { get; set; } = 100;
        public int Speed { get; set; } = 50;
        public int BacklightTimeoutSeconds { get; set; } = 30;
        public string SelectedColorHex { get; set; } = "#00AEC7";
        public int SelectedZone { get; set; } = 1;
        public bool SyncZones { get; set; } = false;
        public string Zone1ColorHex { get; set; } = "#00AEC7";
        public string Zone2ColorHex { get; set; } = "#00AEC7";
        public string Zone3ColorHex { get; set; } = "#00E5FF";
        public string Zone4ColorHex { get; set; } = "#00E5FF";
        public string EffectTag { get; set; } = "MODE";
        public string PresetTheme { get; set; } = "Mode";
    }

    public sealed class CoverLightingConfig
    {
        public bool Enabled { get; set; } = true;
        public int Mode { get; set; } = 4;
        public string ColorHex { get; set; } = "#00AEC7";
        public int Brightness { get; set; } = 100;
        public int Speed { get; set; } = 50;
        public bool SyncWithKeyboard { get; set; } = false;
    }

    [JsonConverter(typeof(JsonStringEnumConverter<OverlayTheme>))]
    public enum OverlayTheme
    {
        Dark = 0,
        White = 1
    }

    public sealed class OverlayConfig
    {
        public OverlayTheme Theme { get; set; } = OverlayTheme.Dark;

        /// <summary>Apply an appearance preset without changing metrics, layout, or polling.</summary>
        public void ApplyTheme(OverlayTheme theme)
        {
            if (!Enum.IsDefined(theme)) throw new ArgumentOutOfRangeException(nameof(theme));
            Theme = theme;
            BackgroundColorHex = theme == OverlayTheme.Dark ? "#000000" : "#F5F5F7";
            CpuTextColorHex = GpuTextColorHex = theme == OverlayTheme.Dark ? "#F5F5F7" : "#17191C";
            BackgroundAlphaPercent = 100;
            TextAlphaPercent = 100;
            CpuGraphColorHex = "#2C7CB4";
            GpuGraphColorHex = theme == OverlayTheme.Dark ? "#3AAA54" : "#218739";
            ShowBackgroundShading = false;
        }

        /// <summary>Master toggle for hardware overlay.</summary>
        public bool Enabled { get; set; } = false;

        /// <summary>Display FPS counter in overlay.</summary>
        public bool ShowFps { get; set; } = true;

        /// <summary>HUD scale percent (50-200%).</summary>
        public int ScalePercent { get; set; } = 100;

        /// <summary>Background opacity percent (0-100%).</summary>
        [JsonPropertyName("BackgroundOpacityPercent")]
        public int BackgroundAlphaPercent { get; set; } = 50;

        /// <summary>Text opacity percent (0-100%).</summary>
        [JsonPropertyName("TextOpacityPercent")]
        public int TextAlphaPercent { get; set; } = 100;

        // Advanced appearance settings are intentionally JSON-only.
        public string BackgroundColorHex { get; set; } = "#000000";
        public string CpuTextColorHex { get; set; } = "#FFFFFF";
        public string GpuTextColorHex { get; set; } = "#FFFFFF";
        public string CpuGraphColorHex { get; set; } = "#2C7CB4";
        public string GpuGraphColorHex { get; set; } = "#3AAA54";
        /// <summary>Corner radius in base overlay pixels, scaled with ScalePercent.</summary>
        public int CornerRadiusPixels { get; set; } = 6;
        /// <summary>Graph stroke width in screen pixels.</summary>
        public float GraphLineWidthPixels { get; set; } = 1.5f;
        public bool ShowBackgroundShading { get; set; } = false;

        /// <summary>Horizontal position preset ('Left', 'Center', 'Right').</summary>
        public string PositionHorizontal { get; set; } = "Left";

        /// <summary>Vertical position preset ('Top', 'Center', 'Bottom').</summary>
        public string PositionVertical { get; set; } = "Top";

        /// <summary>Corner anchor index (-1 if unset).</summary>
        public int Anchor { get; set; } = -1;

        /// <summary>Pixel X offset from screen edge.</summary>
        public int OffsetX { get; set; } = 10;

        /// <summary>Pixel Y offset from screen edge.</summary>
        public int OffsetY { get; set; } = 10;

        /// <summary>Dynamic collection of overlay metric slots.</summary>
        public System.Collections.Generic.List<OverlaySlotConfig> Slots { get; set; } = CreateDefaultSlots();

        public static System.Collections.Generic.List<OverlaySlotConfig> CreateDefaultSlots() => new()
        {
            new() { CpuMetric = "Usage", GpuMetric = "Usage", ShowGraph = false },
            new() { CpuMetric = "Temperature", GpuMetric = "Temperature", ShowGraph = false },
            new() { CpuMetric = "Effective Clock", GpuMetric = "Clock", ShowGraph = false },
            new() { CpuMetric = "Voltage", GpuMetric = "Voltage", ShowGraph = false },
            new() { CpuMetric = "Power", GpuMetric = "Power", ShowGraph = true },
            new() { CpuMetric = "Memory", GpuMetric = "Memory", ShowGraph = false },
            new() { CpuMetric = "Memory Speed", GpuMetric = "Memory Speed", ShowGraph = false }
        };
    }

    public sealed class OverlaySlotConfig
    {
        /// <summary>Metric key displayed for CPU row (or 'None').</summary>
        public string CpuMetric { get; set; } = "None";

        /// <summary>Metric key displayed for GPU row (or 'None').</summary>
        public string GpuMetric { get; set; } = "None";

        /// <summary>Whether graph visualization is enabled for this slot.</summary>
        public bool ShowGraph { get; set; } = false;
    }
}
