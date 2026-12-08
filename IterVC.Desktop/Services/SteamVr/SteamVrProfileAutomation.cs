using IterVC.Core.Interfaces;
using IterVC.Core.Settings;
using Microsoft.Extensions.Logging;

namespace IterVC.Desktop.Services.SteamVr;

/// <summary>The three device selections a profile stores.</summary>
internal sealed record DeviceSelection(string? OutputDeviceId, string? VbCableDeviceId, string? MicrophoneDeviceId)
{
    public static DeviceSelection Of(AudioDeviceProfile profile) =>
        new(profile.OutputDeviceId, profile.VbCableDeviceId, profile.MicrophoneDeviceId);

    public static DeviceSelection Of(SteamVrDeviceSnapshot snapshot) =>
        new(snapshot.OutputDeviceId, snapshot.VbCableDeviceId, snapshot.MicrophoneDeviceId);
}

/// <summary>What the automation needs from the device selectors, so its rules are testable without UI.</summary>
internal interface ISteamVrDeviceHost
{
    DeviceSelection CurrentSelection { get; }
    string? ActiveProfileId { get; }
    AudioDeviceProfile? FindProfile(string profileId);

    /// <summary>True when every non-null device id of the selection is currently present.</summary>
    bool AreAvailable(DeviceSelection selection);

    /// <summary>Raised when Windows adds or removes audio endpoints.</summary>
    event EventHandler? DevicesChanged;

    Task<bool> ApplyProfileAsync(AudioDeviceProfile profile);
    Task<bool> RestoreAsync(SteamVrDeviceSnapshot snapshot);
}

internal enum SteamVrAutomationOutcome
{
    Applied,
    AppliedPartially,
    ProfileMissing,
    Restored,
    RestoredPartially,
    RestoreSkippedBecauseChanged
}

/// <summary>
/// Applies the user's SteamVR profile when a session starts and restores the previous devices when it
/// ends. Rules:
/// <list type="bullet">
/// <item>Nothing happens unless a SteamVR profile is chosen.</item>
/// <item>Headset endpoints often appear seconds after SteamVR starts, so applying waits for the devices
/// (up to a timeout) and then applies whatever is available.</item>
/// <item>The pre-session selection is persisted, so a crash mid-session can still be restored.</item>
/// <item>Restoring only happens while the SteamVR profile is still in use; a manual change wins.</item>
/// </list>
/// Must be used from a single thread (the UI thread).
/// </summary>
internal sealed class SteamVrProfileAutomation
{
    internal static readonly TimeSpan DefaultDeviceWaitTimeout = TimeSpan.FromSeconds(20);

    private readonly ISteamVrDeviceHost _host;
    private readonly ISettingsService _settings;
    private readonly ILogger _logger;
    private readonly TimeSpan _deviceWaitTimeout;
    private CancellationTokenSource? _pending;

    public SteamVrProfileAutomation(ISteamVrDeviceHost host, ISettingsService settings, ILogger logger,
        TimeSpan? deviceWaitTimeout = null)
    {
        _host = host;
        _settings = settings;
        _logger = logger;
        _deviceWaitTimeout = deviceWaitTimeout ?? DefaultDeviceWaitTimeout;
    }

    /// <summary>Raised with the result of an apply or restore, for status messages.</summary>
    public event EventHandler<SteamVrAutomationOutcome>? Outcome;

