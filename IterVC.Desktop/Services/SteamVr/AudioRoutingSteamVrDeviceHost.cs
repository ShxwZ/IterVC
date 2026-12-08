using System.Collections.Specialized;
using IterVC.Core.Settings;
using IterVC.Desktop.ViewModels;

namespace IterVC.Desktop.Services.SteamVr;

/// <summary>Adapts the existing device selectors and profiles to <see cref="ISteamVrDeviceHost"/>.</summary>
internal sealed class AudioRoutingSteamVrDeviceHost : ISteamVrDeviceHost, IDisposable
{
    private readonly AudioRoutingViewModel _audio;

    public AudioRoutingSteamVrDeviceHost(AudioRoutingViewModel audio)
    {
        _audio = audio;
        _audio.OutputDevices.CollectionChanged += OnDevicesChanged;
        _audio.VbCableDevices.CollectionChanged += OnDevicesChanged;
        _audio.Microphone.InputDevices.CollectionChanged += OnDevicesChanged;
    }

    public event EventHandler? DevicesChanged;

    public DeviceSelection CurrentSelection => new(
        _audio.SelectedOutputDevice?.Id,
        _audio.SelectedVbCableDevice?.Id,
        _audio.Microphone.SelectedDevice?.Id);

    public string? ActiveProfileId => _audio.Profiles.SelectedProfile?.Id;

    public AudioDeviceProfile? FindProfile(string profileId) =>
        _audio.Profiles.Profiles.FirstOrDefault(profile => profile.Id == profileId);

    public bool AreAvailable(DeviceSelection selection) =>
        IsPresent(selection.OutputDeviceId, _audio.OutputDevices)
        && IsPresent(selection.VbCableDeviceId, _audio.VbCableDevices)
        && IsPresent(selection.MicrophoneDeviceId, _audio.Microphone.InputDevices);

    public Task<bool> ApplyProfileAsync(AudioDeviceProfile profile) =>
        _audio.Profiles.ApplyProfileForAutomationAsync(profile);

    public Task<bool> RestoreAsync(SteamVrDeviceSnapshot snapshot) =>
        _audio.Profiles.RestoreSelectionAsync(snapshot.OutputDeviceId, snapshot.VbCableDeviceId,
            snapshot.MicrophoneDeviceId, snapshot.ActiveDeviceProfileId);

    public void Dispose()
    {
        _audio.OutputDevices.CollectionChanged -= OnDevicesChanged;
        _audio.VbCableDevices.CollectionChanged -= OnDevicesChanged;
        _audio.Microphone.InputDevices.CollectionChanged -= OnDevicesChanged;
    }

    private static bool IsPresent(string? deviceId, IEnumerable<Core.Models.AudioDeviceInfo> devices) =>
        deviceId is null || devices.Any(device => device.Id == deviceId);

    private void OnDevicesChanged(object? sender, NotifyCollectionChangedEventArgs args) =>
        DevicesChanged?.Invoke(this, EventArgs.Empty);
}
