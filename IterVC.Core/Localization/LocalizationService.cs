namespace IterVC.Core.Localization;

/// <summary>
/// Implementación singleton del <see cref="ILocalizationService"/>.
/// Mantiene los pares clave/valor para cada idioma en memoria y elige el idioma
/// activo. Los diccionarios están escritos a mano aquí (no usamos archivos
/// .resx) para evitar recompilar el XAML al añadir entradas.
/// </summary>
public sealed class LocalizationService : ILocalizationService
{
    private static readonly Lazy<LocalizationService> _instance = new(() => new LocalizationService());
    public static LocalizationService Instance => _instance.Value;

    /// <summary>Claves centralizadas para evitar typos. Usar siempre estas constantes en el código.</summary>
    public static class Keys
    {
        public const string AppTitle           = "app.title";
        public const string AppFooter          = "app.footer";
        public const string StatusRouting      = "status.routing";
        public const string StatusInactive     = "status.inactive";
        public const string StatusMicrophoneActive = "status.microphone_active";
        public const string StatusMicrophoneInactive = "status.microphone_inactive";
        public const string ButtonRefreshApps  = "button.refresh_apps";
        public const string CardAppsTitle      = "card.apps.title";
        public const string ApplicationAudioMute = "application_audio.mute";
        public const string ApplicationAudioUnmute = "application_audio.unmute";
        public const string ApplicationAudioMuted = "application_audio.muted";
        public const string ApplicationAudioActive = "application_audio.active";
        public const string CardAppsHelp       = "card.apps.help";
        public const string AppsDetectedOne    = "apps.detected_one";
        public const string AppsDetectedMany   = "apps.detected_many";
        public const string AppCaptureError    = "apps.capture_error";
        public const string CardDevicesTitle   = "card.devices.title";
        public const string DeviceReference    = "device.reference";
        public const string DeviceVbCable      = "device.vbcable";
        public const string DeviceMicrophone   = "device.microphone";
        public const string DeviceMicrophoneEnable = "device.microphone_enable";
        public const string CardSpatialInfoTitle = "card.spatial.title";
        public const string CardSpatialInfoBody  = "card.spatial.body";
        public const string CardSpatialInfoHelp  = "card.spatial.help";
        public const string CardMixTitle       = "card.mix.title";
        public const string MixAppsGain        = "mix.apps_gain";
        public const string MixAppsBoost       = "mix.apps_boost";
        public const string MixAppsBoostHelp   = "mix.apps_boost.help";
        public const string MixAppsGainHelp    = "mix.apps_gain.help";
        public const string MixMonitorMic      = "mix.monitor_mic";
        public const string NoiseSuppressionEnable = "noise_suppression.enable";
        public const string NoiseGateEnable    = "noise_gate.enable";
        public const string NoiseGateThreshold = "noise_gate.threshold";
        public const string NoiseGateThresholdHelp = "noise_gate.threshold.help";
        public const string NoiseGateAttack    = "noise_gate.attack";
        public const string NoiseGateRelease   = "noise_gate.release";
        public const string NoiseGateTitle     = "noise_gate.title";
        public const string NoiseGateHelp      = "noise_gate.help";
        public const string NoiseGateOpen      = "noise_gate.open";
        public const string NoiseGateClosed    = "noise_gate.closed";
        public const string NoiseGateCalibrate = "noise_gate.calibrate";
        public const string NoiseGateCalibrating = "noise_gate.calibrating";
        public const string NoiseGateAdvanced  = "noise_gate.advanced";
        public const string NoiseGateOutput    = "noise_gate.output";
        public const string NoiseGateAttackHelp = "noise_gate.attack.help";
        public const string NoiseGateReleaseHelp = "noise_gate.release.help";
        public const string CardOscTitle       = "card.osc.title";
        public const string OscEnableChatbox   = "osc.enable_chatbox";
        public const string OscKeepVisibleWhenPaused = "osc.keep_visible_when_paused";
        public const string OscTemplateLabel   = "osc.template_label";
        public const string OscTemplateWatermark = "osc.template_watermark";
        public const string OscTemplateTokens  = "osc.template_tokens";
        public const string OscTokenTitleDescription = "osc.token.title.description";
        public const string OscTokenTimeDescription = "osc.token.time.description";
        public const string OscTokenScrollDescription = "osc.token.scroll.description";
        public const string OscTokenSongDescription = "osc.token.song.description";
        public const string OscTokenArtistDescription = "osc.token.artist.description";
        public const string OscTokenAlbumDescription = "osc.token.album.description";
        public const string OscTokenAppDescription = "osc.token.app.description";
        public const string OscTokenPositionDescription = "osc.token.position.description";
        public const string OscTokenDurationDescription = "osc.token.duration.description";
        public const string OscTokenRemainingDescription = "osc.token.remaining.description";
        public const string OscTokensSongGroup = "osc.tokens.song_group";
        public const string OscTokensTimeGroup = "osc.tokens.time_group";
        public const string OscTokensEffectsGroup = "osc.tokens.effects_group";
        public const string OscTokenInsertHint = "osc.tokens.insert_hint";
        public const string OscTokenProgressDescription = "osc.token.progress.description";
        public const string OscLengthWarningTitle = "osc.length_warning.title";
        public const string OscLengthWarning = "osc.length_warning";
        public const string CardLanguageTitle  = "card.language.title";
        public const string CardLanguageHelp   = "card.language.help";
        public const string MediaPlayingStatus = "media.playing";
        public const string MediaPausedStatus  = "media.paused";
        public const string MediaStoppedStatus = "media.stopped";
        public const string UpdateConsentTitle = "update.consent.title";
        public const string UpdateConsentBody = "update.consent.body";
        public const string UpdateAllow = "update.allow";
        public const string UpdateDecline = "update.decline";
        public const string UpdateAvailable = "update.available";
        public const string UpdateOpen = "update.open";
        public const string UpdateInstall = "update.install";
        public const string UpdateInstalling = "update.installing";
        public const string UpdateInstallFailed = "update.install_failed";
        public const string UpdateSettingsTitle = "update.settings.title";
        public const string UpdateEnabled = "update.enabled";
        public const string UpdateCheckNow = "update.check_now";
        public const string UpdateChecking = "update.checking";
        public const string UpdateCurrent = "update.current";
        public const string UpdateCheckFailed = "update.check_failed";
        public const string UpdateOpenFailed = "update.open_failed";
        public const string SettingsTitle = "settings.title";
        public const string UpdateDismiss = "update.dismiss";
        public const string HotkeyTitle = "hotkey.title";
        public const string HotkeyToggleRouting = "hotkey.toggle_routing";
        public const string HotkeyStartRouting = "hotkey.start_routing";
        public const string HotkeyStopRouting = "hotkey.stop_routing";
        public const string HotkeyToggleMicrophone = "hotkey.toggle_microphone";
        public const string HotkeyToggleApplicationsMute = "hotkey.toggle_applications_mute";
        public const string HotkeyApplicationsAudioGroup = "hotkey.applications_audio_group";
        public const string HotkeyHelp = "hotkey.help";
        public const string HotkeyRegistrationFailed = "hotkey.registration_failed";
        public const string HotkeyNotAssigned = "hotkey.not_assigned";
        public const string HotkeyClear = "hotkey.clear";
        public const string HotkeyCancel = "hotkey.cancel";
        public const string HotkeyAssign = "hotkey.assign";
        public const string HotkeyChange = "hotkey.change";
        public const string HotkeyRecordingKeystrokes = "hotkey.recording_keystrokes";
        public const string HotkeyEscapeToCancel = "hotkey.escape_to_cancel";
        public const string HotkeyConflict = "hotkey.conflict";
        public const string HotkeyRoutingGroup = "hotkey.routing_group";
        public const string HotkeyMicrophoneGroup = "hotkey.microphone_group";
        public const string MicrophoneEnable = "microphone.enable";
        public const string MicrophoneDisable = "microphone.disable";
        public const string DiagnosticsTitle = "diagnostics.title";
        public const string DiagnosticsOpenLogs = "diagnostics.open_logs";
        public const string TrayTitle = "tray.title";
        public const string TrayAsk = "tray.ask";
        public const string TrayMinimize = "tray.minimize";
        public const string TrayExit = "tray.exit";
        public const string TrayMinimizeOnMinimize = "tray.minimize_on_minimize";
        public const string TrayCloseDialogTitle = "tray.close_dialog.title";
        public const string TrayCloseDialogBody = "tray.close_dialog.body";
        public const string TrayRememberChoice = "tray.remember_choice";
        public const string TrayHideNotice = "tray.hide_notice";
        public const string TrayDoNotShowAgain = "tray.do_not_show_again";
        public const string TrayOpen = "tray.open";
        public const string TrayDismiss = "tray.dismiss";
        public const string StartupTitle = "startup.title";
        public const string StartupRegistrationEnabled = "startup.registration.enabled";
        public const string StartupHideOnLaunch = "startup.hide_on_launch";
        public const string StartupRegistrationStale = "startup.registration.stale";
        public const string StartupRegistrationInvalid = "startup.registration.invalid";
        public const string StartupRegistrationError = "startup.registration.error";
        public const string StartupRegistrationPortableNotice = "startup.registration.portable_notice";
        public const string StartupRegistrationPortableNoticeDismiss = "startup.registration.portable_notice.dismiss";
    }

