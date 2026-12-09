# SteamVR integration: in-VR interface and per-session device profiles

**Scope:** design analysis against `master` at [9b7c0c7](https://github.com/ShxwZ/IterVC/commit/9b7c0c7c18d4ebbf558c1b72efc7ef6fdfef595e), plus the device-profile work on `fix/semaforo`. Statements marked **(verify)** were open questions when this was written.

> **Status:** implemented on `fix/semaforo` together with the device profiles (all three phases). Decisions taken: `ISteamVrService` in `IterVC.Core` and a new `IterVC.SteamVR` project; OpenVR v2.18.4 vendored under `ThirdParty/OpenVR`; Direct3D 11 through a minimal hand-written interop instead of a NuGet binding; a profile picked in the VR panel counts as a manual change. The spike questions were settled as follows: IterVC connects first as `VRApplication_Background` (documented never to start SteamVR) and only then as `VRApplication_Overlay`; Avalonia renders the panel off-screen through `EmbeddableControlRoot` with the application styles, and input goes through hit testing plus automation providers (public API). Still to confirm on real hardware: SteamVR's behavior when an overlay app stays alive after `VREvent_Quit`, the manifest JSON keys and the dashboard panel size. After testing on hardware, the dashboard tab was dropped (SteamVR's desktop view already shows the full window) in favor of a watch-sized wrist menu attached to a controller and shown when the user looks at it. User guide: `docs-site/src/content/docs/guides/steamvr.md`.

## Executive summary

Most IterVC users route audio into VRChat. Today, once the headset is on, they cannot see or change IterVC without lifting the headset or opening SteamVR's desktop view. A small IterVC panel inside SteamVR, plus optional automation when SteamVR starts, would remove that friction.

Recommendation, in order of value per unit of risk:

1. **Phase 1, SteamVR session integration, no in-VR UI.** IterVC registers itself with SteamVR as an optional startup overlay app, detects SteamVR sessions, and can apply a user-chosen device profile when SteamVR starts and restore the previous selection when it stops. Low risk, small surface, and it solves the "I always have to switch to my headset devices" problem the profile system was built for.
2. **Phase 2, compact SteamVR dashboard overlay.** A dedicated, VR-first control panel (routing on/off, microphone mute, applications mute, profile picker, level meters, now playing) shown as an IterVC tab in the SteamVR dashboard. Not a mirror of the desktop window.
3. **Phase 3, optional extras.** SteamVR Input controller bindings (toggle microphone without a keyboard; the existing global hotkeys do not help inside VR), a wrist-attached mini overlay, and haptic feedback.

Do **not** mirror the full 1025×580 desktop window into VR. ComboBox popups, small hit targets, text boxes and hover-dependent controls do not work well with a laser pointer, and mirroring creates the hardest rendering and input problems for the least benefit.

Everything must be strictly opt-in and IterVC must behave exactly as today when SteamVR is not installed, not running, or the feature is off.

## 1. What users get today, and what is missing

| Situation | Today | With the proposal |
| --- | --- | --- |
| User puts the headset on and starts VRChat | Must remember to start IterVC and switch reference device and microphone to the headset beforehand | IterVC can start with SteamVR and apply the "VR" profile automatically |
| User wants to mute the microphone or stop routing mid-session | Lift the headset, or find the window in SteamVR's desktop view (only works if the window is not hidden to the tray) | Toggle from the IterVC dashboard tab, or with a controller binding (phase 3) |
| SteamVR session ends | Devices stay on the headset selection | Optionally restore the previous desktop selection |
| SteamVR not installed / not used | — | No change, no extra process, no native DLL loaded |

Zero-code workaround worth documenting right away: SteamVR's dashboard can show the desktop or a single desktop window. That only works while the IterVC window is visible (not minimized to the tray), so it is a stopgap, not a solution.

## 2. Relevant current architecture