    public async Task OnSessionStartedAsync()
    {
        var token = BeginOperation();
        var settings = _settings.Current;
        if (settings.SteamVrProfileId is not { } profileId) return;

        var profile = _host.FindProfile(profileId);
        if (profile is null)
        {
            _logger.LogWarning("The SteamVR profile no longer exists; clearing the choice");
            await _settings.UpdateAsync(current => current.SteamVrProfileId = null);
            Outcome?.Invoke(this, SteamVrAutomationOutcome.ProfileMissing);
            return;
        }

        var target = DeviceSelection.Of(profile);
        var snapshot = settings.SteamVrPreviousSelection;
        if (snapshot is null)
        {
            if (_host.CurrentSelection == target && _host.ActiveProfileId == profile.Id) return;

            var current = _host.CurrentSelection;
            snapshot = new SteamVrDeviceSnapshot
            {
                OutputDeviceId = current.OutputDeviceId,
                VbCableDeviceId = current.VbCableDeviceId,
                MicrophoneDeviceId = current.MicrophoneDeviceId,
                ActiveDeviceProfileId = _host.ActiveProfileId,
                AppliedProfileId = profile.Id
            };
        }
        else
        {
            // A snapshot left by an interrupted session still holds the real desktop selection: keep it.
            snapshot.AppliedProfileId = profile.Id;
        }

        var saved = snapshot;
        await _settings.UpdateAsync(current => current.SteamVrPreviousSelection = saved);

        await WaitForDevicesAsync(target, token);
        if (token.IsCancellationRequested) return;

        var complete = await _host.ApplyProfileAsync(profile);
        _logger.LogInformation("Applied the SteamVR profile (complete: {Complete})", complete);
        Outcome?.Invoke(this, complete ? SteamVrAutomationOutcome.Applied : SteamVrAutomationOutcome.AppliedPartially);
    }

    public async Task OnSessionEndedAsync()
    {
        var token = BeginOperation();
        var settings = _settings.Current;
        if (settings.SteamVrPreviousSelection is not { } snapshot) return;

        if (!settings.RestoreDevicesAfterSteamVr)
        {
            await ClearSnapshotAsync();
            return;
        }

        var applied = snapshot.AppliedProfileId is { } appliedId ? _host.FindProfile(appliedId) : null;
        if (applied is null || _host.CurrentSelection != DeviceSelection.Of(applied))
        {
            _logger.LogInformation("Devices changed during the SteamVR session; keeping the current selection");
            await ClearSnapshotAsync();
            Outcome?.Invoke(this, SteamVrAutomationOutcome.RestoreSkippedBecauseChanged);
            return;
        }

        await WaitForDevicesAsync(DeviceSelection.Of(snapshot), token);
        // A new session started while waiting: keep the snapshot for that session.
        if (token.IsCancellationRequested) return;

        var complete = await _host.RestoreAsync(snapshot);
        await ClearSnapshotAsync();
        _logger.LogInformation("Restored the devices from before SteamVR (complete: {Complete})", complete);
        Outcome?.Invoke(this, complete ? SteamVrAutomationOutcome.Restored : SteamVrAutomationOutcome.RestoredPartially);
    }

    /// <summary>Restores a selection left by a session that never ended cleanly (crash, power loss).</summary>
    public Task RecoverInterruptedSessionAsync() =>
        _settings.Current.SteamVrPreviousSelection is null ? Task.CompletedTask : OnSessionEndedAsync();

    /// <summary>Cancels any pending wait, e.g. when the integration is turned off.</summary>
    public void Cancel()
    {
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;
    }

    private CancellationToken BeginOperation()
    {
        Cancel();
        _pending = new CancellationTokenSource();
        return _pending.Token;
    }

    private Task ClearSnapshotAsync() => _settings.UpdateAsync(current => current.SteamVrPreviousSelection = null);

    private async Task WaitForDevicesAsync(DeviceSelection target, CancellationToken token)
    {
        if (_host.AreAvailable(target)) return;

        var available = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnDevicesChanged(object? sender, EventArgs args)
        {
            if (_host.AreAvailable(target)) available.TrySetResult();
        }

        _host.DevicesChanged += OnDevicesChanged;
        try
        {
            if (_host.AreAvailable(target)) return;
            _logger.LogInformation("Waiting up to {Timeout} for the SteamVR profile devices", _deviceWaitTimeout);
            await Task.WhenAny(available.Task, Task.Delay(_deviceWaitTimeout, token));
        }
        finally { _host.DevicesChanged -= OnDevicesChanged; }
    }
}
