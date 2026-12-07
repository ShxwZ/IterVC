using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IterVC.Core.Interfaces;
using IterVC.Core.Localization;
using IterVC.Core.Settings;
using Microsoft.Extensions.Logging;

namespace IterVC.Desktop.ViewModels;

internal enum ProfileNameProblem
{
    None,
    Empty,
    TooLong,
    Duplicate
}

/// <summary>Reglas puras de los perfiles, separadas del ViewModel para poder probarlas sin interfaz.</summary>
internal static class DeviceProfileRules
{
    public const int MaxNameLength = 40;

    public static string NormalizeName(string? name) => (name ?? string.Empty).Trim();

    public static ProfileNameProblem Validate(string? name, IEnumerable<AudioDeviceProfile> existing)
    {
        var normalized = NormalizeName(name);
        if (normalized.Length == 0) return ProfileNameProblem.Empty;
        if (normalized.Length > MaxNameLength) return ProfileNameProblem.TooLong;
        return existing.Any(profile => string.Equals(profile.Name, normalized, StringComparison.OrdinalIgnoreCase))
            ? ProfileNameProblem.Duplicate
            : ProfileNameProblem.None;
    }

    /// <summary>Un perfil coincide con la selección actual si sus tres ids son idénticos (null incluido).</summary>
    public static bool Matches(AudioDeviceProfile profile, string? outputId, string? cableId, string? microphoneId) =>
        string.Equals(profile.OutputDeviceId, outputId, StringComparison.Ordinal)
        && string.Equals(profile.VbCableDeviceId, cableId, StringComparison.Ordinal)
        && string.Equals(profile.MicrophoneDeviceId, microphoneId, StringComparison.Ordinal);
}

/// <summary>
/// Perfiles de dispositivos: guardan la combinación de dispositivo de referencia, cable virtual y
/// micrófono, y la restauran con un clic. Aplicar un perfil solo cambia las tres selecciones existentes,
/// así que reutiliza todo el comportamiento ya probado de cada selector (reinicio del ruteo, cambio de
/// micrófono, redetección de apps y guardado de ajustes).
/// </summary>
public sealed partial class DeviceProfilesViewModel : ViewModelBase
{
    private readonly AudioRoutingViewModel _audio;
    private readonly ISettingsService _settings;
    private readonly ILogger _logger;
    private bool _suppressApply;
    private bool _applying;

    public DeviceProfilesViewModel(AudioRoutingViewModel audio, ISettingsService settings, ILogger logger)
    {
        _audio = audio;
        _settings = settings;
        _logger = logger;
        Texts = new DeviceProfileTexts(LocalizationService.Instance);
        _audio.PropertyChanged += OnDeviceSelectionChanged;
        _audio.Microphone.PropertyChanged += OnDeviceSelectionChanged;
    }