    private readonly Dictionary<string, string> _es = new()
    {
        [Keys.TrayTitle] = "BANDEJA DEL SISTEMA",
        [Keys.TrayAsk] = "Preguntar siempre",
        [Keys.TrayMinimize] = "Minimizar a la bandeja del sistema",
        [Keys.TrayExit] = "Salir de IterVC",
        [Keys.TrayMinimizeOnMinimize] = "Minimizar a la bandeja del sistema al minimizar",
        [Keys.TrayCloseDialogTitle] = "Cerrar IterVC",
        [Keys.TrayCloseDialogBody] = "¿Qué desea que haga IterVC cuando se cierre la ventana?",
        [Keys.TrayRememberChoice] = "Recordar mi elección",
        [Keys.TrayHideNotice] = "IterVC sigue ejecutándose en la bandeja del sistema. Puede volver a abrirlo o salir completamente desde el icono de la bandeja.",
        [Keys.TrayDoNotShowAgain] = "No mostrar esto de nuevo",
        [Keys.TrayOpen] = "Abrir",
        [Keys.TrayDismiss] = "Aceptar",
        [Keys.StartupTitle] = "INICIO DE WINDOWS",
        [Keys.StartupRegistrationEnabled] = "Iniciar IterVC al iniciar Windows",
        [Keys.StartupHideOnLaunch] = "Iniciar oculto en la bandeja del sistema",
        [Keys.StartupRegistrationStale] = "La configuración de inicio apunta a una ubicación antigua. Desactive y active la opción para repararla.",
        [Keys.StartupRegistrationInvalid] = "La configuración de inicio no es válida. Desactive y active la opción para repararla.",
        [Keys.StartupRegistrationError] = "No se pudo actualizar la configuración de inicio. Compruebe los permisos e inténtelo de nuevo.",
        [Keys.StartupRegistrationPortableNotice] = "IterVC es portable. Si mueve el ejecutable, Windows conservará la ruta anterior. Abra IterVC una vez desde la nueva ubicación para repararla.",
        [Keys.StartupRegistrationPortableNoticeDismiss] = "Entendido",
        [Keys.AppTitle]             = "IterVC",
        [Keys.AppFooter]            = "IterVC - {0}",
        [Keys.StatusRouting]        = "ENRUTAMIENTO ACTIVO",
        [Keys.StatusInactive]       = "ENRUTAMIENTO DETENIDO",
        [Keys.StatusMicrophoneActive] = "MICRÓFONO ACTIVO",
        [Keys.StatusMicrophoneInactive] = "MICRÓFONO SILENCIADO",
        [Keys.ButtonRefreshApps]    = "Actualizar apps",
        [Keys.CardAppsTitle]        = "APLICACIONES CON AUDIO",
        [Keys.ApplicationAudioMute] = "Silenciar sonido de aplicaciones",
        [Keys.ApplicationAudioUnmute] = "Activar sonido de aplicaciones",
        [Keys.ApplicationAudioMuted] = "AUDIO SILENCIADO",
        [Keys.ApplicationAudioActive] = "AUDIO ACTIVO",
        [Keys.CardAppsHelp]         = "Marca las apps que quieres mezclar en el micrófono virtual.",
        [Keys.AppsDetectedOne]      = "1 aplicación con audio detectada.",
        [Keys.AppsDetectedMany]     = "{0} aplicaciones con audio detectadas.",
        [Keys.AppCaptureError]      = "No se pudo capturar el proceso {0}: {1}",
        [Keys.CardDevicesTitle]     = "DISPOSITIVOS",
        [Keys.DeviceReference]      = "Referencia (detectar apps)",
        [Keys.DeviceVbCable]        = "Micrófono virtual (VB-Cable)",
        [Keys.DeviceMicrophone]     = "Micrófono físico",
        [Keys.DeviceMicrophoneEnable] = "Usar micrófono",
        [Keys.CardSpatialInfoTitle] = "* AUDIO ESPACIAL DEL DISPOSITIVO DE REFERENCIA",
        [Keys.CardSpatialInfoBody]  = "Tu dispositivo puede tener Dolby Atmos for Headphones, Windows Sonic o DTS Sound Unbound activos. Esos efectos espaciales se aplican al audio de tus auriculares Y al audio que IterVC captura por proceso.",
        [Keys.CardSpatialInfoHelp]  = "Para obtener señal estéreo limpia en VB-Cable: abre Configuración → Sistema → Sonido → tu dispositivo → Formato de audio espacial → Off.",
        [Keys.CardMixTitle]         = "MEZCLA",
        [Keys.MixAppsGain]          = "Ganancia de apps",
        [Keys.MixAppsGainHelp]      = "Escala en dB: cada paso suena igual de fuerte. Al tope izquierdo se silencian; sobre 100% se amplifican y un limitador evita que la mezcla sature.",
        [Keys.MixAppsBoost]         = "Ganancia del micrófono",
        [Keys.MixAppsBoostHelp]     = "Multiplicador extra aplicado al micro (1× = sin ganancia). Si la mezcla ya está al máximo, el limitador la comprime: sube la densidad, no los picos.",
        [Keys.MixMonitorMic]        = "Monitorizar micrófono",
        [Keys.NoiseSuppressionEnable] = "Supresión de ruido (RNNoise · experimental)",
        [Keys.NoiseGateEnable]      = "Activar puerta de ruido",
        [Keys.NoiseGateThreshold]   = "Umbral",
        [Keys.NoiseGateThresholdHelp] = "Nivel mínimo que debe superar tu voz para que el micrófono se abra.",
        [Keys.NoiseGateAttack]      = "Ataque",
        [Keys.NoiseGateRelease]     = "Liberación",
        [Keys.NoiseGateTitle]       = "PUERTA DE RUIDO",
        [Keys.NoiseGateHelp]        = "Quédate en silencio y coloca el umbral por encima del ruido ambiente. Tu voz debe superar la marca.",
        [Keys.NoiseGateOpen]        = "ABIERTA · transmitiendo",
        [Keys.NoiseGateClosed]      = "CERRADA · silenciado",
        [Keys.NoiseGateCalibrate]   = "Calibrar ruido ambiente",
        [Keys.NoiseGateCalibrating] = "Escuchando el ambiente…",
        [Keys.NoiseGateAdvanced]    = "Ajustes avanzados",
        [Keys.NoiseGateOutput]      = "SALIDA DEL MICRÓFONO",
        [Keys.NoiseGateAttackHelp]  = "Cuánto tarda en dejar pasar tu voz al empezar a hablar.",
        [Keys.NoiseGateReleaseHelp] = "Cuánto tarda en volver a silenciar después de hablar.",
        [Keys.CardOscTitle]         = "OSC - VRCHAT",
        [Keys.OscEnableChatbox]     = "Enviar info al Chatbox",
        [Keys.OscKeepVisibleWhenPaused] = "Mantener el Chatbox visible al pausar la música",
        [Keys.OscTemplateLabel]     = "Plantilla",
        [Keys.OscTemplateWatermark] = "{title}",
        [Keys.OscTemplateTokens]    = "TOKENS DISPONIBLES",
        [Keys.OscTokenTitleDescription] = "Artista y título juntos (Artista - Título).",
        [Keys.OscTokenTimeDescription] = "Posición y duración juntas (03:07 / 04:15).",
        [Keys.OscTokenScrollDescription] = "En una línea, la desplaza si no cabe en el chatbox (unos 28 caracteres). {scroll:20} cambia el ancho.",
        [Keys.OscTokenSongDescription] = "Solo el título de la canción.",
        [Keys.OscTokenArtistDescription] = "Solo el artista (vacío si el reproductor no lo indica).",
        [Keys.OscTokenAlbumDescription] = "Álbum (vacío si el reproductor no lo indica).",
        [Keys.OscTokenAppDescription] = "App que suena: Spotify, Chrome, AIMP…",
        [Keys.OscTokenPositionDescription] = "Posición actual (03:07).",
        [Keys.OscTokenDurationDescription] = "Duración de la canción (04:15).",
        [Keys.OscTokenRemainingDescription] = "Tiempo restante (-01:08).",
        [Keys.OscTokensSongGroup] = "CANCIÓN",
        [Keys.OscTokensTimeGroup] = "TIEMPO",
        [Keys.OscTokensEffectsGroup] = "EFECTOS",
        [Keys.OscTokenInsertHint] = "Pulse un token para añadirlo a la plantilla donde está el cursor.",
        [Keys.OscTokenProgressDescription] = "Barra de progreso de 10 caracteres.",
        [Keys.OscLengthWarningTitle] = "LÍMITE DE VRCHAT",
        [Keys.OscLengthWarning] = "Si una línea supera el ancho disponible, VRChat puede insertar un salto de línea. IterVC no controla este ajuste. El Chatbox admite un máximo de 144 caracteres.",
        [Keys.CardLanguageTitle]    = "IDIOMA",
        [Keys.CardLanguageHelp]     = "Cambia el idioma de la interfaz al vuelo.",
        [Keys.MediaPlayingStatus]   = "Reproduciendo",
        [Keys.MediaPausedStatus]    = "Pausado",
        [Keys.MediaStoppedStatus]   = "Detenido",
        [Keys.UpdateConsentTitle]   = "COMPROBAR ACTUALIZACIONES",
        [Keys.UpdateConsentBody]    = "¿Quieres que IterVC consulte GitHub Releases al iniciarse? Solo se envía una solicitud a GitHub y puedes desactivarla cuando quieras.",
        [Keys.UpdateAllow]          = "Permitir",
        [Keys.UpdateDecline]        = "Ahora no",
        [Keys.UpdateAvailable]      = "Hay una nueva versión disponible.",
        [Keys.UpdateOpen]           = "Ver versión",
        [Keys.UpdateInstall]        = "Instalar actualización",
        [Keys.UpdateInstalling]     = "Descargando y preparando actualización…",
        [Keys.UpdateInstallFailed]  = "No se pudo instalar. Usa «Ver versión» para actualizar manualmente.",
        [Keys.UpdateSettingsTitle]  = "ACTUALIZACIONES",
        [Keys.UpdateEnabled]        = "Comprobar automáticamente al iniciar",
        [Keys.UpdateCheckNow]       = "Comprobar ahora",
        [Keys.UpdateChecking]       = "Buscando actualizaciones…",
        [Keys.UpdateCurrent]        = "Ya tienes la versión más reciente.",
        [Keys.UpdateCheckFailed]    = "No se pudo comprobar. Revisa tu conexión e inténtalo de nuevo.",
        [Keys.UpdateOpenFailed]     = "No se pudo abrir la página de la versión.",
        [Keys.SettingsTitle]        = "CONFIGURACIÓN",
        [Keys.UpdateDismiss]        = "Descartar",
        [Keys.HotkeyTitle]          = "ATAJOS GLOBALES",
        [Keys.HotkeyToggleRouting]  = "Alternar enrutamiento",
        [Keys.HotkeyStartRouting]   = "Iniciar enrutamiento",
        [Keys.HotkeyStopRouting]    = "Detener enrutamiento",
        [Keys.HotkeyToggleMicrophone] = "Alternar silencio",
        [Keys.HotkeyToggleApplicationsMute] = "Alternar silencio",
        [Keys.HotkeyApplicationsAudioGroup] = "Sonido de aplicaciones",
        [Keys.HotkeyHelp]           = "Los atajos funcionan aunque la aplicaci\u00f3n no tenga el foco y no bloquean su uso en otras aplicaciones.",
        [Keys.HotkeyRegistrationFailed] = "No se pudieron aplicar los atajos observados: {0}",
        [Keys.HotkeyNotAssigned]    = "Sin asignar",
        [Keys.HotkeyClear]          = "Borrar",
        [Keys.HotkeyCancel]           = "Cancelar",
        [Keys.HotkeyAssign]           = "Asignar",
        [Keys.HotkeyChange]           = "Cambiar",
        [Keys.HotkeyRecordingKeystrokes] = "Grabando pulsaciones…",
        [Keys.HotkeyEscapeToCancel]   = "Esc para cancelar",
        [Keys.HotkeyConflict]         = "Esta combinación ya está asignada a {0}.",
        [Keys.HotkeyRoutingGroup]     = "ENRUTAMIENTO",
        [Keys.HotkeyMicrophoneGroup]  = "MICRÓFONO",
        [Keys.MicrophoneEnable]       = "Activar micrófono",
        [Keys.MicrophoneDisable]      = "Silenciar micrófono",
        [Keys.DiagnosticsTitle]       = "DIAGNÓSTICO",
        [Keys.DiagnosticsOpenLogs]    = "Abrir carpeta de logs",
    };