- **Single process, single instance.** [`Program.Main`](../IterVC.Desktop/Program.cs) acquires `SingleInstanceCoordinator`; a second launch only sends `OpenMainWindow` over a named pipe and exits. The pipe protocol accepts exactly that one message today ([`SingleInstanceCoordinator.cs`](../IterVC.Desktop/Services/SingleInstanceCoordinator.cs)).
- **Launch options.** [`AppLaunchOptions`](../IterVC.Desktop/Services/AppLaunchOptions.cs) recognizes only `--windows-startup`; when set and the user prefers it, the window starts hidden.
- **Lifecycle.** [`DesktopLifecycleCoordinator`](../IterVC.Desktop/Services/DesktopLifecycleCoordinator.cs) owns the tray icon and hide/restore. Shutdown is explicit (`ShutdownMode.OnExplicitShutdown`) and funneled through `App.ExitAsync`.
- **Global hotkeys** dispatch to `AudioRoutingViewModel` / `MicrophoneViewModel` / `ApplicationsViewModel` methods (`ToggleRoutingAsync`, `ToggleAsync`, `ToggleApplicationsMuteCommand`). The same entry points are exactly what a VR panel needs; no new audio logic is required.
- **Device selection.** Setting `AudioRoutingViewModel.SelectedOutputDevice` / `SelectedVbCableDevice` or `MicrophoneViewModel.SelectedDevice` triggers the already-tested switching paths (application re-detection, router retarget, microphone switch, persistence). `IDeviceService.DevicesChanged` → `MainViewModel.RefreshDevicesAsync` refreshes the lists when Windows endpoints appear or disappear.
- **Startup registration precedent.** [`WindowsStartupRegistrationService`](../IterVC.Desktop/Services/WindowsStartupRegistrationService.cs) writes the HKCU Run key with `Environment.ProcessPath` and detects stale paths. A SteamVR manifest needs the same "portable exe may have moved" handling.
- **Portable updates** replace `IterVC.exe` in place ([`PortableUpdateInstaller`](../IterVC.Desktop/Services/PortableUpdateInstaller.cs)), so a registered path stays valid across updates, but not if the user moves the folder.
- **Native dependencies** are already bundled into the single-file exe (`iter_vc_rnnoise.dll` in `IterVC.Desktop.csproj`), with third-party notices under `ThirdParty/`. OpenVR would follow the same pattern.
- **Localization** is hand-written dictionaries in `LocalizationService` with typed text view models (`TextsViewModel`, `DeviceProfileTexts`). All new strings (overlay labels, settings, statuses) go there, in every supported language.

### Device profiles (in progress on `fix/semaforo`)

- `AudioDeviceProfile { Id, Name, OutputDeviceId, VbCableDeviceId, MicrophoneDeviceId }`, persisted in `AppSettings.DeviceProfiles` with `ActiveDeviceProfileId`.
- `DeviceProfilesViewModel` applies a profile by setting the three existing selections, reports unavailable devices (`AppliedPartially`), and tracks `IsSelectedProfileModified`.
- Applying is triggered only by the `SelectedProfile` setter; `ApplyProfileAsync` is private and applies **immediately**, skipping missing devices.

That last point matters for SteamVR: headset audio endpoints (Index speakers/mic, Quest Link / Air Link / Virtual Desktop audio devices) often appear **a few seconds after** SteamVR starts. An immediate apply at session start will frequently be partial. See section 5.

## 3. SteamVR platform facts that drive the design

Sources: Valve's [OpenVR header](https://github.com/ValveSoftware/openvr/blob/master/headers/openvr.h) and [IVROverlay overview](https://github.com/ValveSoftware/openvr/wiki/IVROverlay_Overview). Repository license: BSD-3-Clause. Latest header on `master`: 2.18.4 (pin to a tagged release when vendoring).

- **Overlays are an OpenVR concept.** There is no cross-runtime overlay standard in OpenXR that SteamVR supports for third-party apps. Consequences:
  - Works for SteamVR users: Valve Index, Vive, WMR via SteamVR, Quest via Steam Link / Air Link / Quest Link **when the game runs on SteamVR**, Virtual Desktop when it launches games through SteamVR.
  - Does **not** show when the game bypasses SteamVR: VRChat via the Meta/Oculus runtime, or Virtual Desktop's own OpenXR runtime (VDXR). Document this clearly; it will be the top support question.
