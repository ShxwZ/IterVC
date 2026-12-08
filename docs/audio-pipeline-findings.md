# Hallazgos del pipeline de audio (pendientes y mejoras de buffer)

Documento vivo con lo encontrado al revisar `IterVC.Audio` y la capa Desktop tras el análisis de buffers de
[#43](https://github.com/ShxwZ/IterVC/pull/43). Los puntos 1 a 9 de "Arreglados en esta PR" ya están corregidos; el resto
queda pendiente, ordenado por impacto. Todo es resultado de revisión de código: **ningún punto pendiente está medido ni
reproducido**, así que cada uno necesita medición o prueba manual en Windows antes de implementarse.

## Arreglados en esta PR

| # | Problema | Dónde |
|---|----------|-------|
| 1 | `SemaphoreFullException` lanzada en el hilo de captura del micrófono | `AudioRouterService.FeedMicrophoneSamples` |
| 2 | El worker del chatbox OSC moría con la primera excepción no cancelada | `OscChatboxWorker.RunAsync` |
| 3 | `settings.json` ilegible se pisaba con valores por defecto; guardado no atómico | `SettingsService` |
| 4 | Carrera `Cancel()` sobre `CancellationTokenSource` liberado, perdía un refresco | `ApplicationsViewModel.OnApplicationsChanged` |
| 5 | El micrófono no se recuperaba tras desenchufarlo y volver a enchufarlo | `MicrophoneViewModel.RecoverCaptureAsync`, `MainViewModel.RefreshDevicesAsync` |
| 6 | El sondeo de navegadores tomaba decenas de instantáneas completas de procesos por segundo | `ApplicationAudioService`, `Interop/ProcessSnapshot` |
| 7 | El temporizador de navegadores podía solaparse consigo mismo y el recorrido de padres no tenía límite | `ApplicationAudioService.CheckForBrowserChanges`, `ProcessSnapshot.GetRootProcessId` |
| 8 | `new byte[]` por paquete en el hilo de captura por proceso | `ProcessLoopbackCapture.CaptureLoop` |
| 9 | Los medidores seguían refrescándose a 20 Hz con la ventana oculta o minimizada | `AudioMetersViewModel.SetViewVisible`, `MainWindow` |

## Pendientes: fiabilidad

### A. Las salidas WASAPI no detectan que el dispositivo desaparece
`AudioLatencyPolicy.StartOutput` no se suscribe a `PlaybackStopped`. Si desaparece VB-Cable o el dispositivo de monitor,
`AudioRouterService.IsRouting` sigue en `true` con la salida muerta. Además, el monitor se enlaza al dispositivo por defecto
**en el momento de arrancar** (`EnsureMonitorOutput`) y no sigue cambios posteriores.
Propuesta: suscribirse a `PlaybackStopped`, exponer un evento al ViewModel y reiniciar la salida con reintentos acotados.

### B. Cualquier cambio de propiedades de un endpoint reinicia todas las capturas de aplicaciones
`DeviceService.OnPropertyValueChanged` reenvía todas las notificaciones y `ApplicationsViewModel.RestartCapturedSourcesAsync`
quita y recrea todas las capturas, con cortes de audio audibles. El motivo (cambios de audio espacial que llegan solo como
propiedades) es válido.
Propuesta: filtrar por la clave de propiedad del formato del dispositivo y reiniciar solo si el formato detectado cambió.

### C. Persistencia y serialización de cambios de dispositivo
- `AudioRoutingViewModel.OnAppsVolumeChanged` y `MicrophoneViewModel.OnBoostChanged` lanzan un `UpdateAsync` por cada paso
  del slider (escritura a disco por cada cambio). Propuesta: debounce de la persistencia, manteniendo el cambio de audio
  inmediato.
- `OnSelectedOutputDeviceChanged` y `OnSelectedVbCableDeviceChanged` no serializan sus tareas, así que cambios rápidos
  pueden solapar llamadas a `AudioRouterService.StartAsync`, que no es seguro para hilos. `MicrophoneViewModel` ya tiene
  un patrón de cola (`QueueTransition`) reutilizable.

### D. `ApplicationAudioService` (arreglado en esta PR, puntos 6 y 7)
Antes, cada segundo se hacían 9 × `Process.GetProcessesByName` y, por cada proceso de navegador, `GetProcessById` +
`ProcessName` por cada nivel del árbol: cada una de esas llamadas toma su propia instantánea completa del sistema. Ahora
una única `CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS)` por sondeo da PID, PPID y nombre sin abrir handles; el
temporizador es de un solo disparo y se rearma al terminar, y el recorrido de padres tiene profundidad máxima.

### E. `DeviceChangeDebouncer`
Reinicia el temporizador en cada aviso, así que bajo una ráfaga continua de notificaciones nunca llega a disparar.
Propuesta: límite máximo de espera (por ejemplo, disparar si pasaron N ms desde el primer aviso).

### F. Detalles menores
- Los `MMDevice` de `EnumerateAudioEndPoints` no se liberan.
- Una captura por proceso que termina por una excepción en el handler de `DataAvailable` deja su `AppSource` registrado sin
  avisar (el buffer solo devuelve silencio). Propuesta: evento de fallo en `ProcessLoopbackCapture` y limpieza en el
  router.

## Pendientes: mejoras de buffer

Complementan las del análisis de #43. Ninguna sustituye medir primero `underflows`, `overflows` y `corrections` con el
reporter de diagnóstico existente.

### G. Sin precarga (prefill) tras arrancar o tras un underflow
`RealtimeAudioBuffer` usa `_targetBytes` solo para descartar datos. La lectura entrega lo que haya y rellena el resto con
silencio. Si el consumidor pide más de lo acumulado de forma recurrente, el resultado son micro-huecos repetidos en lugar de
una pausa única que reconstruye el colchón. En un jitter buffer habitual, la reproducción empieza al alcanzar el objetivo y,
tras un underflow, se vuelve a precargar.
Propuesta: estado "primed" que devuelve silencio (con `ReadFully`) hasta alcanzar `_targetBytes`, y se desactiva tras un
underflow. Cuesta hasta un objetivo de latencia (20 ms por defecto) al arrancar y tras cada underflow; hay que compararlo
contra los huecos actuales.

### H. La corrección descarta datos de golpe
`Write` descarta lo más antiguo hasta `_targetBytes` cuando se supera el umbral. Un corte brusco en audio continuo produce
una discontinuidad audible (clic).
Propuesta: aplicar un fundido corto (1 a 2 ms) en el punto de unión, o descartar de forma gradual.

### I. Métricas
- Una misma escritura puede sumar a la vez `_overflows` y `_corrections`.
- `AudioBufferDiagnosticsReporter` recibe `requestedPeriodMs = 10` fijo para fuentes de aplicación, así que `AvgBudgetPct`
  puede estar mal escalado con otros periodos del motor.
- El mínimo de ocupación acumulado desde el arranque pasa por 0 en buffers con `readFully`, lo que le quita utilidad.
  Propuesta: ventana por intervalo de reporte.

### J. Resto de ideas del análisis de #43 que siguen aplicando
El buffer de captura reutilizable en `ProcessLoopbackCapture` ya está hecho (punto 8). Siguen pendientes: `ISampleProvider` directo
sobre el ring para eliminar la copia de `ToSampleProvider()`, hilo dedicado con MMCSS para el worker del micrófono, y
`AggressiveOptimization` / `SustainedLowLatency` solo si la medición lo justifica.

## Extra

`{flakes}` en la plantilla del chatbox OSC es una barra de copos de nieve (❄❅❆ con • y ·) pensada como `{wave}`:

- Mismo ancho fijo de 15 caracteres, una sola línea, sin espacios ni saltos de línea, así que no descuadra el Chatbox
  ni depende del ancho de los espacios o del recorte de la fuente.
- Se desplaza un carácter por actualización (1 s por defecto), igual que `{wave}`, y tiene su propio índice de animación,
  así que se pueden usar los dos a la vez.
- Cuenta 15 de los 144 caracteres del Chatbox (todos son un único carácter UTF-16), así que se puede combinar con
  `{title}` y `{time}`.
- Se procesa antes que `{title}`: un tema llamado "Let it {flakes}" no se convierte en animación.
- **Sin comprobar en VRChat:** que ❄❅❆ se vean con la fuente del Chatbox. Si alguno no sale, basta cambiar la constante
  `FlakesPattern` de `OscChatboxWorker` por otros símbolos de 15 caracteres.
- Es un guiño de temporada y no está en la guía pública. El anterior `{snow}` de varias filas se eliminó porque
  movía demasiado el Chatbox.
