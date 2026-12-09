using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IterVC.Core.Settings;
using IterVC.Desktop.Services;

namespace IterVC.Desktop.ViewModels;

/// <summary>A profile button on the in-headset panel.</summary>
public sealed partial class VrProfileItem : ViewModelBase
{
    internal VrProfileItem(AudioDeviceProfile profile, bool isActive, Action<AudioDeviceProfile> apply)
    {
        Profile = profile;
        _isActive = isActive;
        ApplyCommand = new RelayCommand(() => apply(Profile));
    }

    public AudioDeviceProfile Profile { get; }
    public string Name => Profile.Name;
    public IRelayCommand ApplyCommand { get; }
    [ObservableProperty] private bool _isActive;
}

/// <summary>
/// State and commands of the SteamVR dashboard panel. It only reuses the existing view models: every
/// action goes through the same code paths as the desktop window and the global hotkeys.
/// </summary>
public sealed partial class VrPanelViewModel : ViewModelBase, IDisposable
{
    private readonly Func<HotkeyAction, Task> _runAction;

    internal VrPanelViewModel(MainViewModel main, SteamVrTexts texts, Func<HotkeyAction, Task> runAction)
    {
        Main = main;
        Texts = texts;
        _runAction = runAction;
        Audio.PropertyChanged += OnStateChanged;
        Audio.Microphone.PropertyChanged += OnStateChanged;
        Applications.PropertyChanged += OnStateChanged;
        Osc.PropertyChanged += OnStateChanged;
        Texts.PropertyChanged += OnStateChanged;
        Audio.Profiles.PropertyChanged += OnProfilesStateChanged;
        Audio.Profiles.Profiles.CollectionChanged += OnProfilesChanged;
        Applications.RunningApps.CollectionChanged += OnRunningAppsChanged;
        RebuildProfiles();
    }

    public MainViewModel Main { get; }
    public SteamVrTexts Texts { get; }
    public AudioRoutingViewModel Audio => Main.Audio;
    public ApplicationsViewModel Applications => Main.Applications;
    public OscChatboxViewModel Osc => Main.OscChatbox;
    public AudioMetersViewModel Meters => Audio.Meters;
    public ObservableCollection<VrProfileItem> Profiles { get; } = [];

    public bool IsRouting => Audio.IsRouting;
    public bool IsMicrophoneEnabled => Audio.Microphone.IsEnabled;
    public bool AreApplicationsMuted => Applications.AreApplicationsMuted;
    public bool IsOscEnabled => Osc.IsEnabled;
    public bool HasProfiles => Profiles.Count > 0;
    public bool HasApps => Applications.RunningApps.Count > 0;

    public string RoutingHeader => IsRouting ? Texts.RoutingActive : Texts.RoutingInactive;
    public string RoutingState => IsRouting ? Texts.On : Texts.Off;
    public string MicrophoneState => IsMicrophoneEnabled ? Texts.On : Texts.Off;
    public string ApplicationsState => AreApplicationsMuted ? Texts.Muted : Texts.Audible;
    public string OscState => IsOscEnabled ? Texts.On : Texts.Off;
    public string? ProfileStatus => Audio.Profiles.StatusMessage;
    public string ActiveProfileName => Audio.Profiles.SelectedProfile?.Name ?? Texts.NoActiveProfile;

    [RelayCommand]
    private Task ToggleRoutingAsync() => _runAction(HotkeyAction.ToggleRouting);

    [RelayCommand]
    private Task ToggleMicrophoneAsync() => _runAction(HotkeyAction.ToggleMicrophone);

    [RelayCommand]
    private Task ToggleApplicationsMuteAsync() => _runAction(HotkeyAction.ToggleApplicationsMute);

    [RelayCommand]
    private void ToggleOsc() => Osc.IsEnabled = !Osc.IsEnabled;

    /// <summary>Applies the profile after the active one (wrapping around), for the compact wrist menu.</summary>
    [RelayCommand]
    private void NextProfile()
    {
        var profiles = Audio.Profiles.Profiles;
        if (profiles.Count == 0) return;
        var index = Audio.Profiles.SelectedProfile is { } current ? profiles.IndexOf(current) : -1;
        ApplyProfile(profiles[(index + 1) % profiles.Count]);
    }

    public void Dispose()
    {
        Audio.PropertyChanged -= OnStateChanged;
        Audio.Microphone.PropertyChanged -= OnStateChanged;
        Applications.PropertyChanged -= OnStateChanged;
        Osc.PropertyChanged -= OnStateChanged;
        Texts.PropertyChanged -= OnStateChanged;
        Audio.Profiles.PropertyChanged -= OnProfilesStateChanged;
        Audio.Profiles.Profiles.CollectionChanged -= OnProfilesChanged;
        Applications.RunningApps.CollectionChanged -= OnRunningAppsChanged;
    }

    // Picking a profile here behaves exactly like picking it in the desktop selector.
    private void ApplyProfile(AudioDeviceProfile profile) => Audio.Profiles.SelectedProfile = profile;

    private void OnStateChanged(object? sender, PropertyChangedEventArgs args)
    {
        OnPropertyChanged(nameof(IsRouting));
        OnPropertyChanged(nameof(IsMicrophoneEnabled));
        OnPropertyChanged(nameof(AreApplicationsMuted));
        OnPropertyChanged(nameof(IsOscEnabled));
        OnPropertyChanged(nameof(RoutingHeader));
        OnPropertyChanged(nameof(RoutingState));
        OnPropertyChanged(nameof(MicrophoneState));
        OnPropertyChanged(nameof(ApplicationsState));
        OnPropertyChanged(nameof(OscState));
        OnPropertyChanged(nameof(ActiveProfileName));
    }

    private void OnProfilesStateChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(DeviceProfilesViewModel.SelectedProfile))
        {
            var active = Audio.Profiles.SelectedProfile;
            foreach (var item in Profiles) item.IsActive = ReferenceEquals(item.Profile, active);
            OnPropertyChanged(nameof(ActiveProfileName));
        }
        else if (args.PropertyName == nameof(DeviceProfilesViewModel.StatusMessage))
        {
            OnPropertyChanged(nameof(ProfileStatus));
        }
    }

    private void OnProfilesChanged(object? sender, NotifyCollectionChangedEventArgs args) => RebuildProfiles();

    private void OnRunningAppsChanged(object? sender, NotifyCollectionChangedEventArgs args) =>
        OnPropertyChanged(nameof(HasApps));

    private void RebuildProfiles()
    {
        Profiles.Clear();
        var active = Audio.Profiles.SelectedProfile;
        foreach (var profile in Audio.Profiles.Profiles)
            Profiles.Add(new VrProfileItem(profile, ReferenceEquals(profile, active), ApplyProfile));
        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(ActiveProfileName));
    }
}