- **Application types.** `VRApplication_Overlay` "only interacts with overlays". `VRApplication_Background` "should not start SteamVR if it's not already running" and `VR_Init` fails with `VRInitError_Init_NoServerForBackgroundApp` otherwise. Whether `VRApplication_Overlay` init launches SteamVR and whether a Background app may create overlays are **not documented (verify)**. Either way, IterVC must never start SteamVR itself: detect first, then initialize.
- **Dashboard overlay.** `IVROverlay::CreateDashboardOverlay(key, friendlyName, &mainHandle, &thumbnailHandle)` adds a tab to the SteamVR dashboard; the thumbnail handle takes the IterVC icon.
- **Pixels.** `SetOverlayTexture` with `TextureType_DirectX` (an `ID3D11Texture2D`) is the efficient path. `SetOverlayRaw` sends a CPU byte buffer but "there is an upper bound on data that can be sent" with no stated number, so treat it as a prototype-only path. `SetOverlayFromFile` is limited to 1920×1080 PNG/JPG (fine for the thumbnail).
- **Input.** With `SetOverlayInputMethod(VROverlayInputMethod_Mouse)` and `SetOverlayMouseScale(width, height)` (UI pixels), SteamVR converts controller pointing into `VREvent_MouseMove/ButtonDown/ButtonUp/Enter/Leave` and scroll events polled via `PollNextOverlayEvent`. Coordinates are in GL space (origin bottom-left), so Y must be flipped. No hover-free keyboard: text needs `ShowKeyboardForOverlay` (avoid text input in the VR panel entirely).
- **Visibility.** `IsDashboardVisible`, `IsOverlayVisible` and `VREvent_DashboardActivated/Deactivated` let IterVC render only while the user can see the panel.
- **Auto-launch with SteamVR.** `IVRApplications::AddApplicationManifest(path, temporary=false)` registers a `.vrmanifest`; `SetApplicationAutoLaunch(appKey, true)` is valid only for dashboard-overlay apps; `IsApplicationInstalled`, `GetApplicationAutoLaunch` and `RemoveApplicationManifest` complete the lifecycle. The JSON fields used by community overlays (`app_key`, `launch_type: "binary"`, `binary_path_windows`, `arguments`, `is_dashboard_overlay: true`, localized `strings`) match the `EVRApplicationProperty` keys in the header but are not specified on the wiki **(verify)**. Users can toggle the app in SteamVR Settings → Startup/Shutdown → startup overlay apps.
- **Quit.** SteamVR sends `VREvent_Quit` when shutting down; `AcknowledgeQuit_Exiting()` extends the kill timeout. IterVC must **not** exit on this event: it releases OpenVR (`VR_Shutdown`), hides the overlay, optionally restores devices, and keeps routing audio for the desktop. Whether SteamVR waits for or force-kills an overlay app that stays alive after only calling `VR_Shutdown` needs testing **(verify)**.

## 4. Proposed architecture

### 4.1 Project placement

AGENTS.md keeps audio in `IterVC.Audio` and UI in Avalonia. OpenVR is neither, so isolate it:

```
IterVC.Core
  Interfaces/ISteamVrSession.cs        (new; public API addition → needs maintainer approval)
IterVC.SteamVR                         (new project, net8.0-windows, x64)
  OpenVR/openvr_api.cs                 (vendored Valve C# bindings, pinned version)
  SteamVrRuntimeProbe.cs               (is SteamVR running? no native load)
  SteamVrSession.cs                    (VR_Init / event pump / VR_Shutdown, own thread)
  SteamVrManifestRegistrar.cs          (.vrmanifest write + register + auto-launch)
  OverlayRenderer.cs                   (phase 2: D3D11 texture upload)
IterVC.Desktop
  Services/SteamVrCoordinator.cs       (glue: session ↔ view models ↔ profiles)
  ViewModels/SteamVrSettingsViewModel.cs
  Views/Vr/VrPanelView.axaml           (phase 2: VR-first layout)
ThirdParty/OpenVR/LICENSE + README     (notice, like ThirdParty/RNNoise)
```

`ISteamVrSession` (sketch, to be agreed):

```csharp
public interface ISteamVrSession : IAsyncDisposable
{
    bool IsRuntimeRunning { get; }
    event EventHandler<bool>? RuntimeRunningChanged;       // SteamVR started / stopped
    event EventHandler<bool>? DashboardVisibilityChanged;   // phase 2
}
```

Keeping the interface in Core lets `SteamVrCoordinator` be unit-tested with a fake, just like the existing audio services.

### 4.2 Detecting a SteamVR session without starting it