    public DeviceProfileTexts Texts { get; }
    public ObservableCollection<AudioDeviceProfile> Profiles { get; } = [];
    public int MaxNameLength => DeviceProfileRules.MaxNameLength;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedProfile))]
    private AudioDeviceProfile? _selectedProfile;

    [ObservableProperty] private bool _isNaming;
    [ObservableProperty] private string _newProfileName = string.Empty;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isSelectedProfileModified;

    public bool HasSelectedProfile => SelectedProfile is not null;

    /// <summary>Carga los perfiles guardados. Debe llamarse cuando ya están hidratadas las tres selecciones.</summary>
    public void Hydrate(AppSettings settings)
    {
        Profiles.Clear();
        foreach (var profile in settings.DeviceProfiles.Where(profile => !string.IsNullOrWhiteSpace(profile.Name)))
            Profiles.Add(profile);

        SelectWithoutApplying(Profiles.FirstOrDefault(profile => profile.Id == settings.ActiveDeviceProfileId));
        UpdateModified();
    }

    partial void OnSelectedProfileChanged(AudioDeviceProfile? value)
    {
        if (_suppressApply || value is null) return;
        _ = ApplyProfileAsync(value);
    }

    private async Task ApplyProfileAsync(AudioDeviceProfile profile)
    {
        var unavailable = new List<string>();
        _applying = true;
        try
        {
            if (profile.OutputDeviceId is not null)
            {
                var device = _audio.OutputDevices.FirstOrDefault(item => item.Id == profile.OutputDeviceId);
                if (device is null) unavailable.Add(Texts.KindReference);
                else _audio.SelectedOutputDevice = device;
            }

            if (profile.VbCableDeviceId is not null)
            {
                var device = _audio.VbCableDevices.FirstOrDefault(item => item.Id == profile.VbCableDeviceId);
                if (device is null) unavailable.Add(Texts.KindCable);
                else _audio.SelectedVbCableDevice = device;
            }

            if (profile.MicrophoneDeviceId is not null)
            {
                var device = _audio.Microphone.InputDevices.FirstOrDefault(item => item.Id == profile.MicrophoneDeviceId);
                if (device is null) unavailable.Add(Texts.KindMicrophone);
                else _audio.Microphone.SelectedDevice = device;
            }
        }
        finally { _applying = false; }

        UpdateModified();
        StatusMessage = unavailable.Count == 0
            ? Texts.Applied(profile.Name)
            : Texts.AppliedPartially(profile.Name, string.Join(", ", unavailable));
        await PersistAsync(profile.Id);
    }

    [RelayCommand]
    private void BeginNew()
    {
        NewProfileName = Texts.SuggestName(Profiles.Count + 1);
        StatusMessage = null;
        IsNaming = true;
    }

    [RelayCommand]
    private void CancelNew()
    {
        IsNaming = false;
        NewProfileName = string.Empty;
    }

    [RelayCommand]
    private async Task ConfirmNewAsync()
    {
        var name = DeviceProfileRules.NormalizeName(NewProfileName);
        switch (DeviceProfileRules.Validate(name, Profiles))
        {
            case ProfileNameProblem.Empty: StatusMessage = Texts.NameEmpty; return;
            case ProfileNameProblem.TooLong: StatusMessage = Texts.NameTooLong(MaxNameLength); return;
            case ProfileNameProblem.Duplicate: StatusMessage = Texts.NameTaken; return;
        }

        var profile = CaptureCurrentSelection(new AudioDeviceProfile { Name = name });
        Profiles.Add(profile);
        SelectWithoutApplying(profile);
        IsNaming = false;
        NewProfileName = string.Empty;
        UpdateModified();
        StatusMessage = Texts.Saved(name);
        await PersistAsync(profile.Id);
    }

    [RelayCommand]
    private async Task UpdateSelectedAsync()
    {
        if (SelectedProfile is not { } profile) return;
        CaptureCurrentSelection(profile);
        UpdateModified();
        StatusMessage = Texts.Updated(profile.Name);
        await PersistAsync(profile.Id);
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        if (SelectedProfile is not { } profile) return;
        Profiles.Remove(profile);
        SelectWithoutApplying(null);
        UpdateModified();
        StatusMessage = Texts.Deleted(profile.Name);
        await PersistAsync(null);
    }

    private AudioDeviceProfile CaptureCurrentSelection(AudioDeviceProfile profile)
    {
        profile.OutputDeviceId = _audio.SelectedOutputDevice?.Id;
        profile.VbCableDeviceId = _audio.SelectedVbCableDevice?.Id;
        profile.MicrophoneDeviceId = _audio.Microphone.SelectedDevice?.Id;
        return profile;
    }

    private void SelectWithoutApplying(AudioDeviceProfile? profile)
    {
        _suppressApply = true;
        try { SelectedProfile = profile; }
        finally { _suppressApply = false; }
    }

    private void OnDeviceSelectionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_applying) return;
        if (args.PropertyName is nameof(AudioRoutingViewModel.SelectedOutputDevice)
            or nameof(AudioRoutingViewModel.SelectedVbCableDevice)
            or nameof(MicrophoneViewModel.SelectedDevice))
            UpdateModified();
    }

    private void UpdateModified() =>
        IsSelectedProfileModified = SelectedProfile is { } profile
            && !DeviceProfileRules.Matches(
                profile,
                _audio.SelectedOutputDevice?.Id,
                _audio.SelectedVbCableDevice?.Id,
                _audio.Microphone.SelectedDevice?.Id);

    private async Task PersistAsync(string? activeProfileId)
    {
        // Snapshot on the UI thread: the settings lock may run the mutation on another thread.
        var snapshot = Profiles.ToList();
        try
        {
            await _settings.UpdateAsync(settings =>
            {
                settings.DeviceProfiles = snapshot;
                settings.ActiveDeviceProfileId = activeProfileId;
            });
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not persist device profiles");
        }
    }
}
