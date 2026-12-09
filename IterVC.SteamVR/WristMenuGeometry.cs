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
    /// <summary>Physical width of the menu: about the size of a large watch face.</summary>
    public const float WidthInMeters = 0.15f;

    // Behind the controller (towards the forearm), slightly above it and towards the body.
    private const float BackOffset = 0.13f;
    private const float UpOffset = 0.025f;
    private const float InwardOffset = 0.02f;

    // The menu lies on top of the forearm, tilted towards the body so it faces the eyes more directly.
    private const float InwardTiltDegrees = 30f;

    /// <summary>Controller-to-menu transform for the given hand.</summary>
    public static float[] LocalTransform(SteamVrHand hand)
    {
        // Left hand: the body is towards +X, so the menu shifts and tilts that way; mirrored for the right.
        var side = hand == SteamVrHand.Left ? 1f : -1f;

        // Pitch -90° about X makes the menu face up (+Y) with its top edge pointing forward, so text reads
        // upright when looking down at the forearm. A roll about Z then tilts the face towards the body.
        var pitch = Matrix3.RotationX(-MathF.PI / 2f);
        var roll = Matrix3.RotationZ(-side * InwardTiltDegrees * MathF.PI / 180f);
        var rotation = roll * pitch;
        return rotation.ToTransform(new Vector3(side * InwardOffset, UpOffset, BackOffset));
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

    /// <summary>Minimal 3x3 rotation used to build the local transform.</summary>
    internal readonly record struct Matrix3(
        float M00, float M01, float M02,
        float M10, float M11, float M12,
        float M20, float M21, float M22)
    {
        public static Matrix3 RotationX(float radians)
        {
            var (sin, cos) = MathF.SinCos(radians);
            return new Matrix3(1, 0, 0, 0, cos, -sin, 0, sin, cos);
        }

        public static Matrix3 RotationZ(float radians)
        {
            var (sin, cos) = MathF.SinCos(radians);
            return new Matrix3(cos, -sin, 0, sin, cos, 0, 0, 0, 1);
        }

        public static Matrix3 operator *(Matrix3 a, Matrix3 b) => new(
            a.M00 * b.M00 + a.M01 * b.M10 + a.M02 * b.M20,
            a.M00 * b.M01 + a.M01 * b.M11 + a.M02 * b.M21,
            a.M00 * b.M02 + a.M01 * b.M12 + a.M02 * b.M22,
            a.M10 * b.M00 + a.M11 * b.M10 + a.M12 * b.M20,
            a.M10 * b.M01 + a.M11 * b.M11 + a.M12 * b.M21,
            a.M10 * b.M02 + a.M11 * b.M12 + a.M12 * b.M22,
            a.M20 * b.M00 + a.M21 * b.M10 + a.M22 * b.M20,
            a.M20 * b.M01 + a.M21 * b.M11 + a.M22 * b.M21,
            a.M20 * b.M02 + a.M21 * b.M12 + a.M22 * b.M22);

        public float[] ToTransform(Vector3 translation) =>
        [
            M00, M01, M02, translation.X,
            M10, M11, M12, translation.Y,
            M20, M21, M22, translation.Z
        ];
    }
}

/// <summary>
/// Decides when the wrist menu is shown: the menu must face the eyes, be within reach and be where the user
/// is looking. Separate show and hide thresholds avoid flicker near the edge, and the menu stays up while
/// the laser pointer is on it.
/// </summary>
internal sealed class WristMenuVisibility
{
    private static readonly float ShowFacing = MathF.Cos(35f * MathF.PI / 180f);
    private static readonly float HideFacing = MathF.Cos(55f * MathF.PI / 180f);
    private static readonly float ShowGaze = MathF.Cos(30f * MathF.PI / 180f);
    private static readonly float HideGaze = MathF.Cos(45f * MathF.PI / 180f);
    private const float MaxDistanceMeters = 0.75f;

    public bool IsVisible { get; private set; }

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
        var looking = distance <= MaxDistanceMeters
                      && facing >= (IsVisible ? HideFacing : ShowFacing)
                      && gaze >= (IsVisible ? HideGaze : ShowGaze);

        IsVisible = looking || (IsVisible && pointerActive);
        return IsVisible;
    }

    public void Reset() => IsVisible = false;
}
