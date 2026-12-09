using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PreySense.Core.Configuration;
using PreySense.Core.Diagnostics;
using PreySense.Core.Hardware;
using PreySense.Core.Services;
using PreySense.Frontend.ViewModels;
using PreySense.Frontend.Views;
using PreySense.Mode;

namespace PreySense.Tests;

[TestClass]
public class NitroEcAndSilentIdleTests
{
    [TestMethod]
    public void FanHardwareCapabilities_NitroAn51558_RemainsGatedForWrites_ButExposesDocumentedProfile()
    {
        // Live native EC writes must remain gated for Nitro AN515-58 until hardware write validation passes.
        Assert.IsNull(FanHardwareCapabilities.TryGetVerified("Nitro AN515-58", "2.12"));

        var documented = FanHardwareCapabilities.TryGetDocumented("Nitro AN515-58", "2.12");
        Assert.IsNotNull(documented);
        Assert.IsFalse(documented.FirmwareTableSupported);
        Assert.IsFalse(documented.DirectEcBoostSupported);
        Assert.AreEqual(10, documented.DiscreteWmiGearStepPercent);
        Assert.AreEqual(3000, documented.KickZoneFirstGearTargetRpm);
        Assert.AreEqual(45, documented.FactoryCpuStartTempC);
        Assert.AreEqual(32, documented.FactoryCpuStopTempC);

        // Wrong EC version must not match AN515-58 EC 2.12 characterization.
        Assert.IsNull(FanHardwareCapabilities.TryGetDocumented("Nitro AN515-58", "2.05"));
    }

    [TestMethod]
    public void FanCurveProfile_FactoryReferenceGraph_UsesNitroAn51558Ec212TablesAndCalibratedIdleFloor()
    {
        var balancedStages = FanCurveProfile.FactoryReferenceStages(mode: 1, modelName: "Nitro AN515-58");
        Assert.AreEqual(45, balancedStages[0].CpuRiseC);
        Assert.AreEqual(32, balancedStages[1].CpuFallC);
        Assert.AreEqual(1800, balancedStages[1].CpuTargetRpm);

        var perfStages = FanCurveProfile.FactoryReferenceStages(mode: 4, modelName: "Nitro AN515-58");
        Assert.AreEqual(45, perfStages[0].CpuRiseC);
        Assert.AreEqual(3200, perfStages[1].CpuTargetRpm);

        var cal = new FanCalibrationData
        {
            BalancedAutoCpuRpm = 1950,
            BalancedAutoGpuRpm = 1900,
            Cpu = new SingleFanCalibration
            {
                MaxRpm = 6400,
                Points = [new(0, 0), new(20, 1800), new(100, 6400)]
            },
            Gpu = new SingleFanCalibration
            {
                MaxRpm = 6400,
                Points = [new(0, 0), new(20, 1800), new(100, 6400)]
            }
        };
        cal.Normalize();

        var (temps, duties, leadIn) = FanCurveProfile.BuildFactoryReferenceGraph(1, gpu: false, "Nitro AN515-58", cal);
        Assert.IsGreaterThanOrEqualTo(8, temps.Length);
        Assert.HasCount(temps.Length, duties);
        Assert.AreEqual(45, temps[0]);
        Assert.IsGreaterThan(0, leadIn, "Calibrated Balanced Auto RPM should lift the reference lead-in baseline.");
        for (int i = 1; i < temps.Length; i++)
        {
            Assert.IsGreaterThan(temps[i - 1], temps[i], "Reference temperatures must be strictly increasing.");
            Assert.IsGreaterThanOrEqualTo(duties[i - 1], duties[i], "Reference duties must be non-decreasing.");
        }
    }

    [TestMethod]
    public async Task FanCalibrationService_ManualZeroStopsFans_DetectedSafelyWithoutAutoForcingPreferManualZeroIdle()
    {
        bool inManualZero = false;
        var service = new FanCalibrationService(
            setFanSpeeds: (c, g) => { inManualZero = false; return true; },
            readExactRpms: () => inManualZero ? (true, 0, 0) : (true, 2000, 2000),
            readTemperatures: () => (44, 40),
            restorePreviousMode: () => { },
            settleDelayMs: 0,
            sampleIntervalMs: 0,
            samplesPerStep: 2,
            delayAsync: (_, _) => Task.CompletedTask,
            setPowerModeForProbe: _ => true,
            setManualZeroFans: () => { inManualZero = true; return true; },
            getCurrentPowerMode: () => 0x01,
            invalidateFanTargets: () => { });

        var result = await service.RunAsync();
        Assert.IsTrue(result.Success);
        Assert.IsNotNull(result.Data);
        Assert.AreEqual(0, result.Data.ManualZeroCpuRpm);
        Assert.AreEqual(0, result.Data.ManualZeroGpuRpm);
        Assert.IsFalse(result.Data.PreferManualZeroIdle, "Zero-RPM must stay opt-in via AllowZeroRpmSilentIdle.");
        Assert.IsTrue(result.Data.ManualZeroStopsFans, "True 0 RPM capability should be recorded during calibration.");

        string summary = FanCurveWindow.FormatCalibrationStatusSummary(result.Data);
        Assert.Contains("0 RPM Capable", summary);
    }

