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
