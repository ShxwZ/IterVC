---
title: SteamVR
description: Control IterVC from inside SteamVR and switch device profiles automatically when a VR session starts.
---

The SteamVR integration is optional and **off by default**. While it is off, IterVC does not poll anything and does not load the OpenVR library. IterVC never starts SteamVR by itself: it only reacts when SteamVR is already running.

Enable **Enable the SteamVR integration** in the **Settings** tab. The **SteamVR** tab then appears; its status line shows whether IterVC is waiting for SteamVR or connected to it.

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

**Wrist menu** (on by default) puts a small round IterVC icon, about 3 cm wide, on the back of one forearm. It appears when you raise your forearm and look at it as if checking the time, and hides when you look away. Its ring turns green while routing and a red dot shows when the microphone is off. Click it with the laser of your other hand to open the menu, a strip about 10 cm long; when you look away, it folds back into the icon. While the laser is on the icon or the menu, SteamVR keeps that controller from the game, so the icon is kept small to avoid catching it by accident.

It has four buttons: microphone, routing, applications mute and the active profile, which switches to the next device profile. The two side buttons on the right end unfold more next to them, stretching the menu to about 18 cm towards your hand; tap the same button again to fold it:

- **Applications**: the applications playing audio; tap one to add it to the mix or take it out, drag the list to scroll it.
- **Mix**: the applications gain and the microphone gain from the Mix tab, as bars you drag with the laser or adjust with − and +.

 The outer ring turns green while IterVC is routing. Choose the hand that carries it with **Left hand** / **Right hand**.

To move it, point at the handle on its left end, hold the trigger and move your hand; release the trigger to drop it. The new spot stays attached to that controller and is remembered. **Reset position** puts it back on the forearm; changing hands also resets it.

To see the full IterVC window in VR, use SteamVR's desktop view; the window must not be hidden in the system tray.

## Controller actions

With **Controller actions** enabled, IterVC exposes three actions to SteamVR Input: toggle microphone, toggle routing and toggle applications mute. No button is bound by default, so games keep their controls. Assign buttons in **SteamVR › Settings › Controllers › Manage controller bindings › IterVC**.

**Vibrate to confirm an action** plays a short vibration after a controller action.

## Limitations

- The wrist menu and controller actions only work when the game runs on SteamVR. They do not appear when the game uses the Oculus/Meta runtime or Virtual Desktop's VDXR runtime. Profile switching still works in those cases, because it only depends on SteamVR running.
- Only one profile can be linked to SteamVR sessions.
- The wrist menu position is tuned for common controllers; it may sit slightly differently on some models.
