using System;
using System.Runtime.InteropServices;

namespace PreySense.Core.Hardware;

public enum CompalEcExtendedRegionState
{
    NotProbed,
    ReadFailed,
    AllFF,
    AllZero,
    MirrorsPage0,
    DistinctNonTrivial
}

/// <summary>
/// Read-only snapshot of Compal Acer EC MMIO (ECMM @ 0xFE0B0800 -> EC XRAM 0xF400..0xF4FF)
/// plus non-destructive visibility probe of the extended +0x100..+0x14F window (EC XRAM 0xF500..0xF54F).
/// </summary>
public sealed record CompalEcMmioSnapshot(
    ulong MmioBase,
    ulong MmioLength,
    ushort CpuFanRpm,
    ushort GpuFanRpm,
    ushort Gpu2FanRpm,
    byte GpuFanBehaviorFlags,
    byte CpuFanBehaviorFlags,
    byte OperatingModeRaw,
    byte GpuModeRaw,
    byte CpuCustomPercent,
    byte GpuCustomPercent,
    byte Gpu2CustomPercent,
    byte FanTableIndex,
    byte ControlFlags,
    byte CpuTempC,
    byte Est1TempC,
    byte Est2TempC,
    byte Est3TempC,
    byte DynamicBoostLimit,
    CompalEcExtendedRegionState ExtendedRegionState,
    byte? Fan1AutoTargetRaw,
    byte? Fan1FlagsRaw,
    byte? Fan1DirectLevelRaw,
    byte? Fan2AutoTargetRaw,
    byte? Fan2FlagsRaw,
    byte? Fan2DirectLevelRaw)
{
    /// <summary>Bit 3 (0x08) of EC XRAM 0xF4AB = INIT (Auto thermal fan control active).</summary>
    public bool AutoThermalControlEnabled => (ControlFlags & 0x08) != 0;

    /// <summary>Bit 4 (0x10) of Fan 1 struct flags (0xF506) = direct manual PWM override active.</summary>
    public bool? Fan1DirectOverrideEnabled => Fan1FlagsRaw.HasValue ? (Fan1FlagsRaw.Value & 0x10) != 0 : null;

    /// <summary>Bit 4 (0x10) of Fan 2 struct flags (0xF52D) = direct manual PWM override active.</summary>
    public bool? Fan2DirectOverrideEnabled => Fan2FlagsRaw.HasValue ? (Fan2FlagsRaw.Value & 0x10) != 0 : null;
}

public sealed record CompalEcMmioProbeResult(
    bool DsdtFound,
    ulong MmioBase,
    ulong MmioLength,
    bool DriverAvailable,
    CompalEcMmioSnapshot? Snapshot,
    string? Note);

/// <summary>
/// Strictly read-only ACPI DSDT + physical MMIO reader for Compal Acer ECs (e.g. Nitro AN515-58 / Jimny_ADH).
/// Never issues any physical writes or EC mailbox commands.
/// </summary>
public static class CompalEcMmioReader
{
    public const ulong ExpectedAn51558Base = 0xFE0B0800UL;
    private const uint FirmwareAcpiTableProvider = 0x41435049; // 'ACPI'

    // EC XRAM 0xF400-relative offsets verified from Jimny_ADH DSDT + IH50A EC 2.12 disassembly
    public const ulong OffsetGpu2FanRpm = 0x11;
    public const ulong OffsetCpuFanRpm = 0x13;
    public const ulong OffsetGpuFanRpm = 0x15;
    public const ulong OffsetGpuFanBehavior = 0x21;
    public const ulong OffsetCpuFanBehavior = 0x22;
    public const ulong OffsetOperatingMode = 0x2C;
    public const ulong OffsetGpuMode = 0x2F;
    public const ulong OffsetCpuCustomPercent = 0x37;
    public const ulong OffsetGpuCustomPercent = 0x3A;
    public const ulong OffsetGpu2CustomPercent = 0x3B;
    public const ulong OffsetFanTableIndex = 0x5C;
    public const ulong OffsetControlFlags = 0xAB;
    public const ulong OffsetCpuTempC = 0xB0;
    public const ulong OffsetEst3TempC = 0xB2;
    public const ulong OffsetEst1TempC = 0xB6;
    public const ulong OffsetEst2TempC = 0xB7;
    public const ulong OffsetDynamicBoostLimit = 0xFA;

