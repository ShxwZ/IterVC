using IterVC.Core.Interfaces;
using IterVC.Core.Models;
using IterVC.Core.Settings;
using IterVC.Core.SteamVr;
using IterVC.Desktop.Services;
using IterVC.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace IterVC.Tests;

[TestClass]
public sealed class SteamVrViewModelTests
{
    [TestMethod]
    public void Settings_ListDoNotChangePlusEveryProfileAndHydrateTheChoice()
    {
        var (audio, settings) = CreateAudio();
        HydrateProfiles(audio);
        var viewModel = new SteamVrSettingsViewModel(settings, audio.Profiles);

        viewModel.Hydrate(new AppSettings { SteamVrIntegrationEnabled = true, SteamVrProfileId = "vr" });

        CollectionAssert.AreEqual(new string?[] { null, "desk", "vr" },
            viewModel.ProfileOptions.Select(option => option.ProfileId).ToArray());
        Assert.AreEqual("vr", viewModel.SelectedProfileOption?.ProfileId);
        Assert.IsTrue(viewModel.IsEnabled);
        Assert.IsTrue(viewModel.HasProfiles);
    }

    [TestMethod]
    public void Settings_PersistChangesAndAnnounceThoseThatAffectTheService()
    {
        var (audio, settings) = CreateAudio();
        HydrateProfiles(audio);
        var viewModel = new SteamVrSettingsViewModel(settings, audio.Profiles);
        viewModel.Hydrate(settings.Current);
        var announcements = 0;
        viewModel.ConfigurationChanged += (_, _) => announcements++;

        viewModel.IsEnabled = true;
        viewModel.StartWithSteamVr = true;
        viewModel.RestoreAfterSession = false;
        viewModel.IsWristMenuOnRightHand = true;
        viewModel.SelectedProfileOption = viewModel.ProfileOptions.Single(option => option.ProfileId == "vr");

        Assert.IsTrue(settings.Current.SteamVrIntegrationEnabled);
        Assert.IsTrue(settings.Current.StartWithSteamVr);
        Assert.IsFalse(settings.Current.RestoreDevicesAfterSteamVr);
        Assert.AreEqual("vr", settings.Current.SteamVrProfileId);
        Assert.AreEqual(SteamVrHand.Right, settings.Current.SteamVrWristMenuHand);
        Assert.AreEqual(SteamVrHand.Right, viewModel.WristMenuHand);
        Assert.IsTrue(viewModel.WristMenuEnabled, "The wrist menu is on by default.");
        Assert.AreEqual(3, announcements, "Only the switches that change what SteamVR shows reconfigure the service.");
    }

    [TestMethod]
    public void Settings_DeletingTheChosenProfileFallsBackToDoNotChange()
    {
        var (audio, settings) = CreateAudio();
        HydrateProfiles(audio);
        settings.Current.SteamVrProfileId = "vr";
        var viewModel = new SteamVrSettingsViewModel(settings, audio.Profiles);
        viewModel.Hydrate(settings.Current);

        audio.Profiles.Profiles.Remove(audio.Profiles.Profiles.Single(profile => profile.Id == "vr"));

        Assert.IsNull(settings.Current.SteamVrProfileId);
        Assert.IsNull(viewModel.SelectedProfileOption?.ProfileId);
        Assert.AreEqual(2, viewModel.ProfileOptions.Count);
    }

    [TestMethod]
    public void Settings_RememberTheDraggedSpotUntilResetOrTheHandChanges()
    {
        var (audio, settings) = CreateAudio();
        var viewModel = new SteamVrSettingsViewModel(settings, audio.Profiles);
        viewModel.Hydrate(settings.Current);
        Assert.IsFalse(viewModel.ResetWristMenuPlacementCommand.CanExecute(null));

        var placement = Enumerable.Range(0, 12).Select(i => (float)i).ToArray();
        viewModel.SetWristMenuPlacement(placement);
        CollectionAssert.AreEqual(placement, settings.Current.SteamVrWristMenuPlacement);
        Assert.IsTrue(viewModel.ResetWristMenuPlacementCommand.CanExecute(null));

        viewModel.ResetWristMenuPlacementCommand.Execute(null);
        Assert.IsNull(settings.Current.SteamVrWristMenuPlacement);
        Assert.IsNull(viewModel.WristMenuPlacement);

        viewModel.SetWristMenuPlacement(placement);
        viewModel.IsWristMenuOnRightHand = true;
        Assert.IsNull(settings.Current.SteamVrWristMenuPlacement, "A spot belongs to the hand it was set on.");

        var reloaded = new SteamVrSettingsViewModel(settings, audio.Profiles);
        settings.Current.SteamVrWristMenuPlacement = placement.ToList();
        reloaded.Hydrate(settings.Current);
        CollectionAssert.AreEqual(placement, reloaded.WristMenuPlacement!.ToArray());
    }

