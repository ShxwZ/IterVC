using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IterVC.Desktop.Services;

namespace IterVC.Desktop.ViewModels;

/// <summary>
/// State and commands of the SteamVR wrist menu. It only reuses the existing view models: every action
/// goes through the same code paths as the desktop window and the global hotkeys.
/// </summary>
public sealed partial class WristMenuViewModel : ViewModelBase, IDisposable
{
    private readonly Func<HotkeyAction, Task> _runAction;

    internal WristMenuViewModel(MainViewModel main, SteamVrTexts texts, Func<HotkeyAction, Task> runAction)
    {
        Main = main;
        Texts = texts;
        _runAction = runAction;
        Audio.PropertyChanged += OnStateChanged;
        Audio.Microphone.PropertyChanged += OnStateChanged;
        Applications.PropertyChanged += OnStateChanged;
        Texts.PropertyChanged += OnStateChanged;
        Audio.Profiles.PropertyChanged += OnStateChanged;
        Audio.Profiles.Profiles.CollectionChanged += OnProfilesChanged;
        Applications.RunningApps.CollectionChanged += OnRunningAppsChanged;
    }

    public MainViewModel Main { get; }
    public SteamVrTexts Texts { get; }
    public AudioRoutingViewModel Audio => Main.Audio;
    public ApplicationsViewModel Applications => Main.Applications;

    public bool IsRouting => Audio.IsRouting;
    public bool IsMicrophoneEnabled => Audio.Microphone.IsEnabled;
    public bool AreApplicationsMuted => Applications.AreApplicationsMuted;
    public bool HasProfiles => Audio.Profiles.Profiles.Count > 0;
    public bool HasApps => Applications.RunningApps.Count > 0;
    public string ActiveProfileName => Audio.Profiles.SelectedProfile?.Name ?? Texts.NoActiveProfile;

    [RelayCommand]
    private Task ToggleRoutingAsync() => _runAction(HotkeyAction.ToggleRouting);

    [RelayCommand]
    private Task ToggleMicrophoneAsync() => _runAction(HotkeyAction.ToggleMicrophone);

    [RelayCommand]
    private Task ToggleApplicationsMuteAsync() => _runAction(HotkeyAction.ToggleApplicationsMute);

    /// <summary>
    /// Applies the profile after the active one (wrapping around), exactly like picking it in the desktop
    /// selector.
    /// </summary>
    [RelayCommand]
    private void NextProfile()
    {
        var profiles = Audio.Profiles.Profiles;
        if (profiles.Count == 0) return;
        var index = Audio.Profiles.SelectedProfile is { } current ? profiles.IndexOf(current) : -1;
        Audio.Profiles.SelectedProfile = profiles[(index + 1) % profiles.Count];
    }

    public void Dispose()
    {
        Audio.PropertyChanged -= OnStateChanged;
        Audio.Microphone.PropertyChanged -= OnStateChanged;
        Applications.PropertyChanged -= OnStateChanged;
        Texts.PropertyChanged -= OnStateChanged;
        Audio.Profiles.PropertyChanged -= OnStateChanged;
        Audio.Profiles.Profiles.CollectionChanged -= OnProfilesChanged;
        Applications.RunningApps.CollectionChanged -= OnRunningAppsChanged;
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs args)
    {
        OnPropertyChanged(nameof(IsRouting));
        OnPropertyChanged(nameof(IsMicrophoneEnabled));
        OnPropertyChanged(nameof(AreApplicationsMuted));
        OnPropertyChanged(nameof(ActiveProfileName));
    }

    private void OnRunningAppsChanged(object? sender, NotifyCollectionChangedEventArgs args) =>
        OnPropertyChanged(nameof(HasApps));

    private void OnProfilesChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(ActiveProfileName));
    }
}
