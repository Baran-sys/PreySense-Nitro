using System;
using System.Collections.Generic;
using System.Linq;

namespace PreySense.Mode;

public enum FanControlMode { Auto = 0, Max = 1, Custom = 2 }

public sealed class FanCurveProfile
{
    public const int StageCount = 12;
    public static bool ValidTemperatures(int cpu, int gpu) => cpu is > 0 and <= 125;
    public static int CoolingTemperature(int cpu, int gpu) => gpu is > 0 and <= 125 ? Math.Max(cpu, gpu) : cpu;

    public FanControlMode ControlMode { get; set; } = FanControlMode.Auto;
    public int RampUpSeconds { get; set; } = 2;
    public int RampDownSeconds { get; set; } = 4;
    public int CooldownDwellSeconds { get; set; } = 3;
    public int HysteresisCelsius { get; set; } = 2;
    /// <summary>Dedicated deadband (°C below first active curve knee) before returning to silent idle / 0 RPM. 0 inherits HysteresisCelsius.</summary>
    public int IdleStopHysteresisCelsius { get; set; } = 0;
    public int MinRpmFloor { get; set; } = 1800;
    public bool UseEcAutoBelowMin { get; set; } = true;
    public bool SafeQuietIdleBase { get; set; } = true;
    /// <summary>Opt-in true 0 RPM silent idle when calibration confirmed Manual 0% stops fans.</summary>
    public bool AllowZeroRpmSilentIdle { get; set; } = false;
    /// <summary>Opt-in 80-step Direct-EC PWM control on verified Compal AN515-58 EC 2.12 hardware.</summary>
    public bool UseDirectEcFanControl { get; set; } = false;
    /// <summary>Opt-in asymmetric acoustic cross-cooling that raises the slower fan to help cool shared heatpipes and trims peak fan noise while preserving a beat-frequency RPM offset and thermal safety lock.</summary>
    public bool AcousticFanBalancing { get; set; } = false;
    public FanStage[] Stages { get; set; } = DefaultStages(1);
    public List<FanCurvePoint> CpuPoints { get; set; } = new();
    public List<FanCurvePoint> GpuPoints { get; set; } = new();

    /// <summary>Factory ZBJ-KQ EC 1.08 variant-0 stage tables (RPM targets, rise/fall °C).</summary>
    public static FanStage[] DefaultStages(byte mode) => mode switch
    {
        5 => Clone(Turbo),
        4 => Clone(Performance),
        0 or 6 => Clone(QuietEco),
        _ => Clone(Balanced)
    };

    public static FanCurveProfile CreateDefault(byte mode)
    {
        var stages = DefaultStages(mode);
        var (cpuPoints, gpuPoints) = MigrateFromLegacyStages(stages);
        return new()
        {
            ControlMode = FanControlMode.Auto,
            RampUpSeconds = 2,
            RampDownSeconds = 4,
            CooldownDwellSeconds = 3,
            HysteresisCelsius = 2,
            IdleStopHysteresisCelsius = 0,
            MinRpmFloor = 1800,
            UseEcAutoBelowMin = true,
            SafeQuietIdleBase = true,
            AllowZeroRpmSilentIdle = false,
            UseDirectEcFanControl = false,
            AcousticFanBalancing = false,
            Stages = stages,
            CpuPoints = cpuPoints,
            GpuPoints = gpuPoints
        };
    }

    public FanCurveProfile Copy() => new()
    {
        ControlMode = ControlMode,
        RampUpSeconds = RampUpSeconds,
        RampDownSeconds = RampDownSeconds,
        CooldownDwellSeconds = CooldownDwellSeconds,
        HysteresisCelsius = HysteresisCelsius,
        IdleStopHysteresisCelsius = IdleStopHysteresisCelsius,
        MinRpmFloor = MinRpmFloor,
        UseEcAutoBelowMin = UseEcAutoBelowMin,
        SafeQuietIdleBase = SafeQuietIdleBase,
        AllowZeroRpmSilentIdle = AllowZeroRpmSilentIdle,
        UseDirectEcFanControl = UseDirectEcFanControl,
        AcousticFanBalancing = AcousticFanBalancing,
        Stages = Clone(Stages),
        CpuPoints = CpuPoints?.Select(p => p.Copy()).ToList() ?? new(),
        GpuPoints = GpuPoints?.Select(p => p.Copy()).ToList() ?? new()
    };

