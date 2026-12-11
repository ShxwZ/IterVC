---
title: SteamVR
description: Controle IterVC desde SteamVR y cambie de perfil de dispositivos automáticamente al empezar una sesión de VR.
---

La integración con SteamVR es opcional y está **desactivada de forma predeterminada**. Mientras está desactivada, IterVC no sondea nada y no carga la biblioteca de OpenVR. IterVC nunca inicia SteamVR por su cuenta: solo reacciona cuando SteamVR ya está abierto.

Active **Activar la integración con SteamVR** en la pestaña **Configuración**. Entonces aparece la pestaña **SteamVR**; su línea de estado indica si IterVC está esperando a SteamVR o conectado a él.

## Iniciar IterVC con SteamVR

**Iniciar IterVC al abrir SteamVR** registra IterVC como app de inicio de SteamVR. También puede activarla en **Ajustes de SteamVR › Inicio/Apagado › Elegir apps de inicio**.

- Cuando SteamVR inicia IterVC, la ventana de escritorio permanece oculta; IterVC sigue disponible en la bandeja del sistema.
- Si IterVC ya estaba abierto, el segundo inicio se cierra sin traer la ventana al frente.
- El registro apunta al ejecutable actual. Si mueve una versión portable, IterVC registra la nueva ubicación la próxima vez que se conecte a SteamVR.
- Si desactiva la integración con SteamVR cerrado, IterVC elimina el registro la próxima vez que SteamVR se abra.

## Perfil de dispositivos para sesiones de VR

Elija un perfil en **Perfil al abrir SteamVR** (antes cree perfiles en la pestaña de dispositivos). Cuando empieza una sesión de SteamVR, IterVC:

1. Guarda su dispositivo de referencia, cable virtual y micrófono actuales.
2. Espera hasta 20 segundos a los dispositivos del perfil, porque los dispositivos de audio del visor suelen aparecer unos segundos después de abrir SteamVR.
3. Aplica el perfil, o los dispositivos disponibles tras la espera.

Con **Restaurar los dispositivos anteriores al cerrar SteamVR**, IterVC vuelve a los anteriores al terminar la sesión, pero solo si sigue usando el perfil de SteamVR. Si cambió de dispositivo durante la sesión, se respeta su cambio. Si IterVC o Windows se cerraron a mitad de una sesión, la restauración se hace la próxima vez que IterVC se inicie sin SteamVR.

Elija **No cambiar los dispositivos** para no usar esta automatización.

## Menú en la muñeca

**Menú en la muñeca** (activado por defecto) coloca un icono redondo de IterVC, de unos 3 cm, sobre el dorso de un antebrazo. Aparece al levantar el antebrazo y mirarlo como para ver la hora, y se oculta al apartar la vista. Su anillo se pone verde mientras rutea y un punto rojo indica que el micrófono está apagado. Púlselo con el láser de la otra mano para abrir el menú, una barra de unos 10 cm; al apartar la vista, vuelve a ser un icono. Mientras el láser está sobre el icono o el menú, SteamVR no pasa ese mando al juego, por eso el icono es pequeño: así es difícil tocarlo sin querer.

Tiene cuatro botones: micro, ruteo, silencio de las aplicaciones y el perfil activo, que pasa al siguiente perfil de dispositivos. Los dos botones laterales del extremo derecho despliegan más opciones a su lado y alargan el menú hasta unos 18 cm hacia la mano; pulse el mismo botón otra vez para plegarlo:

- **Aplicaciones**: las aplicaciones con sonido; pulse una para añadirla a la mezcla o quitarla, arrastre la lista para desplazarla.
- **Mezcla**: la ganancia de aplicaciones y la del micrófono de la pestaña Mezcla, como barras que se arrastran con el láser o se ajustan con − y +.

 El anillo exterior se pone verde mientras IterVC está ruteando. Elija la mano con **Mano izquierda** / **Mano derecha**.

Para moverlo, apunte al asa de su extremo izquierdo, mantenga pulsado el gatillo y mueva la mano; suelte el gatillo para dejarlo. La nueva posición sigue unida a ese mando y se recuerda. **Restablecer posición** lo devuelve al antebrazo; cambiar de mano también lo restablece.

Para ver la ventana completa de IterVC en VR, use la vista de escritorio de SteamVR; la ventana no debe estar oculta en la bandeja del sistema.

## Acciones para los mandos

Con **Acciones para los mandos** activado, IterVC ofrece tres acciones a SteamVR Input: activar/desactivar micrófono, activar/desactivar ruteo y silenciar/activar aplicaciones. Por defecto no se asigna ningún botón, para no interferir con el juego. Asigne botones en **SteamVR › Ajustes › Mandos › Gestionar asignaciones de mandos › IterVC**.

**Vibrar para confirmar una acción** produce una vibración corta tras una acción del mando.

## Limitaciones

- El menú de la muñeca y las acciones de los mandos solo funcionan si el juego usa SteamVR. No aparecen si el juego usa el runtime de Oculus/Meta o el runtime VDXR de Virtual Desktop. El cambio de perfil sí funciona en esos casos, porque solo depende de que SteamVR esté abierto.
- Solo se puede vincular un perfil a las sesiones de SteamVR.
- La posición del menú en la muñeca está ajustada para los mandos habituales; en algunos modelos puede quedar algo desplazada.
