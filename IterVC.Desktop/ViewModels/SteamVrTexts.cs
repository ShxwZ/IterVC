using CommunityToolkit.Mvvm.ComponentModel;
using IterVC.Core.Localization;
using IterVC.Core.SteamVr;

namespace IterVC.Desktop.ViewModels;

/// <summary>
/// Strings of the SteamVR settings and of the in-headset panel. Like <see cref="DeviceProfileTexts"/>,
/// they follow the active language of <see cref="ILocalizationService"/> and refresh on language changes.
/// </summary>
public sealed class SteamVrTexts : ObservableObject
{
    private readonly ILocalizationService _localization;

    public SteamVrTexts(ILocalizationService localization)
    {
        _localization = localization;
        // Empty property name tells the bindings to re-read every property.
        _localization.Changed += (_, _) => OnPropertyChanged(string.Empty);
    }

    private bool IsEnglish => _localization.CurrentLanguage == SupportedLanguages.English;

    private string Pick(string spanish, string english) => IsEnglish ? english : spanish;

    // ---- Settings tab ----
    public string TabTitle => "SteamVR";
    public string Enable => Pick("Activar la integración con SteamVR", "Enable the SteamVR integration");
    public string EnableHelp => Pick(
        "IterVC detecta cuándo SteamVR está abierto. Nunca lo inicia por su cuenta y, si esta opción está desactivada, no hace nada.",
        "IterVC detects when SteamVR is running. It never starts SteamVR itself and does nothing while this is off.");
    public string StatusLabel => Pick("Estado", "Status");
    public string SessionTitle => Pick("SESIÓN", "SESSION");
    public string StartWithSteamVr => Pick("Iniciar IterVC al abrir SteamVR", "Start IterVC when SteamVR starts");
    public string StartWithSteamVrHelp => Pick(
        "Se registra como app de inicio de SteamVR (Ajustes de SteamVR › Inicio/Apagado). La ventana no se abre en el escritorio.",
        "Registers IterVC as a SteamVR startup app (SteamVR Settings › Startup/Shutdown). The window stays hidden on the desktop.");
    public string PanelTitle => Pick("PANEL EN VR", "IN-VR PANEL");
    public string ShowPanel => Pick("Pestaña de IterVC en el menú de SteamVR", "IterVC tab in the SteamVR dashboard");
    public string ShowPanelHelp => Pick(
        "Controla el ruteo, el micrófono, las apps y los perfiles sin quitarte el visor. Solo se dibuja mientras lo miras.",
        "Control routing, microphone, apps and profiles without taking the headset off. It only renders while you look at it.");
    public string WristMenu => Pick("Menú en la muñeca", "Wrist menu");
    public string WristMenuHelp => Pick(
        "Aparece al mirarte la muñeca: micrófono, ruteo, apps y cambio de perfil. Púlsalo con el láser de la otra mano.",
        "Shows up when you look at your wrist: microphone, routing, apps and profile switching. Click it with the other hand's laser.");
    public string WristLeft => Pick("Mano izquierda", "Left hand");
    public string WristRight => Pick("Mano derecha", "Right hand");
    public string ControllersTitle => Pick("MANDOS", "CONTROLLERS");
    public string ControllerActions => Pick("Acciones para los mandos", "Controller actions");
    public string ControllerActionsHelp => Pick(
        "Asigna botones en SteamVR › Ajustes › Mandos › Gestionar asignaciones › IterVC. Por defecto no se asigna ningún botón para no interferir con el juego.",
        "Assign buttons in SteamVR › Settings › Controllers › Manage bindings › IterVC. No button is bound by default, so games are not affected.");
    public string Haptics => Pick("Vibrar para confirmar una acción", "Vibrate to confirm an action");
    public string ProfileTitle => Pick("PERFIL DE DISPOSITIVOS", "DEVICE PROFILE");
    public string ProfileLabel => Pick("Perfil al abrir SteamVR", "Profile when SteamVR starts");
    public string ProfileNone => Pick("No cambiar los dispositivos", "Do not change devices");
    public string ProfileHelp => Pick(
        "Si los dispositivos del visor tardan en aparecer, IterVC los espera hasta 20 segundos antes de aplicar el perfil.",
        "If the headset devices take a while to appear, IterVC waits up to 20 seconds before applying the profile.");
    public string NoProfiles => Pick(
        "Crea un perfil en la pestaña de dispositivos para poder elegirlo aquí.",
        "Create a profile in the devices tab to choose it here.");
    public string Restore => Pick(
        "Restaurar los dispositivos anteriores al cerrar SteamVR",
        "Restore the previous devices when SteamVR closes");
    public string RestoreHelp => Pick(
        "Solo si sigues usando el perfil de SteamVR: si cambias de dispositivo durante la sesión, se respeta tu cambio.",
        "Only if the SteamVR profile is still in use: if you change devices during the session, your change is kept.");
    public string RuntimeNote => Pick(
        "El panel y los mandos solo funcionan si el juego usa SteamVR. Con el runtime de Oculus/Meta o con VDXR (Virtual Desktop) no aparecen, aunque el cambio de perfil sí funciona.",
        "The panel and controller actions only work when the game runs on SteamVR. They do not show with the Oculus/Meta runtime or VDXR (Virtual Desktop), although profile switching still works.");