- Poll `Process.GetProcessesByName("vrserver")` every ~3–5 s while the feature is enabled. Cheap, needs no native code, never starts SteamVR, works whether IterVC started first or second.
- Only after `vrserver` is seen: load `openvr_api.dll` lazily and `VR_Init` (Background first if it permits overlays, Overlay otherwise; see verify note). Retry with backoff while `vrserver` is still starting.
- On `VREvent_Quit` or `vrserver` disappearing: `VR_Shutdown`, raise `RuntimeRunningChanged(false)`, go back to polling.
- Run the OpenVR event pump on a dedicated background thread (OpenVR calls are not UI-thread bound); marshal to the UI thread with `Dispatcher.UIThread.Post` exactly like `globalHotkey.Pressed` does today.
- When the feature is disabled: no polling, no DLL load. This keeps non-VR users at zero cost and avoids any Windows 10 regressions.

### 4.3 Launch with SteamVR (manifest + single instance)

- Settings toggle "Start IterVC with SteamVR". On enable (and while SteamVR is running, since `IVRApplications` needs an initialized session): write `%APPDATA%\IterVC\SteamVR\itervc.vrmanifest` with `binary_path_windows = Environment.ProcessPath` and `arguments = "--steamvr"`, call `AddApplicationManifest(path, false)` then `SetApplicationAutoLaunch("itervc.desktop", true)`.
  - If SteamVR is not running when the user enables it, store the intent and register on the next detected session.
  - On every session start, compare the manifest path with `Environment.ProcessPath` and re-register if the portable exe moved (same idea as `WindowsStartupRegistrationService.ExpectedCommand`).
  - On disable: `SetApplicationAutoLaunch(false)` and `RemoveApplicationManifest`. Never touch other SteamVR settings.
- `AppLaunchOptions` gains `IsSteamVrLaunch` (`--steamvr`). Like `--windows-startup`, a SteamVR launch must not pop the desktop window in front of a headset user.
- Single instance: when IterVC is already running (e.g. it started with Windows), the SteamVR-launched second process must not send `OpenMainWindow`. Add a second pipe message (e.g. `SteamVrSessionStarted`) so the primary reacts without showing its window. This changes only internal types. Note that detection via polling (4.2) makes this message an optimization, not a requirement.

### 4.4 Rendering the VR panel (phase 2)

The hard part. Options evaluated:

| Option | How | Pros | Cons | Verdict |
| --- | --- | --- | --- | --- |
| A. Avalonia offscreen | A dedicated `VrPanelView` bound to the existing view models, measured/arranged at a fixed size (e.g. 1024×640) and rendered with `RenderTargetBitmap`; BGRA buffer uploaded to a D3D11 texture | Reuses XAML, styles, bindings, localization | Detached trees do not get application styles/resources unless hosted under a root **(verify)**; popups (ComboBox, ToolTip, Flyout) are separate top-levels and will not render; no input pipeline, so a small input adapter is needed | **Recommended**, subject to spike |
| B. Capture the real window | Windows.Graphics.Capture of `MainWindow` | Zero UI work | Hidden/minimized-to-tray windows are not captured; desktop layout unusable in VR; input must be injected into a real HWND | Rejected |
| C. Draw with SkiaSharp directly | Immediate-mode drawing of a few big controls, own hit testing | Full control, no Avalonia quirks, tiny cost | Duplicates styling; every widget hand-built | **Fallback** if A fails |
| D. Mirror whole UI | A or B applied to the full window | Feature parity | Worst ergonomics, all the problems of A and B | Rejected |

Option A details:

- **Layout rules for VR:** no popups (replace ComboBox with a scrollable list or chips), no TextBox, no tooltips, no hover-only affordances, hit targets ≥ 56 px at the panel's native resolution, high contrast, large text (≥ 18 px), ~6 primary actions max on the first screen.
- **Content (first iteration):** routing on/off pill; microphone mute; applications mute; VR profile list (tap to apply, shows the partial-apply warning); captured applications with mute toggles (scrollable); compact level meters; OSC "now playing" line and OSC on/off. Settings stay on the desktop.
- **Input adapter:** convert OpenVR mouse events (flip Y, scale to panel pixels) into hit tests via `InputHitTest`, then drive a small set of supported controls (Button/ToggleButton commands, ToggleSwitch, Slider drag, ListBox selection, scroll). Keep it a closed set; unsupported controls are simply not used in `VrPanelView`. **(verify)** whether Avalonia 11.1's `RawPointerEventArgs` can be fed into an offscreen root instead, which would give real pointer semantics for free.
- **Frame pacing:** render only while the dashboard/overlay is visible; 20–30 Hz while meters animate, on-demand otherwise; skip the upload when the bitmap is unchanged. Never block the OpenVR thread on the UI thread (double-buffer the BGRA frame). Budget: well under 1 ms of GPU work per upload; VR compositor time is the user's game frame budget.
- **D3D11:** create a minimal device (`Vortice.Direct3D11`, MIT, or raw COM interop), one dynamic `B8G8R8A8_UNORM` texture, `UpdateSubresource`, `SetOverlayTexture`. Keep `SetOverlayRaw` only for the spike.

