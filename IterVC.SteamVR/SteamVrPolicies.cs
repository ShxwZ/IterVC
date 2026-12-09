#nullable enable
using IterVC.Core.SteamVr;

namespace IterVC.SteamVR;

/// <summary>Converts OpenVR overlay mouse coordinates to panel pixels.</summary>
internal static class SteamVrPointerMapping
{
    /// <summary>
    /// OpenVR reports overlay mouse positions in GL space (origin at the bottom-left) scaled by the
    /// overlay mouse scale, which IterVC sets to the panel size in pixels. Panels use a top-left origin.
    /// </summary>
    public static (double X, double Y) ToPanel(float x, float y, int width, int height)
    {
        var panelX = Math.Clamp(x, 0, width);
        var panelY = Math.Clamp(height - y, 0, height);
        return (panelX, panelY);
    }

    public static SteamVrPointerEvent Create(SteamVrPointerKind kind, float x, float y, int width, int height,
        double scrollDelta = 0, SteamVrPanel panel = SteamVrPanel.Dashboard)
    {
        var (panelX, panelY) = ToPanel(x, y, width, height);
        return new SteamVrPointerEvent(kind, panelX, panelY, scrollDelta, panel);
    }
}

/// <summary>
/// Decides when IterVC may connect to SteamVR. After SteamVR asked IterVC to quit, the same
/// <c>vrserver</c> process is still alive for a moment while shutting down; connecting to it again
/// could keep SteamVR running or restart it, so IterVC waits for that process to go away.
/// </summary>
internal sealed class SteamVrReconnectGate
{
    private int? _quitServerProcessId;

    public void MarkQuit(int? serverProcessId) => _quitServerProcessId = serverProcessId;

    /// <summary>True when a running server exists and it is not the one that asked IterVC to quit.</summary>
    public bool CanConnect(int? runningServerProcessId)
    {
        if (runningServerProcessId is null)
        {
            _quitServerProcessId = null;
            return false;
        }

        if (_quitServerProcessId == runningServerProcessId) return false;
        _quitServerProcessId = null;
        return true;
    }
}

/// <summary>Converts a tightly packed BGRA frame to RGBA, as <c>SetOverlayRaw</c> expects.</summary>
internal static class PixelSwizzle
{
    public static void BgraToRgba(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (destination.Length < source.Length)
            throw new ArgumentException("Destination is smaller than the source.", nameof(destination));

        for (var i = 0; i + 3 < source.Length; i += 4)
        {
            destination[i] = source[i + 2];
            destination[i + 1] = source[i + 1];
            destination[i + 2] = source[i];
            destination[i + 3] = source[i + 3];
        }
    }
}
