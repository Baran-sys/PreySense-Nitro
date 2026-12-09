using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using PreySense.Core.Hardware;

namespace PreySense.Frontend.Services;

/// <summary>
/// Checks whether the official signed PawnIO driver is installed and guides the user
/// through one-click download and installation on first launch if missing.
/// </summary>
public static class PawnIoSetupService
{
    private const string PawnIoReleasesApi = "https://api.github.com/repos/namazso/PawnIO.Setup/releases/latest";
    private const string PawnIoWebsiteUrl = "https://pawnio.eu/";
    private static readonly HttpClient SharedHttpClient = CreateHttpClient();
    private static int _promptShownThisSession;

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PreySense");
        return client;
    }

    public static bool IsInstalled => PawnIoModule.IsLibraryAvailable;

    /// <summary>
    /// Prompts the user to install PawnIO if it is not detected on the system.
    /// Safe to call after startup; runs at most once per session unless forced.
    /// </summary>
    public static async Task<bool> CheckAndPromptAsync(Window? ownerWindow = null, bool forcePrompt = false)
    {
        if (PawnIoModule.RefreshAvailability())
            return true;

        if (!forcePrompt && System.Threading.Interlocked.Exchange(ref _promptShownThisSession, 1) != 0)
            return false;

        bool userWantsInstall = await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            Window? owner = ownerWindow ?? Application.Current.MainWindow;
            if (!forcePrompt && (owner == null || !owner.IsVisible))
                return false;

            var dialog = new Views.CustomModalDialog
            {
                Owner = owner,
                Title = $"PreySense — {LocalizationService.Translate("PawnIO Driver Required")}",
                HeaderSubtitle = $" — {LocalizationService.Translate("PawnIO Driver Required")}",
                Message = LocalizationService.Translate(
                    "PawnIO is not installed on this PC. PreySense uses the official Microsoft-signed, anti-cheat-safe PawnIO driver for CPU telemetry, power limits (PL1/PL2), and PROCHOT control.\n\nWould you like to download and install PawnIO now?"),
                ConfirmText = LocalizationService.Translate("Install PawnIO"),
                CancelText = LocalizationService.Translate("Continue Without"),
                ShowCancelButton = true
            };

            return dialog.ShowDialog() == true;
        });

        if (!userWantsInstall)
            return false;

        bool installed = await DownloadAndRunInstallerAsync();
        if (installed)
        {
            CpuDriverRuntime.ResetForReinitialization();
            if (Application.Current?.MainWindow?.DataContext is ViewModels.MainViewModel vm)
            {
                vm.DiagnosticMessage = LocalizationService.Translate("PawnIO installed and activated successfully.");
                _ = vm.RefreshProchotLockStateAsync();
            }
            return true;
        }

        return false;
    }

    private static async Task<bool> DownloadAndRunInstallerAsync()
    {
        try
        {
            string? downloadUrl = await ResolveLatestSetupUrlAsync();
            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                OpenManualDownloadPage();
                return false;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "PreySense");
            Directory.CreateDirectory(tempDir);
            string installerPath = Path.Combine(tempDir, "PawnIO_setup.exe");

            using (var response = await SharedHttpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync();
                await using var dest = new FileStream(installerPath, FileMode.Create, FileAccess.Write, FileShare.None);
                await source.CopyToAsync(dest);
            }

            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = installerPath,
                UseShellExecute = true,
                Verb = "runas"
            });

            if (process is not null)
                await process.WaitForExitAsync();

            try { File.Delete(installerPath); } catch { }

            if (PawnIoModule.RefreshAvailability())
            {
                AppLogger.Log("PawnIoSetupService: PawnIO installation verified live.");
                return true;
            }

            AppLogger.Log("PawnIoSetupService: Installer exited but PawnIOLib.dll was not detected yet.");
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"PawnIoSetupService: Automatic PawnIO setup failed ({ex.Message}); opening official page.");
            OpenManualDownloadPage();
            return false;
        }
    }

    private static async Task<string?> ResolveLatestSetupUrlAsync()
    {
        try
        {
            string json = await SharedHttpClient.GetStringAsync(PawnIoReleasesApi);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var asset in assets.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                string? url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                if (!string.IsNullOrWhiteSpace(name) &&
                    !string.IsNullOrWhiteSpace(url) &&
                    name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    return url;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Log($"PawnIoSetupService: Failed to query latest PawnIO release: {ex.Message}");
        }

        return null;
    }

    private static void OpenManualDownloadPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = PawnIoWebsiteUrl, UseShellExecute = true });
        }
        catch { }
    }
}
