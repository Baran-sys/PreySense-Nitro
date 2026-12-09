using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using PreySense.Battery;
using PreySense.Core.Hardware;
using PreySense.Core.Services;
using PreySense.Gpu;
using PreySense.Mode;

namespace PreySense.Core.Diagnostics;

/// <summary>
/// Builds a sanitized, human-readable hardware & capability diagnostic report
/// for troubleshooting Nitro/Predator EC, MUX, CPU power registers, and fan curves.
/// </summary>
public static class HardwareDiagnosticsReportBuilder
{
    public static string BuildSanitizedReport(IHardwareService hardware, TelemetrySnapshot? snapshot = null)
    {
        var sb = new StringBuilder(2048);
        string appVersion = Assembly.GetEntryAssembly()?.GetName().Version?.ToString()
            ?? typeof(HardwareDiagnosticsReportBuilder).Assembly.GetName().Version?.ToString()
            ?? "unknown";

        sb.AppendLine("=== PreySense-Nitro Hardware Diagnostics ===");
        sb.AppendLine($"Timestamp (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z");
        sb.AppendLine($"App Version:     {appVersion}");
        sb.AppendLine($"Model (SMBIOS):  {(string.IsNullOrWhiteSpace(AcerModel.ProductName) ? "(unavailable)" : AcerModel.ProductName)}");
        if (!string.IsNullOrWhiteSpace(AcerModel.BaseBoardProduct) || !string.IsNullOrWhiteSpace(AcerModel.BiosVersion) || !string.IsNullOrWhiteSpace(AcerModel.EcVersion))
            sb.AppendLine($"Board/BIOS/EC:   {(string.IsNullOrWhiteSpace(AcerModel.BaseBoardProduct) ? "N/A" : AcerModel.BaseBoardProduct)} / {(string.IsNullOrWhiteSpace(AcerModel.BiosVersion) ? "N/A" : AcerModel.BiosVersion)} / EC {(string.IsNullOrWhiteSpace(AcerModel.EcVersion) ? "N/A" : AcerModel.EcVersion)}");
        sb.AppendLine($"OS:              {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"CPU Vendor:      {(CpuVendorHelper.IsAmd ? "AMD" : "Intel")}");
        sb.AppendLine();

        // Power Modes & Source
        sb.AppendLine("--- Power & EC Modes ---");
        try
        {
            var source = hardware.GetPowerSource();
            bool hasMode = hardware.TryGetPowerMode(out byte currentMode);
            var supported = hardware.GetSupportedPowerModes();
            string supportedText = string.Join(", ", supported.Select(m => $"{ProfileManager.ModeToProfileName(m)}(0x{m:X2})"));
            sb.AppendLine($"Power Source:    {source}");
            sb.AppendLine($"Active Mode:     {(hasMode && ProfileManager.IsSupportedMode(currentMode) ? $"{ProfileManager.ModeToProfileName(currentMode)} (0x{currentMode:X2})" : $"Unknown (0x{currentMode:X2})")}");
            sb.AppendLine($"Supported Modes: {supportedText}");
        }
        catch (Exception ex) { sb.AppendLine($"Power Modes:     Error ({ex.Message})"); }

        // Battery Power
        if (snapshot is { BatteryPower: { } bp })
        {
            string pctText = bp.BatteryPercent is float pct && !float.IsNaN(pct) ? $"{pct:0}%" : "N/A";
            sb.AppendLine($"Battery Power:   {bp.FormattedWatts} ({bp.State}, {pctText})");
        }
        sb.AppendLine();

        // GPU & MUX Capabilities
        sb.AppendLine("--- GPU & Display MUX ---");
        try
        {
            int? fwMux = hardware.GetGpuMuxMode();
            var ddsStatus = hardware.GetDdsStatus();
            var caps = GpuModeCapabilityEvaluator.Evaluate(
                isPending: false,
                isSwitchInProgress: false,
                isBiosDiscreteActive: hardware.IsBiosDiscreteGpuActive,
                isBiosMuxSupported: fwMux is 0 or 1 or 2,
                isDdsAvailable: hardware.IsDdsAvailable,
                ddsStatus: ddsStatus,
                wasDdsSupported: hardware.IsDdsSupported(),
                nvidiaDisplayDisabled: hardware.IsDiscreteGpuDisabled,
                hasDdsBlockers: hardware.HasDdsBlockers());
            sb.AppendLine($"MUX Summary:     {caps.DiagnosticsSummary}");
            sb.AppendLine($"BIOS dGPU Only:  {hardware.IsBiosDiscreteGpuActive}");
            sb.AppendLine($"Firmware MUX:    {(fwMux.HasValue ? fwMux.Value.ToString() : "null (unsupported)")}");
            sb.AppendLine($"NVIDIA DDS:      Available={hardware.IsDdsAvailable}, Supported={hardware.IsDdsSupported()}, ActiveMux={ddsStatus?.ActiveMux}");
            sb.AppendLine($"dGPU Disabled:   {hardware.IsDiscreteGpuDisabled?.ToString() ?? "unknown"}");
        }
        catch (Exception ex) { sb.AppendLine($"GPU MUX:         Error ({ex.Message})"); }

        // Display & LCD Overdrive
        try
        {
            int hz = hardware.GetDisplayRefreshRate();
            var rates = hardware.GetSupportedRefreshRates();
            bool odSupported = hardware.TryGetLcdOverdrive(out bool odEnabled);
            sb.AppendLine($"Refresh Rate:    {hz} Hz (Supported: {string.Join(", ", rates)} Hz)");
            sb.AppendLine($"LCD Overdrive:   {(odSupported ? (odEnabled ? "Enabled" : "Disabled") : "Not supported")}");
        }
        catch (Exception ex) { sb.AppendLine($"Display:         Error ({ex.Message})"); }
        sb.AppendLine();

        // CPU Power Registers (Intel MCHBAR / MSR)
        sb.AppendLine("--- CPU Power Registers ---");
        try
        {
            var backend = CpuDriverRuntime.Backend;
            if (CpuVendorHelper.IsAmd)
            {
                sb.AppendLine("Intel MCHBAR:    N/A (AMD CPU)");
            }
            else if (backend is not { IsInitialized: true })
            {
                sb.AppendLine("Kernel Driver:   Not initialized");
            }
            else
            {
                bool hasMchbar = backend.TryReadMchbar(out ulong mchbar);
                sb.AppendLine($"Kernel Driver:   Active");
                sb.AppendLine($"MCHBAR Base:     {(hasMchbar ? $"0x{mchbar:X}" : "Not found")}");
                var snap = CpuDriverRuntime.PowerLimits?.ReadMsrPowerLimits();
                if (snap is { Success: true } s)
                    sb.AppendLine($"MSR Limits:      PL1={s.Pl1Watts}W, PL2={s.Pl2Watts}W");
            }
        }
        catch (Exception ex) { sb.AppendLine($"CPU Registers:   Error ({ex.Message})"); }
        sb.AppendLine();

        sb.AppendLine();
        try
        {
            sb.AppendLine(hardware.BuildEcProbeReport());
        }
        catch (Exception ex)
        {
            sb.AppendLine($"EC Probe:        Error ({ex.Message})");
        }

        // Telemetry Snapshot
        sb.AppendLine("--- Fan Control Capabilities ---");
        var fanCaps = FanHardwareCapabilities.TryGetVerified(AcerModel.ProductName, AcerModel.EcVersion);
        sb.AppendLine($"Native EC Table: {(fanCaps is { FirmwareTableSupported: true } ? $"Verified ({fanCaps.Model} EC {fanCaps.EcVersion})" : "Not verified for this model (using Software Closed-Loop)")}");
        var docCaps = FanHardwareCapabilities.TryGetDocumented(AcerModel.ProductName, AcerModel.EcVersion);
        if (docCaps is not null && !docCaps.FirmwareTableSupported)
        {
            sb.AppendLine($"Documented EC:   {docCaps.Model} EC {docCaps.EcVersion} (Read-only profile: WMI gear step={docCaps.DiscreteWmiGearStepPercent}%, kick-zone={docCaps.KickZoneFirstGearTargetRpm} RPM, factory Balanced CPU start/stop={docCaps.FactoryCpuStartTempC}°C/{docCaps.FactoryCpuStopTempC}°C; raw EC writes gated)");
        }
        sb.AppendLine();

        if (snapshot is { IsValid: true } snapData)
        {
            sb.AppendLine("--- Live Telemetry ---");
            sb.AppendLine($"CPU Temp / Fan:  {(snapData.CpuTemp is > 0 ? $"{snapData.CpuTemp}°C" : "N/A")} / {(snapData.CpuRpm is >= 0 ? $"{snapData.CpuRpm} RPM" : "N/A")}");
            sb.AppendLine($"GPU Temp / Fan:  {(snapData.GpuTemp is > 0 ? $"{snapData.GpuTemp}°C" : "N/A")} / {(snapData.GpuRpm is >= 0 ? $"{snapData.GpuRpm} RPM" : "N/A")}");
            sb.AppendLine($"Display Adapter: {snapData.DisplayGpuName ?? "N/A"}");
        }

        return DiagnosticReportSanitizer.Sanitize(sb.ToString());
    }
}