    public string State(SteamVrConnectionState state) => state switch
    {
        SteamVrConnectionState.Disabled => Pick("Desactivada", "Off"),
        SteamVrConnectionState.WaitingForSteamVr => Pick("Esperando a SteamVR", "Waiting for SteamVR"),
        SteamVrConnectionState.Connected => Pick("Conectado a SteamVR", "Connected to SteamVR"),
        _ => Pick("SteamVR no está disponible en este equipo", "SteamVR is not available on this PC")
    };

    public string ProfileMissing => Pick(
        "El perfil elegido para SteamVR ya no existe; no se cambió ningún dispositivo.",
        "The profile chosen for SteamVR no longer exists; no device was changed.");
    public string Applied => Pick("Perfil de SteamVR aplicado.", "SteamVR profile applied.");
    public string AppliedPartially => Pick(
        "Perfil de SteamVR aplicado, pero faltan dispositivos.",
        "SteamVR profile applied, but some devices are missing.");
    public string Restored => Pick("Dispositivos anteriores restaurados.", "Previous devices restored.");
    public string RestoredPartially => Pick(
        "Dispositivos anteriores restaurados, pero faltan algunos.",
        "Previous devices restored, but some are missing.");
    public string RestoreSkipped => Pick(
        "Cambiaste de dispositivos durante la sesión; se mantiene tu selección.",
        "You changed devices during the session; your selection was kept.");

    // ---- In-headset panel ----
    public string PanelRouting => Pick("Ruteo", "Routing");
    public string PanelMicrophone => Pick("Micrófono", "Microphone");
    public string PanelApplications => Pick("Apps", "Apps");
    public string PanelOsc => Pick("Chatbox OSC", "OSC chatbox");
    public string On => Pick("Activado", "On");
    public string Off => Pick("Desactivado", "Off");
    public string Muted => Pick("Silenciadas", "Muted");
    public string Audible => Pick("Sonando", "Audible");
    public string RoutingActive => Pick("RUTEANDO", "ROUTING");
    public string RoutingInactive => Pick("INACTIVO", "INACTIVE");
    public string PanelProfiles => Pick("PERFILES", "PROFILES");
    public string PanelNoProfiles => Pick("Sin perfiles guardados", "No saved profiles");
    public string PanelCapturedApps => Pick("APPS EN LA MEZCLA", "APPS IN THE MIX");
    public string PanelNoApps => Pick("No hay apps con audio", "No apps playing audio");
    public string PanelMeters => Pick("NIVELES", "LEVELS");
    public string PanelMeterApps => Pick("Apps", "Apps");
    public string PanelMeterMicrophone => Pick("Mic", "Mic");
    public string PanelMeterOutput => Pick("Salida", "Output");
    public string WristNextProfile => Pick("Perfil", "Profile");
    public string NoActiveProfile => Pick("Sin perfil", "No profile");
    public string PanelIncluded => Pick("En la mezcla", "In the mix");
    public string PanelExcluded => Pick("Fuera", "Excluded");
}
