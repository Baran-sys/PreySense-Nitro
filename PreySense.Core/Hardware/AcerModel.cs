using Microsoft.Win32;

namespace PreySense.Core.Hardware;

/// <summary>SMBIOS product name for model-gated hardware features.</summary>
public static class AcerModel
{
    private static readonly Lazy<string> Product = new(ReadProductName, true);
    private static readonly Lazy<string> Bios = new(ReadBiosVersion, true);

    /// <summary>SMBIOS system product name, e.g. "Predator PHN16-73"; empty when unavailable.</summary>
    public static string ProductName => Product.Value;

    /// <summary>SMBIOS BIOS version string, e.g. "V1.28"; empty when unavailable.</summary>
    public static string BiosVersion => Bios.Value;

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
        return name.Contains("ANV15", StringComparison.OrdinalIgnoreCase)
            || name.Contains("ANV16", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Nitro V 15", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Nitro V 16", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN515-44", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN515-45", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN515-55", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AN515-57", StringComparison.OrdinalIgnoreCase)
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
}
