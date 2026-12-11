using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IterVC.Desktop.Services;

namespace IterVC.Desktop.ViewModels;

/// <summary>What the wrist menu shows next to its action buttons.</summary>
public enum WristMenuPage
{
    None,
    Applications,
    Mix
}

/// <summary>
/// State and commands of the SteamVR wrist menu. It only reuses the existing view models: every action
/// goes through the same code paths as the desktop window and the global hotkeys.
/// </summary>
public sealed partial class WristMenuViewModel : ViewModelBase, IDisposable
{
    private readonly Func<HotkeyAction, Task> _runAction;

    /// <summary>Step of the − and + buttons next to each gain bar; a laser is too imprecise for fine changes.</summary>
    public const float GainStepDb = 1.5f;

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

    /// <summary>What the menu shows next to the actions; it starts collapsed to stay small.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowApplications))]
    [NotifyPropertyChangedFor(nameof(ShowMix))]
    [NotifyPropertyChangedFor(nameof(IsExpanded))]
    private WristMenuPage _page = WristMenuPage.None;

    /// <summary>
    /// Whether the menu is only a small icon. It starts that way and goes back to it whenever the menu
    /// hides, so it takes little space on the wrist and is hard to hit by accident while playing.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    private bool _isMinimized = true;

    public bool IsOpen => !IsMinimized;

    public bool ShowApplications => Page == WristMenuPage.Applications;
    public bool ShowMix => Page == WristMenuPage.Mix;
    public bool IsExpanded => Page != WristMenuPage.None;

    public float AppsGainMinimumDb => AudioRoutingViewModel.AppsGainMinimumDb;
    public float AppsGainMaximumDb => AudioRoutingViewModel.AppsGainMaximumDb;
    public float MicrophoneGainMinimumDb => MicrophoneViewModel.BoostMinimumDb;
    public float MicrophoneGainMaximumDb => MicrophoneViewModel.BoostMaximumDb;

    /// <summary>Same value as the Mix tab's applications gain slider (dB position, linear setting).</summary>
    public float AppsGainDb
    {
        get => Audio.AppsGainDb;
        set => Audio.AppsGainDb = Math.Clamp(value, AppsGainMinimumDb, AppsGainMaximumDb);
    }

    /// <summary>Same value as the Mix tab's microphone gain slider.</summary>
    public float MicrophoneGainDb
    {
        get => Audio.Microphone.BoostDb;
        set => Audio.Microphone.BoostDb = Math.Clamp(value, MicrophoneGainMinimumDb, MicrophoneGainMaximumDb);
    }

    public string AppsGainText => $"{Audio.AppsVolume:P0}";
    public string MicrophoneGainText => $"{Audio.Microphone.Boost:0.0}×";

    /// <summary>Opens the menu from its icon.</summary>
    [RelayCommand]
    private void Open() => IsMinimized = false;

    /// <summary>Folds everything back into the icon.</summary>
    [RelayCommand]
    public void Minimize()
    {
        Page = WristMenuPage.None;
        IsMinimized = true;
    }

    /// <summary>Opens the applications next to the actions, or folds them away if they are already open.</summary>
    [RelayCommand]
    private void ShowApplicationsPage() =>
        Page = Page == WristMenuPage.Applications ? WristMenuPage.None : WristMenuPage.Applications;

    /// <summary>Opens the mix next to the actions, or folds it away if it is already open.</summary>
    [RelayCommand]
    private void ShowMixPage() => Page = Page == WristMenuPage.Mix ? WristMenuPage.None : WristMenuPage.Mix;

    [RelayCommand]
    private void AppsGainDown() => AppsGainDb -= GainStepDb;

    [RelayCommand]
    private void AppsGainUp() => AppsGainDb += GainStepDb;

    [RelayCommand]
    private void MicrophoneGainDown() => MicrophoneGainDb -= GainStepDb;

    [RelayCommand]
    private void MicrophoneGainUp() => MicrophoneGainDb += GainStepDb;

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
        if (args.PropertyName is nameof(AudioRoutingViewModel.AppsVolume) or nameof(AudioRoutingViewModel.AppsGainDb))
        {
            OnPropertyChanged(nameof(AppsGainDb));
            OnPropertyChanged(nameof(AppsGainText));
        }
        else if (args.PropertyName is nameof(MicrophoneViewModel.Boost) or nameof(MicrophoneViewModel.BoostDb))
        {
            OnPropertyChanged(nameof(MicrophoneGainDb));
            OnPropertyChanged(nameof(MicrophoneGainText));
        }
    }

    private void OnRunningAppsChanged(object? sender, NotifyCollectionChangedEventArgs args) =>
        OnPropertyChanged(nameof(HasApps));

    private void OnProfilesChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(ActiveProfileName));
    }
}
