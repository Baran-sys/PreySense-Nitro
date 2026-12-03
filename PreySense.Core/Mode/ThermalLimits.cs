using System;

namespace PreySense.Mode;

public readonly record struct ThermalLimits(int CpuLimitC, int GpuLimitC)
{
    public const int IntelCpuDefault = 100;
    public const int AmdCpuDefault = 95;
    public const int GpuDefault = 87;

    public static ThermalLimits Default => new(IntelCpuDefault, GpuDefault);

    public static ThermalLimits ForCpuVendor(bool isAmd) =>
        new(isAmd ? AmdCpuDefault : IntelCpuDefault, GpuDefault);
}

public static class AntiThrottlePolicy
{
    public static double ComputeCpuBoostFraction(int cpuTempC, int cpuLimitC)
    {
        int limit = Math.Clamp(cpuLimitC, 65, 115);
        int start = limit - 12;
        int full = limit - 6;
        if (cpuTempC <= start)
            return 0.0;
        if (cpuTempC >= full)
            return 1.0;
        return (cpuTempC - start) / 6.0;
    }

    public static double ComputeGpuBoostFraction(int gpuTempC, int gpuLimitC)
    {
        if (gpuTempC <= 0)
            return 0.0;

        int limit = Math.Clamp(gpuLimitC, 65, 105);
        int start = limit - 6;
        if (gpuTempC <= start)
            return 0.0;
        if (gpuTempC >= limit)
            return 1.0;
        return (gpuTempC - start) / 6.0;
    }

    public static int ComputeTargetRpmFloor(double fraction, int minRpm, int maxRpm)
    {
        if (fraction <= 0.0)
            return 0;

        double clamped = Math.Clamp(fraction, 0.0, 1.0);
        int upper = Math.Max(minRpm, maxRpm);
        return (int)Math.Round(minRpm + clamped * (upper - minRpm), MidpointRounding.AwayFromZero);
    }

    public static int ComputeCpuTargetRpmFloor(int cpuTempC, int cpuLimitC, int minRpm, int maxRpm) =>
        ComputeTargetRpmFloor(ComputeCpuBoostFraction(cpuTempC, cpuLimitC), minRpm, maxRpm);

    public static int ComputeCustomCpuTargetRpmFloor(int cpuTempC, int cpuLimitC, int minRpm, int maxRpm)
    {
        int limit = Math.Clamp(cpuLimitC, 65, 115);
        int start = Math.Clamp(limit - 1, 80, 93);
        int full = Math.Clamp(start + 4, start + 1, 97);
        if (cpuTempC <= start)
            return 0;
        if (cpuTempC >= full)
            return Math.Max(minRpm, maxRpm);
        double fraction = (cpuTempC - start) / (double)Math.Max(1, full - start);
        return ComputeTargetRpmFloor(fraction, minRpm, maxRpm);
    }

    public static int ComputeGpuTargetRpmFloor(int gpuTempC, int gpuLimitC, int minRpm, int maxRpm) =>
        ComputeTargetRpmFloor(ComputeGpuBoostFraction(gpuTempC, gpuLimitC), minRpm, maxRpm);

    public static int ComputeHardOverrideCpuTemp(int cpuLimitC) =>
        Math.Clamp(Math.Min(93, cpuLimitC - 5), 75, 95);

    public static int ComputeHardOverrideGpuTemp(int gpuLimitC) =>
        Math.Clamp(Math.Min(84, gpuLimitC - 3), 68, 87);
}
