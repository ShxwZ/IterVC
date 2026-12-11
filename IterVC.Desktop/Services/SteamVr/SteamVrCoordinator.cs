using Avalonia.Threading;
using IterVC.Core.Interfaces;
using IterVC.Core.SteamVr;
using IterVC.Desktop.ViewModels;
using IterVC.Desktop.Views.Vr;
using Microsoft.Extensions.Logging;

namespace IterVC.Desktop.Services.SteamVr;

/// <summary>
/// Glue between the SteamVR service and the desktop app: keeps the service configured from the settings,
/// runs the profile automation on session start and end, hosts the wrist menu and dispatches controller
/// actions through the same path as the global hotkeys. All work runs on the UI thread.
/// </summary>
internal sealed class SteamVrCoordinator : IDisposable
{
    private readonly ISteamVrService _service;
    private readonly MainViewModel _main;
    private readonly SteamVrSettingsViewModel _settingsViewModel;
    private readonly ISettingsService _settings;
    private readonly Func<HotkeyAction, Task> _runAction;
    private readonly ILogger _logger;
    private readonly AudioRoutingSteamVrDeviceHost _deviceHost;
    private readonly SteamVrProfileAutomation _automation;
    private WristMenuViewModel? _wristViewModel;
    private VrPanelHost? _wristPanel;
    private bool _sessionActive;
    private bool _startupRecoveryDone;
    private bool _started;
    private bool _disposed;

    public SteamVrCoordinator(ISteamVrService service, MainViewModel main, SteamVrSettingsViewModel settingsViewModel,
        ISettingsService settings, Func<HotkeyAction, Task> runAction, ILogger logger)
    {
        _service = service;
        _main = main;
        _settingsViewModel = settingsViewModel;
        _settings = settings;
        _runAction = runAction;
        _logger = logger;
        _deviceHost = new AudioRoutingSteamVrDeviceHost(main.Audio);
        _automation = new SteamVrProfileAutomation(_deviceHost, settings, logger);
    }

    /// <summary>Call once, after the main view model (and so the settings) finished initializing.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;

        _automation.Outcome += OnAutomationOutcome;
        _settingsViewModel.ConfigurationChanged += OnConfigurationChanged;
        _service.StateChanged += OnServiceStateChanged;
        _service.PanelVisibilityChanged += OnPanelVisibilityChanged;
        _service.PointerInput += OnPointerInput;
        _service.ActionTriggered += OnActionTriggered;
        _service.ManifestRegistrationChanged += OnManifestRegistrationChanged;
        _service.PanelPlacementChanged += OnPanelPlacementChanged;

        _settingsViewModel.ConnectionState = _service.State;
        // With the integration off, a selection left by an interrupted session is restored right away.
        // With it on, wait for the first detection so a running SteamVR session is not mistaken for none.
        if (!_settingsViewModel.IsEnabled)
        {
            _startupRecoveryDone = true;
            _ = RunSafelyAsync(_automation.RecoverInterruptedSessionAsync, "restore after an interrupted session");
        }

