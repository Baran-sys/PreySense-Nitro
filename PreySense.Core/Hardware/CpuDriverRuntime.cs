namespace PreySense.Core.Hardware;

/// <summary>Owns the application's single PawnIO CPU driver connection.</summary>
public static class CpuDriverRuntime
{
    private static readonly object Gate = new();
    private static PawnIoCpuDriverBackend? _backend;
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

    public static void Dispose()
    {
        lock (Gate)
        {
            _disposed = true;
            if (_temperatureProvider.IsValueCreated)
                _temperatureProvider.Value.Dispose();
            _telemetry?.Dispose();
            _backend?.Dispose();
            _telemetry = null;
            _powerLimits = null;
            _backend = null;
            _attempted = true;
            Status = "CPU driver is closed.";
        }
    }
}