    private readonly Dictionary<string, string> _en = new()
    {
        [Keys.TrayTitle] = "SYSTEM TRAY",
        [Keys.TrayAsk] = "Ask every time",
        [Keys.TrayMinimize] = "Minimize to system tray",
        [Keys.TrayExit] = "Exit IterVC",
        [Keys.TrayMinimizeOnMinimize] = "Minimize to system tray when minimizing",
        [Keys.TrayCloseDialogTitle] = "Close IterVC",
        [Keys.TrayCloseDialogBody] = "What would you like IterVC to do when the window is closed?",
        [Keys.TrayRememberChoice] = "Remember my choice",
        [Keys.TrayHideNotice] = "IterVC is still running in the system tray. You can reopen it or fully exit from the tray icon.",
        [Keys.TrayDoNotShowAgain] = "Don't show this again",
        [Keys.TrayOpen] = "Open",
        [Keys.TrayDismiss] = "OK",
        [Keys.StartupTitle] = "WINDOWS STARTUP",
        [Keys.StartupRegistrationEnabled] = "Start IterVC when Windows starts",
        [Keys.StartupHideOnLaunch] = "Start hidden in the system tray",
        [Keys.StartupRegistrationStale] = "The startup entry points to an old location. Turn the option off and on to repair it.",
        [Keys.StartupRegistrationInvalid] = "The startup entry is invalid. Turn the option off and on to repair it.",
        [Keys.StartupRegistrationError] = "Could not update the startup entry. Check permissions and try again.",
        [Keys.StartupRegistrationPortableNotice] = "IterVC is portable. If you move its executable, Windows keeps the old path. Open IterVC once from its new location to repair it.",
        [Keys.StartupRegistrationPortableNoticeDismiss] = "Got it",
        [Keys.AppTitle]             = "IterVC",
        [Keys.AppFooter]            = "IterVC - {0}",
        [Keys.StatusRouting]        = "ROUTING ACTIVE",
        [Keys.StatusInactive]       = "ROUTING STOPPED",
        [Keys.StatusMicrophoneActive] = "MICROPHONE ON",
        [Keys.StatusMicrophoneInactive] = "MICROPHONE MUTED",
        [Keys.ButtonRefreshApps]    = "Refresh apps",
        [Keys.CardAppsTitle]        = "APPS WITH AUDIO",
        [Keys.ApplicationAudioMute] = "Mute application audio",
        [Keys.ApplicationAudioUnmute] = "Unmute application audio",
        [Keys.ApplicationAudioMuted] = "AUDIO MUTED",
        [Keys.ApplicationAudioActive] = "AUDIO ACTIVE",
        [Keys.CardAppsHelp]         = "Check the apps you want to mix into the virtual microphone.",
        [Keys.AppsDetectedOne]      = "1 application with audio detected.",
        [Keys.AppsDetectedMany]     = "{0} applications with audio detected.",
        [Keys.AppCaptureError]      = "Could not capture process {0}: {1}",
        [Keys.CardDevicesTitle]     = "DEVICES",
        [Keys.DeviceReference]      = "Reference (detect apps)",
        [Keys.DeviceVbCable]        = "Virtual microphone (VB-Cable)",
        [Keys.DeviceMicrophone]     = "Physical microphone",
        [Keys.DeviceMicrophoneEnable] = "Use microphone",
        [Keys.CardSpatialInfoTitle] = "* REFERENCE DEVICE SPATIAL AUDIO",
        [Keys.CardSpatialInfoBody]  = "Your device may have Dolby Atmos for Headphones, Windows Sonic or DTS Sound Unbound enabled. Those spatial effects are applied to your headphone audio AND to the audio IterVC captures per process.",
        [Keys.CardSpatialInfoHelp]  = "To get clean stereo signal in VB-Cable: open Settings → System → Sound → your device → 'Spatial audio format' → 'Off'.",
        [Keys.CardMixTitle]         = "MIX",
        [Keys.MixAppsGain]          = "Apps gain",
        [Keys.MixAppsGainHelp]      = "dB scale: every step sounds equally loud. The far left mutes; above 100% amplifies, and a limiter keeps the mix from clipping.",
        [Keys.MixAppsBoost]         = "Microphone gain",
        [Keys.MixAppsBoostHelp]     = "Extra multiplier applied to the mic (1× = no gain). When the mix is already at full level, the limiter compresses it: it gets denser, not peakier.",
        [Keys.MixMonitorMic]        = "Monitor microphone",
        [Keys.NoiseSuppressionEnable] = "Noise suppression (RNNoise · experimental)",
        [Keys.NoiseGateEnable]      = "Enable noise gate",
        [Keys.NoiseGateThreshold]   = "Threshold",
        [Keys.NoiseGateThresholdHelp] = "Minimum level your voice must exceed before the microphone opens.",
        [Keys.NoiseGateAttack]      = "Attack",
        [Keys.NoiseGateRelease]     = "Release",
        [Keys.NoiseGateTitle]       = "NOISE GATE",
        [Keys.NoiseGateHelp]        = "Stay quiet and place the threshold above the ambient noise. Your voice should cross the marker.",
        [Keys.NoiseGateOpen]        = "OPEN · transmitting",
        [Keys.NoiseGateClosed]      = "CLOSED · muted",
        [Keys.NoiseGateCalibrate]   = "Calibrate ambient noise",
        [Keys.NoiseGateCalibrating] = "Listening to the room…",
        [Keys.NoiseGateAdvanced]    = "Advanced settings",
        [Keys.NoiseGateOutput]      = "MICROPHONE OUTPUT",
        [Keys.NoiseGateAttackHelp]  = "How long it takes to let your voice through after you start speaking.",
        [Keys.NoiseGateReleaseHelp] = "How long it waits before muting again after you stop speaking.",
        [Keys.CardOscTitle]         = "OSC - VRCHAT",
        [Keys.OscEnableChatbox]     = "Send info to Chatbox",
        [Keys.OscKeepVisibleWhenPaused] = "Keep Chatbox visible when music is paused",
        [Keys.OscTemplateLabel]     = "Template",
        [Keys.OscTemplateWatermark] = "{title}",
        [Keys.OscTemplateTokens]    = "AVAILABLE TOKENS",
        [Keys.OscTokenTitleDescription] = "Artist and title together (Artist - Title).",
        [Keys.OscTokenTimeDescription] = "Position and length together (03:07 / 04:15).",
        [Keys.OscTokenScrollDescription] = "On a line, scrolls it when it does not fit the chatbox (about 28 characters). {scroll:20} changes the width.",
        [Keys.OscTokenSongDescription] = "Song title only.",
        [Keys.OscTokenArtistDescription] = "Artist only (empty when the player does not report one).",
        [Keys.OscTokenAlbumDescription] = "Album (empty when the player does not report one).",
        [Keys.OscTokenAppDescription] = "Playing app: Spotify, Chrome, AIMP…",
        [Keys.OscTokenPositionDescription] = "Current position (03:07).",
        [Keys.OscTokenDurationDescription] = "Song length (04:15).",
        [Keys.OscTokenRemainingDescription] = "Time left (-01:08).",
        [Keys.OscTokensSongGroup] = "SONG",
        [Keys.OscTokensTimeGroup] = "TIME",
        [Keys.OscTokensEffectsGroup] = "EFFECTS",
        [Keys.OscTokenInsertHint] = "Click a token to add it to the template at the cursor.",
        [Keys.OscTokenProgressDescription] = "10-character progress bar.",
        [Keys.OscLengthWarningTitle] = "VRCHAT LIMIT",
        [Keys.OscLengthWarning] = "If a line exceeds the available width, VRChat may insert a line break. IterVC does not control this behavior. The Chatbox supports up to 144 characters.",
        [Keys.CardLanguageTitle]    = "LANGUAGE",
        [Keys.CardLanguageHelp]     = "Switches the interface language on the fly.",
        [Keys.MediaPlayingStatus]   = "Playing",
        [Keys.MediaPausedStatus]    = "Paused",
        [Keys.MediaStoppedStatus]   = "Stopped",
        [Keys.UpdateConsentTitle]   = "CHECK FOR UPDATES",
        [Keys.UpdateConsentBody]    = "Allow IterVC to check GitHub Releases at startup? This only sends a request to GitHub and can be disabled at any time.",
        [Keys.UpdateAllow]          = "Allow",
        [Keys.UpdateDecline]        = "Not now",
        [Keys.UpdateAvailable]      = "A new version is available.",
        [Keys.UpdateOpen]           = "View release",
        [Keys.UpdateInstall]        = "Install update",
        [Keys.UpdateInstalling]     = "Downloading and preparing update…",
        [Keys.UpdateInstallFailed]  = "Installation failed. Use View release to update manually.",
        [Keys.UpdateSettingsTitle]  = "UPDATES",
        [Keys.UpdateEnabled]        = "Check automatically at startup",
        [Keys.UpdateCheckNow]       = "Check now",
        [Keys.UpdateChecking]       = "Checking for updates…",
        [Keys.UpdateCurrent]        = "You already have the latest version.",
        [Keys.UpdateCheckFailed]    = "Could not check. Verify your connection and try again.",
        [Keys.UpdateOpenFailed]     = "Could not open the release page.",
        [Keys.SettingsTitle]        = "SETTINGS",
        [Keys.UpdateDismiss]        = "Dismiss",
        [Keys.HotkeyTitle]          = "GLOBAL HOTKEYS",
        [Keys.HotkeyToggleRouting]  = "Toggle routing",
        [Keys.HotkeyStartRouting]   = "Start routing",
        [Keys.HotkeyStopRouting]    = "Stop routing",
        [Keys.HotkeyToggleMicrophone] = "Toggle mute",
        [Keys.HotkeyToggleApplicationsMute] = "Toggle mute",
        [Keys.HotkeyApplicationsAudioGroup] = "Application audio",
        [Keys.HotkeyHelp]           = "Shortcuts work while the app is unfocused without blocking their use in other applications.",
        [Keys.HotkeyRegistrationFailed] = "Could not apply observed shortcuts: {0}",
        [Keys.HotkeyNotAssigned]    = "Not assigned",
        [Keys.HotkeyClear]          = "Clear",
        [Keys.HotkeyCancel]           = "Cancel",
        [Keys.HotkeyAssign]           = "Assign",
        [Keys.HotkeyChange]           = "Change",
        [Keys.HotkeyRecordingKeystrokes] = "Recording keystrokes…",
        [Keys.HotkeyEscapeToCancel]   = "Esc to cancel",
        [Keys.HotkeyConflict]         = "This shortcut is already assigned to {0}.",
        [Keys.HotkeyRoutingGroup]     = "ROUTING",
        [Keys.HotkeyMicrophoneGroup]  = "MICROPHONE",
        [Keys.MicrophoneEnable]       = "Enable microphone",
        [Keys.MicrophoneDisable]      = "Mute microphone",
        [Keys.DiagnosticsTitle]       = "DIAGNOSTICS",
        [Keys.DiagnosticsOpenLogs]    = "Open log folder",
    };

    public string CurrentLanguage { get; private set; } = SupportedLanguages.Spanish;
    public event EventHandler? Changed;

    public string Get(string key)
    {
        var table = CurrentLanguage == SupportedLanguages.Spanish ? _es
                 : CurrentLanguage == SupportedLanguages.English ? _en
                 : _es;
        if (table.TryGetValue(key, out var value)) return value;
        if (_es.TryGetValue(key, out var fallbackEs)) return fallbackEs;
        if (_en.TryGetValue(key, out var fallbackEn)) return fallbackEn;
        return $"[{key}]";
    }

    public void SetLanguage(string lang)
    {
        if (lang != SupportedLanguages.Spanish && lang != SupportedLanguages.English)
            return;
        if (lang == CurrentLanguage) return;
        CurrentLanguage = lang;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
