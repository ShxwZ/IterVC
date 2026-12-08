#nullable enable
using System.Diagnostics;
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

    // Latest panel frame waiting for upload (guarded by _gate).
    private byte[] _pendingFrame = [];
    private int _pendingWidth;
    private int _pendingHeight;
    private bool _hasPendingFrame;

    // Session state, confined to the worker thread.
    private bool _connected;
    private bool _runtimeUnavailable;
    private int? _serverProcessId;
    private DateTime _nextConnectAttemptUtc = DateTime.MinValue;
    private DateTime _nextServerCheckUtc = DateTime.MinValue;
    private SteamVrServiceConfiguration? _applied;
    private ulong _overlay;
    private ulong _thumbnail;
    private bool _panelVisible;
    private D3D11TextureUploader? _uploader;
    private bool _uploaderFailed;
    private bool _textureErrorLogged;
    private byte[] _uploadFrame = [];
    private byte[] _rgbaFrame = [];
    private bool _inputReady;
    private bool _inputFailed;
    private ulong _actionSet;
    private ulong _toggleMicrophoneAction;
    private ulong _toggleRoutingAction;
    private ulong _toggleApplicationsMuteAction;
    private ulong _hapticAction;
    private readonly VRActiveActionSet_t[] _activeActionSets = new VRActiveActionSet_t[1];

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
            if (_pendingFrame.Length != length) _pendingFrame = new byte[length];
            bgraPixels[..length].CopyTo(_pendingFrame);
            _pendingWidth = width;
            _pendingHeight = height;
            _hasPendingFrame = true;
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
                    if (!RunIteration(configuration, runtimeUnavailable)) continue;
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

    /// <summary>Runs one loop step. Returns false when the step already waited or must restart immediately.</summary>
    private bool RunIteration(SteamVrServiceConfiguration configuration, bool runtimeUnavailable)
    {
        if (!configuration.Monitor)
        {
            Disconnect();
            SetState(SteamVrConnectionState.Disabled);
            _wake.WaitOne();
            return false;
        }

        if (runtimeUnavailable)
        {
            Disconnect();
            SetState(SteamVrConnectionState.Unavailable);
            _wake.WaitOne();
            return false;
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
                return false;
            }
        }

        if (DateTime.UtcNow >= _nextServerCheckUtc)
        {
            _nextServerCheckUtc = DateTime.UtcNow + ServerCheckInterval;
            if (_findServerProcessId() != _serverProcessId)
            {
                _logger.LogInformation("SteamVR server stopped; disconnecting");
                Disconnect();
                return false;
            }
        }

        ApplySessionConfiguration(configuration);
        if (!PumpEvents()) return false;
        PollActions(configuration);
        PlayRequestedHaptics(configuration);
        UploadPendingFrame();
        _wake.WaitOne(_panelVisible ? VisibleLoopMilliseconds : HiddenLoopMilliseconds);
        return true;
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

            // Dashboard overlays and SteamVR Input need the overlay application type.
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

        if (configuration.DashboardPanel && _overlay == 0) CreateDashboardOverlay(configuration);
        else if (!configuration.DashboardPanel && _overlay != 0) DestroyDashboardOverlay();
        else if (_overlay != 0 && previous is not null && (previous.PanelWidth != configuration.PanelWidth
                                                         || previous.PanelHeight != configuration.PanelHeight))
            SetMouseScale(configuration);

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

        _overlay = main;
        _thumbnail = thumbnail;
        overlay.SetOverlayWidthInMeters(_overlay, DashboardWidthInMeters);
        overlay.SetOverlayInputMethod(_overlay, VROverlayInputMethod.Mouse);
        overlay.SetOverlayFlag(_overlay, VROverlayFlags.SendVRSmoothScrollEvents, true);
        SetMouseScale(configuration);
        if (_paths.ThumbnailPath is { } thumbnailPath && File.Exists(thumbnailPath))
            overlay.SetOverlayFromFile(_thumbnail, thumbnailPath);
        _logger.LogInformation("SteamVR dashboard panel created");
    }

    private void SetMouseScale(SteamVrServiceConfiguration configuration)
    {
        var scale = new HmdVector2_t { v0 = configuration.PanelWidth, v1 = configuration.PanelHeight };
        OpenVR.Overlay.SetOverlayMouseScale(_overlay, ref scale);
    }

    private void DestroyDashboardOverlay()
    {
        if (_overlay != 0)
        {
            try { OpenVR.Overlay.DestroyOverlay(_overlay); }
            catch (Exception exception) { _logger.LogDebug(exception, "Could not destroy the dashboard panel"); }
        }

        _overlay = _thumbnail = 0;
        SetPanelVisible(false);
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

        if (_overlay == 0) return true;

        var overlay = OpenVR.Overlay;
        var width = _applied?.PanelWidth ?? 1024;
        var height = _applied?.PanelHeight ?? 640;
        while (overlay.PollNextOverlayEvent(_overlay, ref vrEvent, _eventSize))
        {
            var mouse = vrEvent.data.mouse;
            switch ((EVREventType)vrEvent.eventType)
            {
                case EVREventType.VREvent_MouseMove:
                    Raise(PointerInput, SteamVrPointerMapping.Create(SteamVrPointerKind.Move, mouse.x, mouse.y, width, height));
                    break;
                case EVREventType.VREvent_MouseButtonDown when mouse.button == (uint)EVRMouseButton.Left:
                    Raise(PointerInput, SteamVrPointerMapping.Create(SteamVrPointerKind.Down, mouse.x, mouse.y, width, height));
                    break;
                case EVREventType.VREvent_MouseButtonUp when mouse.button == (uint)EVRMouseButton.Left:
                    Raise(PointerInput, SteamVrPointerMapping.Create(SteamVrPointerKind.Up, mouse.x, mouse.y, width, height));
                    break;
                case EVREventType.VREvent_MouseLeave:
                    Raise(PointerInput, new SteamVrPointerEvent(SteamVrPointerKind.Leave, -1, -1));
                    break;
                case EVREventType.VREvent_ScrollSmooth:
                case EVREventType.VREvent_ScrollDiscrete:
                    Raise(PointerInput, new SteamVrPointerEvent(SteamVrPointerKind.Scroll, -1, -1,
                        vrEvent.data.scroll.ydelta));
                    break;
            }
        }

        SetPanelVisible(overlay.IsOverlayVisible(_overlay));
        return true;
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

    private void UploadPendingFrame()
    {
        if (_overlay == 0) return;

        int width, height;
        lock (_gate)
        {
            if (!_hasPendingFrame) return;
            (_uploadFrame, _pendingFrame) = (_pendingFrame, _uploadFrame);
            width = _pendingWidth;
            height = _pendingHeight;
            _hasPendingFrame = false;
        }

        var frame = _uploadFrame.AsSpan(0, width * height * 4);
        if (_uploader is null && !_uploaderFailed)
        {
            _uploader = D3D11TextureUploader.TryCreate();
            if (_uploader is null)
            {
                _uploaderFailed = true;
                _logger.LogInformation("Direct3D 11 is unavailable; the SteamVR panel uses raw uploads");
            }
        }

        if (_uploader is not null)
        {
            try
            {
                var texture = new Texture_t
                {
                    handle = _uploader.Upload(frame, width, height),
                    eType = ETextureType.DirectX,
                    eColorSpace = EColorSpace.Auto
                };
                var error = OpenVR.Overlay.SetOverlayTexture(_overlay, ref texture);
                if (error != EVROverlayError.None && !_textureErrorLogged)
                {
                    _textureErrorLogged = true;
                    _logger.LogWarning("SteamVR rejected the panel texture: {Error}", error);
                }
                return;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Direct3D 11 upload failed; switching to raw uploads");
                _uploader.Dispose();
                _uploader = null;
                _uploaderFailed = true;
            }
        }

        if (_rgbaFrame.Length < frame.Length) _rgbaFrame = new byte[frame.Length];
        PixelSwizzle.BgraToRgba(frame, _rgbaFrame);
        var handle = GCHandle.Alloc(_rgbaFrame, GCHandleType.Pinned);
        try
        {
            OpenVR.Overlay.SetOverlayRaw(_overlay, handle.AddrOfPinnedObject(), (uint)width, (uint)height, 4);
        }
        finally { handle.Free(); }
    }

    private void Disconnect()
    {
        if (!_connected) return;
        DestroyDashboardOverlay();
        _inputReady = false;
        _inputFailed = false;
        _uploader?.Dispose();
        _uploader = null;
        _uploaderFailed = false;
        _textureErrorLogged = false;
        try { OpenVR.Shutdown(); }
        catch (Exception exception) { _logger.LogDebug(exception, "OpenVR shutdown failed"); }
        _connected = false;
        _applied = null;
        _serverProcessId = null;
        _logger.LogInformation("Disconnected from SteamVR");
    }

    private void SetPanelVisible(bool visible)
    {
        if (_panelVisible == visible) return;
        _panelVisible = visible;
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

    private static int? FindServerProcessId()
    {
        var processes = Process.GetProcessesByName(ServerProcessName);
        try { return processes.Length == 0 ? null : processes[0].Id; }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }
}
