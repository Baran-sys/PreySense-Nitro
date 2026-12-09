namespace PreySense.Core.Hardware;

/// <summary>Owns the application's single PawnIO CPU driver connection.</summary>
public static class CpuDriverRuntime
{
    private static readonly object Gate = new();
    private static PawnIoCpuDriverBackend? _backend;
    private static PreySenseDriverBackend? _directEcMmio;
    private static bool _directEcMmioAttempted;
    private static long _lastFailedMmioAttemptTick;
    private static CpuTelemetryReader? _telemetry;
    private static CpuPowerLimitController? _powerLimits;
    private static readonly Lazy<HybridCpuTemperatureProvider> _temperatureProvider = new(() => new HybridCpuTemperatureProvider(), true);
    private static bool _attempted;
    private static bool _disposed;
    private static long _lastFailedAttemptTick;
    private const long RetryCooldownMs = 5000;
    public static string Status { get; private set; } = "PawnIO driver has not been initialized.";

    public static CpuTelemetryReader? Telemetry { get { Initialize(); return _telemetry; } }
    public static CpuPowerLimitController? PowerLimits { get { Initialize(); return _powerLimits; } }
    public static PawnIoCpuDriverBackend? Backend { get { Initialize(); return _backend; } }
    public static HybridCpuTemperatureProvider TemperatureProvider => _temperatureProvider.Value;
    public static string DirectEcMmioStatus { get; private set; } = "Direct-EC MMIO driver not requested.";

    /// <summary>
    /// On-demand physical MMIO backend used exclusively for Compal Direct-EC (0 RPM / N-step PWM) on verified models.
    /// Never loaded unless Direct-EC is actually requested, keeping normal operation 100% PawnIO-only.
    /// </summary>
    public static IPhysicalMemoryByteAccess? DirectEcMmioBackend { get { InitializeDirectEcMmio(); return _directEcMmio; } }

    /// <summary>Returns the Direct-EC MMIO backend only if it was already initialized (never triggers a driver load).</summary>
    public static IPhysicalMemoryByteAccess? DirectEcMmioBackendIfInitialized
    {
        get { lock (Gate) return _directEcMmio; }
    }

    public static bool IsPawnIoAvailable => PawnIoModule.IsLibraryAvailable;

    /// <summary>Clears failed-init cooldown after runtime PawnIO installation so driver features activate immediately.</summary>
    public static void ResetForReinitialization()
    {
        lock (Gate)
        {
            if (_disposed) return;
            if (_backend == null)
            {
                _attempted = false;
                _lastFailedAttemptTick = 0;
            }
            if (_temperatureProvider.IsValueCreated)
                _temperatureProvider.Value.ResetForReinitialization();
        }
    }

    private static void Initialize()
    {
        lock (Gate)
        {
            if (_disposed || _backend != null) return;
            if (_attempted)
            {
                if (Environment.TickCount64 - _lastFailedAttemptTick < RetryCooldownMs)
                    return;
            }
            _attempted = true;
            var backend = new PawnIoCpuDriverBackend();
            try
            {
                if (!backend.Initialize(out var error))
                {
                    Status = error ?? "PawnIO driver is not installed.";
                    backend.Dispose();
                    _lastFailedAttemptTick = Environment.TickCount64;
                    return;
                }
                _telemetry = new CpuTelemetryReader(backend);
                _powerLimits = new CpuPowerLimitController(backend);
                _backend = backend;
                Status = $"PawnIO ({backend.ActiveModuleName}) is ready.";
            }
            catch (Exception ex)
            {
                backend.Dispose();
                _lastFailedAttemptTick = Environment.TickCount64;
                Status = $"PawnIO initialization failed: {ex.Message}";
            }
        }
    }

    private static void InitializeDirectEcMmio()
    {
        lock (Gate)
        {
            if (_disposed || _directEcMmio != null) return;
            if (_directEcMmioAttempted && Environment.TickCount64 - _lastFailedMmioAttemptTick < RetryCooldownMs)
                return;
            _directEcMmioAttempted = true;
            var mmio = new PreySenseDriverBackend();
            try
            {
                if (!mmio.Initialize(out var error, attemptStartService: true))
                {
                    DirectEcMmioStatus = error ?? "Direct-EC MMIO driver failed to initialize.";
                    mmio.Dispose();
                    _lastFailedMmioAttemptTick = Environment.TickCount64;
                    return;
                }
                _directEcMmio = mmio;
                DirectEcMmioStatus = "Direct-EC MMIO driver ready.";
            }
            catch (Exception ex)
            {
                mmio.Dispose();
                _lastFailedMmioAttemptTick = Environment.TickCount64;
                DirectEcMmioStatus = $"Direct-EC MMIO driver failed: {ex.Message}";
            }
        }
    }

    public static void Dispose()
    {
        lock (Gate)
        {
            _disposed = true;
            if (_temperatureProvider.IsValueCreated)
                _temperatureProvider.Value.Dispose();
            _telemetry?.Dispose();
            _backend?.Dispose();
            _directEcMmio?.Dispose();
            _telemetry = null;
            _powerLimits = null;
            _backend = null;
            _directEcMmio = null;
            _attempted = true;
            _directEcMmioAttempted = true;
            Status = "CPU driver is closed.";
        }
    }
}