    [TestMethod]
    public void FanCurveFollower_IdleStopHysteresis_HoldsActiveCoolingUntilConfiguredStopTemp()
    {
        var profile = FanCurveProfile.CreateDefault(1);
        profile.ControlMode = FanControlMode.Custom;
        profile.RampUpSeconds = 0;
        profile.RampDownSeconds = 0;
        profile.CooldownDwellSeconds = 0;
        profile.HysteresisCelsius = 2;
        profile.IdleStopHysteresisCelsius = 10; // Start at 60°C, return to silent idle at <= 50°C
        profile.UseEcAutoBelowMin = true;
        profile.CpuPoints =
        [
            new(30, 0),
            new(59, 0),
            new(60, 2200),
            new(80, 4200),
            new(95, 6400)
        ];
        profile.GpuPoints =
        [
            new(30, 0),
            new(59, 0),
            new(60, 2200),
            new(80, 4200)
        ];

        var follower = new FanCurveFollower();
        // Seed in active cooling at 65°C
        var (d1, _, _) = follower.EvaluateClosedLoop(65, 40, 2500, 1800, profile, nowMs: 1000);
        Assert.IsGreaterThan(0, d1);
        Assert.IsFalse(follower.LastCpuEcAuto);

        // Cool to 54°C (below 60°C start knee, and below 60-2=58°C normal hysteresis, but ABOVE 60-10=50°C idle stop)
        for (int t = 2; t <= 8; t++)
        {
            follower.EvaluateClosedLoop(54, 40, 2200, 1800, profile, nowMs: t * 1000L);
        }
        Assert.IsFalse(follower.LastCpuEcAuto, "Should stay active above FirstNonZeroTemp - IdleStopHysteresis (50°C).");

        // Cool down to 49°C (<= 50°C stop threshold) -> should cleanly release back to silent idle / EC Auto
        for (int t = 9; t <= 20; t++)
        {
            follower.EvaluateClosedLoop(49, 40, 2000, 1800, profile, nowMs: t * 1000L);
        }
        Assert.IsTrue(follower.LastCpuEcAuto, "Should release to silent idle once cooled to <= 50°C.");
    }

    [TestMethod]
    public void FanCurveProfile_NormalizesAndCopies_IdleStopHysteresisAndAllowZeroRpm()
    {
        var profile = FanCurveProfile.CreateDefault(1);
        profile.IdleStopHysteresisCelsius = 25;
        profile.AllowZeroRpmSilentIdle = true;
        profile.Normalize(1);

        Assert.AreEqual(15, profile.IdleStopHysteresisCelsius);
        Assert.IsTrue(profile.AllowZeroRpmSilentIdle);

        var copy = profile.Copy();
        Assert.AreEqual(15, copy.IdleStopHysteresisCelsius);
        Assert.IsTrue(copy.AllowZeroRpmSilentIdle);
    }

    private sealed class ReadOnlyFakeMemory(ulong baseAddress, byte[] buffer) : IPhysicalMemoryByteAccess
    {
        public bool ReadPhysicalByte(ulong physicalAddress, out byte value)
        {
            if (physicalAddress < baseAddress || physicalAddress >= baseAddress + (ulong)buffer.Length)
            {
                value = 0;
                return false;
            }
            value = buffer[physicalAddress - baseAddress];
            return true;
        }

        public bool WritePhysicalByte(ulong physicalAddress, byte value) =>
            throw new InvalidOperationException("Read-only MMIO probe must never write physical memory.");

        public void Dispose() { }
    }

    [TestMethod]
    public void CompalEcMmioReader_ParsesSyntheticDsdtOpRegion_ForEcmAndPecm()
    {
        // DefOpRegion: 5B 80 'E' 'C' 'M' 'M' 00 (SystemMemory) 0C 00 08 0B FE (0xFE0B0800) 0B 00 10 (0x1000)
        byte[] aml =
        [
            0x00, 0x00,
            0x5B, 0x80, (byte)'E', (byte)'C', (byte)'M', (byte)'M',
            0x00,
            0x0C, 0x00, 0x08, 0x0B, 0xFE,
            0x0B, 0x00, 0x10
        ];

        Assert.IsTrue(CompalEcMmioReader.TryParseEcmBaseFromDsdt(aml, out ulong baseAddr, out ulong len));
        Assert.AreEqual(0xFE0B0800UL, baseAddr);
        Assert.AreEqual(0x1000UL, len);

        // Non-SystemMemory region space (0x03 = EmbeddedControl) must be ignored
        aml[8] = 0x03;
        Assert.IsFalse(CompalEcMmioReader.TryParseEcmBaseFromDsdt(aml, out _, out _));
    }

