using CommunityToolkit.Mvvm.ComponentModel;
using PreySense.Core.Hardware;
using System.Threading.Tasks;

namespace PreySense.Frontend.ViewModels;

public partial class MainViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProchotActivationLabel))]
    [NotifyPropertyChangedFor(nameof(TjMaxLabel))]
    private int? _prochotOffsetCelsius;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProchotActivationLabel))]
    [NotifyPropertyChangedFor(nameof(TjMaxLabel))]
    private int? _tjMaxCelsius;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditProchotOffset))]
    private bool _isProchotOffsetEnabled;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditProchotOffset))]
    [NotifyPropertyChangedFor(nameof(CanToggleProchotOffset))]
    [NotifyPropertyChangedFor(nameof(ProchotActivationLabel))]
    private bool _isProchotOffsetLocked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditProchotOffset))]
    [NotifyPropertyChangedFor(nameof(CanToggleProchotOffset))]
    private bool _isProchotOffsetAvailable;

    public bool CanToggleProchotOffset => IsProchotOffsetAvailable && !IsProchotOffsetLocked;
    public bool CanEditProchotOffset => CanToggleProchotOffset && IsProchotOffsetEnabled;

    public string ProchotActivationLabel
    {
        get
        {
            string label = ResolveTjMaxCelsius() is int tjMaxCelsius && TuningEditorProchotOffset is int offsetCelsius
                ? $"PROCHOT {tjMaxCelsius - offsetCelsius}°C"
                : "PROCHOT N/A";
            return IsProchotOffsetLocked ? $"{label} - {Services.LocalizationService.Translate("Locked")}" : label;
        }
    }

    public string TjMaxLabel =>
        ResolveTjMaxCelsius() is int tjMaxCelsius ? $"Tj-Max {tjMaxCelsius}°C" : string.Empty;

    private int? ResolveTjMaxCelsius() =>
        TjMaxCelsius ?? TuningStore.GetCurrent().Tuning.FactoryTjMaxCelsius;

    internal void UpdateProchotLockState(CpuProchotController.Snapshot? snapshot)
    {
        IsProchotOffsetAvailable = snapshot.HasValue;
        IsProchotOffsetLocked = snapshot?.Locked == true;
        TjMaxCelsius = snapshot?.TjMaxCelsius ?? TuningStore.GetCurrent().Tuning.FactoryTjMaxCelsius;
        if (!CanToggleProchotOffset) IsProchotOffsetEnabled = false;
        OnPropertyChanged(nameof(ProchotActivationLabel));
        OnPropertyChanged(nameof(TjMaxLabel));
    }

    internal async Task RefreshProchotLockStateAsync()
    {
        if (CpuVendorHelper.IsAmd)
        {
            if (!_disposed) UpdateProchotLockState(null);
            return;
        }

        var snapshot = await Task.Run(() =>
        {
            var backend = CpuDriverRuntime.Backend;
            return backend is null ? null : new CpuProchotController(backend).Read();
        });
        if (!_disposed)
        {
            bool autoEnabled = false;
            if (snapshot is { } value)
            {
                TuningStore.Update(cfg =>
                {
                    bool firstDiscovery = !value.Locked
                        && cfg.Tuning.FactoryProchotOffsetCelsius is null
                        && cfg.Tuning.ProchotOffsetCelsius is null
                        && !cfg.Tuning.ApplyProchotOffset;
                    cfg.Tuning.FactoryProchotOffsetLocked = value.Locked;
                    cfg.Tuning.FactoryProchotOffsetCelsius ??= value.OffsetCelsius;
                    cfg.Tuning.FactoryTjMaxCelsius ??= value.TjMaxCelsius;
                    if (firstDiscovery)
                    {
                        cfg.Tuning.ProchotOffsetCelsius = value.OffsetCelsius;
                        cfg.Tuning.ApplyProchotOffset = true;
                        autoEnabled = true;
                    }
                });
            }
            UpdateProchotLockState(snapshot);
            if (autoEnabled && snapshot is { Locked: false } unlocked)
            {
                ProchotOffsetCelsius = unlocked.OffsetCelsius;
                IsProchotOffsetEnabled = true;
            }
        }
    }
}
