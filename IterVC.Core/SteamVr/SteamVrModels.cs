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

/// <summary>Controller hand that carries the wrist menu.</summary>
public enum SteamVrHand
{
    Left,
    Right
}

/// <summary>Kind of pointer input produced by a SteamVR laser pointer on the wrist menu.</summary>
public enum SteamVrPointerKind
{
    Move,
    Down,
    Up,
    Leave,
    Scroll
}

/// <summary>
/// Pointer input on the wrist menu, already converted to menu pixels with the origin at the top-left
/// corner. <see cref="ScrollDelta"/> is only meaningful for <see cref="SteamVrPointerKind.Scroll"/>;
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

    /// <summary>Show the small IterVC menu on a wrist when the user looks at it.</summary>
    public bool WristMenu { get; init; }

    /// <summary>Controller hand that carries the wrist menu.</summary>
    public SteamVrHand WristMenuHand { get; init; } = SteamVrHand.Left;

    /// <summary>
    /// Where the user dragged the menu: a 3x4 row-major transform relative to the carrying controller,
    /// or null for the default spot on the back of the forearm.
    /// </summary>
    public IReadOnlyList<float>? WristMenuPlacement { get; init; }

    /// <summary>
    /// Collapsed wrist menu width in pixels. Wider frames make the menu longer at the same scale, growing
    /// away from the drag handle.
    /// </summary>
    public int PanelWidth { get; init; } = 432;

    /// <summary>Wrist menu height in pixels; the frames submitted must use this size.</summary>
    public int PanelHeight { get; init; } = 320;

    /// <summary>Read the IterVC controller actions through SteamVR Input.</summary>
    public bool ControllerActions { get; init; }
}

/// <summary>Files and identity the SteamVR integration needs from the host application.</summary>
/// <param name="ExecutablePath">Absolute path of the IterVC executable SteamVR should launch.</param>
/// <param name="DataDirectory">Writable directory for the manifest, action manifest and bindings.</param>
public sealed record SteamVrHostPaths(string ExecutablePath, string DataDirectory);
