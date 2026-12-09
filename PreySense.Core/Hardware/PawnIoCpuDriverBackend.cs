using System;

namespace PreySense.Core.Hardware;

/// <summary>
/// Signed, HVCI- and anti-cheat-compatible CPU driver backend powered exclusively by PawnIO
/// (official signed IntelMSR.bin and AMDFamily17.bin modules).
/// </summary>
public sealed class PawnIoCpuDriverBackend : ICpuDriverBackend, IPhysicalMemoryByteAccess
{
    private readonly object _lock = new();
    private PawnIoModule? _module;
    private bool _disposed;

    public bool IsInitialized
    {
        get
        {
            lock (_lock)
            {
                return !_disposed && _module is not null;
            }
        }
    }

    public string ActiveModuleName { get; private set; } = string.Empty;

    public bool Initialize(out string? errorMessage)
    {
        errorMessage = null;
        lock (_lock)
        {
            if (_disposed)
            {
                errorMessage = "PawnIO backend is disposed.";
                return false;
            }

            if (_module is not null)
                return true;

            string moduleName = CpuVendorHelper.IsAmd ? "AMDFamily17" : "IntelMSR";
            var module = PawnIoModule.TryOpen(moduleName, out errorMessage);
            if (module is null)
                return false;

            _module = module;
            ActiveModuleName = moduleName;
            return true;
        }
    }

    public bool ReadMsr(uint msr, out ulong value)
    {
        value = 0;
        lock (_lock)
        {
            if (_disposed || _module is null)
                return false;

            ulong? result = _module.Call("ioctl_read_msr", msr);
            if (!result.HasValue)
                return false;

            value = result.Value;
            return true;
        }
    }

    public bool WriteMsr(uint msr, ulong value)
    {
        if (PreySenseDriverBackend.IsMsrRestricted(msr))
            return false;

        lock (_lock)
        {
            if (_disposed || _module is null)
                return false;

            return _module.CallWrite("ioctl_write_msr", msr, value);
        }
    }

    // PawnIO intentionally does not expose arbitrary physical memory R/W to remain HVCI- and anti-cheat-safe.
    public bool ReadPhysicalDword(ulong physicalAddress, out uint value) { value = 0; return false; }
    public bool WritePhysicalDword(ulong physicalAddress, uint value) => false;
    public bool ReadPhysicalByte(ulong physicalAddress, out byte value) { value = 0; return false; }
    public bool WritePhysicalByte(ulong physicalAddress, byte value) => false;
    public bool TryReadMchbar(out ulong address) { address = 0; return false; }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
                return;
            _disposed = true;
            _module?.Dispose();
            _module = null;
        }
    }
}
