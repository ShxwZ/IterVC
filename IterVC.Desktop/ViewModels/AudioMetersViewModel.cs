using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using IterVC.Core.Interfaces;

namespace IterVC.Desktop.ViewModels;

public sealed partial class AudioMetersViewModel : ViewModelBase
{
    private readonly IAudioRouterService _router;
    private readonly DispatcherTimer _timer;
    private ApplicationsViewModel? _applications;
    private bool _started;
    private bool _isViewVisible = true;
    private bool _isVrViewVisible;

    public AudioMetersViewModel(IAudioRouterService router)
    {
        _router = router;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += OnTick;
    }

    public AudioMeterState ApplicationsOutput { get; } = new();
    public AudioMeterState MicrophoneOutput { get; } = new();
    public AudioMeterState RoutedOutput { get; } = new();
    [ObservableProperty] private bool _isNoiseGateOpen;

    internal void Attach(ApplicationsViewModel applications) => _applications = applications;

    public void Start()
    {
        _started = true;
        UpdateTimer();
    }

    public void Stop()
    {
        _started = false;
        UpdateTimer();
    }

    /// <summary>
    /// Pauses the 20 Hz polling while nobody can see the meters (window hidden in the tray or
    /// minimized). Audio processing is unaffected: only the UI refresh stops.
    /// </summary>
    public void SetViewVisible(bool isVisible)
    {
        if (_isViewVisible == isVisible) return;
        _isViewVisible = isVisible;
        UpdateTimer();
    }

    /// <summary>Keeps the meters refreshing while the SteamVR dashboard panel shows them.</summary>
    internal void SetVrViewVisible(bool isVisible)
    {
        if (_isVrViewVisible == isVisible) return;
        _isVrViewVisible = isVisible;
        UpdateTimer();
    }

    private void UpdateTimer()
    {
        if (_started && (_isViewVisible || _isVrViewVisible))
        {
            if (!_timer.IsEnabled)
                _timer.Start();
            return;
        }

        _timer.Stop();
        ResetAll();
    }

    private void ResetAll()
    {
        ApplicationsOutput.Reset();
        MicrophoneOutput.Reset();
        RoutedOutput.Reset();
        if (_applications is not null)
            foreach (var app in _applications.RunningApps)
                app.Meter.Reset();
    }

    internal void Update()
    {
        var now = Environment.TickCount64;
        ApplicationsOutput.Update(_router.ApplicationsOutputLevel, now);
        MicrophoneOutput.Update(_router.MicrophoneOutputLevel, now);
        RoutedOutput.Update(_router.RoutedOutputLevel, now);
        IsNoiseGateOpen = _router.IsNoiseGateOpen;

        if (_applications is null) return;
        foreach (var app in _applications.RunningApps)
        {
            if (app.IsIncludedInMix)
                app.Meter.Update(_router.GetApplicationOutputLevel(app.ProcessId), now);
            else
                app.Meter.Reset();
        }
    }

    private void OnTick(object? sender, EventArgs args) => Update();
}
