using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PreySense.Core.Hardware;

public sealed record EcHidProbeSnapshot(
    bool Available,
    string? Version,
    ushort? ModeCapability,
    IReadOnlyList<byte> SupportedModes,
    byte? CurrentMode,
    bool? BatteryBoost,
    ushort? AdapterRaw,
    bool? BarrelAdapter,
    ushort? ModeLimit,
    bool? UsbCAdapterStrong,
    ushort? OverclockProfiles);

/// <summary>
/// Talks to Acer's ACPI-enumerated EC HID feature-report interface (VID 0x1025, PID 0x174B, UsagePage 0xFF05).
/// Used on 2024+ Nitro/Predator models where WMI 0x0B does not drive operating modes or power limits.
/// </summary>
public sealed class AcerEcHidClient : IDisposable
{
    private const string MachineLockName = @"Global\ECHIDFeatureVID_1025&PID_174B";
    private const int Attempts = 5;

    private readonly object _gate = new();
    private SafeFileHandle? _handle;
    private int _featureLength = AcerEcHidProtocol.ReportLength;
    private EcHidVersion _version = new(0, 0);
    private IReadOnlyList<byte> _supportedModes = [];
    private EcHidProbeSnapshot _snapshot = new(false, null, null, [], null, null, null, null, null, null, null);
    private bool _probed;
    private bool _disposed;

    public bool IsAvailable
    {
        get { EnsureProbed(); lock (_gate) return _snapshot.Available; }
    }

    public EcHidProbeSnapshot Snapshot
    {
        get { EnsureProbed(); lock (_gate) return _snapshot; }
    }

    public IReadOnlyList<byte> SupportedModes
    {
        get { EnsureProbed(); lock (_gate) return _supportedModes; }
    }

    public EcHidProbeSnapshot Probe()
    {
        lock (_gate)
        {
            _probed = false;
            CloseHandleLocked();
        }
        EnsureProbed();
        lock (_gate) return _snapshot;
    }

    public bool TryGetOperatingMode(out byte mode)
    {
        mode = 0;
        EnsureProbed();
        lock (_gate)
        {
            if (!_snapshot.Available || _supportedModes.Count == 0 || _handle is null)
                return false;

            var reply = ExchangeLocked(AcerEcHidProtocol.ModeRequest());
            if (reply is null)
                return false;

            byte? encoded = AcerEcHidProtocol.DecodeMode(reply);
            if (!encoded.HasValue)
                return false;

            byte? decoded = AcerEcHidProtocol.DecodeModeValue(_supportedModes, encoded.Value);
            if (!decoded.HasValue)
                return false;

            mode = decoded.Value;
            return true;
        }
    }

    public bool TrySetOperatingMode(byte mode)
    {
        EnsureProbed();
        lock (_gate)
        {
            if (!_snapshot.Available || _supportedModes.Count == 0 || _handle is null)
                return false;

            byte? encoded = AcerEcHidProtocol.EncodeModeValue(_supportedModes, mode);
            if (!encoded.HasValue)
                return false;

            var reply = ExchangeLocked(AcerEcHidProtocol.SetModeRequest(encoded.Value));
            return reply is not null && AcerEcHidProtocol.Accepted(reply, EcHidCommand.Mode);
        }
    }

    private void EnsureProbed()
    {
        lock (_gate)
        {
            if (_probed || _disposed)
                return;
            _probed = true;

            try
            {
                if (!TryOpenMatchingInterface(out var handle, out int featureLen) || handle is null)
                    return;

                _handle = handle;
                _featureLength = Math.Max(featureLen, AcerEcHidProtocol.ReportLength);

                var verReply = ExchangeLocked(AcerEcHidProtocol.StatusRequest(EcHidStatus.Version));
                var ver = verReply is null ? null : AcerEcHidProtocol.DecodeVersion(verReply);
                _version = ver ?? new EcHidVersion(0, 0);

                ushort? cap = ReadStatusLocked(EcHidStatus.ModeCapability);
                IReadOnlyList<byte> modes = cap.HasValue ? AcerEcHidProtocol.DecodeSupportedModes(cap.Value) : [];
                _supportedModes = modes;

                byte? currentMode = null;
                if (modes.Count > 0)
                {
                    var modeReply = ExchangeLocked(AcerEcHidProtocol.ModeRequest());
                    if (modeReply is not null && AcerEcHidProtocol.DecodeMode(modeReply) is byte enc)
                        currentMode = AcerEcHidProtocol.DecodeModeValue(modes, enc);
                }

                ushort? boost = ReadStatusLocked(EcHidStatus.BatteryBoost);
                ushort? adapter = ReadStatusLocked(EcHidStatus.Adapter);
                ushort? modeLimit = ReadStatusLocked(EcHidStatus.ModeLimit);
                ushort? usbc = ReadStatusLocked(EcHidStatus.UsbCAdapter);
                ushort? ocProfiles = ReadStatusLocked(EcHidStatus.OverclockProfiles);

                _snapshot = new EcHidProbeSnapshot(
                    Available: true,
                    Version: ver?.ToString(),
                    ModeCapability: cap,
                    SupportedModes: modes,
                    CurrentMode: currentMode,
                    BatteryBoost: boost.HasValue ? boost.Value == 1 : null,
                    AdapterRaw: adapter,
                    BarrelAdapter: adapter.HasValue ? (adapter.Value & 1) != 0 : null,
                    ModeLimit: modeLimit,
                    UsbCAdapterStrong: usbc.HasValue ? usbc.Value == 1 : null,
                    OverclockProfiles: ocProfiles);
            }
            catch
            {
                CloseHandleLocked();
                _supportedModes = [];
                _snapshot = new EcHidProbeSnapshot(false, null, null, [], null, null, null, null, null, null, null);
            }
        }
    }

