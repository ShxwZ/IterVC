using Avalonia.Platform;
using Avalonia.Threading;
using IterVC.Core.Interfaces;
using IterVC.Core.SteamVr;
using IterVC.Desktop.ViewModels;
using Microsoft.Extensions.Logging;

namespace IterVC.Desktop.Services.SteamVr;

/// <summary>
/// Glue between the SteamVR service and the desktop app: keeps the service configured from the settings,
/// runs the profile automation on session start and end, hosts the dashboard panel and dispatches
/// controller actions through the same path as the global hotkeys. All work runs on the UI thread.
/// </summary>
internal sealed class SteamVrCoordinator : IDisposable
{
    private readonly ISteamVrService _service;
    private readonly MainViewModel _main;
    private readonly SteamVrSettingsViewModel _settingsViewModel;
    private readonly ISettingsService _settings;
    private readonly Func<HotkeyAction, Task> _runAction;
    private readonly SteamVrHostPaths _paths;
    private readonly ILogger _logger;
    private readonly AudioRoutingSteamVrDeviceHost _deviceHost;
    private readonly SteamVrProfileAutomation _automation;
    private VrPanelViewModel? _panelViewModel;
    private VrPanelHost? _panel;
    private bool _sessionActive;
    private bool _startupRecoveryDone;
    private bool _started;
    private bool _disposed;

    public SteamVrCoordinator(ISteamVrService service, MainViewModel main, SteamVrSettingsViewModel settingsViewModel,
        ISettingsService settings, Func<HotkeyAction, Task> runAction, SteamVrHostPaths paths, ILogger logger)
    {
        _service = service;
        _main = main;
        _settingsViewModel = settingsViewModel;
        _settings = settings;
        _runAction = runAction;
        _paths = paths;
        _logger = logger;
        _deviceHost = new AudioRoutingSteamVrDeviceHost(main.Audio);
        _automation = new SteamVrProfileAutomation(_deviceHost, settings, logger);
    }

    /// <summary>Call once, after the main view model (and so the settings) finished initializing.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        WriteThumbnail();

        _automation.Outcome += OnAutomationOutcome;
        _settingsViewModel.ConfigurationChanged += OnConfigurationChanged;
        _service.StateChanged += OnServiceStateChanged;
        _service.PanelVisibilityChanged += OnPanelVisibilityChanged;
        _service.PointerInput += OnPointerInput;
        _service.ActionTriggered += OnActionTriggered;
        _service.ManifestRegistrationChanged += OnManifestRegistrationChanged;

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
        DisposePanel();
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
            DashboardPanel = enabled && _settingsViewModel.ShowDashboardPanel,
            ControllerActions = enabled && _settingsViewModel.ControllerActionsEnabled,
            PanelWidth = VrPanelHost.PanelWidth,
            PanelHeight = VrPanelHost.PanelHeight
        });

        if (!enabled || !_settingsViewModel.ShowDashboardPanel) DisposePanel();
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
        _panel?.SetVisible(false);
        _main.Audio.Meters.SetVrViewVisible(false);
        _ = RunSafelyAsync(_automation.OnSessionEndedAsync, "restore the devices after SteamVR");
    }

    private void OnPanelVisibilityChanged(object? sender, bool visible) => Post(() =>
    {
        if (visible && !_settingsViewModel.ShowDashboardPanel) return;
        if (visible) EnsurePanel();
        _panel?.SetVisible(visible);
        _main.Audio.Meters.SetVrViewVisible(visible && _panel is not null);
    });

    private void OnPointerInput(object? sender, SteamVrPointerEvent pointer) => Post(() => _panel?.HandlePointer(pointer));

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

    private void EnsurePanel()
    {
        if (_panel is not null || _disposed) return;
        try
        {
            _panelViewModel = new VrPanelViewModel(_main, _settingsViewModel.Texts, _runAction);
            _panel = new VrPanelHost(_panelViewModel, (frame, width, height) =>
                _service.SubmitPanelFrame(frame, width, height));
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not create the SteamVR dashboard panel");
            DisposePanel();
        }
    }

    private void DisposePanel()
    {
        _main.Audio.Meters.SetVrViewVisible(false);
        _panel?.Dispose();
        _panel = null;
        _panelViewModel?.Dispose();
        _panelViewModel = null;
    }

    private void WriteThumbnail()
    {
        if (_paths.ThumbnailPath is not { } path || File.Exists(path)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var source = AssetLoader.Open(new Uri("avares://IterVC/Assets/logo_ivc3.png"));
            using var target = File.Create(path);
            source.CopyTo(target);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not write the SteamVR dashboard icon");
        }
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
