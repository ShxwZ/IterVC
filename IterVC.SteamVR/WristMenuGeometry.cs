#nullable enable
using System.Numerics;
using IterVC.Core.SteamVr;

namespace IterVC.SteamVR;

/// <summary>
/// Placement of the wrist menu relative to the controller that carries it. Transforms are 3x4 row-major
/// matrices (rotation | translation), the layout of OpenVR's <c>HmdMatrix34_t</c>. OpenVR controller space:
/// +X right, +Y up, -Z where the controller points; an overlay is visible from its local +Z side.
/// </summary>
internal static class WristMenuGeometry
{
    /// <summary>Physical width of the menu: a large smartwatch, still easy to hit with a laser pointer.</summary>
    public const float WidthInMeters = 0.07f;

    // On the back of the wrist: behind the controller head (towards the forearm), on the outer side of the hand.
    private const float BackOffset = 0.09f;
    private const float OuterOffset = 0.035f;
    private const float DownOffset = 0.01f;

    /// <summary>
    /// Controller-to-menu transform for the given hand. The menu sits on the back of the wrist like a watch
    /// face. In the natural "check the watch" pose (palm down, back of the hand towards the face) the back
    /// of the hand is the controller's outer side (-X for the left hand, +X for the right), the thumb side
    /// (+Y) points towards the chest and the fingers (-Z) run along the forearm. So the menu faces the outer
    /// side, its top edge points away from the user (-Y) and its text runs towards the fingers.
    /// </summary>
    public static float[] LocalTransform(SteamVrHand hand)
    {
        // Outer side of the hand: -X for the left hand, +X for the right one.
        var outer = hand == SteamVrHand.Left ? -1f : 1f;

        // Columns are the menu axes expressed in controller space:
        // X (reading direction), Y (top edge) and Z (the side the menu faces).
        var menuX = hand == SteamVrHand.Left ? new Vector3(0, 0, -1) : new Vector3(0, 0, 1);
        var menuY = new Vector3(0, -1, 0);
        var menuZ = new Vector3(outer, 0, 0);
        return
        [
            menuX.X, menuY.X, menuZ.X, outer * OuterOffset,
            menuX.Y, menuY.Y, menuZ.Y, -DownOffset,
            menuX.Z, menuY.Z, menuZ.Z, BackOffset
        ];
    }

    public static Vector3 TransformPoint(float[] m, Vector3 p) => new(
        m[0] * p.X + m[1] * p.Y + m[2] * p.Z + m[3],
        m[4] * p.X + m[5] * p.Y + m[6] * p.Z + m[7],
        m[8] * p.X + m[9] * p.Y + m[10] * p.Z + m[11]);

    public static Vector3 TransformDirection(float[] m, Vector3 d) => new(
        m[0] * d.X + m[1] * d.Y + m[2] * d.Z,
        m[4] * d.X + m[5] * d.Y + m[6] * d.Z,
        m[8] * d.X + m[9] * d.Y + m[10] * d.Z);

    /// <summary>World position and facing direction of the menu for a controller pose.</summary>
    public static (Vector3 Position, Vector3 Normal) MenuPose(float[] controllerToWorld, float[] controllerToMenu)
    {
        var position = TransformPoint(controllerToWorld, TransformPoint(controllerToMenu, Vector3.Zero));
        var localNormal = TransformDirection(controllerToMenu, Vector3.UnitZ);
        var normal = Vector3.Normalize(TransformDirection(controllerToWorld, localNormal));
        return (position, normal);
    }
}

/// <summary>
/// Decides when the wrist menu is shown: the menu must face the eyes, be within reach and be where the user
/// is looking. Separate show and hide thresholds avoid flicker near the edge, and the menu stays up while
/// the laser pointer is on it.
/// </summary>
internal sealed class WristMenuVisibility
{
    private static readonly float ShowFacing = MathF.Cos(55f * MathF.PI / 180f);
    private static readonly float HideFacing = MathF.Cos(70f * MathF.PI / 180f);
    private static readonly float ShowGaze = MathF.Cos(40f * MathF.PI / 180f);
    private static readonly float HideGaze = MathF.Cos(55f * MathF.PI / 180f);
    private const float MaxDistanceMeters = 0.75f;

    public bool IsVisible { get; private set; }

    /// <summary>Last measured values, for tuning logs: how directly the menu faces the eyes and is looked at.</summary>
    public (float FacingDegrees, float GazeDegrees, float DistanceMeters) LastMeasurement { get; private set; }

    /// <param name="menuPosition">Menu center in world space.</param>
    /// <param name="menuNormal">Direction the menu faces, normalized.</param>
    /// <param name="headPosition">Headset position in world space.</param>
    /// <param name="headForward">Direction the headset looks, normalized.</param>
    /// <param name="pointerActive">Whether the laser pointer is currently on the menu.</param>
    public bool Update(Vector3 menuPosition, Vector3 menuNormal, Vector3 headPosition, Vector3 headForward,
        bool pointerActive)
    {
        var toHead = headPosition - menuPosition;
        var distance = toHead.Length();
        if (distance < 1e-4f)
        {
            IsVisible = false;
            return IsVisible;
        }

        var directionToHead = toHead / distance;
        var facing = Vector3.Dot(menuNormal, directionToHead);
        var gaze = Vector3.Dot(headForward, -directionToHead);
        LastMeasurement = (Degrees(facing), Degrees(gaze), distance);
        var looking = distance <= MaxDistanceMeters
                      && facing >= (IsVisible ? HideFacing : ShowFacing)
                      && gaze >= (IsVisible ? HideGaze : ShowGaze);

        IsVisible = looking || (IsVisible && pointerActive);
        return IsVisible;
    }

    public void Reset() => IsVisible = false;

    private static float Degrees(float cosine) => MathF.Acos(Math.Clamp(cosine, -1f, 1f)) * 180f / MathF.PI;
}
