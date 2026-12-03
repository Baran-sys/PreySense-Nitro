using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace PreySense.Core.Hardware;

public enum FirmwareFanControlStyle
{
    Auto = 0,
    FixedDuty = 1,
    BoostOverAuto = 2
}

/// <summary>
/// Per-model BIOS/EC firmware behavior profile so PreySense distinguishes
/// Boost-over-Auto EC models from Fixed-PWM-Duty EC models and applies
/// safe write ordering and minimum duty floors.
/// </summary>
public sealed record AcerFirmwareProfile
{
    public string? ModelCode { get; init; }
    public string? Board { get; init; }
    public bool FixedFanSpeeds { get; init; }
    public int MinimumFixedFanSpeed { get; init; }
    public bool RequiresBalancedModeReset { get; init; }
    public bool FanBoostReadbackReliable { get; init; } = true;
    public bool? WmiOperatingModesSupported { get; init; }

    private static readonly string[] KnownModels =
    [
        "ANV16-41", "ANV16-71", "ANV16-72", "ANV16-I31",
        "ANV16-42", "ANV16-61", "ANV16-A31", "ANV16-A71",
        "ANV16S-41", "ANV16S-61", "ANV16S-71",
        "PHN16S-71", "PHN16-73", "NL16-71G", "PH717-71", "ANV15-51"
    ];

    public static AcerFirmwareProfile Generic { get; } = new();

    public static AcerFirmwareProfile For(string? model, string? biosVersion = null, bool ecHidPresent = false)
    {
        _ = biosVersion;
        if (string.IsNullOrWhiteSpace(model))
            return Generic;

        string? code = KnownModels.FirstOrDefault(c =>
            Regex.IsMatch(model, $"(?<![A-Za-z0-9]){Regex.Escape(c)}(?![A-Za-z0-9])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

        if (code is null)
            return Generic;

        bool predator = code.Equals("PHN16-73", StringComparison.OrdinalIgnoreCase);
        bool phn16s = code.Equals("PHN16S-71", StringComparison.OrdinalIgnoreCase);
        bool lite = code.Equals("NL16-71G", StringComparison.OrdinalIgnoreCase);
        bool helios700 = code.Equals("PH717-71", StringComparison.OrdinalIgnoreCase);
        bool zyp = code.Equals("ANV15-51", StringComparison.OrdinalIgnoreCase) && !ecHidPresent;
        bool zyq = code.Equals("ANV15-51", StringComparison.OrdinalIgnoreCase) && ecHidPresent;
        bool noWmiModes = lite || helios700 || code is "ANV16-72" or "ANV16-I31";

        return new AcerFirmwareProfile
        {
            ModelCode = code,
            Board = zyp ? "ZYP" : zyq ? "ZYQ" : null,
            FixedFanSpeeds = helios700 || zyp || phn16s,
            MinimumFixedFanSpeed = zyp ? 30 : 0,
            RequiresBalancedModeReset = predator,
            FanBoostReadbackReliable = !code.Equals("ANV16S-61", StringComparison.OrdinalIgnoreCase),
            WmiOperatingModesSupported = predator ? null : !noWmiModes && !zyq
        };
    }

    public static FirmwareFanControlStyle ParseOverride(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return FirmwareFanControlStyle.Auto;

        if (value.Trim().Equals("FixedDuty", StringComparison.OrdinalIgnoreCase))
            return FirmwareFanControlStyle.FixedDuty;

        if (value.Trim().Equals("BoostOverAuto", StringComparison.OrdinalIgnoreCase))
            return FirmwareFanControlStyle.BoostOverAuto;

        return FirmwareFanControlStyle.Auto;
    }

    public bool ResolveFixedFanSpeeds(string? overrideValue) => ParseOverride(overrideValue) switch
    {
        FirmwareFanControlStyle.FixedDuty => true,
        FirmwareFanControlStyle.BoostOverAuto => false,
        _ => FixedFanSpeeds
    };
}
