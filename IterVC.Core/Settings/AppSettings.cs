using IterVC.Core.SteamVr;

namespace IterVC.Core.Settings;

public enum CloseBehavior
{
    Ask,
    MinimizeToTray,
    Exit
}

/// <summary>
/// Combinación guardada de dispositivos de audio: altavoz de referencia, cable virtual y micrófono físico.
/// Se guardan los ids de dispositivo de Windows; un id nulo significa que no había nada seleccionado.
/// </summary>
public sealed class AudioDeviceProfile
{
    /// <summary>Identificador estable del perfil, independiente de su nombre.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Nombre que ve el usuario. Debe ser único entre los perfiles.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Dispositivo de referencia (altavoces o auriculares) desde el que se detectan las apps.</summary>
    public string? OutputDeviceId { get; set; }

    /// <summary>Dispositivo virtual (VB-Cable) que recibe la mezcla.</summary>
    public string? VbCableDeviceId { get; set; }

    /// <summary>Micrófono físico de entrada.</summary>
    public string? MicrophoneDeviceId { get; set; }

    // Lets a ComboBox show the profile by name without a dedicated item template.
    public override string ToString() => Name;
}

/// <summary>
/// Device selection saved when a SteamVR session applied its profile, so the previous desktop
/// selection can be restored when the session ends (even after a crash or reboot mid-session).
/// </summary>
public sealed class SteamVrDeviceSnapshot
{
    public string? OutputDeviceId { get; set; }
    public string? VbCableDeviceId { get; set; }
    public string? MicrophoneDeviceId { get; set; }

    /// <summary>Profile that was active before the session, or null when none was.</summary>
    public string? ActiveDeviceProfileId { get; set; }

    /// <summary>Profile the SteamVR session applied; restoring only happens while it is still in use.</summary>
    public string? AppliedProfileId { get; set; }
}

/// <summary>
/// Configuración persistida de la aplicación (settings.json).
/// </summary>
public sealed class AppSettings
{
    /// <summary>Versión del esquema, para permitir migraciones futuras.</summary>
    public int SchemaVersion { get; set; } = 5;

    /// <summary>Id del dispositivo de salida principal (altavoces/auriculares) desde el que se hace loopback.</summary>
    public string? OutputDeviceId { get; set; }

    /// <summary>Id del dispositivo virtual VB-Cable donde se enviará la mezcla final.</summary>
    public string? VbCableDeviceId { get; set; }

    /// <summary>Id del micrófono físico de entrada.</summary>
    public string? MicrophoneDeviceId { get; set; }

    /// <summary>
    /// Perfiles de dispositivos guardados por el usuario. Es una propiedad opcional: los archivos
    /// anteriores sin ella se cargan con una lista vacía, así que no requiere subir el esquema.
    /// </summary>
    public List<AudioDeviceProfile> DeviceProfiles { get; set; } = new();

    /// <summary>Id del último perfil aplicado o guardado, o null si el usuario no usa perfiles.</summary>
    public string? ActiveDeviceProfileId { get; set; }

    /// <summary>Whether capture from the selected physical microphone is enabled.</summary>
    public bool MicrophoneEnabled { get; set; } = true;

    /// <summary>Volumen conjunto de las apps capturadas en la mezcla (0.0 - 1.0).</summary>
    public float AppsVolume { get; set; } = 1.0f;

    /// <summary>Volumen del micrófono en la mezcla (0.0 - 1.0).</summary>
    public float MicrophoneVolume { get; set; } = 1.0f;

    /// <summary>
    /// Multiplicador extra aplicado encima de <see cref="MicrophoneVolume"/>: 1.0 = sin boost,
    /// 2.0 = doble de volumen efectivo. Rango de la interfaz 0.5 - 8.0.
    /// </summary>
    public float MicrophoneBoost { get; set; } = 1.0f;

    /// <summary>Si true, el micrófono también se escucha por el dispositivo principal (auto-monitorización).</summary>
    public bool MonitorMicrophone { get; set; }

    /// <summary>Opt-in RNNoise microphone suppression, off by default.</summary>
    public bool NoiseSuppressionEnabled { get; set; }

    /// <summary>Whether the microphone noise gate is enabled.</summary>
    public bool NoiseGateEnabled { get; set; }

    /// <summary>Input level in dB required to open the noise gate.</summary>
    public float NoiseGateThresholdDb { get; set; } = -45f;

    /// <summary>Time in milliseconds for the gate gain to rise from muted to fully open.</summary>
    public float NoiseGateAttackMilliseconds { get; set; } = 10f;

    /// <summary>Time in milliseconds for the gate gain to fall from fully open to muted.</summary>
    public float NoiseGateReleaseMilliseconds { get; set; } = 150f;

    /// <summary>
    /// Nombres de proceso (p. ej. "spotify") que el usuario ha marcado como incluidos en la mezcla.
    /// Se persiste por nombre, no por ProcessId, porque el PID cambia entre ejecuciones.
    /// </summary>
    public List<string> IncludedProcessNames { get; set; } = new();