    public void Normalize() => Normalize(1);

    public void Normalize(byte mode)
    {
        RampUpSeconds = Math.Clamp(RampUpSeconds, 0, 10);
        RampDownSeconds = Math.Clamp(RampDownSeconds, 0, 10);
        CooldownDwellSeconds = Math.Clamp(CooldownDwellSeconds, 0, 10);
        HysteresisCelsius = Math.Clamp(HysteresisCelsius, 0, 5);
        IdleStopHysteresisCelsius = Math.Clamp(IdleStopHysteresisCelsius, 0, 15);
        MinRpmFloor = Math.Clamp(MinRpmFloor, 0, 4000);
        if (!Enum.IsDefined(ControlMode)) ControlMode = FanControlMode.Auto;
        Stages = NormalizeStages(Stages, mode);
        CpuPoints = NormalizePoints(CpuPoints, Stages, gpu: false);
        GpuPoints = NormalizePoints(GpuPoints, Stages, gpu: true);
    }

    /// <summary>
    /// Losslessly converts the legacy offset stage table (Stage[i-1].RiseC, Stage[i].Duty)
    /// into explicit (TempC, Rpm) points using the active fan calibration or physical linear fallback.
    /// </summary>
    public static (List<FanCurvePoint> CpuPoints, List<FanCurvePoint> GpuPoints) MigrateFromLegacyStages(
        FanStage[] stages,
        FanCalibrationData? calibration = null)
    {
        return (
            MigrateSensorPoints(stages, gpu: false, calibration?.Cpu),
            MigrateSensorPoints(stages, gpu: true, calibration?.Gpu)
        );
    }

    public static int GetMaxRpm(bool gpu, FanCalibrationData? calibration = null)
    {
        var fanCal = gpu ? calibration?.Gpu : calibration?.Cpu;
        return fanCal is { IsCalibrated: true }
            ? fanCal.MaxRpm
            : (gpu ? FanStage.GpuMaxRpm : FanStage.CpuMaxRpm);
    }

    public static int ConvertDutyToRpm(int duty, bool gpu, FanCalibrationData? calibration = null)
    {
        int defaultMax = gpu ? FanStage.GpuMaxRpm : FanStage.CpuMaxRpm;
        var fanCal = gpu ? calibration?.Gpu : calibration?.Cpu;
        return fanCal is { IsCalibrated: true }
            ? fanCal.DutyToRpm(duty, defaultMax)
            : FanStage.DutyToPhysicalRpm(duty, defaultMax);
    }

    public static int ConvertRpmToDuty(int rpm, bool gpu, FanCalibrationData? calibration = null)
    {
        int defaultMax = gpu ? FanStage.GpuMaxRpm : FanStage.CpuMaxRpm;
        var fanCal = gpu ? calibration?.Gpu : calibration?.Cpu;
        return fanCal is { IsCalibrated: true }
            ? fanCal.RpmToDuty(rpm, defaultMax)
            : FanStage.PhysicalRpmToDuty(rpm, defaultMax);
    }

