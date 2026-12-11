using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IterVC.Core.Interfaces;
using IterVC.Core.Localization;
using IterVC.Core.Settings;
using IterVC.Core.SteamVr;

namespace IterVC.Desktop.ViewModels;

/// <summary>One entry of the SteamVR profile picker; a null id means "do not change devices".</summary>
public sealed record SteamVrProfileOption(string? ProfileId, string Name)
{
    // Lets a ComboBox show the option without a dedicated item template.
    public override string ToString() => Name;
}

/// <summary>Settings of the optional SteamVR integration. Persists every change immediately.</summary>
public sealed partial class SteamVrSettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly DeviceProfilesViewModel _profiles;
    private bool _hydrating;
    private string? _selectedProfileId;

    internal SteamVrSettingsViewModel(ISettingsService settings, DeviceProfilesViewModel profiles)
    {
        _settings = settings;
        _profiles = profiles;
        Texts = new SteamVrTexts(LocalizationService.Instance);
        Texts.PropertyChanged += (_, _) =>
        {
            RebuildProfileOptions();
            OnPropertyChanged(nameof(StatusText));
        };
        _profiles.Profiles.CollectionChanged += OnProfilesChanged;
        RebuildProfileOptions();
    }

    public SteamVrTexts Texts { get; }
    public ObservableCollection<SteamVrProfileOption> ProfileOptions { get; } = [];
    public bool HasProfiles => _profiles.Profiles.Count > 0;

    [ObservableProperty] private bool _isEnabled;
    [ObservableProperty] private bool _startWithSteamVr;
    [ObservableProperty] private bool _wristMenuEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWristMenuOnRightHand))]
    private bool _isWristMenuOnLeftHand = true;
    [ObservableProperty] private bool _controllerActionsEnabled = true;
    [ObservableProperty] private bool _hapticsEnabled = true;
    [ObservableProperty] private bool _restoreAfterSession = true;
    [ObservableProperty] private SteamVrProfileOption? _selectedProfileOption;
    [ObservableProperty] private string? _lastAutomationMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(IsConnected))]
    private SteamVrConnectionState _connectionState = SteamVrConnectionState.Disabled;

    public string StatusText => Texts.State(ConnectionState);

    /// <summary>Second radio button of the hand choice; mirrors <see cref="IsWristMenuOnLeftHand"/>.</summary>
    public bool IsWristMenuOnRightHand
    {
        get => !IsWristMenuOnLeftHand;
        set
        {
            if (value) IsWristMenuOnLeftHand = false;
        }
    }

    public SteamVrHand WristMenuHand => IsWristMenuOnLeftHand ? SteamVrHand.Left : SteamVrHand.Right;

    /// <summary>Where the user dragged the wrist menu, or null for the default spot.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetWristMenuPlacementCommand))]
    private IReadOnlyList<float>? _wristMenuPlacement;

    /// <summary>Remembers the spot the user dragged the wrist menu to.</summary>
    internal void SetWristMenuPlacement(IReadOnlyList<float> placement)
    {
        var copy = placement.ToList();
        WristMenuPlacement = copy;
        Persist(settings => settings.SteamVrWristMenuPlacement = copy, affectsService: true);
    }

    [RelayCommand(CanExecute = nameof(CanResetWristMenuPlacement))]
    private void ResetWristMenuPlacement()
    {
        WristMenuPlacement = null;
        Persist(settings => settings.SteamVrWristMenuPlacement = null, affectsService: true);
    }

    private bool CanResetWristMenuPlacement() => WristMenuPlacement is not null;
    public bool IsConnected => ConnectionState == SteamVrConnectionState.Connected;

    /// <summary>Raised after a setting that changes what the SteamVR service must do.</summary>
    internal event EventHandler? ConfigurationChanged;

    public void Hydrate(AppSettings settings)
    {
        _hydrating = true;
        try
        {
            IsEnabled = settings.SteamVrIntegrationEnabled;
            StartWithSteamVr = settings.StartWithSteamVr;
            WristMenuEnabled = settings.SteamVrWristMenuEnabled;
            IsWristMenuOnLeftHand = settings.SteamVrWristMenuHand == SteamVrHand.Left;
            WristMenuPlacement = settings.SteamVrWristMenuPlacement is { Count: 12 } placement ? placement.ToList() : null;
            ControllerActionsEnabled = settings.SteamVrControllerActionsEnabled;
            HapticsEnabled = settings.SteamVrHapticsEnabled;
            RestoreAfterSession = settings.RestoreDevicesAfterSteamVr;
            _selectedProfileId = settings.SteamVrProfileId;
            RebuildProfileOptions();
        }
        finally { _hydrating = false; }
    }

    /// <summary>Called when the automation cleared a profile choice that no longer exists.</summary>
    internal void ClearMissingProfile()
    {
        _selectedProfileId = null;
        RebuildProfileOptions();
    }

    partial void OnIsEnabledChanged(bool value) =>
        Persist(settings => settings.SteamVrIntegrationEnabled = value, affectsService: true);

    partial void OnStartWithSteamVrChanged(bool value) =>
        Persist(settings => settings.StartWithSteamVr = value, affectsService: true);

    partial void OnWristMenuEnabledChanged(bool value) =>
        Persist(settings => settings.SteamVrWristMenuEnabled = value, affectsService: true);

    partial void OnIsWristMenuOnLeftHandChanged(bool value)
    {
        if (_hydrating) return;
        // A dragged position belongs to the hand it was set on; the other hand starts at the default spot.
        WristMenuPlacement = null;
        Persist(settings =>
        {
            settings.SteamVrWristMenuHand = value ? SteamVrHand.Left : SteamVrHand.Right;
            settings.SteamVrWristMenuPlacement = null;
        }, affectsService: true);
    }

    partial void OnControllerActionsEnabledChanged(bool value) =>
        Persist(settings => settings.SteamVrControllerActionsEnabled = value, affectsService: true);

    partial void OnHapticsEnabledChanged(bool value) =>
        Persist(settings => settings.SteamVrHapticsEnabled = value, affectsService: false);

    partial void OnRestoreAfterSessionChanged(bool value) =>
        Persist(settings => settings.RestoreDevicesAfterSteamVr = value, affectsService: false);

    partial void OnSelectedProfileOptionChanged(SteamVrProfileOption? value)
    {
        // Rebuilding the options briefly clears the selection; only real choices are persisted.
        if (_hydrating || value is null) return;
        _selectedProfileId = value.ProfileId;
        Persist(settings => settings.SteamVrProfileId = value.ProfileId, affectsService: false);
    }

    private void OnProfilesChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        OnPropertyChanged(nameof(HasProfiles));
        if (args.Action == NotifyCollectionChangedAction.Remove && _selectedProfileId is { } selectedId
            && args.OldItems?.OfType<AudioDeviceProfile>().Any(profile => profile.Id == selectedId) == true)
        {
            // The chosen profile was deleted: fall back to "do not change devices".
            _selectedProfileId = null;
            if (!_hydrating) _ = _settings.UpdateAsync(settings => settings.SteamVrProfileId = null);
        }

        RebuildProfileOptions();
    }

    private void RebuildProfileOptions()
    {
        var wasHydrating = _hydrating;
        _hydrating = true;
        try
        {
            ProfileOptions.Clear();
            ProfileOptions.Add(new SteamVrProfileOption(null, Texts.ProfileNone));
            foreach (var profile in _profiles.Profiles)
                ProfileOptions.Add(new SteamVrProfileOption(profile.Id, profile.Name));

            SelectedProfileOption = ProfileOptions.FirstOrDefault(option => option.ProfileId == _selectedProfileId)
                                    ?? ProfileOptions[0];
        }
        finally { _hydrating = wasHydrating; }
    }

    private void Persist(Action<AppSettings> mutate, bool affectsService)
    {
        if (_hydrating) return;
        _ = _settings.UpdateAsync(mutate);
        if (affectsService) ConfigurationChanged?.Invoke(this, EventArgs.Empty);
    }
}
