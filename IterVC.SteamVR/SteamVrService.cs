#nullable enable
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using IterVC.Core.Interfaces;
using IterVC.Core.SteamVr;
using Microsoft.Extensions.Logging;
using Valve.VR;

namespace IterVC.SteamVR;

/// <summary>
/// OpenVR implementation of <see cref="ISteamVrService"/>. All OpenVR and Direct3D calls run on one
/// dedicated background thread. While the integration is off the thread sleeps without polling and
/// <c>openvr_api.dll</c> is never loaded.
/// </summary>
public sealed class SteamVrService : ISteamVrService
{
    private const string ServerProcessName = "vrserver";
    private static readonly TimeSpan WaitingPollInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ServerCheckInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FailedConnectBackoff = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PointerActivityHold = TimeSpan.FromMilliseconds(600);
    private const int VisibleLoopMilliseconds = 15;
    private const int HiddenLoopMilliseconds = 50;

    private readonly SteamVrHostPaths _paths;
    private readonly ILogger<SteamVrService> _logger;
    private readonly Func<int?> _findServerProcessId;
    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly SteamVrReconnectGate _reconnectGate = new();
    private readonly uint _eventSize = (uint)Marshal.SizeOf<VREvent_t>();

    private SteamVrServiceConfiguration _desired = SteamVrServiceConfiguration.Off;
    private Thread? _thread;
    private bool _disposed;
    private int _state = (int)SteamVrConnectionState.Disabled;
    private int _hapticRequested;
    private int _dragRequest; // 0 none, 1 begin, 2 end

    // Session state, confined to the worker thread.
    private bool _connected;
    private bool _runtimeUnavailable;
    private int? _serverProcessId;
    private Process? _serverProcess;
    private DateTime _nextConnectAttemptUtc = DateTime.MinValue;
    private DateTime _nextServerCheckUtc = DateTime.MinValue;
    private SteamVrServiceConfiguration? _applied;
    private bool _inputReady;
    private bool _inputFailed;
    private ulong _actionSet;
    private ulong _toggleMicrophoneAction;
    private ulong _toggleRoutingAction;
    private ulong _toggleApplicationsMuteAction;
    private ulong _hapticAction;
    private readonly VRActiveActionSet_t[] _activeActionSets = new VRActiveActionSet_t[1];

    // Wrist menu state, confined to the worker thread.
    private uint _wristDevice = OpenVR.k_unTrackedDeviceIndexInvalid;
    private SteamVrHand _wristHand = SteamVrHand.Left;
    // Placement of the collapsed menu; wider frames shift it so the drag handle edge stays put.
    private float[] _wristLocalTransform = WristMenuGeometry.LocalTransform(SteamVrHand.Left);
    private int _wristFrameWidth;
    private int _wristFrameHeight;
    private int _wristCollapsedWidth = 432;
    private readonly WristMenuVisibility _wristVisibility = new();
    private DateTime _wristPointerActiveUntilUtc = DateTime.MinValue;
    private readonly TrackedDevicePose_t[] _poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
    private bool _dragging;
    private bool _wristInteractive;
    // Extra room around the menu for aiming at it. Small on purpose: while the laser is captured,
    // SteamVR keeps the controller (thumbstick included) from the game.
    private const float PointingMargin = 0.015f;
    private const float InteractivePointingMargin = 0.04f;
    private uint _dragPointerDevice = OpenVR.k_unTrackedDeviceIndexInvalid;
    private float[] _dragPointerStart = [];
    private float[] _dragMenuStart = [];
    private float[] _dragMenuNow = [];
    private DateTime _dragStartedUtc;
    private static readonly TimeSpan DragMinimumDuration = TimeSpan.FromMilliseconds(150);
    private const int TriggerButton = (int)EVRButtonId.k_EButton_SteamVR_Trigger;

    private readonly PanelSurface _wrist = new();

    public SteamVrService(SteamVrHostPaths paths, ILogger<SteamVrService> logger)
        : this(paths, logger, FindServerProcessId)
    {
    }

    internal SteamVrService(SteamVrHostPaths paths, ILogger<SteamVrService> logger, Func<int?> findServerProcessId)
    {
        _paths = paths;
        _logger = logger;
        _findServerProcessId = findServerProcessId;
    }

    public SteamVrConnectionState State => (SteamVrConnectionState)Volatile.Read(ref _state);

    public event EventHandler<SteamVrConnectionState>? StateChanged;
    public event EventHandler<bool>? PanelVisibilityChanged;
    public event EventHandler<SteamVrPointerEvent>? PointerInput;
    public event EventHandler<SteamVrAction>? ActionTriggered;
    public event EventHandler<bool>? ManifestRegistrationChanged;
    public event EventHandler<IReadOnlyList<float>>? PanelPlacementChanged;