    public bool UpdatePointFromGraph(bool gpu, int index, int tempC, int dutyPercent, FanCalibrationData? calibration = null)
    {
        var pts = gpu ? GpuPoints : CpuPoints;
        if (index < 0 || index >= pts.Count)
            return false;

        int minTemp = index == 0 ? 30 : pts[index - 1].TempC + 1;
        int maxTemp = index == pts.Count - 1 ? 100 : pts[index + 1].TempC - 1;
        pts[index].TempC = minTemp <= maxTemp ? Math.Clamp(tempC, minTemp, maxTemp) : pts[index].TempC;

        int clampedDuty = Math.Clamp(dutyPercent, 0, 100);
        int currentDuty = ConvertRpmToDuty(pts[index].Rpm, gpu, calibration);
        if (clampedDuty != currentDuty)
        {
            int maxRpmLimit = GetMaxRpm(gpu, calibration);
            int minRpm = index == 0 ? 0 : pts[index - 1].Rpm;
            int maxRpm = index == pts.Count - 1 ? maxRpmLimit : pts[index + 1].Rpm;
            if (minRpm > maxRpm) (minRpm, maxRpm) = (maxRpm, minRpm);
            int newRpm = ConvertDutyToRpm(clampedDuty, gpu, calibration);
            pts[index].Rpm = Math.Clamp(newRpm, minRpm, maxRpm);
        }

        SyncStagesFromPoints(calibration);
        return true;
    }

    public bool UpdatePointTemperature(bool gpu, int index, int tempC, FanCalibrationData? calibration = null)
    {
        var pts = gpu ? GpuPoints : CpuPoints;
        if (index < 0 || index >= pts.Count)
            return false;

        int minTemp = index == 0 ? 30 : pts[index - 1].TempC + 1;
        int maxTemp = index == pts.Count - 1 ? 100 : pts[index + 1].TempC - 1;
        pts[index].TempC = minTemp <= maxTemp ? Math.Clamp(tempC, minTemp, maxTemp) : pts[index].TempC;

        SyncStagesFromPoints(calibration);
        return true;
    }

    public bool UpdatePointRpm(bool gpu, int index, int newRpm, FanCalibrationData? calibration = null)
    {
        var pts = gpu ? GpuPoints : CpuPoints;
        if (index < 0 || index >= pts.Count)
            return false;

        int maxRpmLimit = GetMaxRpm(gpu, calibration);
        pts[index].Rpm = Math.Clamp(newRpm, 0, maxRpmLimit);
        for (int i = index + 1; i < pts.Count; i++)
        {
            if (pts[i].Rpm < pts[i - 1].Rpm)
                pts[i].Rpm = pts[i - 1].Rpm;
        }
        for (int i = index - 1; i >= 0; i--)
        {
            if (pts[i].Rpm > pts[i + 1].Rpm)
                pts[i].Rpm = pts[i + 1].Rpm;
        }

        SyncStagesFromPoints(calibration);
        return true;
    }

    public bool TryInsertPoint(
        bool gpu,
        int celsius,
        int dutyPercent,
        int minCelsius,
        int maxCelsius,
        FanCalibrationData? calibration,
        out int insertedIndex)
    {
        insertedIndex = -1;
        var pts = gpu ? GpuPoints : CpuPoints;
        if (pts.Count >= StageCount - 1)
            return false;

        int targetC = Math.Clamp(celsius, minCelsius, maxCelsius);
        int insertPos = 0;
        while (insertPos < pts.Count && pts[insertPos].TempC < targetC)
            insertPos++;

        if (insertPos < pts.Count && pts[insertPos].TempC == targetC)
        {
            int prevBound = insertPos == 0 ? minCelsius - 1 : pts[insertPos - 1].TempC;
            int nextBound = insertPos + 1 < pts.Count ? pts[insertPos + 1].TempC : maxCelsius + 1;
            if (targetC + 1 < nextBound)
            {
                targetC++;
                insertPos++;
            }
            else if (targetC - 1 > prevBound)
            {
                targetC--;
            }
            else
            {
                return false;
            }
        }

        int maxRpmLimit = GetMaxRpm(gpu, calibration);
        int minRpm = insertPos == 0 ? 0 : pts[insertPos - 1].Rpm;
        int maxRpm = insertPos == pts.Count ? maxRpmLimit : pts[insertPos].Rpm;
        if (minRpm > maxRpm) (minRpm, maxRpm) = (maxRpm, minRpm);
        int newRpm = Math.Clamp(
            ConvertDutyToRpm(Math.Clamp(dutyPercent, 0, 100), gpu, calibration),
            minRpm,
            maxRpm);

        pts.Insert(insertPos, new FanCurvePoint(targetC, newRpm));
        SyncStagesFromPoints(calibration);
        insertedIndex = insertPos;
        return true;
    }