    [TestMethod]
    public void CompalEcMmioReader_TryProbe_DecodesRegistersAndClassifiesExtendedRegion_StrictlyReadOnly()
    {
        byte[] mem = new byte[0x200];
        // Page 0 (EC XRAM 0xF400..0xF4FF)
        mem[0x13] = 0x08; mem[0x14] = 0x07; // C1FR = 1800 RPM (0x0708 LE)
        mem[0x15] = 0xD0; mem[0x16] = 0x07; // G1FR = 2000 RPM (0x07D0 LE)
        mem[0x21] = 0x00;
        mem[0x22] = 0x0C; // CPU Custom flag
        mem[0x2C] = 0x01; // OPMS = Balanced
        mem[0x37] = 30;   // CPUF = 30%
        mem[0x3A] = 0;    // GPUF = 0%
        mem[0x5C] = 0x02; // FTBL
        mem[0xAB] = 0x08; // INIT bit set
        mem[0xB0] = 48;   // CTMP = 48°C
        mem[0xFA] = 0x19; // DBPL

        // Case 1: Extended +0x100..+0x14F all 0xFF -> AllFF
        Array.Fill(mem, (byte)0xFF, 0x100, 0x50);
        using (var fake = new ReadOnlyFakeMemory(0xFE0B0800UL, mem))
        {
            Assert.IsTrue(CompalEcMmioReader.TryProbe(fake, 0xFE0B0800UL, 0x1000UL, out var snap, out var err), err);
            Assert.IsNotNull(snap);
            Assert.AreEqual((ushort)1800, snap.CpuFanRpm);
            Assert.AreEqual((ushort)2000, snap.GpuFanRpm);
            Assert.AreEqual((byte)48, snap.CpuTempC);
            Assert.AreEqual((byte)0x01, snap.OperatingModeRaw);
            Assert.IsTrue(snap.AutoThermalControlEnabled);
            Assert.AreEqual(CompalEcExtendedRegionState.AllFF, snap.ExtendedRegionState);
        }

        // Case 2: Extended mirrors page 0 -> MirrorsPage0
        Array.Copy(mem, 0, mem, 0x100, 0x50);
        using (var fake = new ReadOnlyFakeMemory(0xFE0B0800UL, mem))
        {
            Assert.IsTrue(CompalEcMmioReader.TryProbe(fake, 0xFE0B0800UL, 0x1000UL, out var snap, out _));
            Assert.IsNotNull(snap);
            Assert.AreEqual(CompalEcExtendedRegionState.MirrorsPage0, snap.ExtendedRegionState);
        }

        // Case 3: Distinct non-trivial Fan 1 / Fan 2 structs at 0xF500..0xF54F -> DistinctNonTrivial
        Array.Clear(mem, 0x100, 0x50);
        mem[0x102] = 0x12; // Fan 1 AutoTarget (1800 RPM)
        mem[0x106] = 0x00; // Fan 1 override clear
        mem[0x125] = 0x1A; // Fan 1 direct level 26/79
        mem[0x129] = 0x14; // Fan 2 AutoTarget (2000 RPM)
        mem[0x12D] = 0x10; // Fan 2 override set
        mem[0x14C] = 0x20; // Fan 2 direct level 32/79

        using (var fake = new ReadOnlyFakeMemory(0xFE0B0800UL, mem))
        {
            Assert.IsTrue(CompalEcMmioReader.TryProbe(fake, 0xFE0B0800UL, 0x1000UL, out var snap, out _));
            Assert.IsNotNull(snap);
            Assert.AreEqual(CompalEcExtendedRegionState.DistinctNonTrivial, snap.ExtendedRegionState);
            Assert.AreEqual((byte)0x1A, snap.Fan1DirectLevelRaw);
            Assert.IsFalse(snap.Fan1DirectOverrideEnabled);
            Assert.IsTrue(snap.Fan2DirectOverrideEnabled);

            var probeResult = new CompalEcMmioProbeResult(true, 0xFE0B0800UL, 0x1000UL, true, snap, null);
            var reportData = new EcProbeData(
                ModelName: "Nitro AN515-58",
                BiosVersion: "V2.21",
                FirmwareProfile: AcerFirmwareProfile.For("Nitro AN515-58", "V2.21", false),
                FanModeOverride: "Auto",
                EffectiveFixedFanSpeeds: false,
                CpuTempSource: "MSR",
                ThermalLimits: new ThermalLimits(100, 87),
                GamingMethods: ["GetGamingSysInfo"],
                ApgeMethods: [],
                RawSensorMask: null,
                SupportedSensors: [],
                DiscoveredFans: [],
                RawSensorReadings: new Dictionary<AcerSensorId, int?>
                {
                    [AcerSensorId.CpuFanRpm] = 1800,
                    [AcerSensorId.GpuFanRpm] = 2000,
                    [AcerSensorId.CpuTemperature] = 48
                },
                DustDefenderSupported: false,
                DustDefenderRunning: false,
                EcHid: new EcHidProbeSnapshot(false, null, null, [], null, null, null, null, null, null, null),
                BaseBoardProduct: "Jimny_ADH",
                EcVersion: "2.12",
                CompalMmio: probeResult);

            string report = EcProbeReportBuilder.FormatReport(reportData);
            Assert.Contains("SMBIOS Board:     Jimny_ADH", report);
            Assert.Contains("SMBIOS EC:        2.12", report);
            Assert.Contains("Compal EC MMIO Probe (Read-Only)", report);
            Assert.Contains("ECMM/PECM @ 0xFE0B0800 (len 0x1000)", report);
            Assert.Contains("WMI Cross-Check:  CPU RPM delta=0 RPM, GPU RPM delta=0 RPM, CPU Temp delta=0 C", report);
            Assert.Contains("Extended +0x100:  DistinctNonTrivial", report);
            Assert.Contains("DirectLvl=26/79", report);
        }
    }

    [TestMethod]
    public void CompalEcMmioReader_LiveHostSmBiosAndDsdt_ResolvesCleanlyReadOnly()
    {
        if (!AcerModel.ProductName.Contains("AN515-58", StringComparison.OrdinalIgnoreCase))
            return;

        Assert.AreEqual("Jimny_ADH", AcerModel.BaseBoardProduct);
        Assert.AreEqual("2.12", AcerModel.EcVersion);
        Assert.IsTrue(CompalEcMmioReader.TryReadEcmBaseFromDsdt(out ulong mmioBase, out ulong mmioLength));
        Assert.AreEqual(CompalEcMmioReader.ExpectedAn51558Base, mmioBase);
        Assert.IsGreaterThanOrEqualTo(0x1000UL, mmioLength);
    }

