using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IterVC.Core.Interfaces;
using IterVC.Core.Localization;
using IterVC.Core.Models;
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

/// <summary>Qué está haciendo el editor en línea de la sección de perfiles.</summary>
public enum DeviceProfileEditMode
{
    None,
    Creating,
    Renaming
}

/// <summary>Una fila del resumen del perfil seleccionado: qué dispositivo guarda y si está disponible.</summary>
public sealed record DeviceProfileDeviceRow(string Kind, string Name, bool IsMissing, bool DiffersFromCurrent);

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
        Texts.PropertyChanged += (_, _) => RefreshTexts();
        _audio.PropertyChanged += OnDeviceSelectionChanged;
        _audio.Microphone.PropertyChanged += OnDeviceSelectionChanged;
        _audio.OutputDevices.CollectionChanged += OnDeviceListChanged;
        _audio.VbCableDevices.CollectionChanged += OnDeviceListChanged;
        _audio.Microphone.InputDevices.CollectionChanged += OnDeviceListChanged;
        Profiles.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasProfiles));
    }

    public DeviceProfileTexts Texts { get; }
    public ObservableCollection<AudioDeviceProfile> Profiles { get; } = [];
    public int MaxNameLength => DeviceProfileRules.MaxNameLength;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedProfile))]
    [NotifyPropertyChangedFor(nameof(ShowSummary))]
    [NotifyPropertyChangedFor(nameof(DeleteConfirmationText))]
    private AudioDeviceProfile? _selectedProfile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing))]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyPropertyChangedFor(nameof(ShowSummary))]
    [NotifyPropertyChangedFor(nameof(EditorTitle))]
    private DeviceProfileEditMode _editMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyPropertyChangedFor(nameof(ShowSummary))]
    private bool _isConfirmingDelete;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameError))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmEditCommand))]
    private string? _nameError;

    [ObservableProperty] private string _editName = string.Empty;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isSelectedProfileModified;
    [ObservableProperty] private IReadOnlyList<DeviceProfileDeviceRow> _selectedProfileDevices = [];

    public bool HasProfiles => Profiles.Count > 0;
    public bool HasSelectedProfile => SelectedProfile is not null;
    public bool IsEditing => EditMode != DeviceProfileEditMode.None;
    public bool HasNameError => !string.IsNullOrEmpty(NameError);

    /// <summary>The selector row is shown only while no inline editor or confirmation is open.</summary>
    public bool IsIdle => !IsEditing && !IsConfirmingDelete;

    public bool ShowSummary => HasSelectedProfile && IsIdle;

    public string EditorTitle => EditMode == DeviceProfileEditMode.Renaming ? Texts.RenameTitle : Texts.NewTitle;

    public string DeleteConfirmationText => SelectedProfile is { } profile
        ? Texts.ConfirmDelete(profile.Name)
        : string.Empty;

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
        RefreshSummary();
        if (_suppressApply) return;

        // Picking another profile closes any open editor or confirmation for the previous one.
        CloseEditors();
        if (value is null) return;
        _ = ApplyProfileAsync(value);
    }

    partial void OnEditNameChanged(string value)
    {
        if (IsEditing)
            NameError = DescribeProblem(ValidateEditName(value));
    }

    private async Task<bool> ApplyProfileAsync(AudioDeviceProfile profile)
    {
        var unavailable = ApplyDevices(profile.OutputDeviceId, profile.VbCableDeviceId, profile.MicrophoneDeviceId);
        UpdateModified();
        StatusMessage = unavailable.Count == 0
            ? Texts.Applied(profile.Name)
            : Texts.AppliedPartially(profile.Name, string.Join(", ", unavailable));
        await PersistAsync(profile.Id);
        return unavailable.Count == 0;
    }

    /// <summary>
    /// Applies a profile on behalf of an automation (a SteamVR session), exactly as if the user had picked
    /// it. Returns true when every saved device was available.
    /// </summary>
    internal Task<bool> ApplyProfileForAutomationAsync(AudioDeviceProfile profile)
    {
        CloseEditors();
        SelectWithoutApplying(profile);
        return ApplyProfileAsync(profile);
    }

    /// <summary>
    /// Restores a saved device selection, which is not necessarily a profile, and marks
    /// <paramref name="activeProfileId"/> as the selected profile without applying it again.
    /// A null device id keeps the current selection for that device. Returns true when every device was available.
    /// </summary>
    internal async Task<bool> RestoreSelectionAsync(string? outputDeviceId, string? vbCableDeviceId,
        string? microphoneDeviceId, string? activeProfileId)
    {
        CloseEditors();
        var unavailable = ApplyDevices(outputDeviceId, vbCableDeviceId, microphoneDeviceId);
        SelectWithoutApplying(Profiles.FirstOrDefault(profile => profile.Id == activeProfileId));
        UpdateModified();
        StatusMessage = unavailable.Count == 0
            ? Texts.Restored
            : Texts.RestoredPartially(string.Join(", ", unavailable));
        await PersistAsync(SelectedProfile?.Id);
        return unavailable.Count == 0;
    }

    /// <summary>Sets the three existing selections and returns the kinds of device that were unavailable.</summary>
    private List<string> ApplyDevices(string? outputDeviceId, string? vbCableDeviceId, string? microphoneDeviceId)
    {
        var unavailable = new List<string>();
        _applying = true;
        try
        {
            if (outputDeviceId is not null)
            {
                var device = _audio.OutputDevices.FirstOrDefault(item => item.Id == outputDeviceId);
                if (device is null) unavailable.Add(Texts.KindReference);
                else _audio.SelectedOutputDevice = device;
            }

            if (vbCableDeviceId is not null)
            {
                var device = _audio.VbCableDevices.FirstOrDefault(item => item.Id == vbCableDeviceId);
                if (device is null) unavailable.Add(Texts.KindCable);
                else _audio.SelectedVbCableDevice = device;
            }

            if (microphoneDeviceId is not null)
            {
                var device = _audio.Microphone.InputDevices.FirstOrDefault(item => item.Id == microphoneDeviceId);
                if (device is null) unavailable.Add(Texts.KindMicrophone);
                else _audio.Microphone.SelectedDevice = device;
            }
        }
        finally { _applying = false; }

        return unavailable;
    }

    [RelayCommand]
    private void BeginNew() => OpenEditor(DeviceProfileEditMode.Creating, Texts.SuggestName(NextSuggestionNumber()));

    [RelayCommand]
    private void BeginRename()
    {
        if (SelectedProfile is not { } profile) return;
        OpenEditor(DeviceProfileEditMode.Renaming, profile.Name);
    }

    [RelayCommand]
    private void CancelEdit() => CloseEditors();

    [RelayCommand(CanExecute = nameof(CanConfirmEdit))]
    private async Task ConfirmEditAsync()
    {
        var name = DeviceProfileRules.NormalizeName(EditName);
        var problem = ValidateEditName(name);
        if (problem != ProfileNameProblem.None)
        {
            NameError = DescribeProblem(problem);
            return;
        }

        if (EditMode == DeviceProfileEditMode.Renaming && SelectedProfile is { } renamed)
        {
            var previousName = renamed.Name;
            CloseEditors();
            if (string.Equals(previousName, name, StringComparison.Ordinal)) return;

            renamed.Name = name;
            RefreshProfileDisplay(renamed);
            StatusMessage = Texts.Renamed(previousName, name);
            await PersistAsync(renamed.Id);
            return;
        }

        var profile = CaptureCurrentSelection(new AudioDeviceProfile { Name = name });
        Profiles.Add(profile);
        SelectWithoutApplying(profile);
        CloseEditors();
        UpdateModified();
        StatusMessage = Texts.Saved(name);
        await PersistAsync(profile.Id);
    }

    private bool CanConfirmEdit() => !HasNameError;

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
    private void BeginDelete()
    {
        if (SelectedProfile is null) return;
        EditMode = DeviceProfileEditMode.None;
        StatusMessage = null;
        IsConfirmingDelete = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsConfirmingDelete = false;

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        IsConfirmingDelete = false;
        if (SelectedProfile is not { } profile) return;
        Profiles.Remove(profile);
        SelectWithoutApplying(null);
        UpdateModified();
        StatusMessage = Texts.Deleted(profile.Name);
        await PersistAsync(null);
    }

    private void OpenEditor(DeviceProfileEditMode mode, string initialName)
    {
        IsConfirmingDelete = false;
        StatusMessage = null;
        EditMode = mode;
        EditName = initialName;
        // OnEditNameChanged does not run when the text is unchanged, so validate explicitly.
        NameError = DescribeProblem(ValidateEditName(initialName));
    }

    private void CloseEditors()
    {
        EditMode = DeviceProfileEditMode.None;
        IsConfirmingDelete = false;
        EditName = string.Empty;
        NameError = null;
    }

    /// <summary>Validates against every other profile, so renaming may keep or recase its own name.</summary>
    private ProfileNameProblem ValidateEditName(string? name)
    {
        var others = EditMode == DeviceProfileEditMode.Renaming && SelectedProfile is { } current
            ? Profiles.Where(profile => !ReferenceEquals(profile, current))
            : Profiles;
        return DeviceProfileRules.Validate(name, others);
    }

    private string? DescribeProblem(ProfileNameProblem problem) => problem switch
    {
        ProfileNameProblem.Empty => Texts.NameEmpty,
        ProfileNameProblem.TooLong => Texts.NameTooLong(MaxNameLength),
        ProfileNameProblem.Duplicate => Texts.NameTaken,
        _ => null
    };

    private int NextSuggestionNumber()
    {
        var number = Profiles.Count + 1;
        while (DeviceProfileRules.Validate(Texts.SuggestName(number), Profiles) == ProfileNameProblem.Duplicate)
            number++;
        return number;
    }

    /// <summary>
    /// The ComboBox shows profiles through <see cref="AudioDeviceProfile.ToString"/>, which raises no
    /// change notification. Replacing the item in place makes it re-read the new name.
    /// </summary>
    private void RefreshProfileDisplay(AudioDeviceProfile profile)
    {
        var index = Profiles.IndexOf(profile);
        if (index < 0) return;
        SelectWithoutApplying(null);
        Profiles[index] = profile;
        SelectWithoutApplying(profile);
        OnPropertyChanged(nameof(DeleteConfirmationText));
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

    // A device that is unplugged or comes back changes whether the profile can be fully applied.
    private void OnDeviceListChanged(object? sender, NotifyCollectionChangedEventArgs args) => RefreshSummary();

    private void UpdateModified()
    {
        IsSelectedProfileModified = SelectedProfile is { } profile
            && !DeviceProfileRules.Matches(
                profile,
                _audio.SelectedOutputDevice?.Id,
                _audio.SelectedVbCableDevice?.Id,
                _audio.Microphone.SelectedDevice?.Id);
        RefreshSummary();
    }

    private void RefreshSummary()
    {
        if (SelectedProfile is not { } profile)
        {
            SelectedProfileDevices = [];
            return;
        }

        SelectedProfileDevices =
        [
            DescribeDevice(Texts.LabelReference, profile.OutputDeviceId, _audio.OutputDevices,
                _audio.SelectedOutputDevice?.Id),
            DescribeDevice(Texts.LabelCable, profile.VbCableDeviceId, _audio.VbCableDevices,
                _audio.SelectedVbCableDevice?.Id),
            DescribeDevice(Texts.LabelMicrophone, profile.MicrophoneDeviceId, _audio.Microphone.InputDevices,
                _audio.Microphone.SelectedDevice?.Id)
        ];
    }

    private DeviceProfileDeviceRow DescribeDevice(
        string kind, string? deviceId, IEnumerable<AudioDeviceInfo> devices, string? currentId)
    {
        var differs = !string.Equals(deviceId, currentId, StringComparison.Ordinal);
        if (deviceId is null)
            return new DeviceProfileDeviceRow(kind, Texts.NoDevice, false, differs);

        var device = devices.FirstOrDefault(item => item.Id == deviceId);
        return device is null
            ? new DeviceProfileDeviceRow(kind, Texts.DeviceUnavailable, true, differs)
            : new DeviceProfileDeviceRow(kind, device.Name, false, differs);
    }

    private void RefreshTexts()
    {
        OnPropertyChanged(nameof(EditorTitle));
        OnPropertyChanged(nameof(DeleteConfirmationText));
        if (IsEditing)
            NameError = DescribeProblem(ValidateEditName(EditName));
        RefreshSummary();
    }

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
