using System;

namespace PreySense.Mode;

/// <summary>
/// Verified Native EC / Firmware fan-table capabilities for specific Acer model/EC pairs.
/// Writing raw EC XRAM fan tables is strictly gated to verified hardware so unverified
/// Nitro/Predator ECs safely stay on Software Closed-Loop fan curves.
/// </summary>
public sealed record FanHardwareCapabilities
{
    public const string Phn16s71Model = "Predator PHN16S-71";
    public const string Phn16s71EcVersion = "1.08";

    public static FanHardwareCapabilities Phn16s71Ec108 { get; } = new()
    {
        Model = Phn16s71Model,
        EcVersion = Phn16s71EcVersion,
        MaxCpuRpm = 6800,
        MaxGpuRpm = 6400,
        MinContinuousCpuRpm = 1980,
        MinContinuousGpuRpm = 1330,
        ZeroRpmSupported = true,
        BelowFactorySupported = true,
        AbsoluteRpmSupported = true,
        FirmwareTableSupported = true,
        DirectEcBoostSupported = true
    };

    public string Model { get; init; } = "";
    public string EcVersion { get; init; } = "";
    public int MaxCpuRpm { get; init; }
    public int MaxGpuRpm { get; init; }
    public int? MinContinuousCpuRpm { get; init; }
    public int? MinContinuousGpuRpm { get; init; }
    public bool ZeroRpmSupported { get; init; }
    public bool BelowFactorySupported { get; init; }
    public bool AbsoluteRpmSupported { get; init; }
    public bool FirmwareTableSupported { get; init; }
    public bool DirectEcBoostSupported { get; init; }

    public static FanHardwareCapabilities? TryGetVerified(string? modelName, string? ecVersion = null)
    {
        if (string.IsNullOrWhiteSpace(modelName))
            return null;
        if (modelName.Contains("PHN16S-71", StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(ecVersion) || ecVersion.Trim().Equals(Phn16s71EcVersion, StringComparison.Ordinal)))
            return Phn16s71Ec108;
        return null;
    }
}
