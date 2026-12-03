using PreySense.Core.Configuration;
using PreySense.Core.Driver;
using PreySense.Core.Hardware;
using PreySense.Core.Services;
using PreySense.Mode;

namespace PreySense.Helpers;

public partial class WmiController
{
    public bool SetFanBehavior(byte mode)
    {
        ulong value = mode switch
        {
            0 => 0x410009ul,
            1 => 0x820009ul,
            2 => 0xC30009ul,
            _ => 0x410009ul
        };
        return SendCommand(AcerWmi.GamingMethods.SetFanBehavior, value).success;
    }

    public bool SetFanBehaviorMask(ulong behaviorMask)
    {
        return SendCommand(AcerWmi.GamingMethods.SetFanBehavior, behaviorMask).success;
    }

    public static int ScalePercentToWmi(int percent) => EcFanPolicy.ClampDuty(percent);

    public void InvalidateFanTargets()
    {
        lock (_lock) { _fanTargetsInvalidated = true; }
    }

    private bool ResolveFixedFanSpeeds()
    {
        string overrideVal = FanModeOverrideForTests ?? "Auto";
        try
        {
            if (FanModeOverrideForTests is null)
                overrideVal = ConfigurationService.Instance.GetCurrent().Fans.FirmwareFanModeOverride;
        }
        catch { }

        return FirmwareProfile.ResolveFixedFanSpeeds(overrideVal);
    }

    public bool SetCpuFanSpeed(int percent) => SetFanDuty(1, percent);
    public bool SetGpuFanSpeed(int percent) => SetFanDuty(4, percent) || SetFanDuty(2, percent);
    public bool SetGpu2FanSpeed(int percent) => SetFanDuty(5, percent);

    private bool SetFanDuty(int fan, int percent)
    {
        int duty = EcFanPolicy.ClampDuty(percent);
        ulong payload = (ulong)(((duty * 25600) / 100) & 0xFF00) + (uint)fan;
        return SendCommand(AcerWmi.GamingMethods.SetFanSpeed, payload).success;
    }

