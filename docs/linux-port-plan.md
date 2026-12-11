# Plan de port a Linux (versión simple y usable)

Objetivo: una versión de IterVC en Linux que mezcle el micrófono y el audio de aplicaciones elegidas y lo exponga como
un micrófono virtual, **sin reescribir la app**. Este documento sale de leer `IterVC.Core/Interfaces`, los `.csproj`,
`Program.cs` y la lista de servicios de `IterVC.Desktop`. No se ha compilado ni probado nada en Linux; todo lo que depende
de herramientas del sistema (PipeWire, `pactl`, `pw-link`, `playerctl`) es una propuesta a validar en un equipo real.

## Qué es portable y qué no

| Parte | Estado | Detalle |
|-------|--------|---------|
| Interfaz Avalonia y ViewModels | Portable | Avalonia 11 es multiplataforma. |
| `IterVC.Core` (interfaces, modelos, ajustes, localización) | Portable | Sin APIs de Windows en lo leído. |
| Buffers, medidores, puerta de ruido, protección de salida | Portable | Código gestionado sobre tipos de `NAudio.Core`. |
| `SettingsService`, `OscMediaService`, `OscChatboxWorker` | Portable | JSON en disco y UDP. |
| `RnNoiseSuppressor` | Portable con trabajo nativo | La librería es Rust (`native/iter_vc_rnnoise`): hay que compilarla a `.so`. `Build-RnNoise.ps1` y la copia de la DLL en el `.csproj` son solo de Windows. |
| `IterVC.Audio.csproj` | Bloquea | Apunta a `net8.0-windows10.0.19041.0`, `x64`, y referencia el paquete `NAudio` completo (incluye WASAPI). |
| `AudioRouterService` | Mezclado | Mezcla portable (providers de NAudio) junto con `WasapiOut` y `ProcessLoopbackCapture`. |
| `MicrophoneService`, `DeviceService`, `ApplicationAudioService` | Solo Windows | WASAPI / `MMDeviceEnumerator` / sesiones de audio. |
| `WindowsMediaSessionService`, `AimpMediaSessionService` | Solo Windows | Linux usaría MPRIS. |
| `GlobalHotkeyService` | Solo Windows | Raw Input de Win32. |
| `WindowsStartupRegistrationService` | Solo Windows | Registro. Además `StartupSettingsViewModel` recibe la clase concreta, no una interfaz. |
| `PortableUpdateInstaller` / `PortableUpdateBootstrap` | Solo Windows | Trabajan con el `.exe`. |
| `SingleInstanceCoordinator` | Por revisar | Depende de si usa mutex y pipes con nombre. |

## Interfaces: qué sirve tal cual

`IMicrophoneService`, `IDeviceService`, `IMediaSessionService`, `IApplicationAudioService` e `IAudioRouterService` se pueden
implementar en Linux **sin cambiar firmas** si se interpretan así:

- `AddAppSourceAsync(int processId)`: PipeWire/PulseAudio exponen el PID de cada flujo de audio (propiedad
  `application.process.id`), así que el PID sigue sirviendo para localizar el flujo de la aplicación.
