using IterVC.Core.Interfaces;
using IterVC.Core.Settings;
using IterVC.Desktop.Services.SteamVr;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace IterVC.Tests;

[TestClass]
public sealed class SteamVrProfileAutomationTests
{
    private static readonly AudioDeviceProfile VrProfile = new()
    {
        Id = "vr", Name = "VR", OutputDeviceId = "headset-out", VbCableDeviceId = "cable", MicrophoneDeviceId = "headset-mic"
    };

    [TestMethod]
    public async Task SessionStart_WithoutAChosenProfile_ChangesNothing()
    {
        var (automation, host, settings) = Create();

        await automation.OnSessionStartedAsync();

        Assert.AreEqual(0, host.AppliedProfiles.Count);
        Assert.IsNull(settings.Current.SteamVrPreviousSelection);
    }

    [TestMethod]
    public async Task SessionStart_AppliesTheProfileAndRemembersThePreviousSelection()
    {
        var (automation, host, settings) = Create(profileId: "vr");
        host.MakeAvailable("headset-out", "headset-mic");
        SteamVrAutomationOutcome? outcome = null;
        automation.Outcome += (_, value) => outcome = value;

        await automation.OnSessionStartedAsync();

        CollectionAssert.AreEqual(new[] { "vr" }, host.AppliedProfiles);
        Assert.AreEqual(SteamVrAutomationOutcome.Applied, outcome);
        var snapshot = settings.Current.SteamVrPreviousSelection!;
        Assert.AreEqual("speakers", snapshot.OutputDeviceId);
        Assert.AreEqual("cable", snapshot.VbCableDeviceId);
        Assert.AreEqual("desk-mic", snapshot.MicrophoneDeviceId);
        Assert.AreEqual("desk", snapshot.ActiveDeviceProfileId);
        Assert.AreEqual("vr", snapshot.AppliedProfileId);
    }

    [TestMethod]
    public async Task SessionStart_WaitsForHeadsetDevicesThatAppearLate()
    {
        var (automation, host, _) = Create(profileId: "vr", timeout: TimeSpan.FromSeconds(10));

        var start = automation.OnSessionStartedAsync();
        await Task.Delay(50);
        Assert.AreEqual(0, host.AppliedProfiles.Count, "Nothing may be applied before the devices exist.");

        host.MakeAvailable("headset-out");
        await Task.Delay(20);
        Assert.AreEqual(0, host.AppliedProfiles.Count, "Every device of the profile is awaited.");

        host.MakeAvailable("headset-mic");
        await start.WaitAsync(TimeSpan.FromSeconds(5));
        CollectionAssert.AreEqual(new[] { "vr" }, host.AppliedProfiles);
        Assert.IsTrue(host.LastApplyWasComplete);
    }

    [TestMethod]
    public async Task SessionStart_AppliesWhatIsAvailableAfterTheTimeout()
    {
        var (automation, host, _) = Create(profileId: "vr", timeout: TimeSpan.FromMilliseconds(50));
        host.MakeAvailable("headset-out");
        SteamVrAutomationOutcome? outcome = null;
        automation.Outcome += (_, value) => outcome = value;

        await automation.OnSessionStartedAsync().WaitAsync(TimeSpan.FromSeconds(5));

        CollectionAssert.AreEqual(new[] { "vr" }, host.AppliedProfiles);
        Assert.AreEqual(SteamVrAutomationOutcome.AppliedPartially, outcome);
    }

    [TestMethod]
    public async Task SessionStart_WithADeletedProfile_ClearsTheChoiceAndReportsIt()
    {
        var (automation, host, settings) = Create(profileId: "deleted");
        SteamVrAutomationOutcome? outcome = null;
        automation.Outcome += (_, value) => outcome = value;

        await automation.OnSessionStartedAsync();

        Assert.IsNull(settings.Current.SteamVrProfileId);
        Assert.AreEqual(SteamVrAutomationOutcome.ProfileMissing, outcome);
        Assert.AreEqual(0, host.AppliedProfiles.Count);
    }

    [TestMethod]
    public async Task SessionStart_WhenTheProfileIsAlreadyInUse_DoesNotSnapshotOrReapply()
    {
        var (automation, host, settings) = Create(profileId: "vr");
        host.MakeAvailable("headset-out", "headset-mic");
        host.CurrentSelection = DeviceSelection.Of(VrProfile);
        host.ActiveProfileId = "vr";

        await automation.OnSessionStartedAsync();

        Assert.AreEqual(0, host.AppliedProfiles.Count);
        Assert.IsNull(settings.Current.SteamVrPreviousSelection);
    }

