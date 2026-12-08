namespace IterVC.Core.SteamVr;

/// <summary>Connection state of the optional SteamVR integration.</summary>
public enum SteamVrConnectionState
{
    /// <summary>The integration is turned off; nothing is polled or loaded.</summary>
    Disabled,

    /// <summary>The integration is on and waiting for SteamVR to start. SteamVR is never started by IterVC.</summary>
    WaitingForSteamVr,

    /// <summary>IterVC is connected to a running SteamVR session.</summary>
    Connected,

    /// <summary>The OpenVR runtime could not be loaded or initialized on this machine.</summary>
    Unavailable
}

/// <summary>Controller actions IterVC exposes through SteamVR Input.</summary>
public enum SteamVrAction
{
    ToggleMicrophone,
    ToggleRouting,
    ToggleApplicationsMute
}

/// <summary>Kind of pointer input produced by a SteamVR laser pointer on the IterVC dashboard panel.</summary>
public enum SteamVrPointerKind
{
    Move,
    Down,
    Up,
    Leave,
    Scroll
}

/// <summary>
/// Pointer input on the dashboard panel, already converted to panel pixels with the origin at the
/// top-left corner. <see cref="ScrollDelta"/> is only meaningful for <see cref="SteamVrPointerKind.Scroll"/>;
/// positive values scroll up.
/// </summary>
public readonly record struct SteamVrPointerEvent(SteamVrPointerKind Kind, double X, double Y, double ScrollDelta = 0);

/// <summary>
/// What the SteamVR integration should do. Applied as a whole by <see cref="Interfaces.ISteamVrService.Configure"/>.
/// </summary>
public sealed record SteamVrServiceConfiguration
{
    /// <summary>Configuration that keeps the integration fully idle.</summary>
    public static SteamVrServiceConfiguration Off { get; } = new();

    /// <summary>
    /// Watch for SteamVR sessions and connect to them. Also needed, with <see cref="KeepManifestRegistered"/>
    /// off, to remove a previously registered manifest once SteamVR runs again.
    /// </summary>
    public bool Monitor { get; init; }

    /// <summary>Keep the IterVC application manifest registered in SteamVR (needed for auto-launch and bindings).</summary>
    public bool KeepManifestRegistered { get; init; }

    /// <summary>Ask SteamVR to start IterVC together with SteamVR.</summary>
    public bool AutoLaunch { get; init; }

    /// <summary>Show the IterVC panel as a tab of the SteamVR dashboard.</summary>
    public bool DashboardPanel { get; init; }

    /// <summary>Read the IterVC controller actions through SteamVR Input.</summary>
    public bool ControllerActions { get; init; }

    /// <summary>Panel width in pixels; the frames submitted must use this size.</summary>
    public int PanelWidth { get; init; } = 1024;

    /// <summary>Panel height in pixels; the frames submitted must use this size.</summary>
    public int PanelHeight { get; init; } = 640;
}

/// <summary>Files and identity the SteamVR integration needs from the host application.</summary>
/// <param name="ExecutablePath">Absolute path of the IterVC executable SteamVR should launch.</param>
/// <param name="DataDirectory">Writable directory for the manifest, action manifest and bindings.</param>
/// <param name="ThumbnailPath">PNG shown as the dashboard tab icon, or null for none.</param>
public sealed record SteamVrHostPaths(string ExecutablePath, string DataDirectory, string? ThumbnailPath);