    public void SyncStagesFromPoints(FanCalibrationData? calibration = null)
    {
        if (Stages == null || Stages.Length < StageCount)
            Stages = NormalizeStages(Stages, 1);

        SyncSensorStages(CpuPoints, gpu: false, calibration?.Cpu);
        SyncSensorStages(GpuPoints, gpu: true, calibration?.Gpu);
    }

    private void SyncSensorStages(List<FanCurvePoint>? points, bool gpu, SingleFanCalibration? fanCal)
    {
        if (points == null || points.Count == 0)
            return;

        int defaultMax = gpu ? FanStage.GpuMaxRpm : FanStage.CpuMaxRpm;
        int ConvertPointRpmToDuty(int rpm) => fanCal is { IsCalibrated: true }
            ? fanCal.RpmToDuty(rpm, defaultMax)
            : FanStage.PhysicalRpmToDuty(rpm, defaultMax);

        int visibleCount = Math.Min(points.Count, StageCount - 1);
        Stages[0].SetDuty(gpu, points[0].TempC <= 30 ? ConvertPointRpmToDuty(points[0].Rpm) : 0);

        for (int i = 0; i < visibleCount; i++)
        {
            int temp = Math.Clamp(points[i].TempC, 30, 100);
            int duty = ConvertPointRpmToDuty(points[i].Rpm);
            if (gpu) Stages[i].GpuRiseC = temp;
            else Stages[i].CpuRiseC = temp;
            Stages[i + 1].SetDuty(gpu, duty);
        }

        int tailDuty = ConvertPointRpmToDuty(points[visibleCount - 1].Rpm);
        for (int i = visibleCount; i < StageCount; i++)
        {
            if (gpu) Stages[i].GpuRiseC = FanStage.DisabledTripCelsius;
            else Stages[i].CpuRiseC = FanStage.DisabledTripCelsius;
            if (i > visibleCount)
                Stages[i].SetDuty(gpu, tailDuty);
        }

        for (int i = 0; i < StageCount; i++)
            Stages[i].Normalize();
    }

    private static List<FanCurvePoint> MigrateSensorPoints(
        FanStage[]? stages,
        bool gpu,
        SingleFanCalibration? fanCal)
    {
        var points = new List<FanCurvePoint>();
        if (stages is null || stages.Length == 0)
            return points;

        int defaultMax = gpu ? FanStage.GpuMaxRpm : FanStage.CpuMaxRpm;
        int ConvertDutyToRpm(int duty) => fanCal is { IsCalibrated: true }
            ? fanCal.DutyToRpm(duty, defaultMax)
            : FanStage.DutyToPhysicalRpm(duty, defaultMax);

        for (int i = 1; i < stages.Length; i++)
        {
            if (!stages[i - 1].HasActiveRise(gpu))
                break;

            int tempC = Math.Clamp(stages[i - 1].RiseCelsius(gpu), 30, 100);
            if (points.Count > 0 && tempC <= points[^1].TempC)
            {
                if (points[^1].TempC >= 100)
                    continue;
                tempC = points[^1].TempC + 1;
            }

            int duty = stages[i].DutyPercent(gpu);
            int rpm = ConvertDutyToRpm(duty);
            if (points.Count > 0 && rpm < points[^1].Rpm)
                rpm = points[^1].Rpm;

            points.Add(new FanCurvePoint(tempC, rpm));
        }

        if (points.Count == 0)
        {
            int rpm = ConvertDutyToRpm(stages[0].DutyPercent(gpu));
            points.Add(new FanCurvePoint(30, rpm));
        }

        return points;
    }