    [TestMethod]
    public async Task SessionStart_KeepsTheSnapshotOfAnInterruptedSession()
    {
        var (automation, host, settings) = Create(profileId: "vr");
        host.MakeAvailable("headset-out", "headset-mic");
        settings.Current.SteamVrPreviousSelection = new SteamVrDeviceSnapshot
        {
            OutputDeviceId = "original-speakers", AppliedProfileId = "older"
        };

        await automation.OnSessionStartedAsync();

        Assert.AreEqual("original-speakers", settings.Current.SteamVrPreviousSelection!.OutputDeviceId);
        Assert.AreEqual("vr", settings.Current.SteamVrPreviousSelection.AppliedProfileId);
    }

    [TestMethod]
    public async Task SessionEnd_RestoresThePreviousSelectionWhileTheProfileIsStillInUse()
    {
        var (automation, host, settings) = Create(profileId: "vr");
        host.MakeAvailable("headset-out", "headset-mic");
        await automation.OnSessionStartedAsync();
        SteamVrAutomationOutcome? outcome = null;
        automation.Outcome += (_, value) => outcome = value;

        await automation.OnSessionEndedAsync();

        Assert.AreEqual(new DeviceSelection("speakers", "cable", "desk-mic"), host.CurrentSelection);
        Assert.AreEqual("desk", host.ActiveProfileId);
        Assert.AreEqual(SteamVrAutomationOutcome.Restored, outcome);
        Assert.IsNull(settings.Current.SteamVrPreviousSelection);
    }

    [TestMethod]
    public async Task SessionEnd_KeepsAManualChangeMadeDuringTheSession()
    {
        var (automation, host, settings) = Create(profileId: "vr");
        host.MakeAvailable("headset-out", "headset-mic", "other-mic");
        await automation.OnSessionStartedAsync();
        host.CurrentSelection = host.CurrentSelection with { MicrophoneDeviceId = "other-mic" };
        SteamVrAutomationOutcome? outcome = null;
        automation.Outcome += (_, value) => outcome = value;

        await automation.OnSessionEndedAsync();

        Assert.AreEqual("other-mic", host.CurrentSelection.MicrophoneDeviceId);
        Assert.AreEqual(0, host.Restores);
        Assert.AreEqual(SteamVrAutomationOutcome.RestoreSkippedBecauseChanged, outcome);
        Assert.IsNull(settings.Current.SteamVrPreviousSelection);
    }

    [TestMethod]
    public async Task SessionEnd_WithRestoreDisabled_ForgetsTheSnapshot()
    {
        var (automation, host, settings) = Create(profileId: "vr");
        host.MakeAvailable("headset-out", "headset-mic");
        await automation.OnSessionStartedAsync();
        settings.Current.RestoreDevicesAfterSteamVr = false;

        await automation.OnSessionEndedAsync();

        Assert.AreEqual(0, host.Restores);
        Assert.IsNull(settings.Current.SteamVrPreviousSelection);
        Assert.AreEqual(DeviceSelection.Of(VrProfile), host.CurrentSelection);
    }

    [TestMethod]
    public async Task SessionEnd_InterruptedByANewSession_KeepsTheSnapshot()
    {
        var (automation, host, settings) = Create(profileId: "vr", timeout: TimeSpan.FromSeconds(10));
        host.MakeAvailable("headset-out", "headset-mic");
        await automation.OnSessionStartedAsync();
        host.MakeUnavailable("speakers"); // The desktop device is missing, so restoring waits.

        var end = automation.OnSessionEndedAsync();
        await Task.Delay(30);
        await automation.OnSessionStartedAsync();
        await end.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(0, host.Restores);
        Assert.AreEqual("speakers", settings.Current.SteamVrPreviousSelection?.OutputDeviceId);
    }

