using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IterVC.Core.Helpers;
using IterVC.Core.Interfaces;
using IterVC.Core.Models;
using IterVC.Core.Settings;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;

namespace IterVC.Desktop.ViewModels;

public sealed partial class AudioRoutingViewModel : ViewModelBase
{
    private readonly IAudioRouterService _router;
    private readonly IDeviceService _devices;
    private readonly ISettingsService _settings;
    private readonly ILogger<AudioRoutingViewModel> _logger;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private bool _hydrating;
    private bool _refreshing;
    private Task _outputSelectionTask = Task.CompletedTask;
    private Task _targetSelectionTask = Task.CompletedTask;
    private Task _volumePersistenceTask = Task.CompletedTask;
    private int _stopped;

    public AudioRoutingViewModel(IAudioRouterService router, IDeviceService devices,
        ISettingsService settings, ApplicationsViewModel applications, MicrophoneViewModel microphone,
        NoiseGateViewModel noiseGate,
        ILogger<AudioRoutingViewModel> logger)
        : this(router, devices, settings, applications, microphone, noiseGate,
            new AudioMetersViewModel(router), logger) { }

    public AudioRoutingViewModel(IAudioRouterService router, IDeviceService devices,
        ISettingsService settings, ApplicationsViewModel applications, MicrophoneViewModel microphone,
        NoiseGateViewModel noiseGate, AudioMetersViewModel meters,
        ILogger<AudioRoutingViewModel> logger)
    {
        _router = router;
        _devices = devices;
        _settings = settings;
        _logger = logger;
        Applications = applications;
        Microphone = microphone;
        NoiseGate = noiseGate;
        Meters = meters;
        Meters.Attach(applications);
        // Created last: it observes the device selectors above.
        Profiles = new DeviceProfilesViewModel(this, settings, logger);
    }

    public ApplicationsViewModel Applications { get; }
    public MicrophoneViewModel Microphone { get; }
    public NoiseGateViewModel NoiseGate { get; }
    public AudioMetersViewModel Meters { get; }
    public DeviceProfilesViewModel Profiles { get; }
    public ObservableCollection<AudioDeviceInfo> OutputDevices { get; } = [];
    public ObservableCollection<AudioDeviceInfo> VbCableDevices { get; } = [];

