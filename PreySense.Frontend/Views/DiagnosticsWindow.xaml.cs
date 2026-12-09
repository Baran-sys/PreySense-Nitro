using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PreySense.Core.Diagnostics;
using PreySense.Core.Services;

namespace PreySense.Frontend.Views;

public partial class DiagnosticsWindow : Window
{
    private readonly IHardwareService _hardware;

    public DiagnosticsWindow(IHardwareService hardware)
    {
        _hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        InitializeComponent();
        BtnDirectEcTest.Visibility = (_hardware.IsDirectEcFanControlSupported || _hardware.IsDirectEcCandidateHardware)
            ? Visibility.Visible
            : Visibility.Collapsed;
        Loaded += async (_, _) => await RefreshReportAsync();
    }

    private async Task RefreshReportAsync()
    {
        StatusText.Text = "Collecting hardware diagnostics...";
        string report = await Task.Run(() =>
            HardwareDiagnosticsReportBuilder.BuildSanitizedReport(_hardware, TelemetryCoordinator.CurrentSnapshot));
        ReportTextBox.Text = report;
        StatusText.Text = "Sanitized report ready (personal paths redacted).";
    }

    private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await RefreshReportAsync();

    private async void BtnEcProbe_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "Probing EC, WMI & HID registers...";
        string report = await Task.Run(() => _hardware.BuildEcProbeReport());
        ReportTextBox.Text = report;
        StatusText.Text = "EC Probe report ready (personal paths redacted).";
    }

    private async void BtnDirectEcTest_Click(object sender, RoutedEventArgs e)
    {
        var profile = _hardware.ActiveDirectEcProfile;
        string modelLabel = profile is not null
            ? $"{profile.ModelToken} EC {profile.EcVersion} ({profile.StepCount}-step)"
            : "Compal Direct-EC";
        byte gentleLvl = profile?.GentleTestLevel ?? 15;
        byte maxLvl = profile?.MaxDirectLevel ?? PreySense.Core.Hardware.CompalDirectEcFanController.MaxDirectLevel;

        var confirm = MessageBox.Show(
            this,
            $"Run the ~11-second {modelLabel} Stage 1+2 safe verification?\n\n" +
            $"• Stage 1: Read-only WMI↔MMIO cross-check (0 writes)\n" +
            $"• Step 1: Gentle low speed ({gentleLvl}/{maxLvl}, ~3.5 s)\n" +
            $"• Step 2: Silent stop (0/{maxLvl}, ~4.5 s if CPU < 65°C)\n" +
            $"• Step 3: Guaranteed automatic restore to EC Auto\n\n" +
            "Fans are never commanded to Max and thermal abort guards are active.",
            "Direct-EC Safe Self-Test",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        BtnDirectEcTest.IsEnabled = false;
        StatusText.Text = "Running gentle Direct-EC self-test (~11 s)...";
        try
        {
            string report = await Task.Run(() => _hardware.RunDirectEcSafeSelfTestAsync());
            ReportTextBox.Text = DiagnosticReportSanitizer.Sanitize(report);
            StatusText.Text = "Direct-EC safe self-test complete (EC Auto restored).";
        }
        catch (Exception ex)
        {
            _hardware.RestoreDirectEcFansToAuto();
            StatusText.Text = $"Direct-EC test error (Auto restored): {ex.Message}";
        }
        finally
        {
            BtnDirectEcTest.IsEnabled = true;
        }
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ReportTextBox.Text ?? string.Empty);
            StatusText.Text = "Copied sanitized report to clipboard.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Copy failed: {ex.Message}";
        }
    }

    private void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        App.SuppressAutoHide = true;
        try
        {
            var dlg = new SaveFileDialog
            {
                Title = "Export Sanitized Hardware Diagnostics",
                Filter = "Text Report (*.txt)|*.txt",
                FileName = $"preysense-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.txt"
            };
            if (dlg.ShowDialog(this) != true) return;
            File.WriteAllText(dlg.FileName, ReportTextBox.Text ?? string.Empty);
            StatusText.Text = "Exported report successfully.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Export failed: {ex.Message}";
        }
        finally { App.SuppressAutoHide = false; }
    }
}