### 4.5 Controller bindings (phase 3)

Global hotkeys (`GlobalHotkeyService`) are useless with a headset on. SteamVR Input (`IVRInput`) lets overlay apps declare actions in an action manifest with default bindings that users can rebind in SteamVR. Candidate actions mirror `HotkeyAction`: toggle microphone, toggle routing, toggle applications mute. Dispatch through the same code path as `globalHotkey.Pressed`, including the `hotkeyActionGate` serialization in `App.axaml.cs`. Optional haptic pulse to confirm.

## 5. Profiles applied on SteamVR sessions

Fully optional, fully driven by the existing profile system.

### 5.1 Settings

Additive, nullable `AppSettings` fields (same "optional property, no schema bump" approach the profiles commit uses):

| Field | Type | Default | Meaning |
| --- | --- | --- | --- |
| `SteamVrIntegrationEnabled` | bool | false | Master switch: detection, overlay, automation |
| `StartWithSteamVr` | bool | false | Manifest registered + auto-launch |
| `SteamVrProfileId` | string? | null | Profile to apply when a session starts; null = do nothing |
| `RestoreAfterSteamVr` | bool | true | Restore the pre-session selection when the session ends |
| `SteamVrPreviousSelection` | `{ OutputDeviceId, VbCableDeviceId, MicrophoneDeviceId, ActiveDeviceProfileId }`? | null | Snapshot taken at session start, persisted so a crash or reboot mid-session can still restore |

UI: in the profiles area of the Devices tab (next to the selector from `a47cd04`) or a new "SteamVR" settings section: a "Use with SteamVR" picker listing the profiles plus "Don't change devices", and a "Restore previous devices when SteamVR closes" checkbox. All strings localized.

### 5.2 Session start

1. Session detected and `SteamVrProfileId` resolves to an existing profile; otherwise do nothing (and if the id points to a deleted profile, clear it and show a status message).
2. Snapshot the current three selections + `ActiveDeviceProfileId` into `SteamVrPreviousSelection` and persist it.
3. **Wait for devices:** if any profile device id is missing from the current lists, subscribe to `IDeviceService.DevicesChanged` and retry until all are present or a timeout (~20 s) expires. Then apply. On timeout apply what is available and surface the existing `AppliedPartially` message (desktop status + VR panel).
4. Apply by reusing `DeviceProfilesViewModel`: expose an internal `ApplyAsync(AudioDeviceProfile, ...)` instead of setting `SelectedProfile` from outside, so the coordinator can await completion. (The existing private method already does the right thing; it just needs to be callable and awaitable.)
5. If the selection already matches the profile (`DeviceProfileRules.Matches`), skip the apply to avoid needless router retargets.

### 5.3 Session end

Restore only when `RestoreAfterSteamVr` is on **and** the current selection still matches the SteamVR profile. If the user changed devices manually during the session, their choice wins and the snapshot is discarded. Restore through the same awaitable apply, also with the device wait (the desktop headset may be what just disconnected). Clear the snapshot afterwards.

If IterVC starts and finds a stale `SteamVrPreviousSelection` with no SteamVR running (crash, power loss), offer or perform the restore using the same rule.

### 5.4 Interactions and edge cases

- **SteamVR's own audio switching.** SteamVR can change the Windows default playback/recording device while it runs. IterVC uses explicit device ids, so it is not affected, but users may expect the two to agree. The SteamVR profile is the IterVC-side equivalent; mention SteamVR's setting in the docs.
- **Routing state.** Applying a profile retargets the router and microphone through the existing paths; routing on/off is not changed. A short audio gap during the switch is expected, the same as a manual change.
- **Profiles from both triggers.** A user picking a profile in the VR panel during a session should count as a manual change for the restore rule (or update the snapshot, to be decided). Recommend: treat it as manual, which keeps the rule simple.
- **Concurrency.** Session events, `DevicesChanged` refreshes and user clicks can overlap. Serialize coordinator actions on the UI thread with a gate like `hotkeyActionGate`, and cancel a pending "wait for devices" when the session ends.
- **Multiple headsets / changing endpoints.** Device ids are stable per endpoint, so one profile per headset works; only one SteamVR profile is supported in this proposal. Per-HMD profiles (match on `Prop_ModelNumber_String`) are a possible follow-up, not needed now.

