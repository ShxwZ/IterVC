using CommunityToolkit.Mvvm.ComponentModel;
using IterVC.Core.Localization;

namespace IterVC.Desktop.ViewModels;

/// <summary>
/// Cadenas de la sección de perfiles de dispositivos. Siguen el idioma activo de
/// <see cref="ILocalizationService"/> y se reevalúan solas cuando el usuario cambia de idioma.
/// Viven aquí, junto a la función, para no tocar el diccionario central; migrarlas a
/// <c>LocalizationService</c> es un cambio mecánico si se prefiere.
/// </summary>
public sealed class DeviceProfileTexts : ObservableObject
{
    private readonly ILocalizationService _localization;

    public DeviceProfileTexts(ILocalizationService localization)
    {
        _localization = localization;
        // Empty property name tells the bindings to re-read every property.
        _localization.Changed += (_, _) => OnPropertyChanged(string.Empty);
    }

    private bool IsEnglish => _localization.CurrentLanguage == SupportedLanguages.English;

    private string Pick(string spanish, string english) => IsEnglish ? english : spanish;

    public string Title => Pick("PERFILES", "PROFILES");
    public string Placeholder => Pick("Sin perfil seleccionado", "No profile selected");
    public string New => Pick("Nuevo", "New");
    public string NewTooltip => Pick(
        "Guardar la selección actual como un perfil nuevo",
        "Save the current selection as a new profile");
    public string Update => Pick("Guardar cambios", "Save changes");
    public string UpdateTooltip => Pick(
        "Sobrescribir el perfil con los dispositivos seleccionados ahora",
        "Overwrite the profile with the devices selected now");
    public string Rename => Pick("Renombrar", "Rename");
    public string Delete => Pick("Eliminar", "Delete");
    public string NewTitle => Pick("Nuevo perfil con la selección actual", "New profile from the current selection");
    public string RenameTitle => Pick("Renombrar perfil", "Rename profile");
    public string EditorHint => Pick("Intro para guardar · Esc para cancelar", "Enter to save · Esc to cancel");
    public string LabelReference => Pick("Referencia", "Reference");
    public string LabelCable => Pick("Cable", "Cable");
    public string LabelMicrophone => Pick("Micrófono", "Microphone");
    public string NoDevice => Pick("Sin seleccionar", "Not selected");
    public string DeviceUnavailable => Pick("No disponible", "Unavailable");
    public string Save => Pick("Guardar", "Save");
    public string Cancel => Pick("Cancelar", "Cancel");
    public string Modified => Pick("MODIFICADO", "MODIFIED");
    public string NamePlaceholder => Pick("Nombre del perfil", "Profile name");
    public string Help => Pick(
        "Guarda tu combinación de dispositivo de referencia, cable virtual y micrófono, y cámbiala con un clic.",
        "Save your reference device, virtual cable and microphone combination and switch with one click.");

    public string KindReference => Pick("referencia", "reference");
    public string KindCable => Pick("cable virtual", "virtual cable");
    public string KindMicrophone => Pick("micrófono", "microphone");

    public string NameEmpty => Pick("Escribe un nombre para el perfil.", "Enter a name for the profile.");
    public string NameTooLong(int max) => Pick(
        $"El nombre no puede superar {max} caracteres.",
        $"The name cannot exceed {max} characters.");
    public string NameTaken => Pick("Ya existe un perfil con ese nombre.", "A profile with that name already exists.");

    public string SuggestName(int number) => Pick($"Perfil {number}", $"Profile {number}");
    public string Applied(string name) => Pick($"Perfil «{name}» aplicado.", $"Profile “{name}” applied.");
    public string AppliedPartially(string name, string unavailable) => Pick(
        $"Perfil «{name}» aplicado, pero no están disponibles: {unavailable}.",
        $"Profile “{name}” applied, but these are unavailable: {unavailable}.");
    public string Restored => Pick(
        "Dispositivos anteriores a SteamVR restaurados.",
        "Devices from before SteamVR restored.");
    public string RestoredPartially(string unavailable) => Pick(
        $"Dispositivos anteriores a SteamVR restaurados, pero no están disponibles: {unavailable}.",
        $"Devices from before SteamVR restored, but these are unavailable: {unavailable}.");
    public string Saved(string name) => Pick($"Perfil «{name}» guardado.", $"Profile “{name}” saved.");
    public string ConfirmDelete(string name) => Pick(
        $"¿Eliminar el perfil «{name}»? No afecta a los dispositivos seleccionados.",
        $"Delete the profile “{name}”? The selected devices are not affected.");
    public string Renamed(string previous, string name) => Pick(
        $"Perfil «{previous}» renombrado a «{name}».",
        $"Profile “{previous}” renamed to “{name}”.");
    public string Updated(string name) => Pick($"Perfil «{name}» actualizado.", $"Profile “{name}” updated.");
    public string Deleted(string name) => Pick($"Perfil «{name}» eliminado.", $"Profile “{name}” deleted.");
}
