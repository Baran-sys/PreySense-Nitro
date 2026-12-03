using System;
using System.Collections.Generic;
using System.Linq;
using PreySense.Core.Diagnostics;
using PreySense.Core.Hardware;
using PreySense.Helpers;
using PreySense.Mode;

namespace PreySense.Tests;

[TestClass]
public class HybridDriverAndFirmwareTests
{
    [TestMethod]
    public void AmdTctlDecoder_DecodesNormalOffsetAndGlitchValues()
    {
        // 65.0 C -> 65 * 8 = 520 << 21
        uint normalRaw = 520u << 21;
        Assert.AreEqual(65.0, AmdTctlDecoder.DecodeCelsius(normalRaw), 1e-6);
        Assert.AreEqual(65, AmdTctlDecoder.DecodeValidTemperature(normalRaw));

        // With 49 C offset (bit 19 set): (114 * 8) << 21 | (1 << 19) -> 114 - 49 = 65 C
        uint offsetBit19 = (912u << 21) | (1u << 19);
        Assert.AreEqual(65.0, AmdTctlDecoder.DecodeCelsius(offsetBit19), 1e-6);
        Assert.AreEqual(65, AmdTctlDecoder.DecodeValidTemperature(offsetBit19));

        // With TJ select bits 17:16 both set -> -49 C offset
        uint offsetTj = (912u << 21) | (3u << 16);
        Assert.AreEqual(65, AmdTctlDecoder.DecodeValidTemperature(offsetTj));

        // Bus clash all-ones 0xFFFFFFFF -> rejected
        Assert.IsNull(AmdTctlDecoder.DecodeValidTemperature(0xFFFFFFFFu));
    }

    [TestMethod]
    public void AcerFirmwareProfile_DetectsBoardVariantsAndOverrides()
    {
        var zyp = AcerFirmwareProfile.For("Nitro ANV15-51", ecHidPresent: false);
        Assert.AreEqual("ZYP", zyp.Board);
        Assert.IsTrue(zyp.FixedFanSpeeds);
        Assert.AreEqual(30, zyp.MinimumFixedFanSpeed);

        var zyq = AcerFirmwareProfile.For("Nitro ANV15-51", ecHidPresent: true);
        Assert.AreEqual("ZYQ", zyq.Board);
        Assert.IsFalse(zyq.FixedFanSpeeds);
        Assert.AreEqual(0, zyq.MinimumFixedFanSpeed);

        var ph717 = AcerFirmwareProfile.For("Predator PH717-71");
        Assert.IsTrue(ph717.FixedFanSpeeds);

        var phn16s = AcerFirmwareProfile.For("Predator PHN16S-71");
        Assert.IsTrue(phn16s.FixedFanSpeeds);

        var phn1673 = AcerFirmwareProfile.For("Predator PHN16-73");
        Assert.IsFalse(phn1673.FixedFanSpeeds);
        Assert.IsTrue(phn1673.RequiresBalancedModeReset);

        var s61 = AcerFirmwareProfile.For("Nitro ANV16S-61");
        Assert.IsFalse(s61.FanBoostReadbackReliable);

        var generic = AcerFirmwareProfile.For("Unknown Laptop XYZ");
        Assert.IsNull(generic.ModelCode);
        Assert.IsFalse(generic.FixedFanSpeeds);
        Assert.IsTrue(generic.ResolveFixedFanSpeeds("FixedDuty"));
        Assert.IsFalse(generic.ResolveFixedFanSpeeds("BoostOverAuto"));
        Assert.IsFalse(generic.ResolveFixedFanSpeeds("Auto"));
    }

    [TestMethod]
    public void AcerSensorDiscovery_DecodesBitmapAndBuildsBehaviorMask()
    {
        // AN515-57 answer 0x227000000: bits 0 (CpuTemp), 1 (CpuFan), 2 (SysTemp), 5 (GpuFan), 9 (GpuTemp)
        var sensors = AcerSensorDiscovery.DecodeSupportedSensorMask(0x227000000UL);
        CollectionAssert.Contains(sensors.ToList(), AcerSensorId.CpuTemperature);
        CollectionAssert.Contains(sensors.ToList(), AcerSensorId.CpuFanRpm);
        CollectionAssert.Contains(sensors.ToList(), AcerSensorId.GpuFanRpm);
        CollectionAssert.Contains(sensors.ToList(), AcerSensorId.GpuTemperature);

        var fans = AcerSensorDiscovery.DiscoverFans(sensors);
        Assert.HasCount(2, fans);

        // Dual GPU fan + System fan mask
        ulong dualMask = 0x267000000UL; // + bit 6 (Gpu2FanRpm=7)
        var dualFans = AcerSensorDiscovery.DiscoverFans(AcerSensorDiscovery.DecodeSupportedSensorMask(dualMask));
        Assert.IsTrue(dualFans.Any(f => f.SpeedId == 5));

        ulong behavior = AcerSensorDiscovery.BuildFanBehaviorMask([(0, 3), (3, 3)]);
        Assert.AreEqual(0xC30009UL, behavior);
    }