## 6. Packaging, licensing and size

- Ship `openvr_api.dll` (x64) and the C# bindings from a tagged OpenVR SDK release, with the BSD-3 notice in `ThirdParty/OpenVR` and a mention in the third-party section of the README. Include it in the single-file bundle like RNNoise, but load it only when the feature is enabled.
- Size: `openvr_api.dll` is under 1 MB; a D3D11 binding adds a few hundred KB **(verify exact numbers at the pinned version)**.
- No Steam store listing, Steamworks SDK or Steam account integration is needed for a `.vrmanifest` overlay.
- Antivirus/SmartScreen: no new behavior beyond writing a manifest under `%APPDATA%`.

## 7. Risks

| Risk | Impact | Mitigation |
| --- | --- | --- |
| Game not running on SteamVR (Oculus runtime, VDXR) | Overlay invisible, profile still applies (detection is process-based) | Document; process-based detection keeps phase 1 useful |
| Headset devices appear late | Partial profile apply | Device wait with timeout (5.2) |
| Avalonia offscreen limitations (styles, popups, input) | Phase 2 delay | Spike first; SkiaSharp fallback; no popups by design |
| OpenVR init or event pump bug | Crash in a process that routes the user's voice | Dedicated thread, all OpenVR calls wrapped, failures disable the feature for the session and log; audio never depends on VR state |
| SteamVR kills IterVC on quit | User loses desktop routing after VR | Verify quit semantics; acknowledge and detach cleanly |
| Portable exe moved | Auto-launch silently broken | Re-register on each session; show stale-path status like startup registration |
| Performance in VR | Game frame drops | Render only when visible, capped rate, dirty check |
| Windows 10 compatibility | — | OpenVR and D3D11 are available on Windows 10; nothing in the plan needs Windows 11 APIs |

## 8. Testing

- **Unit tests (new, no existing tests changed):** `SteamVrCoordinator` against a fake `ISteamVrSession` and fake device lists: apply on start, skip when matching, wait-then-apply when devices appear late, timeout partial apply, restore only when unchanged, deleted profile handling, stale snapshot on startup, cancellation when the session ends mid-wait. Manifest content/path-change detection as pure functions. Input-coordinate mapping (GL flip, scaling).
- **Manual matrix:** SteamVR not installed; installed but not running; IterVC first then SteamVR; SteamVR launches IterVC; IterVC already running when SteamVR launches it; SteamVR quit from the dashboard and from the desktop; feature toggled off mid-session; Index, Quest via Steam Link/Air Link, Virtual Desktop (SteamVR and VDXR); window hidden to tray during the whole session; language switch while the overlay is open.

## 9. Suggested delivery plan

| Step | Content | Exit criteria |
| --- | --- | --- |
| 0. Spike (throwaway branch) | Vendored OpenVR; init without starting SteamVR; dashboard overlay with `SetOverlayRaw` of an Avalonia-rendered `VrPanelView`; mouse events → button click; quit behavior | All **(verify)** items answered; go/no-go for option A |
| 1. Session + profiles | `IterVC.SteamVR` probe/session, manifest registrar, `--steamvr`, pipe message, settings + UI, coordinator with tests, docs page (EN/ES) | Profile applies on real hardware with late devices; no change when disabled |
| 2. Dashboard panel | `VrPanelView`, input adapter, D3D11 upload, visibility-driven rendering | Usable with Index/Quest controllers; no measurable frame-time impact |
| 3. Extras | SteamVR Input actions, haptics, optional wrist overlay | Bindings rebindable in SteamVR |

Each step lands as its own PR from `master` following AGENTS.md. Step 1 depends on the device-profiles branch being merged first.

## 10. Decisions needed from the maintainer

1. Approve adding `ISteamVrSession` (or equivalent) to `IterVC.Core` and a new `IterVC.SteamVR` project.
2. Approve the dependency on OpenVR (and a D3D11 binding such as Vortice) with their licenses.
3. Confirm phase 1 scope: is automatic profile switching + launch-with-SteamVR enough to ship before any in-VR UI?
4. Restore rule when the user picks a profile from the VR panel mid-session (treat as manual change, recommended).
5. Whether the feature is visible to all users or behind an "experimental" label for the first release.
