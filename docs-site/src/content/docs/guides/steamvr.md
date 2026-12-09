---
title: SteamVR
description: Control IterVC from inside SteamVR and switch device profiles automatically when a VR session starts.
---

The SteamVR integration is optional and **off by default**. While it is off, IterVC does not poll anything and does not load the OpenVR library. IterVC never starts SteamVR by itself: it only reacts when SteamVR is already running.

Open the **SteamVR** tab and enable **Enable the SteamVR integration**. The status line shows whether IterVC is waiting for SteamVR or connected to it.

## Start IterVC with SteamVR

**Start IterVC when SteamVR starts** registers IterVC as a SteamVR startup overlay app. You can also toggle it in **SteamVR Settings › Startup/Shutdown › Choose startup overlay apps**.

- When SteamVR launches IterVC, the desktop window stays hidden; IterVC remains available from the system tray.
- If IterVC is already running, the second launch exits without bringing the window to the front.
- The registration points to the current executable. If you move a portable build, IterVC registers the new location the next time it connects to SteamVR.
- If you turn the integration off while SteamVR is closed, IterVC removes the registration the next time SteamVR runs.

## Device profile for VR sessions

Pick a profile under **Profile when SteamVR starts** (create profiles first in the devices tab). When a SteamVR session starts, IterVC:

1. Saves your current reference device, virtual cable and microphone.
2. Waits up to 20 seconds for the profile devices, because headset audio devices often appear a few seconds after SteamVR starts.
3. Applies the profile, or the devices that are available after the wait.

With **Restore the previous devices when SteamVR closes**, IterVC switches back when the session ends, but only if you are still using the SteamVR profile. If you changed devices during the session, your change is kept. If IterVC or Windows closed in the middle of a session, the restore happens the next time IterVC starts without SteamVR.

Choose **Do not change devices** to keep this automation off.

## Wrist menu

**Wrist menu** (on by default) attaches a small IterVC menu to one controller, like a watch. It appears when you turn your forearm towards your face and look at it, and hides when you look away. Click it with the laser of your other hand; it stays up while the laser is on it.

It has four buttons: microphone, routing, applications mute and **Profile**, which switches to the next device profile. Choose the hand that carries it with **Left hand** / **Right hand**.

## Panel in the SteamVR dashboard

**IterVC tab in the SteamVR dashboard** adds an IterVC tab to the SteamVR dashboard. Point at it with your controller to:

- turn routing, the microphone, the application mute and the OSC chatbox on or off;
- apply a device profile;
- include or exclude captured applications;
- watch the level meters.

The panel only renders while it is visible in the headset. Settings that need a keyboard stay in the desktop window.

## Controller actions

With **Controller actions** enabled, IterVC exposes three actions to SteamVR Input: toggle microphone, toggle routing and toggle applications mute. No button is bound by default, so games keep their controls. Assign buttons in **SteamVR › Settings › Controllers › Manage controller bindings › IterVC**.

**Vibrate to confirm an action** plays a short vibration after a controller action.

## Limitations

- The panel and controller actions only work when the game runs on SteamVR. They do not appear when the game uses the Oculus/Meta runtime or Virtual Desktop's VDXR runtime. Profile switching still works in those cases, because it only depends on SteamVR running.
- Only one profile can be linked to SteamVR sessions.
- The wrist menu position is tuned for common controllers; it may sit slightly differently on some models.