    /// <summary>
    /// Emulates real Compal ENE EC MMIO hardware on Nitro AN515-58:
    ///   - 0x000..0x0FF (0xF400..0xF4FF) and 0x580..0x59F (ECCD mailbox) are host-writable.
    ///   - 0x100..0x1FF (0xF500..0xF5FF) is read-only to direct host MMIO writes (matching real hardware!),
    ///     and is updated only when ECCD ECTE (0x582 bit 1) executes cmd 0xB1 @ port 0x5F using ERIB (0x5D/0x5E).
    /// </summary>
    private sealed class ReadWriteFakeMemory(ulong baseAddress, byte[] buffer) : IPhysicalMemoryByteAccess
    {
        public bool ReadPhysicalByte(ulong physicalAddress, out byte value)
        {
            if (physicalAddress < baseAddress || physicalAddress >= baseAddress + (ulong)buffer.Length)
            {
                value = 0;
                return false;
            }
            value = buffer[physicalAddress - baseAddress];
            return true;
        }

        public bool WritePhysicalByte(ulong physicalAddress, byte value)
        {
            if (physicalAddress < baseAddress || physicalAddress >= baseAddress + (ulong)buffer.Length)
                return false;
            ulong offset = physicalAddress - baseAddress;
            // Real hardware ignores direct host writes to 0xFE0B0900..0xFE0B09FF (0xF500..0xF5FF)
            if (offset is >= 0x100 and < 0x200)
                return true;

            buffer[offset] = value;

            // Emulate EC firmware 0x1AA38 + 0x1A6F0 when host triggers ECCD ECTE (bit 1 at +0x582)
            if (offset == CompalDirectEcFanController.OffsetEccdControl && (value & 0x02) != 0)
            {
                byte cmd = buffer[CompalDirectEcFanController.OffsetEccdCmd];
                byte port = buffer[CompalDirectEcFanController.OffsetEccdData1];
                ushort erib = (ushort)(buffer[CompalDirectEcFanController.OffsetEribLow]
                    | (buffer[CompalDirectEcFanController.OffsetEribHigh] << 8));

                if (port == 0x5F)
                {
                    if (cmd == 0xB1) // EIDW / ERWT write byte
                    {
                        if (erib is >= 0xF500 and <= 0xF5FF)
                            buffer[0x100 + (erib - 0xF500)] = buffer[CompalDirectEcFanController.OffsetEccdData2];
                        else
                            ExtraXram[erib] = buffer[CompalDirectEcFanController.OffsetEccdData2];
                    }
                    else if (cmd == 0xB0) // EIDR / ERRD read byte -> ERN1 (+0x583)
                    {
                        byte readVal = erib is >= 0xF500 and <= 0xF5FF
                            ? buffer[0x100 + (erib - 0xF500)]
                            : ExtraXram.TryGetValue(erib, out byte v) ? v : (byte)0;
                        buffer[CompalDirectEcFanController.OffsetEccdReturn1] = readVal;
                    }
                }
                // EC firmware clears ECTE (bit 1) upon completion
                buffer[offset] = (byte)(value & ~0x02);
            }
            return true;
        }

        public Dictionary<ushort, byte> ExtraXram { get; } = new();

        public void Dispose() { }
    }

    private static byte[] CreateLiveLikeAn51558Mmio(byte cpuTempC = 48)
    {
        byte[] mem = new byte[0x600];
        mem[0x13] = 0x1A; mem[0x14] = 0x0A; // 2586 RPM
        mem[0x15] = 0x44; mem[0x16] = 0x0B; // 2884 RPM
        mem[0xAB] = 0x08;                   // INIT=1
        mem[0xB0] = cpuTempC;               // CTMP
        mem[0x102] = 0x1E;                  // Fan1 AutoTarget
        mem[0x106] = 0x05;                  // Fan1 Flags (boot low nibble 0x05)
        mem[0x125] = 25;                    // Fan1 DirectLvl
        mem[0x129] = 0x22;                  // Fan2 AutoTarget
        mem[0x12D] = 0x00;                  // Fan2 Flags
        mem[0x14C] = 28;                    // Fan2 DirectLvl
        return mem;
    }

    [TestMethod]
    public void CompalDirectEcFanController_QualificationGates_RejectMismatchedHardware()
    {
        byte[] mem = CreateLiveLikeAn51558Mmio();
        using var fake = new ReadWriteFakeMemory(CompalEcMmioReader.ExpectedAn51558Base, mem);

        var wrongModel = CompalDirectEcFanController.TryCreate(fake, "Nitro AN515-57", "Jimny_ADH", "2.12", out var c1, 0xFE0B0800UL, 0x1000UL);
        Assert.IsFalse(wrongModel.Qualified);
        Assert.IsNull(c1);

        var wrongEc = CompalDirectEcFanController.TryCreate(fake, "Nitro AN515-58", "Jimny_ADH", "2.11", out var c2, 0xFE0B0800UL, 0x1000UL);
        Assert.IsFalse(wrongEc.Qualified);
        Assert.IsNull(c2);

        var ok = CompalDirectEcFanController.TryCreate(fake, "Nitro AN515-58", "Jimny_ADH", "2.12", out var ctrl, 0xFE0B0800UL, 0x1000UL);
        Assert.IsTrue(ok.Qualified, ok.Reason);
        Assert.IsNotNull(ctrl);
        ctrl.Dispose();
    }