- `StartAsync(string vbCableDeviceId)`: en Linux el "cable" lo crea la propia app; el ID sería el de su sumidero virtual.
  Solo habría que renombrar el concepto en comentarios y textos (`FindVbCableDevice` pasaría a significar "el destino
  virtual").
- `FeedMicrophoneSamples(byte[], int)` no cambia: el micrófono entra como PCM float estéreo a 48 kHz.

Cambio mínimo necesario: introducir una interfaz para `WindowsStartupRegistrationService` y para el actualizador, y
registrar cada implementación según el sistema operativo en `Program.ConfigureServices`.

## Diseño simple del backend de Linux

La idea que menos código exige es **dejar que PipeWire haga la mezcla** y que IterVC solo procese el micrófono:

1. Al iniciar el ruteo, crear un sumidero virtual `IterVC_Mix` y exponer su monitor como fuente ("micrófono") para
   Discord o VRChat. Se hace con módulos de PulseAudio sobre PipeWire (`module-null-sink` y `module-remap-source`) mediante
   `pactl`. Al cerrar la app se descargan los módulos y el dispositivo desaparece, que era lo que se quería evitar con
   VB-Cable en Windows.
2. **Micrófono:** capturar el micrófono físico (`parec` o API nativa), pasarlo por RNNoise, puerta, volumen y boost con las
   clases portables existentes, y reproducirlo hacia `IterVC_Mix` (`pacat`).
3. **Aplicaciones:** localizar el flujo de la aplicación por PID y enlazar sus puertos de salida a `IterVC_Mix` con
   `pw-link`. Un flujo de PipeWire puede estar enlazado a varios destinos a la vez, así que la aplicación sigue sonando en
   los altavoces del usuario y no se silencia.
4. **Volumen de aplicaciones:** un sumidero intermedio `IterVC_Apps` (cuyo volumen se controla con `pactl`) que alimenta a
   `IterVC_Mix` con un `module-loopback`.
5. **Dispositivos y cambios:** `pactl list` en formato JSON (versiones recientes) y `pactl subscribe` para el evento
   `DevicesChanged`.
6. **Multimedia (`{title}`, `{time}`):** `playerctl metadata` como primera versión; MPRIS por D-Bus más adelante.

Esto implica que en Linux **no se reutiliza `AudioRouterService`** tal cual: se escribe un
`PipeWireAudioRouterService` que reutiliza los providers y buffers portables para el micrófono. Duplicar esa parte para la
primera versión es más barato que partir `AudioRouterService` en dos mitades; se puede unificar después.

## Fases

### Fase 0: preparar el repositorio (sin cambiar el comportamiento en Windows)
- Extraer lo portable a un proyecto `IterVC.Audio.Shared` (`net8.0`, referencia a `NAudio.Core`): `Buffers`, medidores, puerta
  de ruido, protección de salida, diagnósticos y `RnNoiseSuppressor`.
- Dejar `IterVC.Audio` (renombrable a `IterVC.Audio.Windows`) con WASAPI y la captura por proceso.
- Interfaces para el registro de inicio y el actualizador.
- Compilar `IterVC.Desktop` para `net8.0` en Linux con condiciones por sistema operativo en el `.csproj` (el
  `app.manifest`, `BuiltInComInteropSupport` y la DLL de RNNoise son solo de Windows).
- Un job de CI en Ubuntu que compile y ejecute los tests portables.

### Fase 1: MVP usable (lo mínimo para que sirva)
- `IterVC.Audio.Linux` con: dispositivos (`pactl`), micrófono (`parec`), router con sumidero virtual y enlaces de
  aplicaciones, RNNoise en `.so`.
- Sin atajos globales, sin autoactualización, sin AIMP.
- Aviso claro si no se encuentra PipeWire o `pw-link`/`pactl`.
- Criterio de aceptación: abrir la app, elegir micrófono y una aplicación, y que otra aplicación (Discord, OBS) reciba la
  mezcla como micrófono; al cerrar la app, el dispositivo virtual desaparece.

### Fase 2: paridad razonable
- Multimedia por MPRIS, inicio automático con `.desktop` en `~/.config/autostart`, bandeja y atajos.
- Paquete: AppImage o Flatpak (el Flatpak complica el acceso a PipeWire y a `pw-link`; hay que validar permisos).

### Fase 3: pulido
- API nativa de PipeWire en lugar de procesos externos para bajar latencia y mejorar la robustez.

## Riesgos y límites conocidos
- **Navegadores:** suelen aparecer como un único flujo, no por pestaña ni por proceso de contenido.
- **Flatpak y Snap:** las aplicaciones empaquetadas pueden ocultar o cambiar el PID reportado. Hay que probarlo.
- **Atajos globales en Wayland:** dependen del portal `GlobalShortcuts`, que cambia según el escritorio.
- **Bandeja en GNOME:** requiere una extensión para mostrar el icono.
- **Dependencia de herramientas externas:** `pactl`, `pw-link`, `playerctl`. La primera versión debe comprobar su presencia
  y explicar cómo instalarlas.
- **Latencia:** pasar el PCM por la entrada y salida estándar de `parec`/`pacat` añade latencia respecto a la API nativa.
- **Probar en Linux real:** nada de lo anterior se ha verificado; la Fase 0 sí se puede validar en CI.
