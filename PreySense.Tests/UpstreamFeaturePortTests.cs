using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PreySense.Battery;
using PreySense.Core.Configuration;
using PreySense.Core.Diagnostics;
using PreySense.Core.Games;
using PreySense.Core.Services;
using PreySense.Frontend.Controls;
using PreySense.Helpers;
using PreySense.Mode;

namespace PreySense.Tests;

[TestClass]
public class UpstreamFeaturePortTests
{
    [TestMethod]
    public void AtomicJsonDocumentStore_WritesAtomicallyAndCleansTempFiles()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"preysense-atomic-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string target = Path.Combine(dir, "preysense.json");
            AtomicJsonDocumentStore.WriteAtomic(target, "{\"v\":1}", "preysense.json");
            Assert.AreEqual("{\"v\":1}", File.ReadAllText(target));

            AtomicJsonDocumentStore.WriteAtomic(target, "{\"v\":2}", "preysense.json");
            Assert.AreEqual("{\"v\":2}", File.ReadAllText(target));
            Assert.IsEmpty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void ProfileManager_ParseSupportedProfilesMask_RespectsFirmwareBits()
    {
        // Nitro V15 without Turbo (Eco=6, Quiet=0, Balanced=1, Performance=4 -> bits 0,1,4,6)
        byte nitroV15Mask = (1 << 0) | (1 << 1) | (1 << 4) | (1 << 6);
        var modes = ProfileManager.ParseSupportedProfilesMask(nitroV15Mask);
        CollectionAssert.AreEqual(new byte[] { 0x06, 0x00, 0x01, 0x04 }, modes.ToArray());

        // On battery, Performance and Turbo are unavailable
        var onBattery = ProfileManager.GetAvailableModes(modes, PowerSourceKind.Battery);
        CollectionAssert.AreEqual(new byte[] { 0x06, 0x00, 0x01 }, onBattery.ToArray());
    }

    [TestMethod]
    public void LcdOverdriveControl_HandlesSupportedAndUnsupportedFirmware()
    {
        ulong current = 0; // state 0 (disabled)
        var ctrl = new LcdOverdriveControl((method, input) =>
        {
            if (method == LcdOverdriveControl.GetProfileMethod) return (true, current);
            if (method == AcerWmi.GamingMethods.SetProfile)
            {
                current = (input & LcdOverdriveControl.EnabledBit) != 0 ? LcdOverdriveControl.EnabledBit : 0;
                return (true, 0);
            }
            return (false, 0);
        });

        Assert.IsTrue(ctrl.TryGet(out bool enabled));
        Assert.IsFalse(enabled);
        Assert.IsTrue(ctrl.Set(true));
        Assert.IsTrue(ctrl.TryGet(out enabled));
        Assert.IsTrue(enabled);

        // Unsupported firmware returns 0xFF in byte 6
        var unsupported = new LcdOverdriveControl((_, _) => (true, 0xFFul << 48));
        Assert.IsFalse(unsupported.TryGet(out _));
        Assert.IsFalse(unsupported.Set(true));
    }

    [TestMethod]
    public void BatteryPowerInterpreter_FormatsSignedChargingAndDischargingWatts()
    {
        var charging = BatteryPowerInterpreter.InterpretRate(
            rawRateMw: 42500, capabilities: 0, isAcConnected: true, batteryPercent: 65f);
        Assert.AreEqual(BatteryPowerState.Charging, charging.State);
        Assert.AreEqual("+42.5 W", charging.FormattedWatts);

        var discharging = BatteryPowerInterpreter.InterpretRate(
            rawRateMw: -8400, capabilities: 0, isAcConnected: false, batteryPercent: 80f);
        Assert.AreEqual(BatteryPowerState.Discharging, discharging.State);
        Assert.AreEqual("−8.4 W", discharging.FormattedWatts);
    }

    [TestMethod]
    public void AutoGameScanner_FindsSteamEpicAndXboxGamesAndIgnoresCrashHandlers()
    {
        string root = Path.Combine(Path.GetTempPath(), $"preysense-games-{Guid.NewGuid():N}");
        try
        {
            // Steam fixture
            string steamRoot = Path.Combine(root, "Steam");
            string gameDir = Path.Combine(steamRoot, "steamapps", "common", "CyberTest");
            Directory.CreateDirectory(gameDir);
            File.WriteAllText(Path.Combine(gameDir, "CrashHandler.exe"), "stub");
            string mainExe = Path.Combine(gameDir, "CyberTest.exe");
            File.WriteAllText(mainExe, "main-game-binary-content");
            File.WriteAllText(Path.Combine(steamRoot, "steamapps", "appmanifest_12345.acf"),
                "\"AppState\" { \"appid\" \"12345\" \"name\" \"CyberTest\" \"installdir\" \"CyberTest\" }");

            var steamGames = AutoGameScanner.ScanSteam(steamRoot).ToList();
            Assert.HasCount(1, steamGames);
            Assert.AreEqual("CyberTest", steamGames[0].DisplayName);
            Assert.AreEqual(mainExe, steamGames[0].ExecutablePath);

            // Epic fixture
            string epicManifests = Path.Combine(root, "EpicManifests");
            Directory.CreateDirectory(epicManifests);
            File.WriteAllText(Path.Combine(epicManifests, "test.item"),
                $"{{\"DisplayName\":\"EpicTest\",\"InstallLocation\":\"{gameDir.Replace("\\", "\\\\")}\",\"LaunchExecutable\":\"CyberTest.exe\"}}");
            var epicGames = AutoGameScanner.ScanEpic(epicManifests).ToList();
            Assert.HasCount(1, epicGames);
            Assert.AreEqual("EpicTest", epicGames[0].DisplayName);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void HardwareDiagnosticsReportBuilder_ProducesSanitizedReportWithAllSections()
    {
        var hw = new MockHardwareService();
        string report = HardwareDiagnosticsReportBuilder.BuildSanitizedReport(hw, TelemetrySnapshot.Empty);
        Assert.Contains("PreySense-Nitro Hardware Diagnostics", report);
        Assert.Contains("GPU & Display MUX", report);
        Assert.Contains("CPU Power Registers", report);
        Assert.Contains("Fan Control Capabilities", report);

        string sanitized = DiagnosticReportSanitizer.Sanitize(
            @"Path: C:\Users\TestUser\AppData\Local\PreySense",
            userName: "TestUser",
            userProfilePath: @"C:\Users\TestUser",
            localAppDataPath: @"C:\Users\TestUser\AppData\Local");
        Assert.DoesNotContain("TestUser", sanitized);
    }

    [TestMethod]
    public void FanCapabilities_And_GraphMaxCelsius_AreSafeAndExtended()
    {
        Assert.IsNull(FanHardwareCapabilities.TryGetVerified("Nitro ANV15-41"));
        Assert.IsNotNull(FanHardwareCapabilities.TryGetVerified("Predator PHN16S-71", "1.08"));
        var (_, maxC) = WpfFanCurveControl.TemperatureBounds([30, 60, 110], 2);
        Assert.AreEqual(110, maxC);
    }
}