    [TestMethod]
    public void CompalDirectEcFanController_PreservesBootFlags_RestoresAuto_AndEnforcesThermalEmergency()
    {
        byte[] mem = CreateLiveLikeAn51558Mmio(cpuTempC: 48);
        using var fake = new ReadWriteFakeMemory(CompalEcMmioReader.ExpectedAn51558Base, mem);
        var qual = CompalDirectEcFanController.TryCreate(fake, "Nitro AN515-58", "Jimny_ADH", "2.12", out var ctrl, 0xFE0B0800UL, 0x1000UL);
        Assert.IsTrue(qual.Qualified);
        Assert.IsNotNull(ctrl);

        using (ctrl)
        {
            Assert.IsTrue(ctrl.TrySetDirectLevels(15, 0, out string? err), err);
            Assert.IsTrue(ctrl.IsOverrideActive);
            Assert.AreEqual((byte)15, mem[0x125]);
            Assert.AreEqual((byte)0x15, mem[0x106], "Bit 4 must be set while preserving boot low nibble 0x05.");
            Assert.AreEqual((byte)0, mem[0x14C]);
            Assert.AreEqual((byte)0x10, mem[0x12D]);
            Assert.AreEqual((byte)0x00, mem[0xAB], "INIT bit 3 must be cleared while override is active.");

            // Simulate thermal spike >= 88°C -> must refuse override and immediately restore Auto!
            mem[0xB0] = 89;
            Assert.IsFalse(ctrl.TrySetDirectLevels(20, 20, out string? thermalErr));
            Assert.IsNotNull(thermalErr);
            Assert.IsFalse(ctrl.IsOverrideActive);
            Assert.AreEqual((byte)0x05, mem[0x106], "Boot low nibble 0x05 must be preserved after Auto restore.");
            Assert.AreEqual((byte)0x00, mem[0x12D]);
            Assert.AreEqual((byte)0x08, mem[0xAB], "INIT bit 3 must be restored to 1.");
        }
    }

    [TestMethod]
    public async Task CompalDirectEcFanController_RunSafeSelfTestAsync_ExecutesGentleStepsAndRestoresAuto()
    {
        byte[] mem = CreateLiveLikeAn51558Mmio(cpuTempC: 48);
        using var fake = new ReadWriteFakeMemory(CompalEcMmioReader.ExpectedAn51558Base, mem);
        var qual = CompalDirectEcFanController.TryCreate(fake, "Nitro AN515-58", "Jimny_ADH", "2.12", out var ctrl, 0xFE0B0800UL, 0x1000UL);
        Assert.IsTrue(qual.Qualified);
        Assert.IsNotNull(ctrl);

        using (ctrl)
        {
            string report = await ctrl.RunSafeSelfTestAsync(delayAsync: (_, _) => Task.CompletedTask);
            Assert.Contains("After 15/79", report);
            Assert.Contains("After 0/79", report);
            Assert.Contains("RestoreAuto() -> OK", report);
            Assert.IsFalse(ctrl.IsOverrideActive);
            Assert.AreEqual((byte)0x08, mem[0xAB]);
            Assert.AreEqual((byte)0x05, mem[0x106]);
            Assert.AreEqual((byte)0x00, mem[0x12D]);
        }
    }

    [TestMethod]
    public void CompalDirectEcProfiles_AcceptVerifiedCompal8051_AndBlockArmQuantaAndWrongEc()
    {
        // All 6 offline-verified Compal ENE 8051 profiles must resolve with exact LUT bounds & addresses
        var an58 = CompalDirectEcFanController.FindCandidateProfile("Nitro AN515-58", "Jimny_ADH", "2.12");
        Assert.IsNotNull(an58);
        Assert.AreEqual((byte)79, an58.MaxDirectLevel);
        Assert.IsFalse(an58.RequiresLiveQualification);
        Assert.IsFalse(an58.ChannelsSwapped);

        var anv1671 = CompalDirectEcFanController.FindCandidateProfile("Nitro ANV16-71", "KH62T_Board", "1.08");
        Assert.IsNotNull(anv1671);
        Assert.AreEqual((byte)99, anv1671.MaxDirectLevel);
        Assert.AreEqual(0xFE0B0800UL, anv1671.ExpectedMmioBase);
        Assert.IsTrue(anv1671.RequiresLiveQualification);

        var anv1641 = CompalDirectEcFanController.FindCandidateProfile("Nitro ANV16-41", "JH6FH_Board", "1.09");
        Assert.IsNotNull(anv1641);
        Assert.AreEqual((byte)99, anv1641.MaxDirectLevel);
        Assert.AreEqual(0xFC7E0800UL, anv1641.ExpectedMmioBase);

        var an57 = CompalDirectEcFanController.FindCandidateProfile("Nitro AN515-57", "Scala_TLS", "1.20");
        Assert.IsNotNull(an57);
        Assert.AreEqual((byte)59, an57.MaxDirectLevel);
        Assert.IsTrue(an57.ChannelsSwapped);
        Assert.AreEqual((ushort)0xF52D, an57.CpuFlagsXram);
        Assert.AreEqual((ushort)0xF506, an57.GpuFlagsXram);

        var an45 = CompalDirectEcFanController.FindCandidateProfile("Nitro AN515-45", "Scala_CAS", "1.11");
        Assert.IsNotNull(an45);
        Assert.AreEqual((byte)59, an45.MaxDirectLevel);
        Assert.AreEqual(0xFE000800UL, an45.ExpectedMmioBase);
        Assert.AreEqual((ushort)0xF399, an45.CpuFlagsXram);
        Assert.AreEqual((ushort)0xF3B8, an45.CpuLevelXram);

        var an55 = CompalDirectEcFanController.FindCandidateProfile("Nitro AN515-55", "Stonic_CMS", "2.05");
        Assert.IsNotNull(an55);
        Assert.AreEqual((byte)59, an55.MaxDirectLevel);
        Assert.AreEqual(0xFC7E0800UL, an55.ExpectedMmioBase);
        Assert.AreEqual((ushort)0xF399, an55.CpuFlagsXram);

        // ARM EC (AN515-46), Quanta models (ANV15-41/51, AN16-41/51), and mismatched EC versions MUST be rejected
        Assert.IsNull(CompalDirectEcFanController.FindCandidateProfile("Nitro AN515-46", "HH51R", "1.18"));
        Assert.IsNull(CompalDirectEcFanController.FindCandidateProfile("Nitro ANV15-41", "ZYT", "1.18"));
        Assert.IsNull(CompalDirectEcFanController.FindCandidateProfile("Nitro ANV15-51", "ZYP", "1.53"));
        Assert.IsNull(CompalDirectEcFanController.FindCandidateProfile("Nitro AN16-41", "ZGU", "1.23"));
        Assert.IsNull(CompalDirectEcFanController.FindCandidateProfile("Nitro AN16-51", "ZGS", "1.11"));
        Assert.IsNull(CompalDirectEcFanController.FindCandidateProfile("Nitro ANV16-71", "KH62T", "1.09"));
    }