    [TestMethod]
    public async Task Profiles_AutomationApplyReportsWhetherEveryDeviceWasAvailable()
    {
        var (audio, _) = CreateAudio();
        HydrateProfiles(audio);
        var vr = audio.Profiles.Profiles.Single(profile => profile.Id == "vr");

        Assert.IsTrue(await audio.Profiles.ApplyProfileForAutomationAsync(vr));
        Assert.AreEqual("headset", audio.SelectedOutputDevice?.Id);
        Assert.AreSame(vr, audio.Profiles.SelectedProfile);

        vr.MicrophoneDeviceId = "unplugged-mic";
        Assert.IsFalse(await audio.Profiles.ApplyProfileForAutomationAsync(vr));
    }

    [TestMethod]
    public async Task Profiles_RestoreSelectionMarksThePreviousProfileWithoutReapplyingIt()
    {
        var (audio, _) = CreateAudio();
        HydrateProfiles(audio);
        await audio.Profiles.ApplyProfileForAutomationAsync(audio.Profiles.Profiles.Single(p => p.Id == "vr"));

        var complete = await audio.Profiles.RestoreSelectionAsync("speakers", "cable", "desk-mic", "desk");

        Assert.IsTrue(complete);
        Assert.AreEqual("speakers", audio.SelectedOutputDevice?.Id);
        Assert.AreEqual("desk-mic", audio.Microphone.SelectedDevice?.Id);
        Assert.AreEqual("desk", audio.Profiles.SelectedProfile?.Id);
        Assert.IsFalse(audio.Profiles.IsSelectedProfileModified);
    }

    [TestMethod]
    public async Task WristMenu_TogglesUseTheSharedActionPathAndProfileButtonCyclesProfiles()
    {
        var main = CreateMain(out var audio);
        HydrateProfiles(audio);
        var actions = new List<HotkeyAction>();
        using var wrist = new WristMenuViewModel(main, new SteamVrTexts(Core.Localization.LocalizationService.Instance),
            action => { actions.Add(action); return Task.CompletedTask; });

        await wrist.ToggleRoutingCommand.ExecuteAsync(null);
        await wrist.ToggleMicrophoneCommand.ExecuteAsync(null);
        await wrist.ToggleApplicationsMuteCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[]
        {
            HotkeyAction.ToggleRouting, HotkeyAction.ToggleMicrophone, HotkeyAction.ToggleApplicationsMute
        }, actions);

        Assert.IsTrue(wrist.HasProfiles);
        Assert.IsFalse(wrist.HasApps);
        Assert.AreEqual("Desk", wrist.ActiveProfileName);
        wrist.NextProfileCommand.Execute(null);
        Assert.AreEqual("vr", audio.Profiles.SelectedProfile?.Id);
        Assert.AreEqual("VR", wrist.ActiveProfileName);
        Assert.AreEqual("headset", audio.SelectedOutputDevice?.Id, "Cycling applies the profile like the selector.");