    [TestMethod]
    public void WmiControllerFans_RespectsFixedDutyWriteOrderingAndMinFloor()
    {
        var calls = new List<(string Method, ulong Input)>();
        using var wmi = new WmiController
        {
            FirmwareProfileOverride = new AcerFirmwareProfile
            {
                ModelCode = "ANV15-51",
                Board = "ZYP",
                FixedFanSpeeds = true,
                MinimumFixedFanSpeed = 30
            },
            FanModeOverrideForTests = "Auto",
            CommandOverride = (method, input) =>
            {
                calls.Add((method, input));
                return (true, 0);
            }
        };

        Assert.IsTrue(wmi.SetFanControlWmi(2, cpuSpeed: 15, gpuSpeed: 20));

        // FixedDuty must clamp 15/20 up to MinimumFixedFanSpeed (30%) AND write SetGamingFanSpeed BEFORE SetGamingFanBehavior!
        Assert.HasCount(3, calls);
        Assert.AreEqual(AcerWmi.GamingMethods.SetFanSpeed, calls[0].Method);
        Assert.AreEqual(AcerWmi.GamingMethods.SetFanSpeed, calls[1].Method);
        Assert.AreEqual(AcerWmi.GamingMethods.SetFanBehavior, calls[2].Method);

        // Verify clamped 30% duty payload: ((30 * 25600) / 100) & 0xFF00 = 0x1E00
        Assert.AreEqual(0x1E01UL, calls[0].Input);
        Assert.AreEqual(0x1E04UL, calls[1].Input);

        // Now verify BoostOverAuto writes SetGamingFanBehavior BEFORE SetGamingFanSpeed and does not clamp 15%
        calls.Clear();
        wmi.FanModeOverrideForTests = "BoostOverAuto";
        wmi.InvalidateFanTargets();
        Assert.IsTrue(wmi.SetFanControlWmi(2, cpuSpeed: 15, gpuSpeed: 20));
        Assert.AreEqual(AcerWmi.GamingMethods.SetFanBehavior, calls[0].Method);
        Assert.AreEqual(AcerWmi.GamingMethods.SetFanSpeed, calls[1].Method);
        Assert.AreEqual(AcerWmi.GamingMethods.SetFanSpeed, calls[2].Method);
    }

    [TestMethod]
    public void AcerEcHidProtocol_EncodesAndDecodesVersionsAndModes()
    {
        // Pre-0.6 version reply: bytes 4=0, 5=5, word(6)=0xFFFF
        byte[] pre06Report = new byte[65];
        pre06Report[0] = 0xA0;
        pre06Report[1] = 0x00;
        pre06Report[2] = 0xE0; // StatusDone = 0xE000
        pre06Report[3] = 0x00;
        pre06Report[4] = 0x00; // Command Status = 0x0000
        pre06Report[5] = 0;
        pre06Report[6] = 5;
        pre06Report[7] = 0xFF;
        pre06Report[8] = 0xFF;

        var preReply = AcerEcHidProtocol.Decode(pre06Report);
        Assert.IsNotNull(preReply);
        var preVer = AcerEcHidProtocol.DecodeVersion(preReply);
        Assert.IsTrue(preVer.HasValue);
        Assert.AreEqual(new EcHidVersion(0, 5), preVer.Value);
        Assert.IsFalse(preVer.Value.EchoesStatusType);

        // >=0.6 status reply echoes status type at byte 4 and value at word 6
        byte[] v06Report = new byte[65];
        v06Report[0] = 0xA0;
        v06Report[2] = 0xE0;
        v06Report[5] = (byte)EcHidStatus.ModeCapability;
        v06Report[7] = 5; // capability = 5 (Eco, Quiet, Balanced, Performance, Turbo)
        var capReply = AcerEcHidProtocol.Decode(v06Report);
        Assert.IsNotNull(capReply);
        Assert.AreEqual((ushort)5, AcerEcHidProtocol.DecodeStatus(capReply, EcHidStatus.ModeCapability, new EcHidVersion(0, 6)));

        var modes = AcerEcHidProtocol.DecodeSupportedModes(5);
        CollectionAssert.AreEqual(new byte[] { 0x06, 0x00, 0x01, 0x04, 0x05 }, modes.ToArray());

        byte? turboVal = AcerEcHidProtocol.EncodeModeValue(modes, 0x05);
        Assert.IsTrue(turboVal.HasValue);
        Assert.AreEqual((byte)0, turboVal.Value);
        Assert.AreEqual((byte)0x05, AcerEcHidProtocol.DecodeModeValue(modes, turboVal.Value));
    }

    [TestMethod]
    public void EcProbeReportBuilder_FormatsSanitizedReport()
    {
        var data = new EcProbeData(
            ModelName: "Predator PHN16-73",
            BiosVersion: "V1.28",
            FirmwareProfile: AcerFirmwareProfile.For("Predator PHN16-73"),
            FanModeOverride: "Auto",
            EffectiveFixedFanSpeeds: false,
            CpuTempSource: "PawnIO (IntelMSR)",
            ThermalLimits: new ThermalLimits(92, 87),
            GamingMethods: ["GetGamingSysInfo", "SetGamingFanBehavior", "SetGamingFanSpeed"],
            ApgeMethods: ["GetFunction", "SetFunction"],
            RawSensorMask: 0x227000000UL,
            SupportedSensors: [AcerSensorId.CpuTemperature, AcerSensorId.CpuFanRpm, AcerSensorId.GpuFanRpm],
            DiscoveredFans: [AcerFanChannel.Cpu, AcerFanChannel.Gpu],
            RawSensorReadings: new Dictionary<AcerSensorId, int?> { [AcerSensorId.CpuTemperature] = 55 },
            DustDefenderSupported: true,
            DustDefenderRunning: false,
            EcHid: new EcHidProbeSnapshot(true, "0.6", 4, [0x00, 0x01, 0x04, 0x05], 0x01, true, 0x01, true, 0, true, 3));

        string report = EcProbeReportBuilder.FormatReport(data);
        StringAssert.Contains(report, "Predator PHN16-73");
        StringAssert.Contains(report, "PawnIO (IntelMSR)");
        StringAssert.Contains(report, "BoostOverAuto");
        StringAssert.Contains(report, "Present (v0.6)");
    }
}