    public bool SetFanControlWmi(int mode, int cpuSpeed = 50, int gpuSpeed = 50, bool cpuManualZero = false, bool gpuManualZero = false)
    {
        lock (_lock)
        {
            cpuSpeed = EcFanPolicy.ClampDuty(cpuSpeed);
            gpuSpeed = EcFanPolicy.ClampDuty(gpuSpeed);
            bool effectiveCpuManualZero = mode == 2 && cpuManualZero && cpuSpeed <= 0;
            bool effectiveGpuManualZero = mode == 2 && gpuManualZero && gpuSpeed <= 0;
            bool force = _fanTargetsInvalidated
                || _lastSetManualZero
                || mode != _lastSetFanMode
                || effectiveCpuManualZero != _lastSetCpuManualZero
                || effectiveGpuManualZero != _lastSetGpuManualZero;
            if (!force && (mode != 2 || (cpuSpeed == _lastSetCpuSpeed && gpuSpeed == _lastSetGpuSpeed)))
                return true;

            if (_lastSetFanMode == 1 && mode != 1)
            {
                // Disengage Acer EC Max fan latch by resetting to Auto before applying Custom/other modes.
                SetFanBehavior(0);
            }

            int cachedCpuSpeed = cpuSpeed;
            int cachedGpuSpeed = gpuSpeed;

            if (mode == 2)
            {
                bool isFixedDuty = ResolveFixedFanSpeeds();
                int minFixedDuty = isFixedDuty ? FirmwareProfile.MinimumFixedFanSpeed : 0;
                var fans = _cachedDiscoveredFans ?? (CommandOverride is null ? GetDiscoveredFans() : [AcerFanChannel.Cpu, AcerFanChannel.Gpu]);
                bool hasGpu2 = fans.Any(f => f.SpeedId == 5);

                bool cpuAuto = cpuSpeed <= 0 && !effectiveCpuManualZero;
                bool gpuAuto = gpuSpeed <= 0 && !effectiveGpuManualZero;
                ulong targetMask = (cpuAuto && gpuAuto) ? 0x410009ul :
                                   (!cpuAuto && gpuAuto) ? 0x430009ul :
                                   (cpuAuto && !gpuAuto) ? 0xC10009ul : 0xC30009ul;
                if (hasGpu2)
                {
                    targetMask |= 1UL << 4;
                    targetMask |= (gpuAuto ? 1UL : 3UL) << (16 + 2 * 4);
                }

                bool prevCpuAuto = _lastSetCpuSpeed <= 0 && !_lastSetCpuManualZero;
                bool prevGpuAuto = _lastSetGpuSpeed <= 0 && !_lastSetGpuManualZero;
                ulong prevMask = _lastSetManualZero ? 0xC30009ul :
                                 (prevCpuAuto && prevGpuAuto) ? 0x410009ul :
                                 (!prevCpuAuto && prevGpuAuto) ? 0x430009ul :
                                 (prevCpuAuto && !prevGpuAuto) ? 0xC10009ul : 0xC30009ul;
                if (hasGpu2)
                {
                    prevMask |= 1UL << 4;
                    prevMask |= (prevGpuAuto ? 1UL : 3UL) << (16 + 2 * 4);
                }

                int targetCpuDuty = effectiveCpuManualZero ? 0 : cpuSpeed;
                int targetGpuDuty = effectiveGpuManualZero ? 0 : gpuSpeed;
                if (isFixedDuty && minFixedDuty > 0)
                {
                    if (!cpuAuto && !effectiveCpuManualZero && targetCpuDuty > 0)
                        targetCpuDuty = Math.Max(targetCpuDuty, minFixedDuty);
                    if (!gpuAuto && !effectiveGpuManualZero && targetGpuDuty > 0)
                        targetGpuDuty = Math.Max(targetGpuDuty, minFixedDuty);
                }
                cachedCpuSpeed = targetCpuDuty;
                cachedGpuSpeed = targetGpuDuty;

                bool behaviorChanged = force || targetMask != prevMask;

                if (isFixedDuty)
                {
                    // Fixed-duty ECs stop the fan if Custom is entered before a speed is written: write speeds first.
                    if (!cpuAuto && (behaviorChanged || targetCpuDuty != _lastSetCpuSpeed) && !SetCpuFanSpeed(targetCpuDuty))
                    {
                        _fanTargetsInvalidated = true;
                        return false;
                    }
                    if (!gpuAuto && (behaviorChanged || targetGpuDuty != _lastSetGpuSpeed))
                    {
                        if (!SetGpuFanSpeed(targetGpuDuty))
                        {
                            _fanTargetsInvalidated = true;
                            return false;
                        }
                        if (hasGpu2)
                            SetGpu2FanSpeed(targetGpuDuty);
                    }
                    if (behaviorChanged)
                    {
                        if (!SetFanBehaviorMask(targetMask))
                        {
                            _fanTargetsInvalidated = true;
                            return false;
                        }
                    }
                }
                else
                {
                    if (behaviorChanged)
                    {
                        if (!SetFanBehaviorMask(targetMask))
                        {
                            _fanTargetsInvalidated = true;
                            return false;
                        }
                        // Mark invalidated until all duty writes complete so partial failures never desync cache.
                        _fanTargetsInvalidated = true;
                        force = true;
                    }
                    if (!cpuAuto && (force || targetCpuDuty != _lastSetCpuSpeed) && !SetCpuFanSpeed(targetCpuDuty))
                    {
                        _fanTargetsInvalidated = true;
                        return false;
                    }
                    if (!gpuAuto && (force || targetGpuDuty != _lastSetGpuSpeed))
                    {
                        if (!SetGpuFanSpeed(targetGpuDuty))
                        {
                            _fanTargetsInvalidated = true;
                            return false;
                        }
                        if (hasGpu2)
                            SetGpu2FanSpeed(targetGpuDuty);
                    }
                }
            }
            else
            {
                if (force && !SetFanBehavior((byte)mode))
                {
                    _fanTargetsInvalidated = true;
                    return false;
                }
            }

            _lastSetFanMode = mode;
            _lastSetCpuSpeed = cachedCpuSpeed;
            _lastSetGpuSpeed = cachedGpuSpeed;
            _lastSetManualZero = false;
            _lastSetCpuManualZero = effectiveCpuManualZero;
            _lastSetGpuManualZero = effectiveGpuManualZero;
            _fanTargetsInvalidated = false;
            return true;
        }
    }

    public bool SetManualZeroFansWmi()
    {
        lock (_lock)
        {
            if (_lastSetFanMode == 1)
            {
                // Disengage Acer EC Max fan latch by resetting to Auto before applying Manual 0%.
                SetFanBehavior(0);
            }

            var fans = _cachedDiscoveredFans ?? (CommandOverride is null ? GetDiscoveredFans() : [AcerFanChannel.Cpu, AcerFanChannel.Gpu]);
            bool hasGpu2 = fans.Any(f => f.SpeedId == 5);
            bool maskOk = hasGpu2
                ? SetFanBehaviorMask(0xC30009ul | (1UL << 4) | (3UL << (16 + 2 * 4)))
                : SetFanBehaviorMask(0xC30009ul);

            if (!maskOk)
            {
                _fanTargetsInvalidated = true;
                return false;
            }
            _lastSetManualZero = true;
            _fanTargetsInvalidated = true;
            if (!SetCpuFanSpeed(0))
                return false;
            if (!SetGpuFanSpeed(0))
                return false;
            if (hasGpu2)
                SetGpu2FanSpeed(0);

            _lastSetFanMode = 2;
            _lastSetCpuSpeed = 0;
            _lastSetGpuSpeed = 0;
            _lastSetCpuManualZero = true;
            _lastSetGpuManualZero = true;
            _fanTargetsInvalidated = false;
            return true;
        }
    }
}