    // Candidate linear mapping of EC XRAM 0xF500..0xF54F at ECMM + 0x100..+0x14F (Stage 1 read-only check)
    public const ulong ExtendedOffsetBase = 0x100;
    public const int ExtendedProbeLength = 0x50;
    public const ulong OffsetExtFan1AutoTarget = 0x102;
    public const ulong OffsetExtFan1Flags = 0x106;
    public const ulong OffsetExtFan1DirectLevel = 0x125;
    public const ulong OffsetExtFan2AutoTarget = 0x129;
    public const ulong OffsetExtFan2Flags = 0x12D;
    public const ulong OffsetExtFan2DirectLevel = 0x14C;

    /// <summary>
    /// Locates the Compal EC MMIO SystemMemory OperationRegion ("ECMM", fallback "PECM") in the live ACPI DSDT
    /// and, when the physical-memory driver is available, reads a strictly read-only snapshot.
    /// </summary>
    public static CompalEcMmioProbeResult CollectProbe(
        IPhysicalMemoryByteAccess? memory,
        bool probeExtendedRegion = true)
    {
        if (!TryReadEcmBaseFromDsdt(out ulong mmioBase, out ulong mmioLength))
        {
            return new CompalEcMmioProbeResult(
                DsdtFound: false,
                MmioBase: 0,
                MmioLength: 0,
                DriverAvailable: memory is not null,
                Snapshot: null,
                Note: "No Compal ECMM/PECM SystemMemory OperationRegion in ACPI DSDT.");
        }

        if (memory is null)
        {
            return new CompalEcMmioProbeResult(
                DsdtFound: true,
                MmioBase: mmioBase,
                MmioLength: mmioLength,
                DriverAvailable: false,
                Snapshot: null,
                Note: "Kernel driver not initialized (run elevated to read live MMIO).");
        }

        if (TryProbe(memory, mmioBase, mmioLength, out var snapshot, out string? error, probeExtendedRegion))
        {
            return new CompalEcMmioProbeResult(
                DsdtFound: true,
                MmioBase: mmioBase,
                MmioLength: mmioLength,
                DriverAvailable: true,
                Snapshot: snapshot,
                Note: null);
        }

        return new CompalEcMmioProbeResult(
            DsdtFound: true,
            MmioBase: mmioBase,
            MmioLength: mmioLength,
            DriverAvailable: true,
            Snapshot: null,
            Note: error ?? "Physical MMIO read failed.");
    }

    /// <summary>
    /// Locates the Compal EC MMIO SystemMemory OperationRegion ("ECMM", fallback "PECM") in the live ACPI DSDT.
    /// Safe to call without administrator privileges.
    /// </summary>
    public static bool TryReadEcmBaseFromDsdt(out ulong baseAddress, out ulong regionLength)
    {
        baseAddress = 0;
        regionLength = 0;
        byte[]? dsdt;
        try { dsdt = GetAcpiTable("DSDT"); }
        catch { return false; }
        if (dsdt is null || dsdt.Length < 16)
            return false;

        return TryParseEcmBaseFromDsdt(dsdt, out baseAddress, out regionLength);
    }

    internal static bool TryParseEcmBaseFromDsdt(ReadOnlySpan<byte> dsdt, out ulong baseAddress, out ulong regionLength)
    {
        if (TryFindSystemMemoryOpRegion(dsdt, "ECMM"u8, out baseAddress, out regionLength)
            && IsPlausibleEcMmioBase(baseAddress, regionLength))
            return true;

        if (TryFindSystemMemoryOpRegion(dsdt, "PECM"u8, out baseAddress, out regionLength)
            && IsPlausibleEcMmioBase(baseAddress, regionLength))
            return true;

        baseAddress = 0;
        regionLength = 0;
        return false;
    }

    // Compal EC MMIO windows span 0xFC000000..0xFEFFFFFF (e.g. 0xFC7E0800 on ANV16-41/AN515-55,
    // 0xFE000800 on AN515-45, 0xFE0B0800 on AN515-57/AN515-58/ANV16-71).
    private static bool IsPlausibleEcMmioBase(ulong baseAddress, ulong regionLength) =>
        baseAddress >= 0xFC000000UL && baseAddress < 0xFF000000UL && regionLength >= 0x100UL;