    [TestMethod]
    public async Task RecoverInterruptedSession_RestoresALeftoverSnapshot()
    {
        var (automation, host, settings) = Create(profileId: "vr");
        host.MakeAvailable("headset-out", "headset-mic");
        host.CurrentSelection = DeviceSelection.Of(VrProfile);
        settings.Current.SteamVrPreviousSelection = new SteamVrDeviceSnapshot
        {
            OutputDeviceId = "speakers", VbCableDeviceId = "cable", MicrophoneDeviceId = "desk-mic",
            AppliedProfileId = "vr"
        };

        await automation.RecoverInterruptedSessionAsync();

        Assert.AreEqual(new DeviceSelection("speakers", "cable", "desk-mic"), host.CurrentSelection);
        Assert.IsNull(settings.Current.SteamVrPreviousSelection);
    }

    [TestMethod]
    public async Task RecoverInterruptedSession_WithoutASnapshot_DoesNothing()
    {
        var (automation, host, _) = Create(profileId: "vr");

        await automation.RecoverInterruptedSessionAsync();

        Assert.AreEqual(0, host.Restores);
    }

    private static (SteamVrProfileAutomation Automation, FakeDeviceHost Host, InMemorySettingsService Settings) Create(
        string? profileId = null, TimeSpan? timeout = null)
    {
        var settings = new InMemorySettingsService();
        settings.Current.SteamVrProfileId = profileId;
        var host = new FakeDeviceHost
        {
            CurrentSelection = new DeviceSelection("speakers", "cable", "desk-mic"),
            ActiveProfileId = "desk"
        };
        host.Profiles.Add(new AudioDeviceProfile
        {
            Id = "desk", Name = "Desk", OutputDeviceId = "speakers", VbCableDeviceId = "cable", MicrophoneDeviceId = "desk-mic"
        });
        host.Profiles.Add(VrProfile);
        host.MakeAvailable("speakers", "cable", "desk-mic");
        var automation = new SteamVrProfileAutomation(host, settings, NullLogger.Instance,
            timeout ?? TimeSpan.FromSeconds(5));
        return (automation, host, settings);
    }

    internal sealed class InMemorySettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);
        public Task SaveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UpdateAsync(Action<AppSettings> mutate, CancellationToken cancellationToken = default)
        {
            mutate(Current);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDeviceHost : ISteamVrDeviceHost
    {
        private readonly HashSet<string> _available = [];

        public List<AudioDeviceProfile> Profiles { get; } = [];
        public List<string> AppliedProfiles { get; } = [];
        public int Restores { get; private set; }
        public bool LastApplyWasComplete { get; private set; }
        public DeviceSelection CurrentSelection { get; set; } = new(null, null, null);
        public string? ActiveProfileId { get; set; }

        public event EventHandler? DevicesChanged;

        public void MakeAvailable(params string[] deviceIds)
        {
            foreach (var id in deviceIds) _available.Add(id);
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }

        public void MakeUnavailable(params string[] deviceIds)
        {
            foreach (var id in deviceIds) _available.Remove(id);
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }

        public AudioDeviceProfile? FindProfile(string profileId) => Profiles.FirstOrDefault(p => p.Id == profileId);

        public bool AreAvailable(DeviceSelection selection) =>
            new[] { selection.OutputDeviceId, selection.VbCableDeviceId, selection.MicrophoneDeviceId }
                .All(id => id is null || _available.Contains(id));

        public Task<bool> ApplyProfileAsync(AudioDeviceProfile profile)
        {
            AppliedProfiles.Add(profile.Id);
            LastApplyWasComplete = Select(DeviceSelection.Of(profile));
            ActiveProfileId = profile.Id;
            return Task.FromResult(LastApplyWasComplete);
        }

        public Task<bool> RestoreAsync(SteamVrDeviceSnapshot snapshot)
        {
            Restores++;
            var complete = Select(DeviceSelection.Of(snapshot));
            ActiveProfileId = snapshot.ActiveDeviceProfileId;
            return Task.FromResult(complete);
        }

        // Mirrors the real selectors: an unavailable device keeps the current selection.
        private bool Select(DeviceSelection target)
        {
            string? Pick(string? wanted, string? current) =>
                wanted is not null && _available.Contains(wanted) ? wanted : current;

            CurrentSelection = new DeviceSelection(
                Pick(target.OutputDeviceId, CurrentSelection.OutputDeviceId),
                Pick(target.VbCableDeviceId, CurrentSelection.VbCableDeviceId),
                Pick(target.MicrophoneDeviceId, CurrentSelection.MicrophoneDeviceId));
            return AreAvailable(target);
        }
    }
}