    private ushort? ReadStatusLocked(EcHidStatus status)
    {
        var reply = ExchangeLocked(AcerEcHidProtocol.StatusRequest(status));
        return reply is null ? null : AcerEcHidProtocol.DecodeStatus(reply, status, _version);
    }

    private EcHidReply? ExchangeLocked(byte[] request)
    {
        if (_handle is null || _handle.IsInvalid || _handle.IsClosed)
            return null;

        using var machineLock = AcquireMachineMutex();
        try
        {
            byte[] sendBuf = new byte[_featureLength];
            Buffer.BlockCopy(request, 0, sendBuf, 0, Math.Min(request.Length, sendBuf.Length));
            if (!HidD_SetFeature(_handle, sendBuf, sendBuf.Length))
                return null;

            byte[] recvBuf = new byte[_featureLength];
            for (int i = 0; i < Attempts; i++)
            {
                Thread.Sleep(20);
                Array.Clear(recvBuf);
                recvBuf[0] = AcerEcHidProtocol.ReportId;
                if (!HidD_GetFeature(_handle, recvBuf, recvBuf.Length))
                    continue;

                var reply = AcerEcHidProtocol.Decode(recvBuf);
                if (reply is not null && reply.Final)
                    return reply;
            }
        }
        finally
        {
            if (machineLock is not null)
            {
                try { machineLock.ReleaseMutex(); } catch { }
            }
        }

        return null;
    }

    private static Mutex? AcquireMachineMutex()
    {
        try
        {
            var m = new Mutex(false, MachineLockName);
            try
            {
                if (m.WaitOne(TimeSpan.FromSeconds(1)))
                    return m;
                m.Dispose();
                return null;
            }
            catch (AbandonedMutexException)
            {
                return m;
            }
        }
        catch
        {
            return null;
        }
    }

    private void CloseHandleLocked()
    {
        _handle?.Dispose();
        _handle = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            CloseHandleLocked();
        }
    }

    #region Win32 HID Interop

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll", SetLastError = true)]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, int deviceInterfaceDetailDataSize, out int requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    private static bool TryOpenMatchingInterface(out SafeFileHandle? matchedHandle, out int featureLength)
    {
        matchedHandle = null;
        featureLength = 0;

        HidD_GetHidGuid(out Guid hidGuid);
        IntPtr infoSet = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (infoSet == IntPtr.Zero || infoSet == new IntPtr(-1))
            return false;

        try
        {
            var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint index = 0; SetupDiEnumDeviceInterfaces(infoSet, IntPtr.Zero, ref hidGuid, index, ref ifData); index++)
            {
                SetupDiGetDeviceInterfaceDetail(infoSet, ref ifData, IntPtr.Zero, 0, out int requiredSize, IntPtr.Zero);
                if (requiredSize <= 4)
                    continue;

                IntPtr detailBuf = Marshal.AllocHGlobal(requiredSize);
                try
                {
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(infoSet, ref ifData, detailBuf, requiredSize, out _, IntPtr.Zero))
                        continue;

                    string path = Marshal.PtrToStringUni(detailBuf + 4) ?? string.Empty;
                    if (string.IsNullOrEmpty(path))
                        continue;

                    var handle = CreateFile(
                        path,
                        GENERIC_READ | GENERIC_WRITE,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        0,
                        IntPtr.Zero);
                    if (handle.IsInvalid)
                    {
                        handle.Dispose();
                        continue;
                    }

                    var attrs = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                    if (!HidD_GetAttributes(handle, ref attrs)
                        || attrs.VendorID != AcerEcHidProtocol.VendorId
                        || attrs.ProductID != AcerEcHidProtocol.ProductId)
                    {
                        handle.Dispose();
                        continue;
                    }

                    if (!HidD_GetPreparsedData(handle, out IntPtr preparsed))
                    {
                        handle.Dispose();
                        continue;
                    }

                    try
                    {
                        if (HidP_GetCaps(preparsed, out HIDP_CAPS caps) >= 0
                            && caps.UsagePage == AcerEcHidProtocol.UsagePage
                            && caps.Usage == AcerEcHidProtocol.Usage)
                        {
                            matchedHandle = handle;
                            featureLength = caps.FeatureReportByteLength;
                            return true;
                        }
                    }
                    finally
                    {
                        HidD_FreePreparsedData(preparsed);
                    }

                    handle.Dispose();
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(infoSet);
        }

        return false;
    }

    #endregion
}