    /// <summary>
    /// Performs a strictly read-only snapshot of the Compal EC MMIO page (0xF400..0xF4FF)
    /// and optionally probes whether the +0x100..+0x14F window (0xF500..0xF54F) is linearly exposed.
    /// </summary>
    public static bool TryProbe(
        IPhysicalMemoryByteAccess memory,
        ulong mmioBase,
        ulong mmioLength,
        out CompalEcMmioSnapshot? snapshot,
        out string? errorMessage,
        bool probeExtendedRegion = true)
    {
        snapshot = null;
        errorMessage = null;

        if (memory is null)
        {
            errorMessage = "Physical memory reader is null.";
            return false;
        }

        if (!IsPlausibleEcMmioBase(mmioBase, mmioLength))
        {
            errorMessage = $"MMIO base 0x{mmioBase:X} (len 0x{mmioLength:X}) is outside expected EC MMIO range.";
            return false;
        }

        byte[] page0 = new byte[0x100];
        for (int i = 0; i < page0.Length; i++)
        {
            if (!memory.ReadPhysicalByte(mmioBase + (ulong)i, out page0[i]))
            {
                errorMessage = $"ReadPhysicalByte failed at 0x{mmioBase + (ulong)i:X}.";
                return false;
            }
        }

        ushort ReadU16Le(ulong offset) => (ushort)(page0[offset] | (page0[offset + 1] << 8));

        var extState = CompalEcExtendedRegionState.NotProbed;
        byte? fan1Auto = null, fan1Flags = null, fan1Direct = null;
        byte? fan2Auto = null, fan2Flags = null, fan2Direct = null;

        if (probeExtendedRegion && mmioLength >= ExtendedOffsetBase + ExtendedProbeLength)
        {
            byte[] ext = new byte[ExtendedProbeLength];
            bool extOk = true;
            for (int i = 0; i < ext.Length; i++)
            {
                if (!memory.ReadPhysicalByte(mmioBase + ExtendedOffsetBase + (ulong)i, out ext[i]))
                {
                    extOk = false;
                    break;
                }
            }

            if (!extOk)
            {
                extState = CompalEcExtendedRegionState.ReadFailed;
            }
            else
            {
                extState = ClassifyExtendedRegion(page0.AsSpan(0, ExtendedProbeLength), ext);
                fan1Auto = ext[OffsetExtFan1AutoTarget - ExtendedOffsetBase];
                fan1Flags = ext[OffsetExtFan1Flags - ExtendedOffsetBase];
                fan1Direct = ext[OffsetExtFan1DirectLevel - ExtendedOffsetBase];
                fan2Auto = ext[OffsetExtFan2AutoTarget - ExtendedOffsetBase];
                fan2Flags = ext[OffsetExtFan2Flags - ExtendedOffsetBase];
                fan2Direct = ext[OffsetExtFan2DirectLevel - ExtendedOffsetBase];
            }
        }

        snapshot = new CompalEcMmioSnapshot(
            MmioBase: mmioBase,
            MmioLength: mmioLength,
            CpuFanRpm: ReadU16Le(OffsetCpuFanRpm),
            GpuFanRpm: ReadU16Le(OffsetGpuFanRpm),
            Gpu2FanRpm: ReadU16Le(OffsetGpu2FanRpm),
            GpuFanBehaviorFlags: page0[OffsetGpuFanBehavior],
            CpuFanBehaviorFlags: page0[OffsetCpuFanBehavior],
            OperatingModeRaw: page0[OffsetOperatingMode],
            GpuModeRaw: page0[OffsetGpuMode],
            CpuCustomPercent: page0[OffsetCpuCustomPercent],
            GpuCustomPercent: page0[OffsetGpuCustomPercent],
            Gpu2CustomPercent: page0[OffsetGpu2CustomPercent],
            FanTableIndex: page0[OffsetFanTableIndex],
            ControlFlags: page0[OffsetControlFlags],
            CpuTempC: page0[OffsetCpuTempC],
            Est1TempC: page0[OffsetEst1TempC],
            Est2TempC: page0[OffsetEst2TempC],
            Est3TempC: page0[OffsetEst3TempC],
            DynamicBoostLimit: page0[OffsetDynamicBoostLimit],
            ExtendedRegionState: extState,
            Fan1AutoTargetRaw: fan1Auto,
            Fan1FlagsRaw: fan1Flags,
            Fan1DirectLevelRaw: fan1Direct,
            Fan2AutoTargetRaw: fan2Auto,
            Fan2FlagsRaw: fan2Flags,
            Fan2DirectLevelRaw: fan2Direct);

        return true;
    }

