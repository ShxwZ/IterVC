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
        "Muestra la pestaña SteamVR: menú en la muñeca, perfil para VR y mandos. IterVC nunca inicia SteamVR por su cuenta y, con esta opción desactivada, no hace nada.",
        "Shows the SteamVR tab: wrist menu, VR profile and controllers. IterVC never starts SteamVR itself and does nothing while this is off.");
    public string StatusLabel => Pick("Estado", "Status");
    public string SessionTitle => Pick("SESIÓN", "SESSION");
    public string StartWithSteamVr => Pick("Iniciar IterVC al abrir SteamVR", "Start IterVC when SteamVR starts");
    public string StartWithSteamVrHelp => Pick(
        "Se registra como app de inicio de SteamVR (Ajustes de SteamVR › Inicio/Apagado). La ventana no se abre en el escritorio.",
        "Registers IterVC as a SteamVR startup app (SteamVR Settings › Startup/Shutdown). The window stays hidden on the desktop.");
    public string PanelTitle => Pick("EN VR", "IN VR");
    public string WristMenu => Pick("Menú en la muñeca", "Wrist menu");
    public string WristMenuHelp => Pick(
        "Aparece al mirarte el antebrazo: micro, ruteo, perfil y qué apps entran en la mezcla. Púlsalo con el láser de la otra mano; arrastra el asa para moverlo.",
        "Shows up when you look at your forearm: mic, routing, profile and which apps go into the mix. Click it with the other hand's laser; drag the handle to move it.");
    public string WristLeft => Pick("Mano izquierda", "Left hand");
    public string WristRight => Pick("Mano derecha", "Right hand");
    public string WristResetPosition => Pick("Restablecer posición", "Reset position");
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

    // ---- Wrist menu ----
    public string WristMicrophone => Pick("Micro", "Mic");
    public string WristRouting => Pick("Ruteo", "Routing");
    public string WristApplications => Pick("Apps", "Apps");
    public string NoActiveProfile => Pick("Perfil", "Profile");
    public string WristAppsTitle => Pick("APPS EN LA MEZCLA", "APPS IN THE MIX");
    public string WristMixTitle => Pick("MEZCLA", "MIX");
    public string WristAppsGain => Pick("Apps", "Apps");
    public string WristMicrophoneGain => Pick("Micro", "Mic");
    public string WristNoApps => Pick("No hay apps con sonido", "No apps playing audio");
}