        wrist.NextProfileCommand.Execute(null);
        Assert.AreEqual("desk", audio.Profiles.SelectedProfile?.Id, "Cycling wraps around to the first profile.");
        await main.DisposeAsync();
    }

    [TestMethod]
    public async Task WristMenu_MixPageAdjustsTheSameGainsAsTheMixTab()
    {
        var main = CreateMain(out var audio);
        using var wrist = new WristMenuViewModel(main, new SteamVrTexts(Core.Localization.LocalizationService.Instance),
            _ => Task.CompletedTask);

        Assert.IsFalse(wrist.IsExpanded, "The menu starts folded, with only the actions.");
        wrist.ShowApplicationsPageCommand.Execute(null);
        Assert.IsTrue(wrist.ShowApplications);
        Assert.IsTrue(wrist.IsExpanded);
        wrist.ShowMixPageCommand.Execute(null);
        Assert.IsTrue(wrist.ShowMix);
        Assert.IsFalse(wrist.ShowApplications);

        var changed = new List<string?>();
        wrist.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        var before = wrist.MicrophoneGainDb;
        wrist.MicrophoneGainUpCommand.Execute(null);
        Assert.AreEqual(before + WristMenuViewModel.GainStepDb, audio.Microphone.BoostDb, 0.01f);
        CollectionAssert.Contains(changed, nameof(WristMenuViewModel.MicrophoneGainText));

        for (var i = 0; i < 40; i++) wrist.MicrophoneGainUpCommand.Execute(null);
        Assert.AreEqual(MicrophoneViewModel.BoostMaximum, audio.Microphone.Boost, 0.001f, "Steps stop at the maximum.");

        wrist.AppsGainDb = -100f;
        Assert.AreEqual(0f, audio.AppsVolume, "The bottom of the applications bar is silence, as in the Mix tab.");
        wrist.AppsGainUpCommand.Execute(null);
        Assert.IsTrue(audio.AppsVolume > 0f);

        wrist.ShowMixPageCommand.Execute(null);
        Assert.IsFalse(wrist.IsExpanded, "Tapping the open page again folds the menu.");
        await main.DisposeAsync();
    }

    [TestMethod]
    public async Task WristMenu_StartsAsAnIconAndFoldsBackIntoIt()
    {
        var main = CreateMain(out _);
        using var wrist = new WristMenuViewModel(main, new SteamVrTexts(Core.Localization.LocalizationService.Instance),
            _ => Task.CompletedTask);

        Assert.IsTrue(wrist.IsMinimized, "Only a small icon until the user opens it.");
        wrist.OpenCommand.Execute(null);
        Assert.IsTrue(wrist.IsOpen);
        wrist.ShowMixPageCommand.Execute(null);
        Assert.IsTrue(wrist.IsExpanded);

        wrist.Minimize();
        Assert.IsTrue(wrist.IsMinimized);
        Assert.IsFalse(wrist.IsExpanded, "Minimizing also folds the applications or the mix.");
        await main.DisposeAsync();
    }

    private static void HydrateProfiles(AudioRoutingViewModel audio)
    {
        audio.RefreshDevices();
        audio.Microphone.RefreshDevices();
        audio.SelectedOutputDevice = audio.OutputDevices.Single(device => device.Id == "speakers");
        audio.SelectedVbCableDevice = audio.VbCableDevices.Single(device => device.Id == "cable");
        audio.Microphone.SelectedDevice = audio.Microphone.InputDevices.Single(device => device.Id == "desk-mic");
        audio.Profiles.Hydrate(new AppSettings
        {
            DeviceProfiles =
            [
                new AudioDeviceProfile
                {
                    Id = "desk", Name = "Desk", OutputDeviceId = "speakers", VbCableDeviceId = "cable",
                    MicrophoneDeviceId = "desk-mic"
                },
                new AudioDeviceProfile
                {
                    Id = "vr", Name = "VR", OutputDeviceId = "headset", VbCableDeviceId = "cable",
                    MicrophoneDeviceId = "headset-mic"
                }
            ],
            ActiveDeviceProfileId = "desk"
        });
    }

    private static (AudioRoutingViewModel Audio, SteamVrProfileAutomationTests.InMemorySettingsService Settings) CreateAudio()
    {
        var settings = new SteamVrProfileAutomationTests.InMemorySettingsService();
        var router = Mock.Of<IAudioRouterService>();
        var devices = CreateDevices();
        var applications = new ApplicationsViewModel(Mock.Of<IApplicationAudioService>(), router, settings,
            NullLogger<ApplicationsViewModel>.Instance, new TextsViewModel());
        var microphone = new MicrophoneViewModel(router, Mock.Of<IMicrophoneService>(), devices.Object, settings,
            NullLogger<MicrophoneViewModel>.Instance);
        var noiseGate = new NoiseGateViewModel(router, settings, NullLogger<NoiseGateViewModel>.Instance);
        var audio = new AudioRoutingViewModel(router, devices.Object, settings, applications, microphone, noiseGate,
            NullLogger<AudioRoutingViewModel>.Instance);
        return (audio, settings);
    }

    private static MainViewModel CreateMain(out AudioRoutingViewModel audio)
    {
        var (createdAudio, settings) = CreateAudio();
        audio = createdAudio;
        var texts = new TextsViewModel();
        var osc = new OscChatboxViewModel(Mock.Of<IOscChatboxWorker>(), settings,
            NullLogger<OscChatboxViewModel>.Instance);
        var updates = new UpdateViewModel(Mock.Of<IUpdateService>(), settings,
            Mock.Of<IExternalUrlLauncher>(), texts, NullLogger<UpdateViewModel>.Instance);
        var hotkeys = new HotkeysViewModel(Mock.Of<IGlobalHotkeyService>(), settings, texts);
        var language = new LanguageViewModel(Core.Localization.LocalizationService.Instance, settings,
            texts, hotkeys, audio.Applications, updates, NullLogger<LanguageViewModel>.Instance);
        var settingsViewModel = new SettingsViewModel(language, hotkeys, updates);
        return new MainViewModel(CreateDevices().Object, audio, settings, NullLogger<MainViewModel>.Instance,
            osc, settingsViewModel);
    }

    private static Mock<IDeviceService> CreateDevices()
    {
        var outputs = new[]
        {
            new AudioDeviceInfo { Id = "speakers", Name = "Speakers", Kind = AudioDeviceKind.Output, IsDefault = true },
            new AudioDeviceInfo { Id = "headset", Name = "Headset", Kind = AudioDeviceKind.Output },
            new AudioDeviceInfo { Id = "cable", Name = "VB-Cable", Kind = AudioDeviceKind.Output }
        };
        var inputs = new[]
        {
            new AudioDeviceInfo { Id = "desk-mic", Name = "Desk mic", Kind = AudioDeviceKind.Input, IsDefault = true },
            new AudioDeviceInfo { Id = "headset-mic", Name = "Headset mic", Kind = AudioDeviceKind.Input }
        };
        var devices = new Mock<IDeviceService>();
        devices.Setup(service => service.GetOutputDevices()).Returns(outputs);
        devices.Setup(service => service.GetInputDevices()).Returns(inputs);
        devices.Setup(service => service.FindVbCableDevice()).Returns(outputs[2]);
        return devices;
    }
}
