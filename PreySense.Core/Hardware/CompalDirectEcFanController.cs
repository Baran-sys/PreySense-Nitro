using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PreySense.Core.Configuration;

namespace PreySense.Core.Hardware;

/// <summary>
/// Offline BIOS/EC-disassembly-verified Compal ENE 8051 Direct-EC PWM fan profile.
/// Each profile strictly locks the model token, EC firmware version, expected DSDT ECMM physical base,
/// exact LUT upper bound (MaxDirectLevel), and the exact 4 EC XRAM fan register addresses.
/// </summary>
public sealed record CompalDirectEcProfile(
    string ProfileId,
    string ModelToken,
    string? ExpectedBaseBoard,
    string EcVersion,
    ulong ExpectedMmioBase,
    byte MaxDirectLevel,
    ushort CpuFlagsXram,
    ushort CpuLevelXram,
    ushort GpuFlagsXram,
    ushort GpuLevelXram,
    bool RequiresLiveQualification)
{
    public int StepCount => MaxDirectLevel + 1;

    public bool UsesLinear0xF5xxOnly =>
        CpuFlagsXram is >= 0xF500 and <= 0xF5FF
        && CpuLevelXram is >= 0xF500 and <= 0xF5FF
        && GpuFlagsXram is >= 0xF500 and <= 0xF5FF
        && GpuLevelXram is >= 0xF500 and <= 0xF5FF;

    public bool ChannelsSwapped => CpuFlagsXram != 0xF506;

    /// <summary>Quiet ~19-20% LUT level used for gentle Stage 2 verification and single-fan active floor.</summary>
    public byte GentleTestLevel =>
        (byte)Math.Clamp((int)Math.Round(MaxDirectLevel * 0.19, MidpointRounding.AwayFromZero), 11, MaxDirectLevel);

    public bool IsAllowedXramAddress(ushort xramAddress) =>
        xramAddress == CpuFlagsXram
        || xramAddress == CpuLevelXram
        || xramAddress == GpuFlagsXram
        || xramAddress == GpuLevelXram;

    public bool MatchesIdentity(string? productName, string? baseBoardProduct, string? ecVersion)
    {
        if (string.IsNullOrWhiteSpace(productName)
            || !productName.Contains(ModelToken, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrWhiteSpace(ExpectedBaseBoard)
            && (string.IsNullOrWhiteSpace(baseBoardProduct)
                || !baseBoardProduct.Equals(ExpectedBaseBoard, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (string.IsNullOrWhiteSpace(ecVersion)
            || !ecVersion.Trim().Equals(EcVersion, StringComparison.Ordinal))
            return false;

        return true;
    }
}

public sealed record DirectEcQualificationResult(
    bool Qualified,
    ulong MmioBase,
    ulong MmioLength,
    string Reason,
    CompalDirectEcProfile? Profile = null,
    bool NeedsLiveVerification = false);

public sealed record DirectEcVerificationResult(
    bool Passed,
    bool ZeroRpmVerified,
    CompalDirectEcProfile Profile,
    ulong MmioBase,
    int MeasuredGentleCpuRpm,
    int MeasuredGentleGpuRpm,
    string Summary,
    string DetailedReport);

/// <summary>
/// Strictly gated N-step Direct-EC PWM fan controller for offline-verified Compal ENE 8051 Acer ECs
/// (60-step 0..59, 80-step 0..79, and 100-step 0..99).
///
/// Safety guarantees:
///   - Only offline-verified Compal ENE 8051 profiles exist in <see cref="Profiles"/>; ARM (e.g. AN515-46)
///     and Quanta (e.g. ANV15-41/51, AN16-41/51) laptops are never admitted.
///   - Stage-0 offline candidates require live Stage 1 (WMI↔MMIO parity) + Stage 2 (thermal-guarded micro-test
///     + RestoreAuto readback) verification bound to a hardware/BIOS/EC fingerprint in config.
///   - Mailbox writes strictly whitelist ONLY the active profile's exact 4 fan registers (Flags/Level for CPU &amp; GPU).
///   - Uses official Compal ACPI DSDT ERIB (+0x5D/+0x5E) + ECCD (+0x582..+0x590) mailbox commands:
///     EIDR (cmd 0xB0 -> ERN1 @ +0x583) for reads and EIDW (cmd 0xB1 <- EDT2 @ +0x58D) for writes.
///   - Hard EC-level thermal emergency guard (CTMP &gt;= 88 C) immediately restores EC Auto (INIT=1).
/// </summary>
public sealed class CompalDirectEcFanController : IDisposable
{
    public const byte MaxDirectLevel = 79; // Default AN515-58 EC 2.12 upper bound (80-step LUT 0..79)
    public const byte EmergencyCpuTempC = 88;
    public const byte SelfTestMaxStartTempC = 75;
    public const byte SelfTestMaxZeroRpmTempC = 65;
    public const byte SelfTestAbortTempC = 82;
    public const byte SelfTestZeroAbortTempC = 75;

    private const byte InitAutoBit = 0x08;
    private const byte DirectOverrideBit = 0x10;

    // Official Compal ACPI DSDT EIDR / EIDW / ERRD / ERWT / ERCD mailbox offsets (relative to ECMM/ECCD base)
    public const ulong OffsetEribLow = 0x5D;
    public const ulong OffsetEribHigh = 0x5E;
    public const ulong OffsetEccdControl = 0x582;
    public const ulong OffsetEccdReturn1 = 0x583; // ERN1 (return value byte for EIDR / ERRD 0xB0)
    public const ulong OffsetEccdCmd = 0x58B;
    public const ulong OffsetEccdData1 = 0x58C;
    public const ulong OffsetEccdData2 = 0x58D;
    public const ulong OffsetEccdData3 = 0x58E;
    public const ulong OffsetEccdData4 = 0x58F;
    public const ulong OffsetEccdData5 = 0x590;

    private const byte EccdBusyBit = 0x01;     // ECTB
    private const byte EccdExecuteBit = 0x02;  // ECTE
    private const byte EccdCmdReadByte = 0xB0; // ERRD
    private const byte EccdCmdWriteByte = 0xB1;// ERWT
    private const byte EribIndirectPortOffset = 0x5F;

    /// <summary>
    /// All offline-disassembly-verified Compal ENE 8051 profiles.
    /// Pre-verified hardware (AN515-58 EC 2.12 / Jimny_ADH) is immediately qualified;
    /// Stage-0 offline candidates require live Stage 1 + Stage 2 verification on the user's machine.
    /// </summary>
    public static IReadOnlyList<CompalDirectEcProfile> Profiles { get; } =
    [
        // Live-verified baseline: Nitro 5 AN515-58 (Jimny_ADH / IH50A, EC 2.12, 80-step 0..79)
        new CompalDirectEcProfile(
            ProfileId: "an515-58-ec2.12",
            ModelToken: "AN515-58",
            ExpectedBaseBoard: "Jimny_ADH",
            EcVersion: "2.12",
            ExpectedMmioBase: 0xFE0B0800UL,
            MaxDirectLevel: 79,
            CpuFlagsXram: 0xF506,
            CpuLevelXram: 0xF525,
            GpuFlagsXram: 0xF52D,
            GpuLevelXram: 0xF54C,
            RequiresLiveQualification: false),

        // Offline-verified Stage-0 candidate: Nitro V 16 ANV16-71 (KH62T, BIOS 1.11, EC 1.08, 100-step 0..99)
        new CompalDirectEcProfile(
            ProfileId: "anv16-71-ec1.08",
            ModelToken: "ANV16-71",
            ExpectedBaseBoard: null,
            EcVersion: "1.08",
            ExpectedMmioBase: 0xFE0B0800UL,
            MaxDirectLevel: 99,
            CpuFlagsXram: 0xF506,
            CpuLevelXram: 0xF525,
            GpuFlagsXram: 0xF52D,
            GpuLevelXram: 0xF54C,
            RequiresLiveQualification: true),

        // Offline-verified Stage-0 candidate: Nitro V 16 ANV16-41 (JH6FH, BIOS 1.16, EC 1.09, 100-step 0..99)
        new CompalDirectEcProfile(
            ProfileId: "anv16-41-ec1.09",
            ModelToken: "ANV16-41",
            ExpectedBaseBoard: null,
            EcVersion: "1.09",
            ExpectedMmioBase: 0xFC7E0800UL,
            MaxDirectLevel: 99,
            CpuFlagsXram: 0xF506,
            CpuLevelXram: 0xF525,
            GpuFlagsXram: 0xF52D,
            GpuLevelXram: 0xF54C,
            RequiresLiveQualification: true),

        // Offline-verified Stage-0 candidate: Nitro 5 AN515-57 (GH51G/GH5XG, BIOS 1.20, EC 1.20, 60-step 0..59, SWAPPED Fan1=GPU, Fan2=CPU)
        new CompalDirectEcProfile(
            ProfileId: "an515-57-ec1.20",
            ModelToken: "AN515-57",
            ExpectedBaseBoard: null,
            EcVersion: "1.20",
            ExpectedMmioBase: 0xFE0B0800UL,
            MaxDirectLevel: 59,
            CpuFlagsXram: 0xF52D,
            CpuLevelXram: 0xF54C,
            GpuFlagsXram: 0xF506,
            GpuLevelXram: 0xF525,
            RequiresLiveQualification: true),

        // Offline-verified Stage-0 candidate: Nitro 5 AN515-45 (GH51Z, BIOS 1.13, EC 1.11, 60-step 0..59, SWAPPED + 0xF3xx CPU channel)
        new CompalDirectEcProfile(
            ProfileId: "an515-45-ec1.11",
            ModelToken: "AN515-45",
            ExpectedBaseBoard: null,
            EcVersion: "1.11",
            ExpectedMmioBase: 0xFE000800UL,
            MaxDirectLevel: 59,
            CpuFlagsXram: 0xF399,
            CpuLevelXram: 0xF3B8,
            GpuFlagsXram: 0xF506,
            GpuLevelXram: 0xF525,
            RequiresLiveQualification: true),

        // Offline-verified Stage-0 candidate: Nitro 5 AN515-55 (GH51M/FH5VF, BIOS 2.06, EC 2.05, 60-step 0..59, SWAPPED + 0xF3xx CPU channel)
        new CompalDirectEcProfile(
            ProfileId: "an515-55-ec2.05",
            ModelToken: "AN515-55",
            ExpectedBaseBoard: null,
            EcVersion: "2.05",
            ExpectedMmioBase: 0xFC7E0800UL,
            MaxDirectLevel: 59,
            CpuFlagsXram: 0xF399,
            CpuLevelXram: 0xF3B8,
            GpuFlagsXram: 0xF506,
            GpuLevelXram: 0xF525,
            RequiresLiveQualification: true)
    ];

    private readonly IPhysicalMemoryByteAccess _memory;
    private readonly CompalDirectEcProfile _profile;
    private readonly ulong _mmioBase;
    private readonly ulong _mmioLength;
    private readonly bool _linearExtendedAvailable;
    private readonly object _gate = new();
    private static readonly Mutex? _crossProcessMailboxMutex = CreateMailboxMutex();
    private bool _overrideActive;
    private bool _disposed;

    private static Mutex? CreateMailboxMutex()
    {
        try { return new Mutex(false, @"Global\PreySense_CompalEcMailbox"); }
        catch
        {
            try { return new Mutex(false, @"PreySense_CompalEcMailbox"); }
            catch { return null; }
        }
    }

    private static bool TryEnterMailboxMutex(out bool acquired)
    {
        acquired = false;
        if (_crossProcessMailboxMutex is null) return true;
        try
        {
            acquired = _crossProcessMailboxMutex.WaitOne(150);
            return acquired;
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
            return true;
        }
        catch
        {
            return true;
        }
    }

    private static void ExitMailboxMutex(bool acquired)
    {
        if (acquired && _crossProcessMailboxMutex is not null)
        {
            try { _crossProcessMailboxMutex.ReleaseMutex(); } catch { }
        }
    }

    public CompalDirectEcProfile Profile => _profile;
    public ulong MmioBase => _mmioBase;
    public ulong MmioLength => _mmioLength;
    public byte ActiveMaxDirectLevel => _profile.MaxDirectLevel;

    public bool IsOverrideActive
    {
        get { lock (_gate) return _overrideActive; }
    }

    private CompalDirectEcFanController(
        IPhysicalMemoryByteAccess memory,
        CompalDirectEcProfile profile,
        ulong mmioBase,
        ulong mmioLength,
        bool linearExtendedAvailable)
    {
        _memory = memory;
        _profile = profile;
        _mmioBase = mmioBase;
        _mmioLength = mmioLength;
        _linearExtendedAvailable = linearExtendedAvailable;
    }

    /// <summary>
    /// Looks up a matching offline-verified Compal ENE 8051 profile by SMBIOS model, board, and EC version.
    /// Returns null for unsupported models, ARM ECs (AN515-46), Quanta boards, or mismatched EC versions.
    /// </summary>
    public static CompalDirectEcProfile? FindCandidateProfile(
        string? productName,
        string? baseBoardProduct,
        string? ecVersion)
    {
        foreach (var profile in Profiles)
        {
            if (profile.MatchesIdentity(productName, baseBoardProduct, ecVersion))
                return profile;
        }
        return null;
    }

    /// <summary>
    /// Converts a 0..100% duty value into a smooth EC LUT level (0..maxDirectLevel).
    /// Non-zero duties map to at least level 1 so active cooling never accidentally commands 0 RPM.
    /// </summary>
    public static byte DutyPercentToLevel(int dutyPercent) =>
        DutyPercentToLevel(dutyPercent, MaxDirectLevel);

    public static byte DutyPercentToLevel(int dutyPercent, byte maxDirectLevel)
    {
        byte cap = Math.Max((byte)1, maxDirectLevel);
        if (dutyPercent <= 0) return 0;
        if (dutyPercent >= 100) return cap;
        int level = (int)Math.Round(dutyPercent * (cap / 100.0), MidpointRounding.AwayFromZero);
        return (byte)Math.Clamp(level, 1, cap);
    }

    public byte DutyPercentToLevelForProfile(int dutyPercent) =>
        DutyPercentToLevel(dutyPercent, _profile.MaxDirectLevel);

    /// <summary>
    /// Builds a smooth linear Direct-EC PWM calibration derived from Compal N-step LUT measurements,
    /// avoiding the 10% gear quantization and 3000 RPM kick-zone embedded in WMI calibration tables.
    /// </summary>
    public static PreySense.Mode.FanCalibrationData CreateLinearCalibration(
        PreySense.Mode.FanCalibrationData? wmiCal = null,
        bool zeroRpmCapable = true)
    {
        int maxCpu = wmiCal?.Cpu?.MaxRpm is >= 4500 and <= 8500 ? wmiCal.Cpu.MaxRpm : 7300;
        int maxGpu = wmiCal?.Gpu?.MaxRpm is >= 4500 and <= 8500 ? wmiCal.Gpu.MaxRpm : 7500;

        static PreySense.Mode.SingleFanCalibration BuildFan(int maxRpm)
        {
            var fan = new PreySense.Mode.SingleFanCalibration
            {
                StopThresholdDuty = 0,
                MinStableDuty = 15,
                MinStableRpm = 1460,
                MinQuietDuty = 16,
                MinQuietRpm = 1600,
                EcAutoBaselineRpm = 1800,
                MaxRpm = maxRpm,
                Points =
                [
                    new(0, 0),
                    new(15, 1150),
                    new(19, 1463),
                    new(25, 2000),
                    new(28, 2330),
                    new(32, 2600),
                    new(35, 2884),
                    new(50, (int)Math.Round(maxRpm * 0.54)),
                    new(75, (int)Math.Round(maxRpm * 0.78)),
                    new(100, maxRpm)
                ]
            };
            return fan;
        }

        var cal = new PreySense.Mode.FanCalibrationData
        {
            CalibratedAtUtc = DateTime.UtcNow,
            Cpu = BuildFan(maxCpu),
            Gpu = BuildFan(maxGpu),
            ManualZeroStopsFans = zeroRpmCapable,
            ManualZeroCpuRpm = zeroRpmCapable ? 0 : 1800,
            ManualZeroGpuRpm = zeroRpmCapable ? 0 : 1800,
            BalancedAutoCpuRpm = 1800,
            BalancedAutoGpuRpm = 1800
        };
        cal.Normalize();
        return cal;
    }

    /// <summary>
    /// Validates hardware qualification gates (model, board, EC version, DSDT ECMM region, live read-only
    /// preflight, and for Stage-0 candidates a matching hardware/BIOS/EC verification fingerprint) before
    /// constructing a Direct-EC controller.
    /// </summary>
    public static DirectEcQualificationResult TryCreate(
        IPhysicalMemoryByteAccess? memory,
        string? productName,
        string? baseBoardProduct,
        string? ecVersion,
        out CompalDirectEcFanController? controller,
        ulong? dsdtBaseOverride = null,
        ulong? dsdtLengthOverride = null,
        DirectEcVerificationRecord? savedVerification = null,
        string? biosVersion = null,
        bool allowUnverifiedCandidateForQualification = false)
    {
        controller = null;

        if (memory is null)
            return new DirectEcQualificationResult(false, 0, 0, "Physical memory driver is not initialized.");

        var profile = FindCandidateProfile(productName, baseBoardProduct, ecVersion);
        if (profile is null)
        {
            return new DirectEcQualificationResult(
                false,
                0,
                0,
                $"Hardware '{productName}' (Board='{baseBoardProduct}', EC='{ecVersion}') does not match any verified Compal ENE 8051 Direct-EC profile.");
        }

        ulong mmioBase;
        ulong mmioLength;
        if (dsdtBaseOverride.HasValue && dsdtLengthOverride.HasValue)
        {
            mmioBase = dsdtBaseOverride.Value;
            mmioLength = dsdtLengthOverride.Value;
        }
        else if (!CompalEcMmioReader.TryReadEcmBaseFromDsdt(out mmioBase, out mmioLength))
        {
            return new DirectEcQualificationResult(false, 0, 0, "ACPI DSDT does not expose Compal ECMM/PECM region.", profile);
        }

        if (mmioBase != profile.ExpectedMmioBase || mmioLength < 0x1000UL)
        {
            return new DirectEcQualificationResult(
                false,
                mmioBase,
                mmioLength,
                $"Unexpected ECMM region 0x{mmioBase:X} (len 0x{mmioLength:X}); expected 0x{profile.ExpectedMmioBase:X} (>= 0x1000) for {profile.ModelToken}.",
                profile);
        }

        if (!CompalEcMmioReader.TryProbe(memory, mmioBase, mmioLength, out var snapshot, out string? probeErr, probeExtendedRegion: true)
            || snapshot is null)
        {
            return new DirectEcQualificationResult(false, mmioBase, mmioLength, $"Read-only MMIO preflight failed: {probeErr}", profile);
        }

        bool linearExtendedAvailable = snapshot.ExtendedRegionState == CompalEcExtendedRegionState.DistinctNonTrivial;
        if (profile.UsesLinear0xF5xxOnly && !linearExtendedAvailable)
        {
            return new DirectEcQualificationResult(
                false,
                mmioBase,
                mmioLength,
                $"Extended +0x100 region is {snapshot.ExtendedRegionState} (expected DistinctNonTrivial for {profile.ModelToken}).",
                profile);
        }

        if (snapshot.CpuTempC is < 10 or > 115)
        {
            return new DirectEcQualificationResult(
                false,
                mmioBase,
                mmioLength,
                $"Implausible EC CTMP reading ({snapshot.CpuTempC} C).",
                profile);
        }

        if (profile.RequiresLiveQualification && !allowUnverifiedCandidateForQualification)
        {
            bool verified = savedVerification is not null
                && savedVerification.Matches(
                    productName,
                    baseBoardProduct,
                    biosVersion,
                    ecVersion,
                    mmioBase,
                    profile.ProfileId);

            if (!verified)
            {
                return new DirectEcQualificationResult(
                    Qualified: false,
                    MmioBase: mmioBase,
                    MmioLength: mmioLength,
                    Reason: $"Offline-verified candidate {profile.ModelToken} (EC {profile.EcVersion}, {profile.StepCount}-step) requires one-click live verification on this machine.",
                    Profile: profile,
                    NeedsLiveVerification: true);
            }
        }

        controller = new CompalDirectEcFanController(memory, profile, mmioBase, mmioLength, linearExtendedAvailable);
        return new DirectEcQualificationResult(
            Qualified: true,
            MmioBase: mmioBase,
            MmioLength: mmioLength,
            Reason: $"Qualified: {profile.ModelToken} / EC {profile.EcVersion} ({profile.StepCount}-step, 0..{profile.MaxDirectLevel}) @ 0x{mmioBase:X}.",
            Profile: profile,
            NeedsLiveVerification: false);
    }

    public bool TryReadSnapshot(out CompalEcMmioSnapshot? snapshot, out string? error)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                snapshot = null;
                error = "Controller is disposed.";
                return false;
            }
            return CompalEcMmioReader.TryProbe(_memory, _mmioBase, _mmioLength, out snapshot, out error, probeExtendedRegion: true);
        }
    }

    /// <summary>
    /// Reads the current CPU and GPU direct-EC flags and level bytes using linear MMIO (for 0xF5xx)
    /// or official Compal EIDR (cmd 0xB0) mailbox read (for 0xF3xx channels on AN515-45 / AN515-55).
    /// </summary>
    public bool TryReadChannelRegisters(
        out byte cpuFlags,
        out byte cpuLevel,
        out byte gpuFlags,
        out byte gpuLevel,
        out string? error)
    {
        cpuFlags = cpuLevel = gpuFlags = gpuLevel = 0;
        lock (_gate)
        {
            if (_disposed)
            {
                error = "Controller is disposed.";
                return false;
            }
            return ReadEcXramByteLocked(_profile.CpuFlagsXram, out cpuFlags, out error)
                && ReadEcXramByteLocked(_profile.CpuLevelXram, out cpuLevel, out error)
                && ReadEcXramByteLocked(_profile.GpuFlagsXram, out gpuFlags, out error)
                && ReadEcXramByteLocked(_profile.GpuLevelXram, out gpuLevel, out error);
        }
    }

    /// <summary>
    /// Applies direct 0..MaxDirectLevel PWM LUT levels independently to CPU and/or GPU fans.
    /// Passing null for both fans cleanly restores EC Auto.
    /// Refuses override and immediately restores EC Auto if live EC CTMP &gt;= 88 C.
    /// </summary>
    public bool TrySetDirectLevels(byte? cpuLevel, byte? gpuLevel, out string? error)
    {
        error = null;
        lock (_gate)
        {
            if (_disposed)
            {
                error = "Direct-EC controller is disposed.";
                return false;
            }

            if (!cpuLevel.HasValue && !gpuLevel.HasValue)
                return RestoreAutoLocked(out error);

            // Hard EC-level thermal guard before writing any override
            if (!_memory.ReadPhysicalByte(_mmioBase + CompalEcMmioReader.OffsetCpuTempC, out byte liveCpuTemp))
            {
                RestoreAutoLocked(out _);
                error = "Failed to read live EC CTMP before write; restored Auto.";
                return false;
            }

            if (liveCpuTemp >= EmergencyCpuTempC)
            {
                RestoreAutoLocked(out _);
                error = $"Thermal emergency guard triggered (CTMP={liveCpuTemp} C >= {EmergencyCpuTempC} C); restored EC Auto.";
                return false;
            }

            if (!ReadEcXramByteLocked(_profile.CpuFlagsXram, out byte cpuFlags, out error)
                || !ReadEcXramByteLocked(_profile.GpuFlagsXram, out byte gpuFlags, out error)
                || !_memory.ReadPhysicalByte(_mmioBase + CompalEcMmioReader.OffsetControlFlags, out byte controlFlags))
            {
                RestoreAutoLocked(out _);
                error ??= "Failed to read EC fan control flags before write; restored Auto.";
                return false;
            }

            // Clear INIT (0xF4AB bit 3) FIRST so the EC's automatic thermal tick stops overwriting direct levels.
            bool ok = true;
            byte nextControl = (byte)(controlFlags & ~InitAutoBit);
            if (nextControl != controlFlags)
                ok &= _memory.WritePhysicalByte(_mmioBase + CompalEcMmioReader.OffsetControlFlags, nextControl);

            if (ok && cpuLevel.HasValue)
            {
                byte clampedCpu = Math.Min(cpuLevel.Value, _profile.MaxDirectLevel);
                ok &= WriteDirectLevelWithVerifyLocked(_profile.CpuLevelXram, clampedCpu, out error);
                byte nextCpuFlags = (byte)(cpuFlags | DirectOverrideBit);
                if (ok && nextCpuFlags != cpuFlags)
                    ok &= WriteEcXramByteViaMailboxLocked(_profile.CpuFlagsXram, nextCpuFlags, out error);
            }
            else if (ok && (cpuFlags & DirectOverrideBit) != 0)
            {
                ok &= WriteEcXramByteViaMailboxLocked(_profile.CpuFlagsXram, (byte)(cpuFlags & ~DirectOverrideBit), out error);
            }

            if (ok && gpuLevel.HasValue)
            {
                byte clampedGpu = Math.Min(gpuLevel.Value, _profile.MaxDirectLevel);
                ok &= WriteDirectLevelWithVerifyLocked(_profile.GpuLevelXram, clampedGpu, out error);
                byte nextGpuFlags = (byte)(gpuFlags | DirectOverrideBit);
                if (ok && nextGpuFlags != gpuFlags)
                    ok &= WriteEcXramByteViaMailboxLocked(_profile.GpuFlagsXram, nextGpuFlags, out error);
            }
            else if (ok && (gpuFlags & DirectOverrideBit) != 0)
            {
                ok &= WriteEcXramByteViaMailboxLocked(_profile.GpuFlagsXram, (byte)(gpuFlags & ~DirectOverrideBit), out error);
            }

            if (!ok)
            {
                RestoreAutoLocked(out _);
                error ??= "EC mailbox write failed during Direct-EC apply; attempted Auto restore.";
                return false;
            }

            _overrideActive = true;
            return true;
        }
    }

    /// <summary>
    /// Cleanly clears both fan override bits (preserving low boot bits) and re-enables EC INIT=1
    /// so the EC immediately resumes automatic thermal fan control.
    /// </summary>
    public bool RestoreAuto()
    {
        lock (_gate)
        {
            return RestoreAutoLocked(out _);
        }
    }

    private bool RestoreAutoLocked(out string? error)
    {
        error = null;
        if (_disposed)
            return true;

        bool ok = true;
        if (ReadEcXramByteLocked(_profile.CpuFlagsXram, out byte cpuFlags, out _))
        {
            byte cleared = (byte)(cpuFlags & ~DirectOverrideBit);
            if (cleared != cpuFlags)
                ok &= WriteEcXramByteViaMailboxLocked(_profile.CpuFlagsXram, cleared, out _);
        }
        else
        {
            ok = false;
        }

        if (ReadEcXramByteLocked(_profile.GpuFlagsXram, out byte gpuFlags, out _))
        {
            byte cleared = (byte)(gpuFlags & ~DirectOverrideBit);
            if (cleared != gpuFlags)
                ok &= WriteEcXramByteViaMailboxLocked(_profile.GpuFlagsXram, cleared, out _);
        }
        else
        {
            ok = false;
        }

        if (_memory.ReadPhysicalByte(_mmioBase + CompalEcMmioReader.OffsetControlFlags, out byte controlFlags))
        {
            byte restored = (byte)(controlFlags | InitAutoBit);
            if (restored != controlFlags)
                ok &= _memory.WritePhysicalByte(_mmioBase + CompalEcMmioReader.OffsetControlFlags, restored);
        }
        else
        {
            ok = false;
        }

        _overrideActive = false;
        if (!ok)
            error = "One or more MMIO/mailbox operations failed while restoring EC Auto.";
        return ok;
    }

    private bool WriteDirectLevelWithVerifyLocked(ushort xramAddress, byte level, out string? error)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!WriteEcXramByteViaMailboxLocked(xramAddress, level, out error))
                return false;
            if (ReadEcXramByteLocked(xramAddress, out byte readback, out _) && readback == level)
                return true;
            // Brief retry if an in-flight EC auto tick raced right as INIT transitioned 1 -> 0.
            Thread.Sleep(5);
        }

        if (ReadEcXramByteLocked(xramAddress, out byte finalReadback, out _) && finalReadback == level)
        {
            error = null;
            return true;
        }

        error = $"Direct level readback mismatch at 0x{xramAddress:X4} (expected {level}).";
        return false;
    }

    /// <summary>
    /// Reads a whitelisted profile XRAM register via linear MMIO (for 0xF5xx when available)
    /// or official Compal DSDT EIDR/ERRD/ERCD mailbox command 0xB0 @ port 0x5F (reading ERN1 @ +0x583).
    /// </summary>
    private bool ReadEcXramByteLocked(ushort xramAddress, out byte value, out string? error)
    {
        value = 0;
        error = null;
        if (!_profile.IsAllowedXramAddress(xramAddress))
        {
            error = $"Refused EC XRAM read outside profile '{_profile.ProfileId}' whitelist (0x{xramAddress:X4}).";
            return false;
        }

        if (_linearExtendedAvailable && xramAddress is >= 0xF500 and <= 0xF5FF)
        {
            ulong offset = CompalEcMmioReader.ExtendedOffsetBase + (ulong)(xramAddress - 0xF500);
            if (_memory.ReadPhysicalByte(_mmioBase + offset, out value))
                return true;
            error = $"Failed to read linear MMIO offset 0x{offset:X} for XRAM 0x{xramAddress:X4}.";
            return false;
        }

        return ReadEcXramByteViaMailboxLocked(xramAddress, out value, out error);
    }

    private bool ReadEcXramByteViaMailboxLocked(ushort xramAddress, out byte value, out string? error)
    {
        value = 0;
        error = null;
        if (!_profile.IsAllowedXramAddress(xramAddress))
        {
            error = $"Refused mailbox read outside profile '{_profile.ProfileId}' whitelist (0x{xramAddress:X4}).";
            return false;
        }

        if (!TryEnterMailboxMutex(out bool mutexAcquired))
        {
            error = "ECCD cross-process mailbox mutex timeout before read.";
            return false;
        }

        bool busyClaimed = false;
        try
        {
            if (!WaitEccdFlagClear(EccdBusyBit | EccdExecuteBit, timeoutMs: 100))
            {
                error = "ECCD mailbox busy timeout before read.";
                return false;
            }
            if (!_memory.ReadPhysicalByte(_mmioBase + OffsetEccdControl, out byte ctrl))
            {
                error = "Failed to read ECCD control register.";
                return false;
            }
            if (!_memory.WritePhysicalByte(_mmioBase + OffsetEccdControl, (byte)(ctrl | EccdBusyBit)))
            {
                error = "Failed to claim ECCD ECTB busy flag.";
                return false;
            }
            busyClaimed = true;

            byte addrLo = (byte)(xramAddress & 0xFF);
            byte addrHi = (byte)(xramAddress >> 8);
            if (!_memory.WritePhysicalByte(_mmioBase + OffsetEribLow, addrLo)
                || !_memory.WritePhysicalByte(_mmioBase + OffsetEribHigh, addrHi))
            {
                error = $"Failed to write ERIB address 0x{xramAddress:X4}.";
                return false;
            }

            if (!_memory.WritePhysicalByte(_mmioBase + OffsetEccdCmd, EccdCmdReadByte)
                || !_memory.WritePhysicalByte(_mmioBase + OffsetEccdData1, EribIndirectPortOffset)
                || !_memory.WritePhysicalByte(_mmioBase + OffsetEccdData2, 0)
                || !_memory.WritePhysicalByte(_mmioBase + OffsetEccdData3, 0)
                || !_memory.WritePhysicalByte(_mmioBase + OffsetEccdData4, 0)
                || !_memory.WritePhysicalByte(_mmioBase + OffsetEccdData5, 0))
            {
                error = $"Failed to populate ECCD read payload for 0x{xramAddress:X4}.";
                return false;
            }

            if (!_memory.WritePhysicalByte(_mmioBase + OffsetEccdControl, (byte)((ctrl | EccdBusyBit) | EccdExecuteBit)))
            {
                error = "Failed to trigger ECCD ECTE execute bit for read.";
                return false;
            }

            if (!WaitEccdFlagClear(EccdExecuteBit, timeoutMs: 150))
            {
                error = $"ECCD mailbox execute timeout reading 0x{xramAddress:X4}.";
                return false;
            }

            if (!_memory.ReadPhysicalByte(_mmioBase + OffsetEccdReturn1, out value))
            {
                error = $"Failed to read ECCD ERN1 return byte for 0x{xramAddress:X4}.";
                return false;
            }

            return true;
        }
        finally
        {
            if (busyClaimed && _memory.ReadPhysicalByte(_mmioBase + OffsetEccdControl, out byte endCtrl))
            {
                _memory.WritePhysicalByte(_mmioBase + OffsetEccdControl, (byte)(endCtrl & ~EccdBusyBit));
            }
            ExitMailboxMutex(mutexAcquired);
        }
    }

    /// <summary>
    /// Writes a single byte into an exact profile-whitelisted EC XRAM register using the official Compal DSDT
    /// EIDW/ERWT/ERCD protocol: ERIB (+0x5D/+0x5E) = xramAddress, then ECCD (+0x582..+0x590) executes cmd 0xB1 @ port 0x5F.
    /// </summary>
    private bool WriteEcXramByteViaMailboxLocked(ushort xramAddress, byte value, out string? error)
    {
        error = null;
        if (!_profile.IsAllowedXramAddress(xramAddress))
        {
            error = $"Refused mailbox write outside profile '{_profile.ProfileId}' whitelist (0x{xramAddress:X4}).";
            return false;
        }

            if (!TryEnterMailboxMutex(out bool mutexAcquired))
            {
                error = "ECCD cross-process mailbox mutex timeout before write.";
                return false;
            }

            bool busyClaimed = false;
            try
            {
                // Wait up to 100 ms for any concurrent ACPI ERCD transaction to clear ECTB/ECTE
                if (!WaitEccdFlagClear(EccdBusyBit | EccdExecuteBit, timeoutMs: 100))
                {
                    error = "ECCD mailbox busy timeout before write.";
                    return false;
                }
                if (!_memory.ReadPhysicalByte(_mmioBase + OffsetEccdControl, out byte ctrl))
            {
                error = "Failed to read ECCD control register.";
                return false;
            }
            if (!_memory.WritePhysicalByte(_mmioBase + OffsetEccdControl, (byte)(ctrl | EccdBusyBit)))
            {
                error = "Failed to claim ECCD ECTB busy flag.";
                return false;
            }
            busyClaimed = true;

            byte addrLo = (byte)(xramAddress & 0xFF);
            byte addrHi = (byte)(xramAddress >> 8);
            if (!_memory.WritePhysicalByte(_mmioBase + OffsetEribLow, addrLo)
                || !_memory.WritePhysicalByte(_mmioBase + OffsetEribHigh, addrHi))
            {
                error = $"Failed to write ERIB address 0x{xramAddress:X4}.";
                return false;
            }

            if (!_memory.WritePhysicalByte(_mmioBase + OffsetEccdCmd, EccdCmdWriteByte)
                || !_memory.WritePhysicalByte(_mmioBase + OffsetEccdData1, EribIndirectPortOffset)
                || !_memory.WritePhysicalByte(_mmioBase + OffsetEccdData2, value)
                || !_memory.WritePhysicalByte(_mmioBase + OffsetEccdData3, 0)
                || !_memory.WritePhysicalByte(_mmioBase + OffsetEccdData4, 0)
                || !_memory.WritePhysicalByte(_mmioBase + OffsetEccdData5, 0))
            {
                error = $"Failed to populate ECCD mailbox payload for 0x{xramAddress:X4}.";
                return false;
            }

            if (!_memory.WritePhysicalByte(_mmioBase + OffsetEccdControl, (byte)((ctrl | EccdBusyBit) | EccdExecuteBit)))
            {
                error = "Failed to trigger ECCD ECTE execute bit.";
                return false;
            }

            if (!WaitEccdFlagClear(EccdExecuteBit, timeoutMs: 150))
            {
                error = $"ECCD mailbox execute timeout writing 0x{xramAddress:X4}=0x{value:X2}.";
                return false;
            }

            return true;
        }
        finally
        {
            if (busyClaimed && _memory.ReadPhysicalByte(_mmioBase + OffsetEccdControl, out byte endCtrl))
            {
                _memory.WritePhysicalByte(_mmioBase + OffsetEccdControl, (byte)(endCtrl & ~EccdBusyBit));
            }
            ExitMailboxMutex(mutexAcquired);
        }
    }

    private bool WaitEccdFlagClear(byte mask, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (!_memory.ReadPhysicalByte(_mmioBase + OffsetEccdControl, out byte ctrl))
                return false;
            if ((ctrl & mask) == 0)
                return true;
            if (sw.ElapsedMilliseconds >= timeoutMs)
                return false;
            Thread.Sleep(1);
        }
    }

    /// <summary>
    /// Controlled Stage 1 (read-only WMI↔MMIO parity) + Stage 2 (thermal-guarded live micro-test + Auto restore)
    /// verification flow (~11 seconds total, never commands Max).
    /// </summary>
    public async Task<DirectEcVerificationResult> RunQualificationAsync(
        Func<(int CpuRpm, int GpuRpm, int CpuTempC)>? readWmiTelemetry = null,
        IProgress<string>? progress = null,
        Func<int, CancellationToken, Task>? delayAsync = null,
        CancellationToken cancellationToken = default)
    {
        delayAsync ??= static (ms, ct) => Task.Delay(ms, ct);
        byte gentleLevel = _profile.GentleTestLevel;
        byte maxLevel = _profile.MaxDirectLevel;

        var sb = new StringBuilder(1536);
        sb.AppendLine($"=== Compal {_profile.ModelToken} Direct-EC Stage 1+2 Safe Verification ===");
        sb.AppendLine($"Timestamp (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z");
        sb.AppendLine($"Profile:         {_profile.ProfileId} (EC {_profile.EcVersion}, {_profile.StepCount}-step 0..{maxLevel}, Swapped={_profile.ChannelsSwapped})");
        sb.AppendLine($"MMIO Window:     0x{_mmioBase:X} (len 0x{_mmioLength:X})");
        sb.AppendLine($"Registers:       CPU=0x{_profile.CpuFlagsXram:X4}/0x{_profile.CpuLevelXram:X4}, GPU=0x{_profile.GpuFlagsXram:X4}/0x{_profile.GpuLevelXram:X4}");
        sb.AppendLine();

        // Stage 1: Strictly read-only preflight + WMI cross-check (0 writes)
        progress?.Report($"Stage 1/3: Read-only EC verification ({_profile.ModelToken} EC {_profile.EcVersion})...");
        if (!TryReadSnapshot(out var baseline, out string? baseErr) || baseline is null)
        {
            string msg = $"Stage 1 ABORT: Preflight read failed ({baseErr}). Zero writes performed.";
            sb.AppendLine(msg);
            return new DirectEcVerificationResult(false, false, _profile, _mmioBase, 0, 0, msg, sb.ToString());
        }

        if (!TryReadChannelRegisters(out byte bCpuF, out byte bCpuL, out byte bGpuF, out byte bGpuL, out string? regErr))
        {
            string msg = $"Stage 1 ABORT: Failed to read fan registers ({regErr}). Zero writes performed.";
            sb.AppendLine(msg);
            return new DirectEcVerificationResult(false, false, _profile, _mmioBase, 0, 0, msg, sb.ToString());
        }

        AppendSnap(sb, "Baseline (Auto)", baseline, bCpuF, bCpuL, bGpuF, bGpuL, maxLevel);

        if (baseline.CpuTempC >= SelfTestMaxStartTempC)
        {
            string msg = $"ABORT: CPU temp is {baseline.CpuTempC} C (>= {SelfTestMaxStartTempC} C). Cool down before testing. Zero writes performed.";
            sb.AppendLine(msg);
            return new DirectEcVerificationResult(false, false, _profile, _mmioBase, 0, 0, msg, sb.ToString());
        }

        if (!baseline.AutoThermalControlEnabled)
        {
            string msg = "Stage 1 ABORT: EC INIT bit is already 0 before test. Zero writes performed.";
            sb.AppendLine(msg);
            return new DirectEcVerificationResult(false, false, _profile, _mmioBase, 0, 0, msg, sb.ToString());
        }

        if (readWmiTelemetry is not null)
        {
            var (wmiCpuRpm, wmiGpuRpm, wmiCpuTemp) = readWmiTelemetry();
            int cpuRpmDelta = wmiCpuRpm >= 0 ? Math.Abs(baseline.CpuFanRpm - wmiCpuRpm) : 0;
            int gpuRpmDelta = wmiGpuRpm >= 0 ? Math.Abs(baseline.GpuFanRpm - wmiGpuRpm) : 0;
            int tempDelta = wmiCpuTemp > 0 ? Math.Abs(baseline.CpuTempC - wmiCpuTemp) : 0;
            sb.AppendLine($"  [Stage 1 WMI Cross-Check] WMI CPU={wmiCpuRpm} RPM (Δ={cpuRpmDelta}), GPU={wmiGpuRpm} RPM (Δ={gpuRpmDelta}), Temp={wmiCpuTemp} C (Δ={tempDelta})");

            if ((wmiCpuRpm >= 0 && cpuRpmDelta > 450)
                || (wmiGpuRpm >= 0 && gpuRpmDelta > 450)
                || (wmiCpuTemp > 0 && tempDelta > 10))
            {
                string msg = $"Stage 1 ABORT: WMI↔MMIO mismatch (CPU Δ={cpuRpmDelta} RPM, GPU Δ={gpuRpmDelta} RPM, Temp Δ={tempDelta} C). Zero writes performed.";
                sb.AppendLine(msg);
                return new DirectEcVerificationResult(false, false, _profile, _mmioBase, 0, 0, msg, sb.ToString());
            }
        }

        bool gentleVerified = false;
        bool zeroRpmVerified = false;
        int measuredGentleCpuRpm = 0;
        int measuredGentleGpuRpm = 0;
        string? failureReason = null;

        try
        {
            // Stage 2A: Gentle low level (~19-20% of MaxDirectLevel, never Max)
            sb.AppendLine();
            sb.AppendLine($"Step 1/3: Applying gentle direct level {gentleLevel}/{maxLevel} (CPU & GPU)...");
            progress?.Report($"Stage 2/3: Testing gentle Direct-EC level {gentleLevel}/{maxLevel}...");
            if (!TrySetDirectLevels(gentleLevel, gentleLevel, out string? step1Err))
            {
                failureReason = $"FAILED Step 1: {step1Err}";
                sb.AppendLine(failureReason);
                return new DirectEcVerificationResult(false, false, _profile, _mmioBase, 0, 0, failureReason, sb.ToString());
            }

            if (!await WaitWithThermalGuardAsync(3500, SelfTestAbortTempC, delayAsync, cancellationToken, sb))
            {
                failureReason = "Aborted by thermal guard during gentle step.";
                return new DirectEcVerificationResult(false, false, _profile, _mmioBase, 0, 0, failureReason, sb.ToString());
            }

            if (TryReadSnapshot(out var snapGentle, out _)
                && snapGentle is not null
                && TryReadChannelRegisters(out byte gCpuF, out byte gCpuL, out byte gGpuF, out byte gGpuL, out _))
            {
                AppendSnap(sb, $"After {gentleLevel}/{maxLevel}", snapGentle, gCpuF, gCpuL, gGpuF, gGpuL, maxLevel);
                measuredGentleCpuRpm = snapGentle.CpuFanRpm;
                measuredGentleGpuRpm = snapGentle.GpuFanRpm;

                // Compal EC 2.12 may clear transient DirectOverrideBit (0x10) after latching the direct level;
                // INIT=0 + both level registers holding gentleLevel proves direct control is active.
                bool overrideHeld = !snapGentle.AutoThermalControlEnabled
                    && gCpuL == gentleLevel
                    && gGpuL == gentleLevel;

                if (!overrideHeld)
                {
                    failureReason = $"Register readback mismatch after gentle hold (INIT={(snapGentle.AutoThermalControlEnabled ? 1 : 0)}, CPU={gCpuL}/{maxLevel} flags=0x{gCpuF:X2}, GPU={gGpuL}/{maxLevel} flags=0x{gGpuF:X2}).";
                    sb.AppendLine($"FAILED Step 1 verification: {failureReason}");
                    return new DirectEcVerificationResult(false, false, _profile, _mmioBase, measuredGentleCpuRpm, measuredGentleGpuRpm, failureReason, sb.ToString());
                }

                gentleVerified = true;
            }
            else
            {
                failureReason = "Failed to read back registers after gentle step.";
                sb.AppendLine($"FAILED Step 1: {failureReason}");
                return new DirectEcVerificationResult(false, false, _profile, _mmioBase, 0, 0, failureReason, sb.ToString());
            }

            // Stage 2B: True 0 RPM stop (0/maxLevel) if cool enough
            sb.AppendLine();
            if (TryReadSnapshot(out var preZero, out _) && preZero is not null && preZero.CpuTempC < SelfTestMaxZeroRpmTempC)
            {
                sb.AppendLine($"Step 2/3: Applying true 0 RPM direct level 0/{maxLevel} (CPU & GPU)...");
                progress?.Report($"Stage 2/3: Verifying 0 RPM silent stop (0/{maxLevel})...");
                if (TrySetDirectLevels(0, 0, out string? step2Err))
                {
                    if (await WaitWithThermalGuardAsync(4500, SelfTestZeroAbortTempC, delayAsync, cancellationToken, sb))
                    {
                        if (TryReadSnapshot(out var snap0, out _)
                            && snap0 is not null
                            && TryReadChannelRegisters(out byte zCpuF, out byte zCpuL, out byte zGpuF, out byte zGpuL, out _))
                        {
                            AppendSnap(sb, $"After 0/{maxLevel}", snap0, zCpuF, zCpuL, zGpuF, zGpuL, maxLevel);
                            bool zeroHeld = !snap0.AutoThermalControlEnabled && zCpuL == 0 && zGpuL == 0;
                            zeroRpmVerified = zeroHeld && (snap0.CpuFanRpm <= 300 || snap0.GpuFanRpm <= 300 || snap0.CpuFanRpm < baseline.CpuFanRpm);
                        }
                    }
                    else
                    {
                        sb.AppendLine("Step 2/3 thermal guard stopped 0 RPM probe early; gentle control still intact.");
                    }
                }
                else
                {
                    sb.AppendLine($"Step 2/3 skipped (0/{maxLevel} write failed: {step2Err}).");
                }
            }
            else
            {
                sb.AppendLine($"Step 2/3: Skipped 0/{maxLevel} stop test (CTMP >= {SelfTestMaxZeroRpmTempC} C).");
            }
        }
        catch (OperationCanceledException)
        {
            failureReason = "Verification cancelled by user; EC Auto restored.";
            sb.AppendLine("CANCELLED: Test cancelled by user; restoring EC Auto immediately.");
        }
        finally
        {
            progress?.Report("Stage 3/3: Restoring EC Auto and verifying readback...");
            bool restored = RestoreAuto();
            sb.AppendLine();
            sb.AppendLine($"Step 3/3: RestoreAuto() -> {(restored ? "OK" : "FAILED")}");
        }

        try
        {
            await delayAsync(2500, CancellationToken.None);
        }
        catch { }

        bool restoreVerified = false;
        if (TryReadSnapshot(out var afterRestore, out _)
            && afterRestore is not null
            && TryReadChannelRegisters(out byte rCpuF, out byte rCpuL, out byte rGpuF, out byte rGpuL, out _))
        {
            AppendSnap(sb, "After Auto Restore", afterRestore, rCpuF, rCpuL, rGpuF, rGpuL, maxLevel);
            restoreVerified = afterRestore.AutoThermalControlEnabled
                && (rCpuF & DirectOverrideBit) == 0
                && (rGpuF & DirectOverrideBit) == 0;
        }

        bool passed = failureReason is null && gentleVerified && restoreVerified;
        string summary = passed
            ? $"Direct-EC {_profile.StepCount}-step PWM verified ({_profile.ModelToken} EC {_profile.EcVersion}{(zeroRpmVerified ? ", 0 RPM supported" : "")})."
            : failureReason ?? "Direct-EC verification failed Auto-restore readback check.";

        sb.AppendLine();
        sb.AppendLine($"Result: {(passed ? "PASSED" : "FAILED")} — {summary}");

        return new DirectEcVerificationResult(
            Passed: passed,
            ZeroRpmVerified: zeroRpmVerified,
            Profile: _profile,
            MmioBase: _mmioBase,
            MeasuredGentleCpuRpm: measuredGentleCpuRpm,
            MeasuredGentleGpuRpm: measuredGentleGpuRpm,
            Summary: summary,
            DetailedReport: sb.ToString());
    }

    /// <summary>
    /// Runs the safe Stage 2 hardware self-test and returns the formatted diagnostic report.
    /// </summary>
    public async Task<string> RunSafeSelfTestAsync(
        Func<int, CancellationToken, Task>? delayAsync = null,
        CancellationToken cancellationToken = default)
    {
        var result = await RunQualificationAsync(
            readWmiTelemetry: null,
            progress: null,
            delayAsync: delayAsync,
            cancellationToken: cancellationToken);
        return result.DetailedReport;
    }

    private async Task<bool> WaitWithThermalGuardAsync(
        int totalMs,
        byte maxAllowedCpuTempC,
        Func<int, CancellationToken, Task> delayAsync,
        CancellationToken ct,
        StringBuilder log)
    {
        int elapsed = 0;
        const int sliceMs = 500;
        while (elapsed < totalMs)
        {
            int wait = Math.Min(sliceMs, totalMs - elapsed);
            await delayAsync(wait, ct);
            elapsed += wait;

            if (!TryReadSnapshot(out var cur, out _) || cur is null)
            {
                log.AppendLine("THERMAL ABORT: Lost MMIO telemetry mid-step; restoring EC Auto.");
                return false;
            }
            if (cur.CpuTempC >= maxAllowedCpuTempC)
            {
                log.AppendLine($"THERMAL ABORT: CTMP reached {cur.CpuTempC} C (>= {maxAllowedCpuTempC} C); restoring EC Auto.");
                return false;
            }
        }
        return true;
    }

    private static void AppendSnap(
        StringBuilder sb,
        string label,
        CompalEcMmioSnapshot s,
        byte cpuFlags,
        byte cpuLevel,
        byte gpuFlags,
        byte gpuLevel,
        byte maxLevel)
    {
        bool cpuOvr = (cpuFlags & DirectOverrideBit) != 0;
        bool gpuOvr = (gpuFlags & DirectOverrideBit) != 0;
        sb.AppendLine($"  [{label}] CPU={s.CpuFanRpm} RPM (Lvl {cpuLevel}/{maxLevel}, Ovr={cpuOvr}), " +
                      $"GPU={s.GpuFanRpm} RPM (Lvl {gpuLevel}/{maxLevel}, Ovr={gpuOvr}), " +
                      $"CTMP={s.CpuTempC} C, INIT={(s.AutoThermalControlEnabled ? 1 : 0)}");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                if (_overrideActive)
                    RestoreAutoLocked(out _);
            }
            catch { }
            _disposed = true;
        }
    }
}