    [TestMethod]
    public void CompalDirectEcFanController_Stage0Candidate_RequiresFingerprint_AndAutoInvalidatesOnBiosBump()
    {
        byte[] mem = CreateLiveLikeAn51558Mmio(cpuTempC: 45);
        using var fake = new ReadWriteFakeMemory(0xFC7E0800UL, mem);

        // Without saved verification fingerprint, ANV16-41 must NOT qualify for runtime writes
        var unverified = CompalDirectEcFanController.TryCreate(
            fake, "Nitro ANV16-41", "JH6FH_Board", "1.09",
            out var c1, dsdtBaseOverride: 0xFC7E0800UL, dsdtLengthOverride: 0x1000UL,
            savedVerification: null, biosVersion: "V1.16");
        Assert.IsFalse(unverified.Qualified);
        Assert.IsTrue(unverified.NeedsLiveVerification);
        Assert.IsNull(c1);

        // Matching hardware/BIOS/EC fingerprint unlocks runtime 100-step controller
        var fingerprint = new DirectEcVerificationRecord
        {
            ProfileId = "anv16-41-ec1.09",
            ModelName = "Nitro ANV16-41",
            BaseBoardProduct = "JH6FH_Board",
            BiosVersion = "V1.16",
            EcVersion = "1.09",
            MmioBase = 0xFC7E0800UL,
            MaxDirectLevel = 99,
            ZeroRpmVerified = true,
            VerifiedAtUtc = DateTime.UtcNow
        };
        var verified = CompalDirectEcFanController.TryCreate(
            fake, "Nitro ANV16-41", "JH6FH_Board", "1.09",
            out var ctrl, dsdtBaseOverride: 0xFC7E0800UL, dsdtLengthOverride: 0x1000UL,
            savedVerification: fingerprint, biosVersion: "V1.16");
        Assert.IsTrue(verified.Qualified, verified.Reason);
        Assert.IsNotNull(ctrl);
        Assert.AreEqual((byte)99, ctrl.ActiveMaxDirectLevel);
        Assert.AreEqual((byte)99, ctrl.DutyPercentToLevelForProfile(100));
        ctrl.Dispose();

        // Flashing a newer BIOS version must auto-invalidate the saved fingerprint
        var biosBumped = CompalDirectEcFanController.TryCreate(
            fake, "Nitro ANV16-41", "JH6FH_Board", "1.09",
            out var c3, dsdtBaseOverride: 0xFC7E0800UL, dsdtLengthOverride: 0x1000UL,
            savedVerification: fingerprint, biosVersion: "V1.17");
        Assert.IsFalse(biosBumped.Qualified);
        Assert.IsTrue(biosBumped.NeedsLiveVerification);
        Assert.IsNull(c3);
    }

    [TestMethod]
    public async Task CompalDirectEcFanController_SwappedAnd0xF3xxProfile_UsesEidrEidwMailboxAndVerifiesCleanly()
    {
        byte[] mem = CreateLiveLikeAn51558Mmio(cpuTempC: 46);
        using var fake = new ReadWriteFakeMemory(0xFC7E0800UL, mem);
        fake.ExtraXram[0xF399] = 0x05; // AN515-55 CPU flags boot low bits
        fake.ExtraXram[0xF3B8] = 20;   // AN515-55 CPU direct level

        var qual = CompalDirectEcFanController.TryCreate(
            fake, "Nitro AN515-55", "Stonic_CMS", "2.05",
            out var ctrl, dsdtBaseOverride: 0xFC7E0800UL, dsdtLengthOverride: 0x1000UL,
            allowUnverifiedCandidateForQualification: true);
        Assert.IsTrue(qual.Qualified, qual.Reason);
        Assert.IsNotNull(ctrl);

        using (ctrl)
        {
            // Verify swapped channel routing: CPU -> 0xF399/0xF3B8, GPU -> 0xF506/0xF525, clamped to 59
            Assert.IsTrue(ctrl.TrySetDirectLevels(40, 25, out string? err), err);
            Assert.AreEqual((byte)0x15, fake.ExtraXram[0xF399], "CPU flags at 0xF399 must preserve 0x05 low bits.");
            Assert.AreEqual((byte)40, fake.ExtraXram[0xF3B8], "CPU level must route to 0xF3B8.");
            Assert.AreEqual((byte)0x15, mem[0x106], "GPU flags must route to swapped 0xF506.");
            Assert.AreEqual((byte)25, mem[0x125], "GPU level must route to swapped 0xF525.");
            Assert.IsTrue(ctrl.RestoreAuto());
            Assert.AreEqual((byte)0x05, fake.ExtraXram[0xF399]);
            Assert.AreEqual((byte)0x05, mem[0x106]);
            Assert.AreEqual((byte)0x08, mem[0xAB]);

            // Stage 1 WMI mismatch must abort with zero writes
            var mismatch = await ctrl.RunQualificationAsync(
                readWmiTelemetry: () => (CpuRpm: 5500, GpuRpm: 2884, CpuTempC: 46),
                delayAsync: (_, _) => Task.CompletedTask);
            Assert.IsFalse(mismatch.Passed);
            Assert.Contains("Zero writes performed", mismatch.Summary);
            Assert.AreEqual((byte)0x08, mem[0xAB]);

            // Matching Stage 1 + Stage 2 verification must pass and restore Auto cleanly
            var passed = await ctrl.RunQualificationAsync(
                readWmiTelemetry: () => (CpuRpm: 2586, GpuRpm: 2884, CpuTempC: 46),
                delayAsync: (_, _) => Task.CompletedTask);
            Assert.IsTrue(passed.Passed, passed.DetailedReport);
            Assert.AreEqual((byte)59, passed.Profile.MaxDirectLevel);
            Assert.AreEqual((byte)0x08, mem[0xAB]);
            Assert.AreEqual((byte)0x05, fake.ExtraXram[0xF399]);
            Assert.AreEqual((byte)0x05, mem[0x106]);
        }
    }

