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
    private const string WristOverlayKey = "itervc.wrist";
    private static readonly TimeSpan WaitingPollInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ServerCheckInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FailedConnectBackoff = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PointerActivityHold = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan WristDiagnosticInterval = TimeSpan.FromSeconds(10);
    private const int VisibleLoopMilliseconds = 15;
    private const int HiddenLoopMilliseconds = 50;
    private const float DashboardWidthInMeters = 2.0f;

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

    // Session state, confined to the worker thread.
    private bool _connected;
    private bool _runtimeUnavailable;
    private int? _serverProcessId;
    private DateTime _nextConnectAttemptUtc = DateTime.MinValue;
    private DateTime _nextServerCheckUtc = DateTime.MinValue;
    private SteamVrServiceConfiguration? _applied;
    private ulong _dashboardThumbnail;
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
    private float[] _wristLocalTransform = WristMenuGeometry.LocalTransform(SteamVrHand.Left);
    private readonly WristMenuVisibility _wristVisibility = new();
    private DateTime _wristPointerActiveUntilUtc = DateTime.MinValue;
    private DateTime _nextWristDiagnosticUtc = DateTime.MinValue;
    private float _closestWristFacing = float.MaxValue;
    private (float Facing, float Gaze, float Distance) _closestWristMeasurement;
    private readonly TrackedDevicePose_t[] _poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];

    private readonly PanelSurface _dashboard = new(SteamVrPanel.Dashboard);
    private readonly PanelSurface _wrist = new(SteamVrPanel.Wrist);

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
    public event EventHandler<SteamVrPanelVisibility>? PanelVisibilityChanged;
    public event EventHandler<SteamVrPointerEvent>? PointerInput;
    public event EventHandler<SteamVrAction>? ActionTriggered;
    public event EventHandler<bool>? ManifestRegistrationChanged;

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

    public void SubmitPanelFrame(SteamVrPanel panel, ReadOnlySpan<byte> bgraPixels, int width, int height)
    {
        var length = width * height * 4;
        if (width <= 0 || height <= 0 || bgraPixels.Length < length) return;
        lock (_gate)
        {
            if (_disposed) return;
            Surface(panel).Queue(bgraPixels[..length], width, height);
        }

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

    private PanelSurface Surface(SteamVrPanel panel) => panel == SteamVrPanel.Wrist ? _wrist : _dashboard;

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
            if (_findServerProcessId() != _serverProcessId)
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
        UploadPendingFrame(_dashboard);
        UploadPendingFrame(_wrist);
        var anyVisible = _dashboard.IsVisible || _wrist.IsVisible;
        _wake.WaitOne(anyVisible ? VisibleLoopMilliseconds : HiddenLoopMilliseconds);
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

        if (configuration.DashboardPanel && _dashboard.Handle == 0) CreateDashboardOverlay(configuration);
        else if (!configuration.DashboardPanel && _dashboard.Handle != 0) DestroyOverlay(_dashboard);
        else if (_dashboard.Handle != 0 && previous is not null
                 && (previous.PanelWidth != configuration.PanelWidth || previous.PanelHeight != configuration.PanelHeight))
            SetMouseScale(_dashboard.Handle, configuration.PanelWidth, configuration.PanelHeight);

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

    private void CreateDashboardOverlay(SteamVrServiceConfiguration configuration)
    {
        var overlay = OpenVR.Overlay;
        ulong main = 0, thumbnail = 0;
        var error = overlay.CreateDashboardOverlay(SteamVrIdentity.DashboardOverlayKey,
            SteamVrIdentity.DashboardOverlayName, ref main, ref thumbnail);
        if (error != EVROverlayError.None)
        {
            _logger.LogWarning("Could not create the SteamVR dashboard panel: {Error}", error);
            return;
        }

        _dashboard.Handle = main;
        _dashboardThumbnail = thumbnail;
        overlay.SetOverlayWidthInMeters(main, DashboardWidthInMeters);
        overlay.SetOverlayInputMethod(main, VROverlayInputMethod.Mouse);
        overlay.SetOverlayFlag(main, VROverlayFlags.SendVRSmoothScrollEvents, true);
        SetMouseScale(main, configuration.PanelWidth, configuration.PanelHeight);
        if (_paths.ThumbnailPath is { } thumbnailPath && File.Exists(thumbnailPath))
            overlay.SetOverlayFromFile(_dashboardThumbnail, thumbnailPath);
        _logger.LogInformation("SteamVR dashboard panel created");
    }

    private void CreateWristOverlay(SteamVrServiceConfiguration configuration)
    {
        var overlay = OpenVR.Overlay;
        ulong handle = 0;
        var error = overlay.CreateOverlay(WristOverlayKey, SteamVrIdentity.DashboardOverlayName, ref handle);
        if (error != EVROverlayError.None)
        {
            _logger.LogWarning("Could not create the SteamVR wrist menu: {Error}", error);
            return;
        }

        _wrist.Handle = handle;
        overlay.SetOverlayWidthInMeters(handle, WristMenuGeometry.WidthInMeters);
        overlay.SetOverlayInputMethod(handle, VROverlayInputMethod.Mouse);
        // Lets the other hand's laser click the menu without opening the SteamVR dashboard.
        overlay.SetOverlayFlag(handle, VROverlayFlags.MakeOverlaysInteractiveIfVisible, true);
        SetMouseScale(handle, configuration.WristPanelWidth, configuration.WristPanelHeight);
        overlay.HideOverlay(handle);
        _wristDevice = OpenVR.k_unTrackedDeviceIndexInvalid;
        _wristVisibility.Reset();
        _logger.LogInformation("SteamVR wrist menu created");
    }

    private void ApplyWristConfiguration(SteamVrServiceConfiguration configuration, SteamVrServiceConfiguration? previous)
    {
        if (previous is not null && previous.WristMenu && previous.WristMenuHand == configuration.WristMenuHand
            && previous.WristPanelWidth == configuration.WristPanelWidth
            && previous.WristPanelHeight == configuration.WristPanelHeight)
            return;

        _wristHand = configuration.WristMenuHand;
        _wristLocalTransform = WristMenuGeometry.LocalTransform(_wristHand);
        _wristDevice = OpenVR.k_unTrackedDeviceIndexInvalid; // Re-attach on the next update.
        SetMouseScale(_wrist.Handle, configuration.WristPanelWidth, configuration.WristPanelHeight);
    }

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
            catch (Exception exception) { _logger.LogDebug(exception, "Could not destroy the {Panel} overlay", surface.Panel); }
        }

        surface.Handle = 0;
        if (surface.Panel == SteamVrPanel.Dashboard) _dashboardThumbnail = 0;
        else
        {
            _wristDevice = OpenVR.k_unTrackedDeviceIndexInvalid;
            _wristVisibility.Reset();
        }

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

        if (_dashboard.Handle != 0)
        {
            PumpOverlayEvents(_dashboard, _applied?.PanelWidth ?? 1024, _applied?.PanelHeight ?? 640);
            SetPanelVisible(_dashboard, OpenVR.Overlay.IsOverlayVisible(_dashboard.Handle));
        }

        if (_wrist.Handle != 0)
            PumpOverlayEvents(_wrist, _applied?.WristPanelWidth ?? 640, _applied?.WristPanelHeight ?? 400);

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
                    SteamVrPointerMapping.Create(SteamVrPointerKind.Move, mouse.x, mouse.y, width, height, panel: surface.Panel),
                EVREventType.VREvent_MouseButtonDown when mouse.button == (uint)EVRMouseButton.Left =>
                    SteamVrPointerMapping.Create(SteamVrPointerKind.Down, mouse.x, mouse.y, width, height, panel: surface.Panel),
                EVREventType.VREvent_MouseButtonUp when mouse.button == (uint)EVRMouseButton.Left =>
                    SteamVrPointerMapping.Create(SteamVrPointerKind.Up, mouse.x, mouse.y, width, height, panel: surface.Panel),
                EVREventType.VREvent_MouseLeave =>
                    new SteamVrPointerEvent(SteamVrPointerKind.Leave, -1, -1, Panel: surface.Panel),
                EVREventType.VREvent_ScrollSmooth or EVREventType.VREvent_ScrollDiscrete =>
                    new SteamVrPointerEvent(SteamVrPointerKind.Scroll, -1, -1, vrEvent.data.scroll.ydelta, surface.Panel),
                _ => null
            };

            if (pointer is not { } value) continue;
            if (surface.Panel == SteamVrPanel.Wrist && value.Kind != SteamVrPointerKind.Leave)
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
            var transform = ToHmdMatrix(_wristLocalTransform);
            var attachError = overlay.SetOverlayTransformTrackedDeviceRelative(_wrist.Handle, device, ref transform);
            _wristDevice = device;
            _logger.LogInformation("Wrist menu attached to the {Hand} controller (device {Device}, {Result})",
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

        var headMatrix = FromHmdMatrix(head.mDeviceToAbsoluteTracking);
        var (menuPosition, menuNormal) = WristMenuGeometry.MenuPose(
            FromHmdMatrix(controller.mDeviceToAbsoluteTracking), _wristLocalTransform);
        var headPosition = WristMenuGeometry.TransformPoint(headMatrix, Vector3.Zero);
        var headForward = Vector3.Normalize(WristMenuGeometry.TransformDirection(headMatrix, -Vector3.UnitZ));
        var visible = _wristVisibility.Update(menuPosition, menuNormal, headPosition, headForward,
            DateTime.UtcNow < _wristPointerActiveUntilUtc);
        LogWristDiagnostics(visible);

        if (visible == _wrist.IsVisible) return;
        var error = visible ? overlay.ShowOverlay(_wrist.Handle) : overlay.HideOverlay(_wrist.Handle);
        var (facing, gaze, distance) = _wristVisibility.LastMeasurement;
        _logger.LogInformation(
            "Wrist menu {State} (facing {Facing:F0}°, gaze {Gaze:F0}°, distance {Distance:F2} m, {Result})",
            visible ? "shown" : "hidden", facing, gaze, distance, error);
        SetPanelVisible(_wrist, visible);
    }

    /// <summary>
    /// While the menu stays hidden, logs the closest it came to appearing every few seconds, so the
    /// placement can be tuned from real sessions without a debugger.
    /// </summary>
    private void LogWristDiagnostics(bool visible)
    {
        var measurement = _wristVisibility.LastMeasurement;
        if (!visible && measurement.FacingDegrees < _closestWristFacing)
        {
            _closestWristFacing = measurement.FacingDegrees;
            _closestWristMeasurement = measurement;
        }

        if (DateTime.UtcNow < _nextWristDiagnosticUtc) return;
        _nextWristDiagnosticUtc = DateTime.UtcNow + WristDiagnosticInterval;
        if (!visible && _closestWristFacing < float.MaxValue)
        {
            var (facing, gaze, distance) = _closestWristMeasurement;
            _logger.LogInformation(
                "Wrist menu stayed hidden; closest in the last {Seconds} s: facing {Facing:F0}° (needs ≤ 55), " +
                "gaze {Gaze:F0}° (needs ≤ 40), distance {Distance:F2} m (needs ≤ 0.75)",
                WristDiagnosticInterval.TotalSeconds, facing, gaze, distance);
        }

        _closestWristFacing = float.MaxValue;
    }

    private void HideWristMenu()
    {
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

        var frame = surface.UploadFrame.AsSpan(0, width * height * 4);
        if (surface.Uploader is null && !surface.UploaderFailed)
        {
            surface.Uploader = D3D11TextureUploader.TryCreate();
            if (surface.Uploader is null)
            {
                surface.UploaderFailed = true;
                _logger.LogInformation("Direct3D 11 is unavailable; the SteamVR {Panel} uses raw uploads", surface.Panel);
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
                    _logger.LogWarning("SteamVR rejected the {Panel} texture: {Error}", surface.Panel, error);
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
        DestroyOverlay(_dashboard);
        DestroyOverlay(_wrist);
        _dashboard.ReleaseGraphics();
        _wrist.ReleaseGraphics();
        _inputReady = false;
        _inputFailed = false;
        try { OpenVR.Shutdown(); }
        catch (Exception exception) { _logger.LogDebug(exception, "OpenVR shutdown failed"); }
        _connected = false;
        _applied = null;
        _serverProcessId = null;
        _logger.LogInformation("Disconnected from SteamVR");
    }

    private void SetPanelVisible(PanelSurface surface, bool visible)
    {
        if (surface.IsVisible == visible) return;
        surface.IsVisible = visible;
        Raise(PanelVisibilityChanged, new SteamVrPanelVisibility(surface.Panel, visible));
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

    private static int? FindServerProcessId()
    {
        var processes = Process.GetProcessesByName(ServerProcessName);
        try { return processes.Length == 0 ? null : processes[0].Id; }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    /// <summary>One overlay plus its pending frame and graphics resources.</summary>
    private sealed class PanelSurface(SteamVrPanel panel)
    {
        private byte[] _pendingFrame = [];
        private int _pendingWidth;
        private int _pendingHeight;
        private bool _hasPendingFrame;

        public SteamVrPanel Panel { get; } = panel;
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