    /// <summary>Whether the routed application mix is muted. False for existing settings.</summary>
    public bool ApplicationsMuted { get; set; }

    // ----------------------------------------------------------------
    // Campos nuevos (schemaversion 2): preferencias de UI y OSC.
    // ----------------------------------------------------------------

    /// <summary>Language selected for localized UI strings.</summary>
    public string Language { get; set; } = "Español";

    /// <summary>OSC message template. Default: "{title}".</summary>
    public string OscTemplate { get; set; } = "{title}";

    /// <summary>Si el chatbox OSC estaba activo al cerrar la app.</summary>
    public bool EnableOscChatbox { get; set; }

    /// <summary>Keep showing the current song in VRChat while playback is paused.</summary>
    public bool KeepOscChatboxVisibleWhenPaused { get; set; } = false;

    /// <summary>Whether the user consented to automatic update checks. Null means not answered yet.</summary>
    public bool? CheckForUpdates { get; set; }

    /// <summary>UTC timestamp of the last successful GitHub Releases check.</summary>
    public DateTimeOffset? LastSuccessfulUpdateCheckUtc { get; set; }

    /// <summary>Latest release version returned by the last successful check.</summary>
    public string? CachedLatestVersion { get; set; }

    /// <summary>Validated GitHub URL returned by the last successful check.</summary>
    public string? CachedReleaseUrl { get; set; }

    /// <summary>Release version whose notification the user explicitly dismissed.</summary>
    public string? DismissedUpdateVersion { get; set; }

    public bool ToggleRoutingHotkeyEnabled { get; set; } = true;
    public string ToggleRoutingHotkeyGesture { get; set; } = "Ctrl+Shift+R";
    public bool StartRoutingHotkeyEnabled { get; set; }
    public string StartRoutingHotkeyGesture { get; set; } = "";
    public bool StopRoutingHotkeyEnabled { get; set; }
    public string StopRoutingHotkeyGesture { get; set; } = "";
    public bool ToggleApplicationsMuteHotkeyEnabled { get; set; }
    public string ToggleApplicationsMuteHotkeyGesture { get; set; } = "";
    public bool ToggleMicrophoneHotkeyEnabled { get; set; }
    public string ToggleMicrophoneHotkeyGesture { get; set; } = "";

    /// <summary>Preferred action when the main window is closed.</summary>
    public CloseBehavior CloseBehavior { get; set; } = CloseBehavior.Ask;

    /// <summary>Whether minimizing the window hides it in the system tray.</summary>
    public bool MinimizeToTrayWhenMinimized { get; set; }

    /// <summary>Whether the first tray-hide notification has been dismissed.</summary>
    public bool TrayHideNotificationSuppressed { get; set; }

    /// <summary>Whether a Windows startup launch should remain hidden after initialization.</summary>
    public bool StartHiddenOnWindowsStartup { get; set; } = true;

    /// <summary>Whether the portable Windows startup registration notice has been acknowledged.</summary>
    public bool StartupRegistrationNoticeAcknowledged { get; set; }

    // ----------------------------------------------------------------
    // Optional SteamVR integration. Every field is additive and defaults to "off",
    // so files written by older versions load unchanged without a schema bump.
    // ----------------------------------------------------------------

    /// <summary>Master switch: watch for SteamVR sessions. Off by default.</summary>
    public bool SteamVrIntegrationEnabled { get; set; }

    /// <summary>Register IterVC as a SteamVR startup overlay app.</summary>
    public bool StartWithSteamVr { get; set; }

    /// <summary>Show the small IterVC menu on a wrist when looking at it.</summary>
    public bool SteamVrWristMenuEnabled { get; set; } = true;

    /// <summary>Controller hand that carries the wrist menu.</summary>
    public SteamVrHand SteamVrWristMenuHand { get; set; } = SteamVrHand.Left;

    /// <summary>Wrist menu position after the user dragged it (3x4 transform relative to the controller), or null.</summary>
    public List<float>? SteamVrWristMenuPlacement { get; set; }

    /// <summary>Expose IterVC actions to SteamVR controller bindings.</summary>
    public bool SteamVrControllerActionsEnabled { get; set; } = true;

    /// <summary>Vibrate the controllers to confirm a controller action.</summary>
    public bool SteamVrHapticsEnabled { get; set; } = true;

    /// <summary>Profile applied when a SteamVR session starts, or null to leave the devices alone.</summary>
    public string? SteamVrProfileId { get; set; }

    /// <summary>Restore the previous devices when the session ends, if the SteamVR profile is still in use.</summary>
    public bool RestoreDevicesAfterSteamVr { get; set; } = true;

    /// <summary>Selection to restore after the current (or interrupted) SteamVR session, if any.</summary>
    public SteamVrDeviceSnapshot? SteamVrPreviousSelection { get; set; }

    /// <summary>Whether the IterVC manifest is registered in SteamVR, so it can be removed after opting out.</summary>
    public bool SteamVrManifestRegistered { get; set; }
}