    private sealed class DirectEcFlowTestHardware(
        bool isCandidate,
        CompalDirectEcProfile? profile,
        Func<DirectEcVerificationResult?> verifyFactory) : IHardwareService
    {
        private readonly MockHardwareService _inner = new();
        public bool DirectEcActive { get; private set; }
        public int VerifyCalls { get; private set; }
        public int WmiSetSpeedCalls { get; private set; }

        public bool IsDirectEcFanControlSupported => DirectEcActive;
        public bool IsDirectEcCandidateHardware => isCandidate;
        public CompalDirectEcProfile? ActiveDirectEcProfile => profile;

        public Task<DirectEcVerificationResult?> TryVerifyDirectEcAsync(
            IProgress<string>? progress = null,
            CancellationToken cancellationToken = default)
        {
            VerifyCalls++;
            var res = verifyFactory();
            if (res is { Passed: true })
                DirectEcActive = true;
            return Task.FromResult(res);
        }

        public PowerSourceKind GetPowerSource() => _inner.GetPowerSource();
        public byte CurrentPowerMode => _inner.CurrentPowerMode;
        public bool SetPowerMode(byte mode) => _inner.SetPowerMode(mode);
        public event EventHandler<byte>? PowerModeChanged { add => _inner.PowerModeChanged += value; remove => _inner.PowerModeChanged -= value; }
        public bool SetFanMode(byte cpuMode, byte gpuMode) => _inner.SetFanMode(cpuMode, gpuMode);
        public bool SetFanSpeeds(byte cpuPercentage, byte gpuPercentage) { WmiSetSpeedCalls++; return _inner.SetFanSpeeds(cpuPercentage, gpuPercentage); }
        public int GetBatteryChargeLimit() => _inner.GetBatteryChargeLimit();
        public bool SetBatteryChargeLimit(int limitMode) => _inner.SetBatteryChargeLimit(limitMode);
        public int? GetGpuMuxMode() => _inner.GetGpuMuxMode();
        public bool SetGpuMuxMode(int muxMode) => _inner.SetGpuMuxMode(muxMode);
        public bool IsBiosDiscreteGpuActive => _inner.IsBiosDiscreteGpuActive;
        public bool IsDdsAvailable => _inner.IsDdsAvailable;
        public bool IsDdsSupported() => _inner.IsDdsSupported();
        public PreySense.Gpu.DdsStatus? GetDdsStatus() => _inner.GetDdsStatus();
        public bool HasDdsBlockers() => _inner.HasDdsBlockers();
        public (bool Success, string Message) SetDdsMode(PreySense.Gpu.DdsDisplayMode mode) => _inner.SetDdsMode(mode);
        public (bool Success, string Message) RestartDiscreteGpu() => _inner.RestartDiscreteGpu();
        public void SetRgbStatic(byte zone, System.Drawing.Color color) => _inner.SetRgbStatic(zone, color);
        public void SetRgbAllZones(System.Drawing.Color z1, System.Drawing.Color z2, System.Drawing.Color z3, System.Drawing.Color z4) => _inner.SetRgbAllZones(z1, z2, z3, z4);
        public void SetRgbAllZones(System.Drawing.Color z1, System.Drawing.Color z2, System.Drawing.Color z3, System.Drawing.Color z4, byte brightness) => _inner.SetRgbAllZones(z1, z2, z3, z4, brightness);
        public void SetRgbHardwareEffect(int mode, byte r, byte g, byte b, byte brightness, byte speed, byte direction) => _inner.SetRgbHardwareEffect(mode, r, g, b, brightness, speed, direction);
        public void SetRgbBrightness(byte brightness) => _inner.SetRgbBrightness(brightness);
        public int? GetKeyboardBrightness() => _inner.GetKeyboardBrightness();
        public void SetCoverLogoLighting(int mode, System.Drawing.Color color, byte brightness, byte speed, bool enabled = true) => _inner.SetCoverLogoLighting(mode, color, brightness, speed, enabled);
        public bool GetLcdOverdrive() => _inner.GetLcdOverdrive();
        public bool SetLcdOverdrive(bool enable) => _inner.SetLcdOverdrive(enable);
        public bool GetBootSound() => _inner.GetBootSound();
        public void SetBootSound(bool enable) => _inner.SetBootSound(enable);
        public bool GetKbdBacklightTimeout() => _inner.GetKbdBacklightTimeout();
        public void SetKbdBacklightTimeout(bool enable) => _inner.SetKbdBacklightTimeout(enable);
        public void SetKbdBacklightTimeoutSeconds(int seconds) => _inner.SetKbdBacklightTimeoutSeconds(seconds);
        public int GetUsbChargingLevel() => _inner.GetUsbChargingLevel();
        public void SetUsbChargingLevel(int percent) => _inner.SetUsbChargingLevel(percent);
        public bool GetBlueLightShield() => _inner.GetBlueLightShield();
        public int GetBlueLightShieldMode() => _inner.GetBlueLightShieldMode();
        public void SetBlueLightShield(bool enable) => _inner.SetBlueLightShield(enable);
        public void SetBlueLightShield(int mode) => _inner.SetBlueLightShield(mode);
        public int GetDisplayRefreshRate() => _inner.GetDisplayRefreshRate();
        public bool SetDisplayRefreshRate(int hz) => _inner.SetDisplayRefreshRate(hz);
        public List<int> GetSupportedRefreshRates() => _inner.GetSupportedRefreshRates();
        public List<PreySense.Gpu.GpuProcessInfo> GetActiveGpuProcesses() => _inner.GetActiveGpuProcesses();
        public bool KillProcess(uint pid) => _inner.KillProcess(pid);
    }

