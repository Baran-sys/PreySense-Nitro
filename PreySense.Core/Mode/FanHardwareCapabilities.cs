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
    public const string NitroAn51558Model = "Nitro AN515-58";
    public const string NitroAn51558EcVersion = "2.12";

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

    /// <summary>
    /// Offline-decoded read-only EC characterization for Acer Nitro AN515-58 (Compal IH50A EC 2.12).
    /// Raw EC writes stay gated (<see cref="FirmwareTableSupported"/> and <see cref="DirectEcBoostSupported"/>
    /// are false) until live hardware validation is explicitly enabled.
    /// </summary>
    public static FanHardwareCapabilities NitroAn51558Ec212Documented { get; } = new()
    {
        Model = NitroAn51558Model,
        EcVersion = NitroAn51558EcVersion,
        MaxCpuRpm = 7300,
        MaxGpuRpm = 7500,
        MinContinuousCpuRpm = 1800,
        MinContinuousGpuRpm = 1800,
        ZeroRpmSupported = false,
        BelowFactorySupported = false,
        AbsoluteRpmSupported = false,
        FirmwareTableSupported = false,
        DirectEcBoostSupported = false,
        DiscreteWmiGearStepPercent = 10,
        KickZoneFirstGearTargetRpm = 3000,
        FactoryCpuStopTempC = 32,
        FactoryCpuStartTempC = 45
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
    /// <summary>Granularity of WMI Custom % accepted by the EC (e.g., 10% discrete gears on AN515-58 EC 2.12).</summary>
    public int DiscreteWmiGearStepPercent { get; init; } = 1;
    /// <summary>RPM floor the EC forces on first non-zero WMI gear when Auto is 0 RPM (0 if none documented).</summary>
    public int KickZoneFirstGearTargetRpm { get; init; }
    /// <summary>Factory Balanced CPU retreat temperature (°C) required to return to 0 RPM.</summary>
    public int? FactoryCpuStopTempC { get; init; }
    /// <summary>Factory Balanced CPU spin-up temperature (°C) from 0 RPM.</summary>
    public int? FactoryCpuStartTempC { get; init; }

    public static FanHardwareCapabilities? TryGetVerified(string? modelName, string? ecVersion = null)
    {
        if (string.IsNullOrWhiteSpace(modelName))
            return null;
        if (modelName.Contains("PHN16S-71", StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(ecVersion) || ecVersion.Trim().Equals(Phn16s71EcVersion, StringComparison.Ordinal)))
            return Phn16s71Ec108;
        return null;
    }

    /// <summary>
    /// Returns either a live-verified native-EC capability profile or an offline-documented
    /// read-only characterization (for factory curve reference overlays and WMI diagnostics).
    /// </summary>
    public static FanHardwareCapabilities? TryGetDocumented(string? modelName, string? ecVersion = null)
    {
        if (TryGetVerified(modelName, ecVersion) is { } verified)
            return verified;
        if (string.IsNullOrWhiteSpace(modelName))
            return null;
        if (modelName.Contains("AN515-58", StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(ecVersion) || ecVersion.Trim().Equals(NitroAn51558EcVersion, StringComparison.Ordinal)))
            return NitroAn51558Ec212Documented;
        return null;
    }
}
