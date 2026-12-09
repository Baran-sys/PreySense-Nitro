using Microsoft.Win32;

namespace PreySense.Core.Hardware;

/// <summary>SMBIOS product name for model-gated hardware features.</summary>
public static class AcerModel
{
    private static readonly Lazy<string> Product = new(ReadProductName, true);
    private static readonly Lazy<string> Board = new(ReadBaseBoardProduct, true);
    private static readonly Lazy<string> Bios = new(ReadBiosVersion, true);
    private static readonly Lazy<string> Ec = new(ReadEcVersion, true);

    /// <summary>SMBIOS system product name, e.g. "Predator PHN16-73"; empty when unavailable.</summary>
    public static string ProductName => Product.Value;

    /// <summary>SMBIOS baseboard product name, e.g. "Jimny_ADH"; empty when unavailable.</summary>
    public static string BaseBoardProduct => Board.Value;

    /// <summary>SMBIOS BIOS version string, e.g. "V1.28"; empty when unavailable.</summary>
    public static string BiosVersion => Bios.Value;

    /// <summary>SMBIOS EC firmware release string, e.g. "2.12" or "1.08"; empty when unavailable.</summary>
    public static string EcVersion => Ec.Value;

    /// <summary>
    /// Acer models known to lack a physical display MUX switch even though their shared ACPI WMI
    /// stub still responds to GetGamingMiscSetting(0x02) with Optimus. Staging BIOS dGPU Only on
    /// these boards causes a black-screen / POST hang.
    /// </summary>
    public static bool IsKnownNoMuxModel(string? productName)
    {
        if (string.IsNullOrWhiteSpace(productName))
            return false;

        string name = productName.Trim();
        string compact = name.Replace(" ", "", StringComparison.Ordinal);
        return name.Contains("ANV14", StringComparison.OrdinalIgnoreCase)
            || name.Contains("ANV15", StringComparison.OrdinalIgnoreCase)
            || name.Contains("ANV16", StringComparison.OrdinalIgnoreCase)
            || compact.Contains("NitroV14", StringComparison.OrdinalIgnoreCase)
            || compact.Contains("NitroV15", StringComparison.OrdinalIgnoreCase)
            || compact.Contains("NitroV16", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN515-43", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN515-44", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN515-45", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN515-46", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN515-54", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN515-55", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN515-56", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN515-57", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN517-41", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN517-51", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN517-52", StringComparison.OrdinalIgnoreCase)
            || name.Contains("NL16-71G", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PH315-51", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PH315-52", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PH315-53", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PH315-54", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Aspire", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Swift", StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadProductName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            return (key?.GetValue("SystemProductName") as string)?.Trim() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadBiosVersion()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            return (key?.GetValue("BIOSVersion") as string)?.Trim() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadBaseBoardProduct()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            return (key?.GetValue("BaseBoardProduct") as string)?.Trim() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadEcVersion()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            if (key?.GetValue("ECFirmwareMajorRelease") is int major &&
                key.GetValue("ECFirmwareMinorRelease") is int minor &&
                major is >= 0 and < 255 &&
                minor is >= 0 and < 255)
            {
                return $"{major}.{minor:00}";
            }
            return string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}
