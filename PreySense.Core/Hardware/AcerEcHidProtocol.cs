using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace PreySense.Core.Hardware;

public enum EcHidCommand : ushort
{
    Status = 0x0000,
    Mode = 0x0001,
    OverclockProfile = 0x0002,
    Device = 0x000A
}

public enum EcHidStatus : byte
{
    Version = 0,
    BatteryBoost = 2,
    Adapter = 3,
    OverclockProfiles = 4,
    ModeCapability = 5,
    ModeLimit = 6,
    UsbCAdapter = 7
}

public readonly record struct EcHidVersion(byte First, byte Second)
{
    public bool EchoesStatusType => First > 0 || Second >= 6;
    public override string ToString() => $"{First}.{Second}";
}

public sealed record EcHidReply(ushort Status, ushort Command, byte[] Data)
{
    public bool Done => Status == AcerEcHidProtocol.StatusDone;
    public bool Final => Status is AcerEcHidProtocol.StatusDone or AcerEcHidProtocol.StatusUnsupported;
    public byte Byte(int offset) => offset < Data.Length ? Data[offset] : (byte)0;
    public ushort Word(int offset) => offset + 1 < Data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(offset)) : (ushort)0;
}

/// <summary>
/// Pure encoders/decoders for Acer's 2024+ EC HID feature report interface (VID 0x1025, PID 0x174B, UsagePage 0xFF05).
/// </summary>
public static class AcerEcHidProtocol
{
    public const ushort VendorId = 0x1025;
    public const ushort ProductId = 0x174B;
    public const ushort UsagePage = 0xFF05;
    public const ushort Usage = 0x0001;
    public const byte ReportId = 0xA0;
    public const int ReportLength = 65;

    public const ushort RequestHeader = 0xA000;
    public const ushort StatusDone = 0xE000;
    public const ushort StatusUnsupported = 0xE001;

    public const byte Get = 2;
    public const byte Set = 1;

    // Canonical Acer Quick Access mode order: Eco (0x06), Quiet (0x00), Balanced (0x01), Performance (0x04), Turbo (0x05)
    private static readonly byte[] ModeOrder = [0x06, 0x00, 0x01, 0x04, 0x05];

    public static byte[] Request(EcHidCommand command, byte function, params ReadOnlySpan<byte> data)
    {
        byte[] report = new byte[ReportLength];
        report[0] = ReportId;
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(1), RequestHeader);
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(3), (ushort)command);
        report[5] = function;
        if (!data.IsEmpty)
            data[..Math.Min(data.Length, report.Length - 6)].CopyTo(report.AsSpan(6));
        return report;
    }

    public static byte[] StatusRequest(EcHidStatus type) => Request(EcHidCommand.Status, (byte)type);
    public static byte[] ModeRequest() => Request(EcHidCommand.Mode, Get);
    public static byte[] SetModeRequest(byte value) => Request(EcHidCommand.Mode, Set, value);

    public static EcHidReply? Decode(ReadOnlySpan<byte> report)
    {
        if (report.Length < 6 || report[0] != ReportId)
            return null;

        byte[] data = report[1..].ToArray();
        return new EcHidReply(
            BinaryPrimitives.ReadUInt16LittleEndian(data),
            BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2)),
            data);
    }

    public static EcHidVersion? DecodeVersion(EcHidReply reply)
    {
        if (!reply.Done || reply.Command != (ushort)EcHidCommand.Status)
            return null;

        if (reply.Word(6) == 0xFFFF)
            return new EcHidVersion(reply.Byte(4), reply.Byte(5));

        return reply.Byte(4) == (byte)EcHidStatus.Version
            ? new EcHidVersion(reply.Byte(6), reply.Byte(7))
            : null;
    }

    public static ushort? DecodeStatus(EcHidReply reply, EcHidStatus type, EcHidVersion version)
    {
        if (!reply.Done || reply.Command != (ushort)EcHidCommand.Status)
            return null;

        if (!version.EchoesStatusType)
            return reply.Word(4);

        return reply.Byte(4) == (byte)type ? reply.Word(6) : null;
    }

    public static byte? DecodeMode(EcHidReply reply) =>
        reply.Done && reply.Command == (ushort)EcHidCommand.Mode ? reply.Byte(4) : null;

    public static bool Accepted(EcHidReply reply, EcHidCommand command) =>
        reply.Done && reply.Command == (ushort)command;

    public static IReadOnlyList<byte> DecodeSupportedModes(ushort capability) => capability switch
    {
        1 or 2 => [0x01],
        3 => [0x00, 0x01, 0x04],
        4 => [0x00, 0x01, 0x04, 0x05],
        5 => ModeOrder.ToArray(),
        _ => []
    };

    public static byte? EncodeModeValue(IReadOnlyList<byte> modes, byte mode)
    {
        for (int i = 0; i < modes.Count; i++)
        {
            if (modes[i] == mode)
                return (byte)(modes.Count - 1 - i);
        }
        return null;
    }

    public static byte? DecodeModeValue(IReadOnlyList<byte> modes, byte value) =>
        value < modes.Count ? modes[modes.Count - 1 - value] : null;
}
