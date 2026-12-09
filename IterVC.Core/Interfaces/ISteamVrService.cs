using IterVC.Core.SteamVr;

namespace IterVC.Core.Interfaces;

/// <summary>
/// Optional bridge to a running SteamVR session: session detection, manifest registration,
/// the dashboard panel overlay and controller actions.
/// </summary>
/// <remarks>
/// Implementations never start SteamVR. Events are raised on a background thread; consumers must
/// marshal to their UI thread. Every member is safe to call while SteamVR is not installed.
/// </remarks>
public interface ISteamVrService : IDisposable
{
    /// <summary>Current connection state.</summary>
    SteamVrConnectionState State { get; }

    /// <summary>Raised when <see cref="State"/> changes.</summary>
    event EventHandler<SteamVrConnectionState>? StateChanged;

    /// <summary>Raised when a panel becomes visible or hidden in the headset.</summary>
    event EventHandler<SteamVrPanelVisibility>? PanelVisibilityChanged;

    /// <summary>Raised for laser-pointer input on a panel; <see cref="SteamVrPointerEvent.Panel"/> says which.</summary>
    event EventHandler<SteamVrPointerEvent>? PointerInput;

    /// <summary>Raised when the user presses a bound IterVC controller action.</summary>
    event EventHandler<SteamVrAction>? ActionTriggered;

    /// <summary>
    /// Raised after the IterVC manifest was registered in (true) or removed from (false) SteamVR,
    /// so the host can remember whether a cleanup is still pending.
    /// </summary>
    event EventHandler<bool>? ManifestRegistrationChanged;

    /// <summary>Applies a new configuration. Cheap and thread-safe; changes take effect asynchronously.</summary>
    void Configure(SteamVrServiceConfiguration configuration);

    /// <summary>
    /// Queues one frame of a panel, as tightly packed 32-bit BGRA pixels of that panel's configured size.
    /// The buffer is copied; the caller may reuse it.
    /// </summary>
    void SubmitPanelFrame(SteamVrPanel panel, ReadOnlySpan<byte> bgraPixels, int width, int height);

    /// <summary>Plays a short confirmation vibration on the controllers, when controller actions are active.</summary>
    void PulseHaptics();
}