    [TestMethod]
    public void CompalEcMmioReader_Accepts0xFC7E0800Base_AndSkipsExtendedWhenDisabled()
    {
        byte[] aml =
        [
            0x5B, 0x80, (byte)'E', (byte)'C', (byte)'M', (byte)'M',
            0x00,
            0x0C, 0x00, 0x08, 0x7E, 0xFC, // 0xFC7E0800 (ANV16-41 / AN515-55)
            0x0B, 0x00, 0x10
        ];
        Assert.IsTrue(CompalEcMmioReader.TryParseEcmBaseFromDsdt(aml, out ulong baseAddr, out ulong len));
        Assert.AreEqual(0xFC7E0800UL, baseAddr);
        Assert.AreEqual(0x1000UL, len);

        byte[] mem = CreateLiveLikeAn51558Mmio(46);
        using var fake = new ReadOnlyFakeMemory(0xFC7E0800UL, mem);
        Assert.IsTrue(CompalEcMmioReader.TryProbe(fake, 0xFC7E0800UL, 0x1000UL, out var snap, out _, probeExtendedRegion: false));
        Assert.IsNotNull(snap);
        Assert.AreEqual(CompalEcExtendedRegionState.NotProbed, snap.ExtendedRegionState);
    }

    [TestMethod]
    public async Task OneClickCalibration_PassesDirectEcVerification_AutoEnablesBestModeImmediately()
    {
        var origCfg = ConfigurationService.Instance.GetCurrent();
        var prevCal = origCfg.Fans.Calibration;
        bool prevEco = origCfg.Fans.Eco.UseDirectEcFanControl;
        bool prevQuiet = origCfg.Fans.Quiet.UseDirectEcFanControl;
        bool prevBal = origCfg.Fans.Balanced.UseDirectEcFanControl;
        bool prevPerf = origCfg.Fans.Performance.UseDirectEcFanControl;
        bool prevTurbo = origCfg.Fans.Turbo.UseDirectEcFanControl;

        try
        {
            var profile = CompalDirectEcFanController.FindCandidateProfile("Nitro ANV16-71", "KH62T", "1.08")!;
            var hw = new DirectEcFlowTestHardware(
                isCandidate: true,
                profile: profile,
                verifyFactory: () => new DirectEcVerificationResult(
                    Passed: true,
                    ZeroRpmVerified: true,
                    Profile: profile,
                    MmioBase: profile.ExpectedMmioBase,
                    MeasuredGentleCpuRpm: 1500,
                    MeasuredGentleGpuRpm: 1550,
                    Summary: "Direct-EC 100-step PWM verified (ANV16-71 EC 1.08, 0 RPM supported).",
                    DetailedReport: "OK"));

            using var vm = new MainViewModel(hw);
            var result = await vm.RunFanCalibrationAsync();

            Assert.IsTrue(result.Success, result.Message);
            Assert.AreEqual(1, hw.VerifyCalls);
            Assert.AreEqual(0, hw.WmiSetSpeedCalls, "Successful Direct-EC verification must skip slow WMI step sweep.");
            Assert.IsTrue(vm.IsDirectEcFanControlSupported);
            Assert.IsTrue(result.Data?.ManualZeroStopsFans ?? false);

            var cfg = ConfigurationService.Instance.GetCurrent();
            Assert.IsTrue(cfg.Fans.Balanced.UseDirectEcFanControl, "Direct-EC must be auto-enabled across modes with zero extra steps.");
            Assert.IsTrue(cfg.Fans.Performance.UseDirectEcFanControl);
            Assert.IsTrue(cfg.Fans.Turbo.UseDirectEcFanControl);
        }
        finally
        {
            ConfigurationService.Instance.Update(cfg =>
            {
                cfg.Fans.Calibration = prevCal;
                cfg.Fans.Eco.UseDirectEcFanControl = prevEco;
                cfg.Fans.Quiet.UseDirectEcFanControl = prevQuiet;
                cfg.Fans.Balanced.UseDirectEcFanControl = prevBal;
                cfg.Fans.Performance.UseDirectEcFanControl = prevPerf;
                cfg.Fans.Turbo.UseDirectEcFanControl = prevTurbo;
            });
        }
    }
}
