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
    /// <summary>
    /// Physical size of one panel pixel. The menu keeps this scale while it grows or shrinks, so a 800 px
    /// wide panel is 18 cm long and the 320 px height is 7.2 cm.
    /// </summary>
    public const float MetersPerPixel = 0.18f / 800f;

    // Centered along the back of the forearm: the 18 cm menu starts just behind the controller head.
    private const float BackOffset = 0.15f;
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

    /// <summary>Composes two rigid 3x4 transforms: the result applies <paramref name="b"/> first, then <paramref name="a"/>.</summary>
    public static float[] Multiply(float[] a, float[] b)
    {
        var result = new float[12];
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 4; column++)
            {
                var value = a[row * 4] * b[column] + a[row * 4 + 1] * b[4 + column] + a[row * 4 + 2] * b[8 + column];
                if (column == 3) value += a[row * 4 + 3];
                result[row * 4 + column] = value;
            }
        }

        return result;
    }

    /// <summary>Inverse of a rigid transform (rotation plus translation): transposed rotation, rotated back translation.</summary>
    public static float[] InverseRigid(float[] m)
    {
        float[] inverse =
        [
            m[0], m[4], m[8], 0,
            m[1], m[5], m[9], 0,
            m[2], m[6], m[10], 0
        ];
        for (var row = 0; row < 3; row++)
            inverse[row * 4 + 3] = -(inverse[row * 4] * m[3] + inverse[row * 4 + 1] * m[7] + inverse[row * 4 + 2] * m[11]);
        return inverse;
    }

    /// <summary>
    /// Where the menu ends up while it is dragged: it keeps the offset it had from the pointing controller
    /// when the drag started, so it moves and turns rigidly with that hand.
    /// </summary>
    public static float[] DraggedMenuPose(float[] pointerNow, float[] pointerAtStart, float[] menuAtStart) =>
        Multiply(pointerNow, Multiply(InverseRigid(pointerAtStart), menuAtStart));

    /// <summary>Converts a world pose of the menu into a transform relative to the controller that carries it.</summary>
    public static float[] RelativeTo(float[] controllerToWorld, float[] menuToWorld) =>
        Multiply(InverseRigid(controllerToWorld), menuToWorld);

    // SteamVR's laser starts at the controller "tip", which is tilted from the raw pose on most controllers;
    // testing a fan of directions covers that without knowing the model.
    private static readonly float[] PointingTiltsRadians = [0f, -0.6f, 0.6f, -1.0f];
    private const float MaxPointingDistance = 1.5f;

    /// <summary>
    /// Whether the controller is aiming at the menu, so the menu should take laser input. Outside that,
    /// the game keeps the controllers. <paramref name="margin"/> enlarges the menu rectangle; use a larger
    /// one while already interactive so the laser does not flicker on and off at the edge.
    /// </summary>
    public static bool IsPointedAt(float[] pointerToWorld, float[] menuToWorld, float margin,
        float widthInMeters, float heightInMeters)
    {
        var origin = TransformPoint(pointerToWorld, Vector3.Zero);
        var center = TransformPoint(menuToWorld, Vector3.Zero);
        var axisX = Vector3.Normalize(TransformDirection(menuToWorld, Vector3.UnitX));
        var axisY = Vector3.Normalize(TransformDirection(menuToWorld, Vector3.UnitY));
        var normal = Vector3.Normalize(TransformDirection(menuToWorld, Vector3.UnitZ));

        foreach (var tilt in PointingTiltsRadians)
        {
            var (sin, cos) = MathF.SinCos(tilt);
            // Forward (-Z) tilted about the controller's X axis.
            var local = new Vector3(0, sin, -cos);
            var direction = Vector3.Normalize(TransformDirection(pointerToWorld, local));
            var facing = Vector3.Dot(direction, normal);
            if (MathF.Abs(facing) < 1e-4f) continue;

            var distance = Vector3.Dot(center - origin, normal) / facing;
            if (distance <= 0 || distance > MaxPointingDistance) continue;

            var offset = origin + direction * distance - center;
            if (MathF.Abs(Vector3.Dot(offset, axisX)) <= widthInMeters / 2 + margin
                && MathF.Abs(Vector3.Dot(offset, axisY)) <= heightInMeters / 2 + margin)
                return true;
        }

        return false;
    }

    /// <summary>A pure translation along the menu's own X axis (its reading direction).</summary>
    public static float[] TranslationX(float meters) => [1, 0, 0, meters, 0, 1, 0, 0, 0, 0, 1, 0];

    /// <summary>
    /// Offset that keeps the menu's left edge (the drag handle) in place when the panel is wider than its
    /// collapsed width: the overlay is centered on its transform, so the center moves by half the growth.
    /// </summary>
    public static float AnchorOffset(int widthInPixels, int collapsedWidthInPixels) =>
        (widthInPixels - collapsedWidthInPixels) / 2f * MetersPerPixel;

    /// <summary>True when a stored placement has the right shape and only finite values.</summary>
    public static bool IsValidPlacement(IReadOnlyList<float>? placement) =>
        placement is { Count: 12 } && placement.All(float.IsFinite);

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