    private static List<FanCurvePoint> NormalizePoints(List<FanCurvePoint>? source, FanStage[] stages, bool gpu)
    {
        if (source is null || source.Count == 0)
            return MigrateSensorPoints(stages, gpu, null);

        var ordered = source
            .Where(p => p != null)
            .Select(p => new FanCurvePoint(Math.Clamp(p.TempC, 30, 100), Math.Clamp(p.Rpm, 0, 10000)))
            .OrderBy(p => p.TempC)
            .ToList();

        if (ordered.Count == 0)
            return MigrateSensorPoints(stages, gpu, null);

        var result = new List<FanCurvePoint>(ordered.Count);
        foreach (var pt in ordered)
        {
            if (result.Count > 0 && pt.TempC == result[^1].TempC)
            {
                result[^1].Rpm = Math.Max(result[^1].Rpm, pt.Rpm);
                continue;
            }

            int rpm = result.Count > 0 ? Math.Max(result[^1].Rpm, pt.Rpm) : pt.Rpm;
            result.Add(new FanCurvePoint(pt.TempC, rpm));
        }

        return result;
    }

    private static FanStage[] NormalizeStages(FanStage[]? source, byte mode)
    {
        var result = DefaultStages(mode);
        if (source is not { Length: > 0 }) return result;
        for (int i = 0; i < StageCount && i < source.Length; i++)
        {
            result[i] = source[i]?.Copy() ?? result[i];
            result[i].Normalize();
        }
        // Compact storage ends at a terminal plateau. Never restore factory trips
        // into its omitted tail: a hand-edited shorter curve must stay terminal.
        if (source.Length < StageCount)
        {
            var terminal = result[source.Length - 1];
            terminal.CpuRiseC = terminal.GpuRiseC = FanStage.DisabledTripCelsius;
            terminal.Normalize();
            for (int i = source.Length; i < StageCount; i++) result[i] = terminal.Copy();
        }
        return result;
    }

    private static FanStage[] Clone(FanStage[] source)
    {
        var copy = new FanStage[source.Length];
        for (int i = 0; i < source.Length; i++) copy[i] = source[i].Copy();
        return copy;
    }

    private static FanStage S(int cpuRise, int cpuFall, int gpuRise, int gpuFall, int cpuRpm, int gpuRpm) => new()
    {
        CpuRiseC = cpuRise, CpuFallC = cpuFall, GpuRiseC = gpuRise, GpuFallC = gpuFall,
        CpuTargetRpm = cpuRpm, GpuTargetRpm = gpuRpm
    };

    // Quiet and Eco share the same EC table.
    private static readonly FanStage[] QuietEco =
    [
        S(57, 0, 57, 0, 0, 0),
        S(64, 40, 62, 40, 1800, 1850),
        S(70, 56, 66, 56, 1970, 1980),
        S(76, 65, 71, 61, 2150, 2150),
        S(81, 71, 75, 65, 2350, 2350),
        S(127, 77, 80, 70, 2550, 2550),
        S(127, 127, 127, 74, 2850, 2850),
        S(127, 127, 127, 127, 2850, 2850),
        S(127, 127, 127, 127, 2850, 2850),
        S(127, 127, 127, 127, 2850, 2850),
        S(127, 127, 127, 127, 2850, 2850),
        S(127, 127, 127, 127, 6400, 6400),
    ];

    private static readonly FanStage[] Balanced =
    [
        S(56, 0, 50, 0, 0, 0),
        S(65, 40, 56, 40, 1800, 1850),
        S(72, 55, 62, 51, 1970, 1980),
        S(78, 64, 68, 57, 2350, 2350),
        S(84, 71, 73, 63, 2550, 2550),
        S(89, 77, 77, 69, 3180, 3170),
        S(127, 83, 127, 74, 3600, 3600),
        S(127, 127, 127, 127, 3600, 3600),
        S(127, 127, 127, 127, 3600, 3600),
        S(127, 127, 127, 127, 3600, 3600),
        S(127, 127, 127, 127, 3600, 3600),
        S(127, 127, 127, 127, 6400, 6400),
    ];