    internal static CompalEcExtendedRegionState ClassifyExtendedRegion(ReadOnlySpan<byte> page0Prefix, ReadOnlySpan<byte> extendedSlice)
    {
        bool allFF = true;
        bool allZero = true;
        for (int i = 0; i < extendedSlice.Length; i++)
        {
            byte b = extendedSlice[i];
            if (b != 0xFF) allFF = false;
            if (b != 0x00) allZero = false;
        }

        if (allFF) return CompalEcExtendedRegionState.AllFF;
        if (allZero) return CompalEcExtendedRegionState.AllZero;
        if (page0Prefix.Length == extendedSlice.Length && page0Prefix.SequenceEqual(extendedSlice))
            return CompalEcExtendedRegionState.MirrorsPage0;
        return CompalEcExtendedRegionState.DistinctNonTrivial;
    }

    private static bool TryFindSystemMemoryOpRegion(
        ReadOnlySpan<byte> dsdt,
        ReadOnlySpan<byte> nameSeg4,
        out ulong baseAddress,
        out ulong regionLength)
    {
        baseAddress = 0;
        regionLength = 0;
        if (nameSeg4.Length != 4)
            return false;

        // DefOpRegion: ExtOp (0x5B) OpRegionOp (0x80) NameSeg[4] RegionSpace(0x00=SystemMemory) Offset Length
        for (int i = 0; i <= dsdt.Length - 9; i++)
        {
            if (dsdt[i] != 0x5B || dsdt[i + 1] != 0x80)
                continue;
            if (!dsdt.Slice(i + 2, 4).SequenceEqual(nameSeg4))
                continue;

            int p = i + 6;
            if (p >= dsdt.Length)
                return false;
            byte regionSpace = dsdt[p++];
            if (regionSpace != 0x00)
                continue;
            if (!TryReadAmlInteger(dsdt, ref p, out ulong offset))
                continue;
            if (!TryReadAmlInteger(dsdt, ref p, out ulong length))
                continue;

            baseAddress = offset;
            regionLength = length;
            return true;
        }

        return false;
    }

    private static bool TryReadAmlInteger(ReadOnlySpan<byte> data, ref int p, out ulong value)
    {
        value = 0;
        if (p >= data.Length) return false;
        byte op = data[p++];
        if (op == 0x00) { value = 0; return true; }
        if (op == 0x01) { value = 1; return true; }
        if (op == 0xFF) { value = 0xFFFFFFFFFFFFFFFFUL; return true; }
        return op switch
        {
            0x0A when p < data.Length => ReadLe(data, ref p, 1, out value),
            0x0B when p + 1 < data.Length => ReadLe(data, ref p, 2, out value),
            0x0C when p + 3 < data.Length => ReadLe(data, ref p, 4, out value),
            0x0E when p + 7 < data.Length => ReadLe(data, ref p, 8, out value),
            _ => false
        };

        static bool ReadLe(ReadOnlySpan<byte> buf, ref int index, int size, out ulong result)
        {
            result = 0;
            for (int i = 0; i < size; i++)
                result |= (ulong)buf[index++] << (8 * i);
            return true;
        }
    }

    private static byte[]? GetAcpiTable(string signature)
    {
        if (signature.Length != 4) return null;
        uint sig = (uint)(signature[0] | signature[1] << 8 | signature[2] << 16 | signature[3] << 24);
        uint size = GetSystemFirmwareTable(FirmwareAcpiTableProvider, sig, nint.Zero, 0);
        if (size == 0) return null;
        byte[] buffer = new byte[size];
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            uint written = GetSystemFirmwareTable(FirmwareAcpiTableProvider, sig, handle.AddrOfPinnedObject(), size);
            return written == 0 ? null : buffer;
        }
        finally { handle.Free(); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint provider, uint tableId, nint buffer, uint bufferSize);
}
