using System;
using System.Threading;
using PreySense.Mode;

namespace PreySense.Core.Hardware;

public static class AmdTctlDecoder
{
    public static double DecodeCelsius(uint raw)
    {
        double celsius = (raw >> 21) * 0.125;
        if ((raw & (1u << 19)) != 0 || (raw & (3u << 16)) == (3u << 16))
            celsius -= 49.0;
        return celsius;
    }

    public static int? DecodeValidTemperature(uint raw)
    {
        if (raw == 0xFFFFFFFFu)
            return null;

        double celsius = DecodeCelsius(raw);
        if (celsius is < 1.0 or > 125.0)
            return null;

        return (int)Math.Round(celsius, MidpointRounding.AwayFromZero);
    }
}

/// <summary>
/// Hybrid direct CPU temperature reader:
/// 1) PawnIO (IntelMSR on Intel, AMDFamily17 on AMD Zen)
/// 2) Bundled PreySenseDriver.sys fallback (Intel)
/// 3) Null (callers fall back to EC WMI)
/// </summary>
public sealed class HybridCpuTemperatureProvider : IDisposable
{
    private const ulong MsrTemperatureTarget = 0x1A2;
    private const ulong MsrPackageThermStatus = 0x1B1;
    private const ulong AmdThmTconCurTmp = 0x00059800;

    private readonly object _gate = new();
    private bool _initialized;
    private bool _disposed;
    private PawnIoModule? _pawnModule;
    private Mutex? _amdPciMutex;
    private bool _isAmdMode;
    private int? _lastThrottleLimitC;
    private long _glitchCount;
    private string _activeSourceName = "EC WMI Fallback";

    public string ActiveSourceName
    {
        get { lock (_gate) return _activeSourceName; }
    }

    public int? LastThrottleLimitCelsius
    {
        get { lock (_gate) return _lastThrottleLimitC; }
    }

    public long GlitchCount
    {
        get { lock (_gate) return _glitchCount; }
    }

    public void ResetForReinitialization()
    {
        lock (_gate)
        {
            if (_disposed || _pawnModule is not null)
                return;
            _initialized = false;
        }
    }

    public int? ReadPackageTemperature()
    {
        lock (_gate)
        {
            if (_disposed)
                return null;

            EnsureInitializedLocked();

            if (_pawnModule is not null)
            {
                if (_isAmdMode)
                    return ReadAmdPawnIoLocked();

                return ReadIntelPawnIoLocked();
            }

            if (!CpuVendorHelper.IsAmd)
            {
                var telemetry = CpuDriverRuntime.Telemetry;
                int? driverTemp = telemetry?.ReadPackageTemperature();
                if (driverTemp is > 0 and <= 125)
                {
                    _activeSourceName = "PreySenseDriver";
                    if (telemetry?.LastThrottleLimitCelsius is int limit)
                        _lastThrottleLimitC = limit;
                    return driverTemp;
                }
            }

            _activeSourceName = "EC WMI Fallback";
            return null;
        }
    }

    private void EnsureInitializedLocked()
    {
        if (_initialized)
            return;
        _initialized = true;

        if (CpuVendorHelper.IsAmd)
        {
            var mod = PawnIoModule.TryOpen("AMDFamily17", out _);
            if (mod is not null)
            {
                try
                {
                    _amdPciMutex = new Mutex(false, @"Global\Access_PCI");
                    _pawnModule = mod;
                    _isAmdMode = true;
                    _activeSourceName = "PawnIO (AMDFamily17)";
                    _lastThrottleLimitC = ThermalLimits.AmdCpuDefault;
                    return;
                }
                catch
                {
                    mod.Dispose();
                }
            }
            return;
        }

        if (IntelCpuTemperature.IsSupportedCpu())
        {
            var mod = PawnIoModule.TryOpen("IntelMSR", out _);
            if (mod is not null)
            {
                _pawnModule = mod;
                _isAmdMode = false;
                _activeSourceName = "PawnIO (IntelMSR)";
            }
        }
    }

    private int? ReadIntelPawnIoLocked()
    {
        if (_pawnModule is null)
            return null;

        ulong? targetRaw = _pawnModule.Call("ioctl_read_msr", MsrTemperatureTarget);
        ulong? statusRaw = _pawnModule.Call("ioctl_read_msr", MsrPackageThermStatus);
        if (!targetRaw.HasValue || !statusRaw.HasValue)
            return null;

        int? limit = IntelCpuTemperature.DecodeThrottleLimitCelsius(targetRaw.Value);
        if (limit.HasValue)
            _lastThrottleLimitC = limit.Value;

        return IntelCpuTemperature.DecodePackageTemperature(targetRaw.Value, statusRaw.Value);
    }

    private int? ReadAmdPawnIoLocked()
    {
        if (_pawnModule is null || _amdPciMutex is null)
            return null;

        bool locked;
        try
        {
            locked = _amdPciMutex.WaitOne(TimeSpan.FromMilliseconds(100));
        }
        catch (AbandonedMutexException)
        {
            locked = true;
        }

        if (!locked)
            return null;

        try
        {
            ulong? rawVal = _pawnModule.Call("ioctl_read_smn", AmdThmTconCurTmp);
            if (!rawVal.HasValue)
                return null;

            uint raw = (uint)rawVal.Value;
            int? temp = AmdTctlDecoder.DecodeValidTemperature(raw);
            if (!temp.HasValue)
                _glitchCount++;
            return temp;
        }
        finally
        {
            _amdPciMutex.ReleaseMutex();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _pawnModule?.Dispose();
            _pawnModule = null;
            _amdPciMutex?.Dispose();
            _amdPciMutex = null;
        }
    }
}