    public void Configure(SteamVrServiceConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (configuration.Monitor && !_desired.Monitor)
                _runtimeUnavailable = false; // Turning the integration back on retries a failed runtime load.
            _desired = configuration;
            if (configuration.Monitor && _thread is null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "IterVC SteamVR" };
                _thread.Start();
            }
        }

        Wake();
    }

    public void SubmitPanelFrame(ReadOnlySpan<byte> bgraPixels, int width, int height)
    {
        var length = width * height * 4;
        if (width <= 0 || height <= 0 || bgraPixels.Length < length) return;
        lock (_gate)
        {
            if (_disposed) return;
            _wrist.Queue(bgraPixels[..length], width, height);
        }

        Wake();
    }

    public void BeginPanelDrag()
    {
        Interlocked.Exchange(ref _dragRequest, 1);
        Wake();
    }

    public void EndPanelDrag()
    {
        Interlocked.CompareExchange(ref _dragRequest, 2, 0);
        Wake();
    }

    public void PulseHaptics()
    {
        Interlocked.Exchange(ref _hapticRequested, 1);
        Wake();
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            thread = _thread;
        }

        Wake();
        if (thread is not null && !thread.Join(TimeSpan.FromSeconds(3)))
        {
            // Leave the event alive: the worker may still touch it while finishing its last call.
            _logger.LogWarning("The SteamVR worker did not stop within the timeout");
            return;
        }

        _wake.Dispose();
    }

    private void Wake()
    {
        try { _wake.Set(); }
        catch (ObjectDisposedException) { }
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                SteamVrServiceConfiguration configuration;
                bool runtimeUnavailable;
                lock (_gate)
                {
                    if (_disposed) break;
                    configuration = _desired;
                    runtimeUnavailable = _runtimeUnavailable;
                }

                try
                {
                    RunIteration(configuration, runtimeUnavailable);
                }
                catch (Exception exception)
                {
                    // A failing SteamVR call must never take down the process that routes audio.
                    _logger.LogError(exception, "SteamVR integration error; disconnecting");
                    Disconnect();
                    _nextConnectAttemptUtc = DateTime.UtcNow + FailedConnectBackoff;
                    _wake.WaitOne(WaitingPollInterval);
                }
            }
        }
        finally
        {
            Disconnect();
            SetState(SteamVrConnectionState.Disabled);
        }
    }

    private void RunIteration(SteamVrServiceConfiguration configuration, bool runtimeUnavailable)
    {
        if (!configuration.Monitor)
        {
            Disconnect();
            SetState(SteamVrConnectionState.Disabled);
            _wake.WaitOne();
            return;
        }

        if (runtimeUnavailable)
        {
            Disconnect();
            SetState(SteamVrConnectionState.Unavailable);
            _wake.WaitOne();
            return;
        }

        if (!_connected)
        {
            SetState(SteamVrConnectionState.WaitingForSteamVr);
            var serverProcessId = _findServerProcessId();
            if (_reconnectGate.CanConnect(serverProcessId) && DateTime.UtcNow >= _nextConnectAttemptUtc
                && !TryConnect(serverProcessId))
                _nextConnectAttemptUtc = DateTime.UtcNow + FailedConnectBackoff;

            if (!_connected)
            {
                _wake.WaitOne(WaitingPollInterval);
                return;
            }
        }

        if (DateTime.UtcNow >= _nextServerCheckUtc)
        {
            _nextServerCheckUtc = DateTime.UtcNow + ServerCheckInterval;
            if (!IsServerAlive())
            {
                _logger.LogInformation("SteamVR server stopped; disconnecting");
                Disconnect();
                return;
            }
        }

        ApplySessionConfiguration(configuration);
        if (!PumpEvents()) return;
        UpdateWristMenu();
        PollActions(configuration);
        PlayRequestedHaptics(configuration);
        UploadPendingFrame(_wrist);
        _wake.WaitOne(_wrist.IsVisible ? VisibleLoopMilliseconds : HiddenLoopMilliseconds);
    }

    private bool TryConnect(int? serverProcessId)
    {
        try
        {
            // A background application never starts SteamVR: use it to confirm the server is alive.
            var error = EVRInitError.None;
            OpenVR.Init(ref error, EVRApplicationType.VRApplication_Background);
            if (error != EVRInitError.None)
            {
                _logger.LogDebug("SteamVR is not ready yet: {Error}", error);
                return false;
            }

            OpenVR.Shutdown();

            // Overlays and SteamVR Input need the overlay application type.
            error = EVRInitError.None;
            OpenVR.Init(ref error, EVRApplicationType.VRApplication_Overlay);
            if (error != EVRInitError.None)
            {
                _logger.LogWarning("Could not connect to SteamVR as an overlay application: {Error}", error);
                return false;
            }

            _connected = true;
            _serverProcessId = serverProcessId;
            _serverProcess = OpenServerProcess(serverProcessId);
            _applied = null;
            _nextServerCheckUtc = DateTime.UtcNow + ServerCheckInterval;
            _logger.LogInformation("Connected to SteamVR");
            SetState(SteamVrConnectionState.Connected);
            return true;
        }
        catch (Exception exception) when (exception is DllNotFoundException or BadImageFormatException
                                              or EntryPointNotFoundException)
        {
            _logger.LogWarning(exception, "The OpenVR runtime library could not be loaded");
            lock (_gate) _runtimeUnavailable = true;
            return false;
        }
    }

    private void ApplySessionConfiguration(SteamVrServiceConfiguration configuration)
    {
        var previous = _applied;
        if (previous == configuration) return;

        if (previous is null || previous.KeepManifestRegistered != configuration.KeepManifestRegistered
                             || previous.AutoLaunch != configuration.AutoLaunch)
        {
            if (configuration.KeepManifestRegistered) RegisterApplication(configuration.AutoLaunch);
            else UnregisterApplication();
        }

        if (configuration.WristMenu && _wrist.Handle == 0) CreateWristOverlay(configuration);
        else if (!configuration.WristMenu && _wrist.Handle != 0) DestroyOverlay(_wrist);
        if (_wrist.Handle != 0) ApplyWristConfiguration(configuration, previous);

        if (configuration.ControllerActions && !_inputReady && !_inputFailed) InitializeInput();
        _applied = configuration;
    }

    private void RegisterApplication(bool autoLaunch)
    {
        var manifestPath = SteamVrManifestWriter.ManifestPath(_paths.DataDirectory);
        var previousContent = File.Exists(manifestPath) ? File.ReadAllText(manifestPath) : null;
        SteamVrManifestWriter.WriteAll(_paths.DataDirectory, _paths.ExecutablePath);
        var applications = OpenVR.Applications;

        // SteamVR caches manifests: remove and add again when the executable moved or the content changed.
        if (previousContent is not null && previousContent != File.ReadAllText(manifestPath))
            applications.RemoveApplicationManifest(manifestPath);

        var error = applications.AddApplicationManifest(manifestPath, false);
        if (error != EVRApplicationError.None)
        {
            _logger.LogWarning("SteamVR rejected the IterVC manifest: {Error}", error);
            return;
        }

        var identifyError = applications.IdentifyApplication((uint)Environment.ProcessId, SteamVrIdentity.AppKey);
        if (identifyError != EVRApplicationError.None)
            _logger.LogDebug("SteamVR could not identify the IterVC process: {Error}", identifyError);

        var autoLaunchError = applications.SetApplicationAutoLaunch(SteamVrIdentity.AppKey, autoLaunch);
        if (autoLaunchError != EVRApplicationError.None)
            _logger.LogWarning("Could not change the SteamVR auto-launch flag: {Error}", autoLaunchError);

        _logger.LogInformation("IterVC manifest registered in SteamVR (auto-launch: {AutoLaunch})", autoLaunch);
        Raise(ManifestRegistrationChanged, true);
    }

    private void UnregisterApplication()
    {
        var applications = OpenVR.Applications;
        if (applications.IsApplicationInstalled(SteamVrIdentity.AppKey))
            applications.SetApplicationAutoLaunch(SteamVrIdentity.AppKey, false);
        var error = applications.RemoveApplicationManifest(SteamVrManifestWriter.ManifestPath(_paths.DataDirectory));
        _logger.LogInformation("IterVC manifest removed from SteamVR ({Result})", error);
        Raise(ManifestRegistrationChanged, false);
    }

    private void CreateWristOverlay(SteamVrServiceConfiguration configuration)
    {
        var overlay = OpenVR.Overlay;
        ulong handle = 0;
        var error = overlay.CreateOverlay(SteamVrIdentity.WristOverlayKey, SteamVrIdentity.OverlayName, ref handle);
        if (error != EVROverlayError.None)
        {
            _logger.LogWarning("Could not create the SteamVR wrist menu: {Error}", error);
            return;
        }

        _wrist.Handle = handle;
        _wristCollapsedWidth = configuration.PanelWidth;
        _wristFrameWidth = configuration.PanelWidth;
        _wristFrameHeight = configuration.PanelHeight;
        overlay.SetOverlayWidthInMeters(handle, WristMenuGeometry.MetersPerPixel * _wristFrameWidth);
        overlay.SetOverlayInputMethod(handle, VROverlayInputMethod.Mouse);
        // Laser input is only enabled while the other hand aims at the menu (see UpdateInteractivity),
        // because an interactive overlay takes the controllers away from the game.
        _wristInteractive = false;
        overlay.SetOverlayFlag(handle, VROverlayFlags.MakeOverlaysInteractiveIfVisible, false);
        // Thumbstick or touchpad scrolling over the menu (the application list).
        overlay.SetOverlayFlag(handle, VROverlayFlags.SendVRSmoothScrollEvents, true);
        SetMouseScale(handle, configuration.PanelWidth, configuration.PanelHeight);
        overlay.HideOverlay(handle);
        _wristDevice = OpenVR.k_unTrackedDeviceIndexInvalid;
        _wristVisibility.Reset();
        _logger.LogInformation("SteamVR wrist menu created");
    }

    private void ApplyWristConfiguration(SteamVrServiceConfiguration configuration, SteamVrServiceConfiguration? previous)
    {
        if (previous is not null && previous.WristMenu && previous.WristMenuHand == configuration.WristMenuHand
            && previous.PanelWidth == configuration.PanelWidth
            && previous.PanelHeight == configuration.PanelHeight
            && SamePlacement(previous.WristMenuPlacement, configuration.WristMenuPlacement))
            return;

        _wristHand = configuration.WristMenuHand;
        _wristLocalTransform = WristMenuGeometry.IsValidPlacement(configuration.WristMenuPlacement)
            ? configuration.WristMenuPlacement!.ToArray()
            : WristMenuGeometry.LocalTransform(_wristHand);
        _wristDevice = OpenVR.k_unTrackedDeviceIndexInvalid; // Re-attach on the next update.
        _wristCollapsedWidth = configuration.PanelWidth;
        SetMouseScale(_wrist.Handle, _wristFrameWidth, _wristFrameHeight);
    }

    /// <summary>Menu transform relative to its controller, including the shift for a widened panel.</summary>
    private float[] EffectiveWristTransform() => WristMenuGeometry.Multiply(_wristLocalTransform,
        WristMenuGeometry.TranslationX(WristMenuGeometry.AnchorOffset(_wristFrameWidth, _wristCollapsedWidth)));

    /// <summary>
    /// The menu grows and shrinks with its content: keep the same pixel scale, match the laser mapping to
    /// the new size and re-attach it so the drag handle edge does not move.
    /// </summary>
    private void ApplyWristFrameSize(int width, int height)
    {
        if (width == _wristFrameWidth && height == _wristFrameHeight) return;
        _wristFrameWidth = width;
        _wristFrameHeight = height;
        OpenVR.Overlay.SetOverlayWidthInMeters(_wrist.Handle, WristMenuGeometry.MetersPerPixel * width);
        SetMouseScale(_wrist.Handle, width, height);
        if (!_dragging) _wristDevice = OpenVR.k_unTrackedDeviceIndexInvalid; // Re-attach with the new offset.
    }

    private static bool SamePlacement(IReadOnlyList<float>? a, IReadOnlyList<float>? b) =>
        a is null ? b is null : b is not null && a.SequenceEqual(b);

    private static void SetMouseScale(ulong handle, int width, int height)
    {
        var scale = new HmdVector2_t { v0 = width, v1 = height };
        OpenVR.Overlay.SetOverlayMouseScale(handle, ref scale);
    }

    private void DestroyOverlay(PanelSurface surface)
    {
        if (surface.Handle != 0)
        {
            try { OpenVR.Overlay.DestroyOverlay(surface.Handle); }
            catch (Exception exception) { _logger.LogDebug(exception, "Could not destroy the wrist menu"); }
        }

        surface.Handle = 0;
        _dragging = false;
        _wristDevice = OpenVR.k_unTrackedDeviceIndexInvalid;
        _wristVisibility.Reset();
        SetPanelVisible(surface, false);
    }

    private void InitializeInput()
    {
        SteamVrManifestWriter.WriteAll(_paths.DataDirectory, _paths.ExecutablePath);
        var input = OpenVR.Input;
        var error = input.SetActionManifestPath(SteamVrManifestWriter.ActionManifestPath(_paths.DataDirectory));
        if (error != EVRInputError.None)
        {
            _inputFailed = true;
            _logger.LogWarning("SteamVR Input rejected the IterVC action manifest: {Error}", error);
            return;
        }

        input.GetActionSetHandle(SteamVrIdentity.ActionSet, ref _actionSet);
        input.GetActionHandle(SteamVrIdentity.ToggleMicrophoneAction, ref _toggleMicrophoneAction);
        input.GetActionHandle(SteamVrIdentity.ToggleRoutingAction, ref _toggleRoutingAction);
        input.GetActionHandle(SteamVrIdentity.ToggleApplicationsMuteAction, ref _toggleApplicationsMuteAction);
        input.GetActionHandle(SteamVrIdentity.HapticAction, ref _hapticAction);
        _activeActionSets[0] = new VRActiveActionSet_t { ulActionSet = _actionSet };
        _inputReady = true;
        _logger.LogInformation("SteamVR controller actions ready");
    }

    /// <summary>Processes pending events. Returns false when SteamVR asked IterVC to quit.</summary>
    private bool PumpEvents()
    {
        var vrEvent = new VREvent_t();
        var system = OpenVR.System;
        while (system.PollNextEvent(ref vrEvent, _eventSize))
        {
            if ((EVREventType)vrEvent.eventType != EVREventType.VREvent_Quit) continue;

            // IterVC keeps routing audio after SteamVR closes: release OpenVR only, never exit the app.
            _logger.LogInformation("SteamVR is shutting down; releasing the session");
            system.AcknowledgeQuit_Exiting();
            _reconnectGate.MarkQuit(_serverProcessId);
            Disconnect();
            return false;
        }

        if (_wrist.Handle != 0)
            PumpOverlayEvents(_wrist, _wristFrameWidth, _wristFrameHeight);

        return true;
    }

    private void PumpOverlayEvents(PanelSurface surface, int width, int height)
    {
        var vrEvent = new VREvent_t();
        var overlay = OpenVR.Overlay;
        while (overlay.PollNextOverlayEvent(surface.Handle, ref vrEvent, _eventSize))
        {
            var mouse = vrEvent.data.mouse;
            SteamVrPointerEvent? pointer = (EVREventType)vrEvent.eventType switch
            {
                EVREventType.VREvent_MouseMove =>
                    SteamVrPointerMapping.Create(SteamVrPointerKind.Move, mouse.x, mouse.y, width, height),
                EVREventType.VREvent_MouseButtonDown when mouse.button == (uint)EVRMouseButton.Left =>
                    SteamVrPointerMapping.Create(SteamVrPointerKind.Down, mouse.x, mouse.y, width, height),
                EVREventType.VREvent_MouseButtonUp when mouse.button == (uint)EVRMouseButton.Left =>
                    SteamVrPointerMapping.Create(SteamVrPointerKind.Up, mouse.x, mouse.y, width, height),
                EVREventType.VREvent_MouseLeave =>
                    new SteamVrPointerEvent(SteamVrPointerKind.Leave, -1, -1),
                EVREventType.VREvent_ScrollSmooth or EVREventType.VREvent_ScrollDiscrete =>
                    new SteamVrPointerEvent(SteamVrPointerKind.Scroll, -1, -1, vrEvent.data.scroll.ydelta),
                _ => null
            };

            if (pointer is not { } value) continue;
            if (value.Kind != SteamVrPointerKind.Leave)
                _wristPointerActiveUntilUtc = DateTime.UtcNow + PointerActivityHold;
            Raise(PointerInput, value);
        }
    }

    /// <summary>Attaches the wrist menu to the chosen hand and shows it only while the user looks at it.</summary>
    private void UpdateWristMenu()
    {
        if (_wrist.Handle == 0) return;

        var system = OpenVR.System;
        var role = _wristHand == SteamVrHand.Left ? ETrackedControllerRole.LeftHand : ETrackedControllerRole.RightHand;
        var device = system.GetTrackedDeviceIndexForControllerRole(role);
        if (device == OpenVR.k_unTrackedDeviceIndexInvalid || device >= _poses.Length)
        {
            HideWristMenu();
            return;
        }

        var overlay = OpenVR.Overlay;
        if (device != _wristDevice)
        {
            var transform = ToHmdMatrix(EffectiveWristTransform());
            var attachError = overlay.SetOverlayTransformTrackedDeviceRelative(_wrist.Handle, device, ref transform);
            _wristDevice = device;
            _logger.LogDebug("Wrist menu attached to the {Hand} controller (device {Device}, {Result})",
                _wristHand, device, attachError);
        }

        system.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseStanding, 0f, _poses);
        var head = _poses[OpenVR.k_unTrackedDeviceIndex_Hmd];
        var controller = _poses[device];
        if (!head.bPoseIsValid || !controller.bPoseIsValid)
        {
            HideWristMenu();
            return;
        }

        var controllerMatrix = FromHmdMatrix(controller.mDeviceToAbsoluteTracking);
        if (UpdateDrag(system, overlay, device, controllerMatrix))
        {
            SetInteractive(overlay, true);
            return;
        }

        var headMatrix = FromHmdMatrix(head.mDeviceToAbsoluteTracking);
        var (menuPosition, menuNormal) = WristMenuGeometry.MenuPose(controllerMatrix, EffectiveWristTransform());
        var headPosition = WristMenuGeometry.TransformPoint(headMatrix, Vector3.Zero);
        var headForward = Vector3.Normalize(WristMenuGeometry.TransformDirection(headMatrix, -Vector3.UnitZ));
        var visible = _wristVisibility.Update(menuPosition, menuNormal, headPosition, headForward,
            DateTime.UtcNow < _wristPointerActiveUntilUtc);
        UpdateInteractivity(system, overlay, visible, controllerMatrix);

        if (visible == _wrist.IsVisible) return;
        var error = visible ? overlay.ShowOverlay(_wrist.Handle) : overlay.HideOverlay(_wrist.Handle);
        // Debug only: this happens every time the user glances at the wrist.
        var (facing, gaze, distance) = _wristVisibility.LastMeasurement;
        _logger.LogDebug(
            "Wrist menu {State} (facing {Facing:F0}°, gaze {Gaze:F0}°, distance {Distance:F2} m, {Result})",
            visible ? "shown" : "hidden", facing, gaze, distance, error);
        SetPanelVisible(_wrist, visible);
    }

    /// <summary>
    /// Moves the menu with the pointing hand while a drag is active. Returns true while dragging, so the
    /// visibility rules do not hide the menu mid-move.
    /// </summary>
    private bool UpdateDrag(CVRSystem system, CVROverlay overlay, uint wristDevice, float[] wristMatrix)
    {
        var request = Interlocked.Exchange(ref _dragRequest, 0);
        if (request == 1 && !_dragging && _wrist.IsVisible) StartDrag(system, wristDevice, wristMatrix);
        if (!_dragging) return false;

        var pointer = _dragPointerDevice < _poses.Length ? _poses[_dragPointerDevice] : default;
        var released = request == 2 || !pointer.bPoseIsValid || !IsTriggerHeld(system, _dragPointerDevice);
        if (released && DateTime.UtcNow - _dragStartedUtc >= DragMinimumDuration)
        {
            FinishDrag(overlay, wristDevice, wristMatrix);
            return false;
        }

        if (pointer.bPoseIsValid)
        {
            _dragMenuNow = WristMenuGeometry.DraggedMenuPose(
                FromHmdMatrix(pointer.mDeviceToAbsoluteTracking), _dragPointerStart, _dragMenuStart);
            var transform = ToHmdMatrix(_dragMenuNow);
            overlay.SetOverlayTransformAbsolute(_wrist.Handle, ETrackingUniverseOrigin.TrackingUniverseStanding,
                ref transform);
        }

        return true;
    }

    private void StartDrag(CVRSystem system, uint wristDevice, float[] wristMatrix)
    {
        // The menu is moved by the other hand: the one holding the laser pointer.
        var pointerRole = _wristHand == SteamVrHand.Left ? ETrackedControllerRole.RightHand : ETrackedControllerRole.LeftHand;
        var pointerDevice = system.GetTrackedDeviceIndexForControllerRole(pointerRole);
        if (pointerDevice == OpenVR.k_unTrackedDeviceIndexInvalid || pointerDevice >= _poses.Length
            || pointerDevice == wristDevice || !_poses[pointerDevice].bPoseIsValid)
            return;

        _dragging = true;
        _dragPointerDevice = pointerDevice;
        _dragStartedUtc = DateTime.UtcNow;
        _dragPointerStart = FromHmdMatrix(_poses[pointerDevice].mDeviceToAbsoluteTracking);
        _dragMenuStart = WristMenuGeometry.Multiply(wristMatrix, EffectiveWristTransform());
        _dragMenuNow = _dragMenuStart;
        _logger.LogInformation("Wrist menu drag started");
    }

    private void FinishDrag(CVROverlay overlay, uint wristDevice, float[] wristMatrix)
    {
        _dragging = false;
        // Store the collapsed placement: undo the shift of the current (maybe widened) panel.
        _wristLocalTransform = WristMenuGeometry.Multiply(WristMenuGeometry.RelativeTo(wristMatrix, _dragMenuNow),
            WristMenuGeometry.TranslationX(-WristMenuGeometry.AnchorOffset(_wristFrameWidth, _wristCollapsedWidth)));
        var transform = ToHmdMatrix(EffectiveWristTransform());
        overlay.SetOverlayTransformTrackedDeviceRelative(_wrist.Handle, wristDevice, ref transform);
        _logger.LogInformation("Wrist menu moved to a new spot on the {Hand} controller", _wristHand);
        Raise(PanelPlacementChanged, (IReadOnlyList<float>)_wristLocalTransform.ToArray());
    }

    private bool IsTriggerHeld(CVRSystem system, uint device)
    {
        var state = new VRControllerState_t();
        if (!system.GetControllerState(device, ref state, (uint)Marshal.SizeOf<VRControllerState_t>()))
            return true; // No legacy state: rely on the panel's button-up event instead.
        return (state.ulButtonPressed & (1UL << TriggerButton)) != 0;
    }

    /// <summary>
    /// Makes the menu take laser input only while the other hand aims at it (or is using it), so the game
    /// keeps the controllers the rest of the time, even while the menu is on screen.
    /// </summary>
    private void UpdateInteractivity(CVRSystem system, CVROverlay overlay, bool visible, float[] wristMatrix)
    {
        var interactive = false;
        if (visible)
        {
            if (DateTime.UtcNow < _wristPointerActiveUntilUtc)
            {
                interactive = true;
            }
            else
            {
                var pointerRole = _wristHand == SteamVrHand.Left
                    ? ETrackedControllerRole.RightHand
                    : ETrackedControllerRole.LeftHand;
                var pointer = system.GetTrackedDeviceIndexForControllerRole(pointerRole);
                if (pointer != OpenVR.k_unTrackedDeviceIndexInvalid && pointer < _poses.Length
                    && _poses[pointer].bPoseIsValid)
                {
                    interactive = WristMenuGeometry.IsPointedAt(
                        FromHmdMatrix(_poses[pointer].mDeviceToAbsoluteTracking),
                        WristMenuGeometry.Multiply(wristMatrix, EffectiveWristTransform()),
                        _wristInteractive ? InteractivePointingMargin : PointingMargin,
                        WristMenuGeometry.MetersPerPixel * _wristFrameWidth,
                        WristMenuGeometry.MetersPerPixel * _wristFrameHeight);
                }
            }
        }

        SetInteractive(overlay, interactive);
    }

    private void SetInteractive(CVROverlay overlay, bool interactive)
    {
        if (_wristInteractive == interactive || _wrist.Handle == 0) return;
        _wristInteractive = interactive;
        overlay.SetOverlayFlag(_wrist.Handle, VROverlayFlags.MakeOverlaysInteractiveIfVisible, interactive);
    }

    private void HideWristMenu()
    {
        if (_wrist.Handle != 0) SetInteractive(OpenVR.Overlay, false);
        if (_dragging)
        {
            // Abandon the move and re-attach the menu to the controller at its previous spot.
            _dragging = false;
            _wristDevice = OpenVR.k_unTrackedDeviceIndexInvalid;
        }

        _wristVisibility.Reset();
        if (!_wrist.IsVisible) return;
        OpenVR.Overlay.HideOverlay(_wrist.Handle);
        SetPanelVisible(_wrist, false);
    }

    private void PollActions(SteamVrServiceConfiguration configuration)
    {
        if (!_inputReady || !configuration.ControllerActions) return;
        var input = OpenVR.Input;
        if (input.UpdateActionState(_activeActionSets, (uint)Marshal.SizeOf<VRActiveActionSet_t>())
            != EVRInputError.None)
            return;

        RaiseIfPressed(input, _toggleMicrophoneAction, SteamVrAction.ToggleMicrophone);
        RaiseIfPressed(input, _toggleRoutingAction, SteamVrAction.ToggleRouting);
        RaiseIfPressed(input, _toggleApplicationsMuteAction, SteamVrAction.ToggleApplicationsMute);
    }

    private void RaiseIfPressed(CVRInput input, ulong action, SteamVrAction steamVrAction)
    {
        var data = new InputDigitalActionData_t();
        var error = input.GetDigitalActionData(action, ref data, (uint)Marshal.SizeOf<InputDigitalActionData_t>(),
            OpenVR.k_ulInvalidInputValueHandle);
        if (error == EVRInputError.None && data.bActive && data.bChanged && data.bState)
            Raise(ActionTriggered, steamVrAction);
    }

    private void PlayRequestedHaptics(SteamVrServiceConfiguration configuration)
    {
        if (Interlocked.Exchange(ref _hapticRequested, 0) == 0) return;
        if (!_inputReady || !configuration.ControllerActions) return;
        OpenVR.Input.TriggerHapticVibrationAction(_hapticAction, 0f, 0.06f, 160f, 0.5f,
            OpenVR.k_ulInvalidInputValueHandle);
    }

    private void UploadPendingFrame(PanelSurface surface)
    {
        if (surface.Handle == 0) return;

        int width, height;
        lock (_gate)
        {
            if (!surface.TakePending(out width, out height)) return;
        }

        ApplyWristFrameSize(width, height);
        var frame = surface.UploadFrame.AsSpan(0, width * height * 4);
        if (surface.Uploader is null && !surface.UploaderFailed)
        {
            // Use the GPU SteamVR renders on, so the texture is never copied between adapters on
            // machines with an integrated and a dedicated GPU.
            var adapterIndex = -1;
            OpenVR.System.GetDXGIOutputInfo(ref adapterIndex);
            surface.Uploader = D3D11TextureUploader.TryCreate(adapterIndex);
            if (surface.Uploader is not null)
                _logger.LogInformation("SteamVR wrist menu uploads on DXGI adapter {Adapter}", adapterIndex);
            if (surface.Uploader is null)
            {
                surface.UploaderFailed = true;
                _logger.LogInformation("Direct3D 11 is unavailable; the SteamVR wrist menu uses raw uploads");
            }
        }

        if (surface.Uploader is not null)
        {
            try
            {
                var texture = new Texture_t
                {
                    handle = surface.Uploader.Upload(frame, width, height),
                    eType = ETextureType.DirectX,
                    eColorSpace = EColorSpace.Auto
                };
                var error = OpenVR.Overlay.SetOverlayTexture(surface.Handle, ref texture);
                if (error != EVROverlayError.None && !surface.TextureErrorLogged)
                {
                    surface.TextureErrorLogged = true;
                    _logger.LogWarning("SteamVR rejected the wrist menu texture: {Error}", error);
                }
                return;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Direct3D 11 upload failed; switching to raw uploads");
                surface.Uploader.Dispose();
                surface.Uploader = null;
                surface.UploaderFailed = true;
            }
        }

        if (surface.RgbaFrame.Length < frame.Length) surface.RgbaFrame = new byte[frame.Length];
        PixelSwizzle.BgraToRgba(frame, surface.RgbaFrame);
        var handle = GCHandle.Alloc(surface.RgbaFrame, GCHandleType.Pinned);
        try
        {
            OpenVR.Overlay.SetOverlayRaw(surface.Handle, handle.AddrOfPinnedObject(), (uint)width, (uint)height, 4);
        }
        finally { handle.Free(); }
    }

    private void Disconnect()
    {
        if (!_connected) return;
        DestroyOverlay(_wrist);
        _wrist.ReleaseGraphics();
        _inputReady = false;
        _inputFailed = false;
        try { OpenVR.Shutdown(); }
        catch (Exception exception) { _logger.LogDebug(exception, "OpenVR shutdown failed"); }
        _connected = false;
        _applied = null;
        _serverProcessId = null;
        _serverProcess?.Dispose();
        _serverProcess = null;
        _logger.LogInformation("Disconnected from SteamVR");
    }

    private void SetPanelVisible(PanelSurface surface, bool visible)
    {
        if (surface.IsVisible == visible) return;
        surface.IsVisible = visible;
        Raise(PanelVisibilityChanged, visible);
    }

    private void SetState(SteamVrConnectionState state)
    {
        if (Interlocked.Exchange(ref _state, (int)state) == (int)state) return;
        Raise(StateChanged, state);
    }

    private void Raise<T>(EventHandler<T>? handler, T value)
    {
        if (handler is null) return;
        try { handler(this, value); }
        catch (Exception exception) { _logger.LogError(exception, "A SteamVR event handler failed"); }
    }

    private static HmdMatrix34_t ToHmdMatrix(float[] m) => new()
    {
        m0 = m[0], m1 = m[1], m2 = m[2], m3 = m[3],
        m4 = m[4], m5 = m[5], m6 = m[6], m7 = m[7],
        m8 = m[8], m9 = m[9], m10 = m[10], m11 = m[11]
    };

    private static float[] FromHmdMatrix(HmdMatrix34_t m) =>
        [m.m0, m.m1, m.m2, m.m3, m.m4, m.m5, m.m6, m.m7, m.m8, m.m9, m.m10, m.m11];

    /// <summary>
    /// Whether the SteamVR server IterVC connected to is still running. Watching that process is a cheap
    /// handle check; listing every process (several milliseconds) is only the fallback.
    /// </summary>
    private bool IsServerAlive()
    {
        if (_serverProcess is { } process)
        {
            try { return !process.HasExited; }
            catch (InvalidOperationException) { }
        }

        return _findServerProcessId() == _serverProcessId;
    }

    private static Process? OpenServerProcess(int? processId)
    {
        if (processId is not { } id) return null;
        try { return Process.GetProcessById(id); }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static int? FindServerProcessId()
    {
        var processes = Process.GetProcessesByName(ServerProcessName);
        try { return processes.Length == 0 ? null : processes[0].Id; }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    /// <summary>The wrist menu overlay plus its pending frame and graphics resources.</summary>
    private sealed class PanelSurface
    {
        private byte[] _pendingFrame = [];
        private int _pendingWidth;
        private int _pendingHeight;
        private bool _hasPendingFrame;

        public ulong Handle { get; set; }
        public bool IsVisible { get; set; }
        public byte[] UploadFrame { get; private set; } = [];
        public byte[] RgbaFrame { get; set; } = [];
        public D3D11TextureUploader? Uploader { get; set; }
        public bool UploaderFailed { get; set; }
        public bool TextureErrorLogged { get; set; }

        /// <summary>Stores the latest frame. Call under the service lock.</summary>
        public void Queue(ReadOnlySpan<byte> pixels, int width, int height)
        {
            if (_pendingFrame.Length != pixels.Length) _pendingFrame = new byte[pixels.Length];
            pixels.CopyTo(_pendingFrame);
            _pendingWidth = width;
            _pendingHeight = height;
            _hasPendingFrame = true;
        }

        /// <summary>Moves the pending frame to <see cref="UploadFrame"/>. Call under the service lock.</summary>
        public bool TakePending(out int width, out int height)
        {
            width = _pendingWidth;
            height = _pendingHeight;
            if (!_hasPendingFrame) return false;
            (UploadFrame, _pendingFrame) = (_pendingFrame, UploadFrame);
            _hasPendingFrame = false;
            return true;
        }

        public void ReleaseGraphics()
        {
            Uploader?.Dispose();
            Uploader = null;
            UploaderFailed = false;
            TextureErrorLogged = false;
        }
    }
}