    [ObservableProperty] private AudioDeviceInfo? _selectedOutputDevice;
    [ObservableProperty] private AudioDeviceInfo? _selectedVbCableDevice;
    [ObservableProperty] private bool _isRouting;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AppsGainDb))]
    private float _appsVolume = 1f;

    public const float AppsGainMinimumDb = -40f;
    public const float AppsGainMaximumDb = 9.5f;

    /// <summary>
    /// Slider position for <see cref="AppsVolume"/> in dB, so equal slider steps sound like equal
    /// changes. The left end mutes (0 %) and the right end is 300 %. The setting stays linear.
    /// </summary>
    public float AppsGainDb
    {
        get => GainMath.LinearToDb(AppsVolume, AppsGainMinimumDb, AppsGainMaximumDb);
        set => AppsVolume = GainMath.SliderDbToLinear(value, AppsGainMinimumDb, AppsGainMaximumDb, 0f, 3f);
    }

    public async Task HydrateAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        _hydrating = true;
        try
        {
            RefreshDevices();
            // Restore the application mix state before starting any routed output.
            _router.SetApplicationsMuted(settings.ApplicationsMuted);
            Applications.HydrateIncludedProcessNames(settings.IncludedProcessNames);
            AppsVolume = settings.AppsVolume;
            _router.SetAppsVolume(AppsVolume);
            Meters.Start();

            SelectedVbCableDevice = VbCableDevices.FirstOrDefault(device => device.Id == settings.VbCableDeviceId)
                ?? FindVbCableDevice(VbCableDevices);
            SelectedOutputDevice = OutputDevices.FirstOrDefault(device => device.Id == settings.OutputDeviceId)
                ?? OutputDevices.FirstOrDefault(device => device.IsDefault);

            if (SelectedVbCableDevice is not null)
                await StartRoutingWithDeviceInUseRecoveryAsync(SelectedVbCableDevice.Id, cancellationToken);

            if (SelectedOutputDevice is not null)
                await Applications.InitializeOutputDeviceAsync(SelectedOutputDevice.Id, cancellationToken);
        }
        finally { _hydrating = false; }
    }

    public void RefreshDevices()
    {
        _refreshing = true;
        try
        {
            var currentOutputId = SelectedOutputDevice?.Id;
            var currentVbId = SelectedVbCableDevice?.Id;
            var outputs = _devices.GetOutputDevices();

            SelectedOutputDevice = null;
            SelectedVbCableDevice = null;
            OutputDevices.Clear();
            VbCableDevices.Clear();
            foreach (var device in outputs)
            {
                OutputDevices.Add(device);
                VbCableDevices.Add(device);
            }

            SelectedOutputDevice = OutputDevices.FirstOrDefault(device => device.Id == currentOutputId)
                ?? OutputDevices.FirstOrDefault(device => device.IsDefault);
            SelectedVbCableDevice = VbCableDevices.FirstOrDefault(device => device.Id == currentVbId)
                ?? FindVbCableDevice(VbCableDevices);
        }
        finally { _refreshing = false; }
    }

    private static AudioDeviceInfo? FindVbCableDevice(IEnumerable<AudioDeviceInfo> devices)
    {
        var outputs = devices as IReadOnlyCollection<AudioDeviceInfo> ?? devices.ToArray();
        return outputs.FirstOrDefault(device =>
                   device.Name.Contains("CABLE", StringComparison.OrdinalIgnoreCase)
                   && device.Name.Contains("Input", StringComparison.OrdinalIgnoreCase))
               ?? outputs.FirstOrDefault(device =>
                   device.Name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase));
    }

    partial void OnSelectedOutputDeviceChanged(AudioDeviceInfo? value)
    {
        if (_hydrating || _refreshing || value is null || Volatile.Read(ref _stopped) != 0) return;
        _outputSelectionTask = SelectOutputDeviceSafelyAsync(value.Id);
    }

    partial void OnSelectedVbCableDeviceChanged(AudioDeviceInfo? value)
    {
        if (_hydrating || _refreshing || value is null || Volatile.Read(ref _stopped) != 0) return;
        _targetSelectionTask = SelectTargetDeviceSafelyAsync(value.Id);
    }

    partial void OnAppsVolumeChanged(float value)
    {
        if (_hydrating || Volatile.Read(ref _stopped) != 0) return;
        _router.SetAppsVolume(value);
        _volumePersistenceTask = PersistVolumeSafelyAsync(value);
    }

    [RelayCommand]
    public async Task ToggleRoutingAsync()
    {
        if (Volatile.Read(ref _stopped) != 0) return;
        if (IsRouting) await StopRoutingAsync();
        else await StartRoutingAsync();
    }

    public async Task StartRoutingAsync()
    {
        if (Volatile.Read(ref _stopped) != 0 || IsRouting || SelectedVbCableDevice is null) return;
        await StartRoutingWithDeviceInUseRecoveryAsync(SelectedVbCableDevice.Id, _lifetimeCancellation.Token);
    }

    private async Task StartRoutingWithDeviceInUseRecoveryAsync(
        string deviceId, CancellationToken cancellationToken)
    {
        try
        {
            await _router.StartAsync(deviceId, cancellationToken);
            IsRouting = true;
        }
        catch (Exception exception) when (WasapiDeviceInUse.Matches(exception))
        {
            IsRouting = false;
            _logger.LogWarning(exception,
                "Audio routing to {DeviceId} could not start because the device is in use. " +
                "Release exclusive access to the device, then retry routing.", deviceId);
        }
    }

    public async Task StopRoutingAsync()
    {
        if (Volatile.Read(ref _stopped) != 0 || !IsRouting) return;
        await _router.StopAsync();
        IsRouting = false;
    }

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
        _lifetimeCancellation.Cancel();
        Meters.Stop();
        await AwaitSafelyAsync(_outputSelectionTask, "application output selection");
        await AwaitSafelyAsync(_targetSelectionTask, "routing target selection");
        await AwaitSafelyAsync(_volumePersistenceTask, "applications volume persistence");
        try
        {
            await _router.StopAsync();
            IsRouting = false;
        }
        finally { _lifetimeCancellation.Dispose(); }
    }

    private async Task SelectOutputDeviceSafelyAsync(string deviceId)
    {
        try { await Applications.SelectOutputDeviceAsync(deviceId, _lifetimeCancellation.Token); }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { }
        catch (Exception exception) { _logger.LogError(exception, "Could not change application output device"); }
    }

    private async Task SelectTargetDeviceSafelyAsync(string deviceId)
    {
        try
        {
            await _router.SetTargetDeviceAsync(deviceId);
            await _settings.UpdateAsync(settings => settings.VbCableDeviceId = deviceId,
                _lifetimeCancellation.Token);
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { }
        catch (Exception exception) { _logger.LogError(exception, "Could not change routing target device"); }
    }

    private async Task PersistVolumeSafelyAsync(float value)
    {
        try { await _settings.UpdateAsync(settings => settings.AppsVolume = value, _lifetimeCancellation.Token); }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { }
        catch (Exception exception) { _logger.LogError(exception, "Could not persist applications volume"); }
    }

    private async Task AwaitSafelyAsync(Task task, string operation)
    {
        try { await task; }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { }
        catch (Exception exception) { _logger.LogError(exception, "Failed to finish {Operation}", operation); }
    }
}