    private static readonly FanStage[] Performance =
    [
        S(50, 0, 50, 0, 0, 0),
        S(54, 40, 56, 40, 1970, 1980),
        S(60, 51, 61, 51, 2350, 2350),
        S(65, 55, 66, 57, 2550, 2550),
        S(70, 61, 71, 62, 3180, 3170),
        S(75, 66, 76, 67, 3900, 3900),
        S(127, 71, 127, 72, 4350, 4350),
        S(127, 127, 127, 127, 4350, 4350),
        S(127, 127, 127, 127, 4350, 4350),
        S(127, 127, 127, 127, 4350, 4350),
        S(127, 127, 127, 127, 4350, 4350),
        S(127, 127, 127, 127, 6400, 6400),
    ];

    private static readonly FanStage[] Turbo =
    [
        S(55, 0, 52, 0, 0, 0),
        S(60, 40, 55, 40, 2150, 2150),
        S(65, 56, 58, 53, 2350, 2350),
        S(70, 61, 61, 56, 2550, 2550),
        S(74, 66, 64, 59, 3180, 3170),
        S(78, 71, 67, 62, 3950, 3900),
        S(95, 75, 86, 65, 4950, 4950),
        S(127, 85, 127, 78, 5500, 5500),
        S(127, 127, 127, 127, 5500, 5500),
        S(127, 127, 127, 127, 5500, 5500),
        S(127, 127, 127, 127, 5500, 5500),
        S(127, 127, 127, 127, 6400, 6400),
    ];

    // Offline-decoded Acer Nitro AN515-58 (Compal IH50A EC 2.12) ROM thermal tables:
    // Quiet: CPU 0x498D / GPU 0x43ED, Balanced: CPU 0x4A7D / GPU 0x44DD, Performance: CPU 0x4B6D / GPU 0x45CD.
    private static readonly FanStage[] NitroAn51558QuietEco =
    [
        S(45, 0, 45, 0, 0, 0),
        S(55, 35, 55, 35, 1800, 1800),
        S(60, 40, 58, 40, 2000, 2000),
        S(65, 45, 62, 45, 2200, 2200),
        S(70, 52, 65, 50, 2400, 2400),
        S(75, 63, 69, 55, 2500, 2500),
        S(85, 73, 75, 60, 2700, 2700),
        S(93, 78, 93, 65, 3200, 2700),
        S(98, 83, 98, 75, 3200, 3200),
        S(127, 86, 127, 80, 3200, 3200),
        S(127, 127, 127, 127, 3200, 3200),
        S(127, 127, 127, 127, 7300, 7500),
    ];

    private static readonly FanStage[] NitroAn51558Balanced =
    [
        S(45, 0, 45, 0, 0, 0),
        S(55, 32, 55, 35, 1800, 1800),
        S(60, 40, 60, 40, 2000, 2000),
        S(65, 45, 65, 45, 2200, 2200),
        S(70, 50, 70, 50, 2400, 2400),
        S(75, 55, 75, 55, 2500, 2500),
        S(82, 60, 82, 60, 2700, 2500),
        S(86, 65, 86, 65, 3200, 2700),
        S(90, 75, 90, 75, 3600, 3200),
        S(127, 80, 127, 80, 3900, 3600),
        S(127, 127, 127, 127, 3900, 3600),
        S(127, 127, 127, 127, 7300, 7500),
    ];

    private static readonly FanStage[] NitroAn51558Performance =
    [
        S(45, 0, 45, 0, 0, 0),
        S(55, 35, 55, 35, 3200, 3200),
        S(60, 40, 60, 40, 3600, 3600),
        S(65, 43, 65, 45, 3900, 3900),
        S(70, 45, 70, 50, 4400, 4400),
        S(75, 52, 75, 55, 4900, 4900),
        S(85, 60, 85, 60, 5800, 5800),
        S(93, 65, 93, 65, 5800, 5800),
        S(97, 75, 97, 75, 7300, 7300),
        S(127, 80, 127, 80, 7300, 7500),
        S(127, 127, 127, 127, 7300, 7500),
        S(127, 127, 127, 127, 7300, 7500),
    ];

