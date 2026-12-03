using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using PreySense.Core.Hardware;
using PreySense.Mode;

namespace PreySense.Core.Diagnostics;

public sealed record EcProbeData(
    string ModelName,
    string BiosVersion,
    AcerFirmwareProfile FirmwareProfile,
    string FanModeOverride,
    bool EffectiveFixedFanSpeeds,
    string CpuTempSource,
    ThermalLimits ThermalLimits,
    IReadOnlyList<string> GamingMethods,
    IReadOnlyList<string> ApgeMethods,
    ulong? RawSensorMask,
    IReadOnlyList<AcerSensorId> SupportedSensors,
    IReadOnlyList<AcerFanChannel> DiscoveredFans,
    IReadOnlyDictionary<AcerSensorId, int?> RawSensorReadings,
    bool DustDefenderSupported,
    bool DustDefenderRunning,
    EcHidProbeSnapshot EcHid);

public static class EcProbeReportBuilder
{
    public static string FormatReport(EcProbeData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var sb = new StringBuilder(2048);

        sb.AppendLine("=== PreySense EC & Firmware Probe ===");
        sb.AppendLine($"Timestamp (UTC):  {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z");
        sb.AppendLine($"SMBIOS Model:     {(string.IsNullOrWhiteSpace(data.ModelName) ? "(unavailable)" : data.ModelName)}");
        sb.AppendLine($"SMBIOS BIOS:      {(string.IsNullOrWhiteSpace(data.BiosVersion) ? "(unavailable)" : data.BiosVersion)}");
        sb.AppendLine($"CPU Temp Source:  {data.CpuTempSource}");
        sb.AppendLine($"Thermal Limits:   CPU={data.ThermalLimits.CpuLimitC} C, GPU={data.ThermalLimits.GpuLimitC} C");
        sb.AppendLine();

        sb.AppendLine("--- Firmware Profile ---");
        var fp = data.FirmwareProfile;
        sb.AppendLine($"Matched Code:     {fp.ModelCode ?? "(generic)"} {(fp.Board is not null ? $"[{fp.Board}]" : "")}".TrimEnd());
        sb.AppendLine($"Fan Style:        {(data.EffectiveFixedFanSpeeds ? "FixedDuty" : "BoostOverAuto")} (Profile={fp.FixedFanSpeeds}, Override={data.FanModeOverride})");
        sb.AppendLine($"Min Fixed Duty:   {fp.MinimumFixedFanSpeed}%");
        sb.AppendLine($"Balanced Reset:   {fp.RequiresBalancedModeReset}");
        sb.AppendLine($"Boost Readback:   {fp.FanBoostReadbackReliable}");
        sb.AppendLine($"Dust Defender:    Supported={data.DustDefenderSupported}, Running={data.DustDefenderRunning}");
        sb.AppendLine();

        sb.AppendLine("--- WMI Surface ---");
        sb.AppendLine($"AcerGamingFunction: {(data.GamingMethods.Count > 0 ? string.Join(", ", data.GamingMethods) : "(unavailable)")}");
        sb.AppendLine($"APGeAction:         {(data.ApgeMethods.Count > 0 ? string.Join(", ", data.ApgeMethods) : "(unavailable)")}");
        sb.AppendLine($"Sensor Mask Raw:    {(data.RawSensorMask.HasValue ? $"0x{data.RawSensorMask.Value:X}" : "(unavailable)")}");
        sb.AppendLine($"Supported Sensors:  {(data.SupportedSensors.Count > 0 ? string.Join(", ", data.SupportedSensors) : "(none/unreported)")}");
        sb.AppendLine($"Discovered Fans:    {(data.DiscoveredFans.Count > 0 ? string.Join(", ", data.DiscoveredFans.Select(f => $"{f.Name}(bit={f.GroupBit?.ToString() ?? "-"},id={f.SpeedId?.ToString() ?? "-"})")) : "(none)")}");
        sb.AppendLine();

        sb.AppendLine("--- Raw EC Sensor Probes ---");
        foreach (var kv in data.RawSensorReadings.OrderBy(k => (byte)k.Key))
        {
            string val = kv.Value.HasValue ? kv.Value.Value.ToString() : "N/A";
            sb.AppendLine($"  0x{(byte)kv.Key:X2} ({kv.Key,-20}): {val}");
        }
        sb.AppendLine();

        sb.AppendLine("--- 2024+ EC HID (1025:174B) ---");
        var hid = data.EcHid;
        if (!hid.Available)
        {
            sb.AppendLine("Status:           Absent / not present");
        }
        else
        {
            string modes = hid.SupportedModes.Count > 0
                ? string.Join(", ", hid.SupportedModes.Select(m => $"{ProfileManager.ModeToProfileName(m)}(0x{m:X2})"))
                : "(none)";
            sb.AppendLine($"Status:           Present (v{hid.Version ?? "?"})");
            sb.AppendLine($"Mode Capability:  {hid.ModeCapability?.ToString() ?? "N/A"} -> [{modes}]");
            sb.AppendLine($"Current Mode:     {(hid.CurrentMode.HasValue ? $"{ProfileManager.ModeToProfileName(hid.CurrentMode.Value)} (0x{hid.CurrentMode.Value:X2})" : "N/A")}");
            sb.AppendLine($"Battery Boost:    {hid.BatteryBoost?.ToString() ?? "N/A"}");
            sb.AppendLine($"Adapter Raw/AC:   {(hid.AdapterRaw.HasValue ? $"0x{hid.AdapterRaw.Value:X}" : "N/A")} (Barrel={hid.BarrelAdapter?.ToString() ?? "N/A"}, UsbCStrong={hid.UsbCAdapterStrong?.ToString() ?? "N/A"})");
            sb.AppendLine($"Mode Limit:       {hid.ModeLimit?.ToString() ?? "N/A"}");
            sb.AppendLine($"OC Profiles:      {hid.OverclockProfiles?.ToString() ?? "N/A"}");
        }

        return DiagnosticReportSanitizer.Sanitize(sb.ToString());
    }
}
