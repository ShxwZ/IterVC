using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IterVC.Core.Helpers;
using IterVC.Core.Interfaces;
using IterVC.Core.Models;
using IterVC.Core.Settings;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;

namespace IterVC.Desktop.ViewModels;

public sealed partial class MicrophoneViewModel : ViewModelBase
{
    private readonly IAudioRouterService _router;
    private readonly IMicrophoneService _microphone;
    private readonly IDeviceService _devices;
    private readonly ISettingsService _settings;
    private readonly ILogger<MicrophoneViewModel> _logger;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly object _taskLock = new();
    private Task _transitionTask = Task.CompletedTask;
    private Task _persistenceTask = Task.CompletedTask;
    private bool _hydrating;
    private bool _refreshing;
    private int _stopped;

    public MicrophoneViewModel(IAudioRouterService router, IMicrophoneService microphone,
        IDeviceService devices, ISettingsService settings, ILogger<MicrophoneViewModel> logger)
    {
        _router = router;
        _microphone = microphone;
        _devices = devices;
        _settings = settings;
        _logger = logger;
    }

    public ObservableCollection<AudioDeviceInfo> InputDevices { get; } = [];
    [ObservableProperty] private AudioDeviceInfo? _selectedDevice;
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private bool _monitor;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BoostDb))]
    private float _boost = 1f;

    public const float BoostMinimumDb = -6f;
    public const float BoostMaximumDb = 18f;
    public const float BoostMinimum = 0.5f;

    /// <summary>Highest microphone gain: 8x (about +18 dB), for quiet microphones. The bus limiter keeps it from clipping.</summary>
    public const float BoostMaximum = 8f;

    /// <summary>
    /// Slider position for <see cref="Boost"/> in dB (0.5x at the left end, 8x at the right end).
    /// The setting stays a linear multiplier.
    /// </summary>
    public float BoostDb
    {
        get => GainMath.LinearToDb(Boost, BoostMinimumDb, BoostMaximumDb);
        set => Boost = GainMath.SliderDbToLinear(value, BoostMinimumDb, BoostMaximumDb, BoostMinimum, BoostMaximum);
    }

    public async Task HydrateAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        _hydrating = true;
        try
        {
            RefreshDevices();
            var usedLegacyDisabledValue = settings.MicrophoneDeviceId == "none";
            IsEnabled = settings.MicrophoneEnabled && !usedLegacyDisabledValue;
            Monitor = settings.MonitorMicrophone;
            Boost = settings.MicrophoneBoost;
            _router.SetMicrophoneVolume(settings.MicrophoneVolume);
            _router.SetMonitorMicrophone(Monitor);
            _router.SetMicrophoneBoost(Boost);
            SelectedDevice = InputDevices.FirstOrDefault(device => device.Id == settings.MicrophoneDeviceId)
                ?? InputDevices.FirstOrDefault(device => device.IsDefault);

            if (IsEnabled && SelectedDevice is not null)
                await TryStartMicrophoneAsync(SelectedDevice.Id, cancellationToken);

            if (usedLegacyDisabledValue && SelectedDevice is not null)
            {
                await _settings.UpdateAsync(current =>
                {
                    current.MicrophoneEnabled = false;
                    current.MicrophoneDeviceId = SelectedDevice.Id;
                }, cancellationToken);
            }
        }
        finally { _hydrating = false; }
    }

    public void RefreshDevices()
    {
        _refreshing = true;
        try
        {
            var currentId = SelectedDevice?.Id;
            SelectedDevice = null;
            InputDevices.Clear();
            foreach (var device in _devices.GetInputDevices()) InputDevices.Add(device);
            SelectedDevice = InputDevices.FirstOrDefault(device => device.Id == currentId)
                ?? InputDevices.FirstOrDefault(device => device.IsDefault);
        }
        finally { _refreshing = false; }
    }

    /// <summary>
    /// Restarts microphone capture when it is enabled but no longer running, which happens
    /// after the device is unplugged and plugged back in. Does nothing while capture is
    /// healthy, so unrelated device notifications never interrupt the signal.
    /// </summary>
    public Task RecoverCaptureAsync()
    {
        if (Volatile.Read(ref _stopped) != 0 || _hydrating || !IsEnabled || _microphone.IsCapturing)
            return Task.CompletedTask;

        var deviceId = SelectedDevice?.Id;
        if (deviceId is null)
            return Task.CompletedTask;

        QueueTransition(async () =>
        {
            // Another queued transition may already have restarted capture.
            if (!IsEnabled || _microphone.IsCapturing) return;

            try
            {
                await _microphone.StartAsync(deviceId, _lifetimeCancellation.Token);
                _logger.LogInformation("Microphone capture recovered on device {DeviceId}", deviceId);
            }
            catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { }
            catch (Exception exception)
            {
                // Keep the user's enabled state: the device may simply not be back yet,
                // and the next device notification retries.
                _logger.LogWarning(exception,
                    "Could not recover microphone capture on device {DeviceId}", deviceId);
            }
        }, "recover microphone capture");

        lock (_taskLock) return _transitionTask;
    }

    [RelayCommand]
    public void Toggle()
    {
        if (Volatile.Read(ref _stopped) != 0) return;
        IsEnabled = !IsEnabled;
    }

    public Task ToggleAsync()
    {
        Toggle();
        lock (_taskLock) return _transitionTask;
    }

    partial void OnSelectedDeviceChanged(AudioDeviceInfo? value)
    {
        if (_hydrating || _refreshing || value is null || Volatile.Read(ref _stopped) != 0) return;
        QueueTransition(async () =>
        {
            if (IsEnabled)
            {
                try { await _microphone.SetDeviceAsync(value.Id); }
                catch (Exception exception) when (WasapiDeviceInUse.Matches(exception))
                {
                    IsEnabled = false;
                    _logger.LogWarning(exception,
                        "Microphone device {DeviceId} is in use. Release exclusive access, then retry capture.",
                        value.Id);
                }
            }
            await _settings.UpdateAsync(current => current.MicrophoneDeviceId = value.Id,
                _lifetimeCancellation.Token);
        }, "change microphone device");
    }

    partial void OnIsEnabledChanged(bool value)
    {
        if (_hydrating || Volatile.Read(ref _stopped) != 0) return;
        var deviceId = SelectedDevice?.Id;
        QueueTransition(async () =>
        {
            if (value && deviceId is not null)
            {
                if (!await TryStartMicrophoneAsync(deviceId, _lifetimeCancellation.Token)) return;
            }
            else
                await _microphone.StopAsync();
            await _settings.UpdateAsync(current => current.MicrophoneEnabled = value,
                _lifetimeCancellation.Token);
        }, value ? "enable microphone" : "disable microphone");
    }

    partial void OnMonitorChanged(bool value)
    {
        if (_hydrating || Volatile.Read(ref _stopped) != 0) return;
        _router.SetMonitorMicrophone(value);
        QueuePersistence(current => current.MonitorMicrophone = value, "persist microphone monitoring");
    }

    partial void OnBoostChanged(float value)
    {
        if (_hydrating || Volatile.Read(ref _stopped) != 0) return;
        _router.SetMicrophoneBoost(value);
        QueuePersistence(current => current.MicrophoneBoost = value, "persist microphone boost");
    }

    private async Task<bool> TryStartMicrophoneAsync(string deviceId, CancellationToken cancellationToken)
    {
        try
        {
            await _microphone.StartAsync(deviceId, cancellationToken);
            return true;
        }
        catch (Exception exception) when (WasapiDeviceInUse.Matches(exception))
        {
            IsEnabled = false;
            _logger.LogWarning(exception,
                "Microphone device {DeviceId} is in use. Release exclusive access, then retry capture.",
                deviceId);
            return false;
        }
    }

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
        _lifetimeCancellation.Cancel();
        Task transition;
        Task persistence;
        lock (_taskLock)
        {
            transition = _transitionTask;
            persistence = _persistenceTask;
        }
        await ObserveAsync(transition, "microphone transition");
        await ObserveAsync(persistence, "microphone persistence");
        try { await _microphone.StopAsync(); }
        finally { _lifetimeCancellation.Dispose(); }
    }

    private void QueueTransition(Func<Task> operation, string description)
    {
        if (Volatile.Read(ref _stopped) != 0) return;
        lock (_taskLock)
        {
            if (_stopped == 0)
                _transitionTask = RunAfterAsync(_transitionTask, operation, description);
        }
    }

    private void QueuePersistence(Action<AppSettings> mutation, string description)
    {
        if (Volatile.Read(ref _stopped) != 0) return;
        lock (_taskLock)
        {
            if (_stopped == 0)
                _persistenceTask = RunAfterAsync(_persistenceTask,
                    () => _settings.UpdateAsync(mutation, _lifetimeCancellation.Token), description);
        }
    }

    private async Task RunAfterAsync(Task previous, Func<Task> operation, string description)
    {
        // Defer execution until the queued task is assigned, including for synchronous failures.
        await Task.Yield();
        try { await previous; }
        catch { }
        if (Volatile.Read(ref _stopped) != 0) return;
        try { await operation(); }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { }
        catch (Exception exception) { _logger.LogError(exception, "Could not {Operation}", description); }
    }

    private async Task ObserveAsync(Task task, string description)
    {
        try { await task; }
        catch (Exception exception) { _logger.LogError(exception, "Failed to finish {Operation}", description); }
    }
}