    /// <summary>
    /// Returns the offline-decoded factory EC stage table matching the detected laptop model
    /// (Nitro AN515-58 EC 2.12 when matched; verified Predator ZBJ-KQ EC 1.08 otherwise).
    /// </summary>
    public static FanStage[] FactoryReferenceStages(byte mode, string? modelName)
    {
        if (!string.IsNullOrWhiteSpace(modelName)
            && modelName.Contains("AN515-58", StringComparison.OrdinalIgnoreCase))
        {
            return mode switch
            {
                4 or 5 => Clone(NitroAn51558Performance),
                0 or 6 => Clone(NitroAn51558QuietEco),
                _ => Clone(NitroAn51558Balanced)
            };
        }

        return DefaultStages(mode);
    }

    /// <summary>
    /// Builds reference (Temperatures, Duties, LeadInDuty) arrays for drawing the dashed factory
    /// EC baseline overlay behind the user's editable fan curve.
    /// </summary>
    public static (int[] Temperatures, int[] Duties, int LeadInDuty) BuildFactoryReferenceGraph(
        byte mode,
        bool gpu,
        string? modelName,
        FanCalibrationData? calibration = null)
    {
        var stages = FactoryReferenceStages(mode, modelName);
        var temps = new List<int>(StageCount);
        var duties = new List<int>(StageCount);
        int leadInRpm = stages.Length > 0 ? (gpu ? stages[0].GpuTargetRpm : stages[0].CpuTargetRpm) : 0;

        if (calibration != null)
        {
            var (modeCpuRpm, modeGpuRpm) = calibration.GetIdleAutoRpms(mode);
            int measuredIdle = gpu ? modeGpuRpm : modeCpuRpm;
            if (measuredIdle > 0)
                leadInRpm = Math.Max(leadInRpm, measuredIdle);
        }

        int leadInDuty = leadInRpm > 0 ? ConvertRpmToDuty(leadInRpm, gpu, calibration) : 0;

        for (int i = 1; i < stages.Length; i++)
        {
            if (!stages[i - 1].HasActiveRise(gpu))
                break;

            int entryC = Math.Clamp(stages[i - 1].RiseCelsius(gpu), 30, 110);
            if (temps.Count > 0 && entryC <= temps[^1])
                entryC = Math.Min(110, temps[^1] + 1);

            int rpm = gpu ? stages[i].GpuTargetRpm : stages[i].CpuTargetRpm;
            int duty = ConvertRpmToDuty(rpm, gpu, calibration);
            if (duties.Count > 0 && duty < duties[^1])
                duty = duties[^1];

            temps.Add(entryC);
            duties.Add(Math.Clamp(duty, 0, 100));
        }

        return (temps.ToArray(), duties.ToArray(), Math.Clamp(leadInDuty, 0, 100));
    }
}

public static class FanCurveStorage
{
    private static PreySense.Core.Configuration.ModeFanCurveConfig GetModeFanConfig(
        PreySense.Core.Configuration.PreySenseConfig cfg, byte mode) => mode switch
    {
        0 => cfg.Fans.Quiet,
        6 => cfg.Fans.Eco,
        4 => cfg.Fans.Performance,
        5 => cfg.Fans.Turbo,
        _ => cfg.Fans.Balanced
    };

