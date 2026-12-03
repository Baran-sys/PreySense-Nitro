using System;

namespace PreySense.Mode;

public enum EcAutoBridgeStage
{
    QuietIdle = 0,
    BalancedBridge = 1,
    NativeBridge = 2
}

/// <summary>
/// Multi-stage EC Auto bridge for laptops whose WMI manual duty floor jumps straight from
/// silent EC Auto (~2500-2800 RPM) to high minimum manual gear (~4500 RPM).
/// Bridges the gap using native EC Auto curves (Quiet -> Balanced -> Performance/Turbo)
/// with immediate thermal escalation and hysteresis + dwell controlled descent.
/// </summary>
public sealed class EcAutoBridgePlanner
{
    public const int Stage1EnterMarginC = 14;
    public const int Stage2EnterMarginC = 7;
    public const int RetreatHysteresisC = 3;

    private bool _initialized;
    private long? _descentPendingSinceMs;

    public EcAutoBridgeStage CurrentStage { get; private set; } = EcAutoBridgeStage.QuietIdle;

    public void Reset()
    {
        _initialized = false;
        CurrentStage = EcAutoBridgeStage.QuietIdle;
        _descentPendingSinceMs = null;
    }

    public void SeedFromManualExit(long nowMs)
    {
        _ = nowMs;
        _initialized = true;
        CurrentStage = EcAutoBridgeStage.NativeBridge;
        _descentPendingSinceMs = null;
    }

    public void SeedFromBalancedLatchRelief()
    {
        _initialized = true;
        CurrentStage = EcAutoBridgeStage.BalancedBridge;
        _descentPendingSinceMs = null;
    }

    public byte? Evaluate(
        byte userPowerMode,
        byte idleEcMode,
        int cpuTempC,
        int gpuTempC,
        int? cpuKneeTempC,
        int? gpuKneeTempC,
        int cooldownDwellSeconds,
        int rampDownSeconds,
        long nowMs,
        bool allowNativeBridge = true)
    {
        if (userPowerMode is not (0x01 or 0x04 or 0x05))
        {
            Reset();
            return null;
        }

        if (userPowerMode == 0x01 && idleEcMode == 0x01)
        {
            Reset();
            return null;
        }

        int cpuMargin = cpuKneeTempC.HasValue && cpuTempC > 0 ? cpuKneeTempC.Value - cpuTempC : int.MaxValue;
        int gpuMargin = gpuKneeTempC.HasValue && gpuTempC > 0 ? gpuKneeTempC.Value - gpuTempC : int.MaxValue;
        int margin = Math.Min(cpuMargin, gpuMargin);

        if (margin == int.MaxValue)
            return idleEcMode != userPowerMode ? idleEcMode : null;

        EcAutoBridgeStage maxAllowedStage = (userPowerMode == 0x01 || !allowNativeBridge)
            ? EcAutoBridgeStage.BalancedBridge
            : EcAutoBridgeStage.NativeBridge;

        if (!_initialized)
        {
            EcAutoBridgeStage initial = margin <= Stage2EnterMarginC
                ? EcAutoBridgeStage.NativeBridge
                : margin <= Stage1EnterMarginC
                    ? EcAutoBridgeStage.BalancedBridge
                    : EcAutoBridgeStage.QuietIdle;
            if (initial > maxAllowedStage)
                initial = maxAllowedStage;

            CurrentStage = initial;
            _initialized = true;
            _descentPendingSinceMs = null;
        }
        else
        {
            if (margin <= Stage2EnterMarginC && maxAllowedStage >= EcAutoBridgeStage.NativeBridge)
            {
                CurrentStage = EcAutoBridgeStage.NativeBridge;
                _descentPendingSinceMs = null;
            }
            else if (margin <= Stage1EnterMarginC && CurrentStage < EcAutoBridgeStage.BalancedBridge)
            {
                CurrentStage = EcAutoBridgeStage.BalancedBridge;
                _descentPendingSinceMs = null;
            }
            else
            {
                int dwellSec = Math.Clamp(cooldownDwellSeconds, 0, 10);
                if (CurrentStage == EcAutoBridgeStage.NativeBridge && margin >= Stage2EnterMarginC + RetreatHysteresisC)
                {
                    if (dwellSec == 0 && rampDownSeconds == 0 && margin >= Stage1EnterMarginC + RetreatHysteresisC)
                    {
                        CurrentStage = EcAutoBridgeStage.QuietIdle;
                        _descentPendingSinceMs = null;
                    }
                    else if (dwellSec <= 0)
                    {
                        CurrentStage = EcAutoBridgeStage.BalancedBridge;
                        _descentPendingSinceMs = null;
                    }
                    else
                    {
                        _descentPendingSinceMs ??= nowMs;
                        if (nowMs - _descentPendingSinceMs.Value >= dwellSec * 1000L)
                        {
                            CurrentStage = EcAutoBridgeStage.BalancedBridge;
                            _descentPendingSinceMs = null;
                        }
                    }
                }
                else if (CurrentStage == EcAutoBridgeStage.BalancedBridge && margin >= Stage1EnterMarginC + RetreatHysteresisC)
                {
                    if (dwellSec <= 0)
                    {
                        CurrentStage = EcAutoBridgeStage.QuietIdle;
                        _descentPendingSinceMs = null;
                    }
                    else
                    {
                        _descentPendingSinceMs ??= nowMs;
                        if (nowMs - _descentPendingSinceMs.Value >= dwellSec * 1000L)
                        {
                            CurrentStage = EcAutoBridgeStage.QuietIdle;
                            _descentPendingSinceMs = null;
                        }
                    }
                }
                else
                {
                    _descentPendingSinceMs = null;
                }
            }
        }

        if (CurrentStage > maxAllowedStage)
            CurrentStage = maxAllowedStage;

        return CurrentStage switch
        {
            EcAutoBridgeStage.QuietIdle => idleEcMode != userPowerMode ? idleEcMode : null,
            EcAutoBridgeStage.BalancedBridge => userPowerMode != 0x01 ? (byte)0x01 : null,
            _ => null
        };
    }
}