        ApplyConfiguration();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _automation.Cancel();
        _automation.Outcome -= OnAutomationOutcome;
        _settingsViewModel.ConfigurationChanged -= OnConfigurationChanged;
        _service.StateChanged -= OnServiceStateChanged;
        _service.PanelVisibilityChanged -= OnPanelVisibilityChanged;
        _service.PointerInput -= OnPointerInput;
        _service.ActionTriggered -= OnActionTriggered;
        _service.ManifestRegistrationChanged -= OnManifestRegistrationChanged;
        _service.PanelPlacementChanged -= OnPanelPlacementChanged;
        DisposeWristPanel();
        _deviceHost.Dispose();
    }

    private void ApplyConfiguration()
    {
        if (_disposed) return;
        var enabled = _settingsViewModel.IsEnabled;
        var cleanupPending = _settings.Current.SteamVrManifestRegistered;
        _service.Configure(new SteamVrServiceConfiguration
        {
            // A registered manifest must still be removed after opting out, which needs one more session.
            Monitor = enabled || cleanupPending,
            KeepManifestRegistered = enabled,
            AutoLaunch = enabled && _settingsViewModel.StartWithSteamVr,
            WristMenu = enabled && _settingsViewModel.WristMenuEnabled,
            WristMenuHand = _settingsViewModel.WristMenuHand,
            WristMenuPlacement = _settingsViewModel.WristMenuPlacement,
            ControllerActions = enabled && _settingsViewModel.ControllerActionsEnabled,
            PanelWidth = VrPanelHost.WristCollapsedWidth,
            PanelHeight = VrPanelHost.WristHeight
        });

        if (!enabled || !_settingsViewModel.WristMenuEnabled) DisposeWristPanel();
    }

    private void OnConfigurationChanged(object? sender, EventArgs args)
    {
        if (!_settingsViewModel.IsEnabled && _sessionActive) EndSession();
        ApplyConfiguration();
    }

    private void OnServiceStateChanged(object? sender, SteamVrConnectionState state) => Post(() =>
    {
        _settingsViewModel.ConnectionState = state;
        var enabled = _settingsViewModel.IsEnabled;

        if (state == SteamVrConnectionState.Connected && enabled && !_sessionActive)
        {
            _sessionActive = true;
            _startupRecoveryDone = true;
            _logger.LogInformation("SteamVR session started");
            _ = RunSafelyAsync(_automation.OnSessionStartedAsync, "apply the SteamVR profile");
        }
        else if (state != SteamVrConnectionState.Connected && _sessionActive)
        {
            EndSession();
        }
        else if (state == SteamVrConnectionState.WaitingForSteamVr && !_startupRecoveryDone)
        {
            _startupRecoveryDone = true;
            _ = RunSafelyAsync(_automation.RecoverInterruptedSessionAsync, "restore after an interrupted session");
        }
    });

    private void EndSession()
    {
        _sessionActive = false;
        _logger.LogInformation("SteamVR session ended");
        _wristPanel?.SetVisible(false);
        _ = RunSafelyAsync(_automation.OnSessionEndedAsync, "restore the devices after SteamVR");
    }

    private void OnPanelVisibilityChanged(object? sender, bool visible) => Post(() =>
    {
        if (visible && !_settingsViewModel.WristMenuEnabled) return;
        var panel = visible ? EnsureWristPanel() : _wristPanel;
        panel?.SetVisible(visible);
        // Looking away folds the menu back into its icon, so the next glance shows only the icon.
        if (!visible) _wristViewModel?.Minimize();
    });

    private void OnPointerInput(object? sender, SteamVrPointerEvent pointer) =>
        Post(() => _wristPanel?.HandlePointer(pointer));

    private void OnPanelPlacementChanged(object? sender, IReadOnlyList<float> placement) => Post(() =>
    {
        // The drag may end with the trigger released off the menu, so the panel never saw the button-up.
        _wristPanel?.CancelDrag();
        _settingsViewModel.SetWristMenuPlacement(placement);
    });

    private void OnActionTriggered(object? sender, SteamVrAction action) => Post(() =>
    {
        if (!_settingsViewModel.IsEnabled || !_settingsViewModel.ControllerActionsEnabled) return;
        var hotkeyAction = action switch
        {
            SteamVrAction.ToggleRouting => HotkeyAction.ToggleRouting,
            SteamVrAction.ToggleApplicationsMute => HotkeyAction.ToggleApplicationsMute,
            _ => HotkeyAction.ToggleMicrophone
        };
        _ = RunSafelyAsync(async () =>
        {
            await _runAction(hotkeyAction);
            if (_settingsViewModel.HapticsEnabled) _service.PulseHaptics();
        }, "run a SteamVR controller action");
    });

    private void OnManifestRegistrationChanged(object? sender, bool registered) => Post(() =>
    {
        _ = RunSafelyAsync(async () =>
        {
            await _settings.UpdateAsync(settings => settings.SteamVrManifestRegistered = registered);
            // After a pending cleanup finished, the service can go idle again.
            ApplyConfiguration();
        }, "remember the SteamVR manifest registration");
    });

    private void OnAutomationOutcome(object? sender, SteamVrAutomationOutcome outcome)
    {
        var texts = _settingsViewModel.Texts;
        _settingsViewModel.LastAutomationMessage = outcome switch
        {
            SteamVrAutomationOutcome.Applied => texts.Applied,
            SteamVrAutomationOutcome.AppliedPartially => texts.AppliedPartially,
            SteamVrAutomationOutcome.ProfileMissing => texts.ProfileMissing,
            SteamVrAutomationOutcome.Restored => texts.Restored,
            SteamVrAutomationOutcome.RestoredPartially => texts.RestoredPartially,
            _ => texts.RestoreSkipped
        };
        if (outcome == SteamVrAutomationOutcome.ProfileMissing) _settingsViewModel.ClearMissingProfile();
    }

    private VrPanelHost? EnsureWristPanel()
    {
        if (_wristPanel is not null || _disposed) return _wristPanel;
        try
        {
            _wristViewModel = new WristMenuViewModel(_main, _settingsViewModel.Texts, _runAction);
            var viewModel = _wristViewModel;
            var (width, height) = WristSize(viewModel);
            _wristPanel = new VrPanelHost(new WristMenuView { DataContext = viewModel }, width, height,
                (frame, width, height) => _service.SubmitPanelFrame(frame, width, height));
            _wristPanel.DragStarted += (_, _) => _service.BeginPanelDrag();
            _wristPanel.DragEnded += (_, _) => _service.EndPanelDrag();
            viewModel.PropertyChanged += (_, args) =>
            {
                // Icon, menu, or menu with the applications or the mix: each has its own size.
                if (args.PropertyName is nameof(WristMenuViewModel.IsExpanded) or nameof(WristMenuViewModel.IsMinimized))
                {
                    var (newWidth, newHeight) = WristSize(viewModel);
                    _wristPanel?.Resize(newWidth, newHeight);
                }
            };
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not create the SteamVR wrist menu");
            DisposeWristPanel();
        }

        return _wristPanel;
    }

    private static (int Width, int Height) WristSize(WristMenuViewModel viewModel) =>
        viewModel.IsMinimized ? (VrPanelHost.WristIconSize, VrPanelHost.WristIconSize)
        : viewModel.IsExpanded ? (VrPanelHost.WristExpandedWidth, VrPanelHost.WristHeight)
        : (VrPanelHost.WristCollapsedWidth, VrPanelHost.WristHeight);

    private void DisposeWristPanel()
    {
        _wristPanel?.Dispose();
        _wristPanel = null;
        _wristViewModel?.Dispose();
        _wristViewModel = null;
    }

    private void Post(Action action) => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        try { action(); }
        catch (Exception exception) { _logger.LogError(exception, "SteamVR coordination failed"); }
    });

    private async Task RunSafelyAsync(Func<Task> operation, string description)
    {
        try { await operation(); }
        catch (Exception exception) { _logger.LogError(exception, "Could not {Operation}", description); }
    }
}