    public static FanCurveProfile Load(byte mode)
    {
        var profile = FanCurveProfile.CreateDefault(mode);
        try
        {
            var cfg = PreySense.Core.Configuration.ConfigurationService.Instance.GetCurrent();
            var fanMode = GetModeFanConfig(cfg, mode);
            profile.ControlMode = (FanControlMode)Math.Clamp(fanMode.ControlMode, 0, 2);
            profile.RampUpSeconds = Math.Clamp(fanMode.RampUpSeconds, 0, 10);
            profile.RampDownSeconds = Math.Clamp(fanMode.RampDownSeconds, 0, 10);
            profile.CooldownDwellSeconds = Math.Clamp(fanMode.CooldownDwellSeconds, 0, 10);
            profile.HysteresisCelsius = Math.Clamp(fanMode.HysteresisCelsius, 0, 5);
            profile.IdleStopHysteresisCelsius = Math.Clamp(fanMode.IdleStopHysteresisCelsius, 0, 15);
            profile.MinRpmFloor = Math.Clamp(fanMode.MinRpmFloor, 0, 4000);
            profile.UseEcAutoBelowMin = fanMode.UseEcAutoBelowMin;
            profile.SafeQuietIdleBase = fanMode.SafeQuietIdleBase;
            profile.AllowZeroRpmSilentIdle = fanMode.AllowZeroRpmSilentIdle;
            profile.UseDirectEcFanControl = fanMode.UseDirectEcFanControl;
            profile.AcousticFanBalancing = fanMode.AcousticFanBalancing;

            bool hasRpmPoints = (fanMode.Cpu is { Count: > 0 }) || (fanMode.Gpu is { Count: > 0 });
            if (hasRpmPoints)
            {
                if (fanMode.Cpu is { Count: > 0 })
                    profile.CpuPoints = fanMode.Cpu.Select(p => p.Copy()).ToList();
                if (fanMode.Gpu is { Count: > 0 })
                    profile.GpuPoints = fanMode.Gpu.Select(p => p.Copy()).ToList();
                profile.Normalize(mode);
                profile.SyncStagesFromPoints(cfg.Fans.Calibration);
                return profile;
            }

            if (fanMode.Stages is { Length: > 0 } stages)
            {
                profile.Stages = stages.Select(stage => stage?.ToFanStage() ?? new FanStage
                {
                    CpuRiseC = FanStage.DisabledTripCelsius,
                    GpuRiseC = FanStage.DisabledTripCelsius
                }).ToArray();
                profile.Normalize(mode);
                var (cpuPts, gpuPts) = FanCurveProfile.MigrateFromLegacyStages(profile.Stages, cfg.Fans.Calibration);
                profile.CpuPoints = cpuPts;
                profile.GpuPoints = gpuPts;
                profile.Normalize(mode);
                return profile;
            }
        }
        catch { }
        profile.Normalize(mode);
        return profile;
    }

    public static FanControlMode DecodeControlMode(int? saved, bool legacyEnabled, bool legacyMax, int? legacyGlobalMode)
    {
        if (saved.HasValue)
            return saved.Value is >= 0 and <= 2 ? (FanControlMode)saved.Value : FanControlMode.Auto;
        if (legacyGlobalMode == 0 || !legacyEnabled) return FanControlMode.Auto;
        return legacyMax ? FanControlMode.Max : FanControlMode.Custom;
    }

    public static void Save(byte mode, FanCurveProfile profile)
    {
        var saved = profile.Copy();
        saved.Normalize(mode);
        try
        {
            PreySense.Core.Configuration.ConfigurationService.Instance.Update(cfg =>
            {
                var fanMode = GetModeFanConfig(cfg, mode);
                fanMode.ControlMode = (int)saved.ControlMode;
                fanMode.RampUpSeconds = saved.RampUpSeconds;
                fanMode.RampDownSeconds = saved.RampDownSeconds;
                fanMode.CooldownDwellSeconds = saved.CooldownDwellSeconds;
                fanMode.HysteresisCelsius = saved.HysteresisCelsius;
                fanMode.IdleStopHysteresisCelsius = saved.IdleStopHysteresisCelsius;
                fanMode.MinRpmFloor = saved.MinRpmFloor;
                fanMode.UseEcAutoBelowMin = saved.UseEcAutoBelowMin;
                fanMode.SafeQuietIdleBase = saved.SafeQuietIdleBase;
                fanMode.AllowZeroRpmSilentIdle = saved.AllowZeroRpmSilentIdle;
                fanMode.UseDirectEcFanControl = saved.UseDirectEcFanControl;
                fanMode.AcousticFanBalancing = saved.AcousticFanBalancing;
                fanMode.Cpu = saved.CpuPoints.Select(p => p.Copy()).ToList();
                fanMode.Gpu = saved.GpuPoints.Select(p => p.Copy()).ToList();
                fanMode.Stages = null;
            });
        }
        catch { }
    }
}
