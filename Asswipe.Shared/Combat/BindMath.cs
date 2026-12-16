using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>
/// The geometry of a bind, shared by blades and limbs. When a blow meets a guard and binds, the striking edge (or fist,
/// or shin) snaps to a <b>socket</b> on the guarding surface: the point of the guard's rail (a blade, a forearm, a shin)
/// nearest the blow, facing out along the surface's normal toward the attacker. The striking limb is held on the socket,
/// standing off it by the surface's thickness, and the block then pushes it off its line: aside, up, down, or around both
/// fighters (<see cref="BindDeflect"/>).
/// </summary>
public static class BindMath
{
    /// <summary>Share of the bind spent snapping onto the socket before the block starts pushing the blow off.</summary>
    public const float SnapShare = 0.3f;

    /// <summary>
    /// The socket on a guard rail (segment <paramref name="a"/>-<paramref name="b"/>) for a blow whose striking point is
    /// <paramref name="tip"/>, travelling along <paramref name="blowDirection"/>: the nearest point of the rail
    /// (<paramref name="point"/>, at <paramref name="t"/> along it) and the surface's unit normal there, at right angles to
    /// the rail and facing the side the blow comes from.
    /// </summary>
    public static void Socket(Vector3 a, Vector3 b, Vector3 tip, Vector3 blowDirection, out Vector3 point, out Vector3 normal, out float t)
    {
        Vector3 axis = b - a;
        float len2 = axis.LengthSquared();
        t = len2 > 1e-10f ? Math.Clamp(Vector3.Dot(tip - a, axis) / len2, 0f, 1f) : 0f;
        point = a + axis * t;
        Vector3 along = len2 > 1e-10f ? axis / MathF.Sqrt(len2) : Vector3.Zero;
        // The side the striking point is on, off the rail's axis; with the tip on the axis (or through it), back up the blow.
        normal = Perpendicular(tip - point, along);
        if (normal.LengthSquared() < 1e-8f) normal = Perpendicular(-blowDirection, along);
        if (normal.LengthSquared() < 1e-8f) normal = Perpendicular(Vector3.UnitY, along);
        if (normal.LengthSquared() < 1e-8f) normal = Perpendicular(Vector3.UnitX, along);
        normal = Vector3.Normalize(normal);
        // It faces the attacker: a tip that has gone through the rail still binds on the near face.
        if (blowDirection.LengthSquared() > 1e-8f && Vector3.Dot(normal, blowDirection) > 0f)
        {
            Vector3 back = Perpendicular(-blowDirection, along);
            if (back.LengthSquared() > 1e-8f) normal = Vector3.Normalize(back);
        }
    }

    /// <summary>The closest points between segments p0-p1 and q0-q1: <paramref name="onP"/> on the first,
    /// <paramref name="onQ"/> on the second.</summary>
    public static void ClosestPoints(Vector3 p0, Vector3 p1, Vector3 q0, Vector3 q1, out Vector3 onP, out Vector3 onQ)
    {
        Vector3 d1 = p1 - p0, d2 = q1 - q0, r = p0 - q0;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
        float s, t;
        if (a <= 1e-9f && e <= 1e-9f) { onP = p0; onQ = q0; return; }
        if (a <= 1e-9f) { s = 0f; t = Math.Clamp(f / e, 0f, 1f); }
        else
        {
            float c = Vector3.Dot(d1, r);
            if (e <= 1e-9f) { t = 0f; s = Math.Clamp(-c / a, 0f, 1f); }
            else
            {
                float b = Vector3.Dot(d1, d2), denom = a * e - b * b;
                s = denom > 1e-9f ? Math.Clamp((b * f - c * e) / denom, 0f, 1f) : 0f;
                t = (b * s + f) / e;
                if (t < 0f) { t = 0f; s = Math.Clamp(-c / a, 0f, 1f); }
                else if (t > 1f) { t = 1f; s = Math.Clamp((b - c) / a, 0f, 1f); }
            }
        }
        onP = p0 + d1 * s;
        onQ = q0 + d2 * t;
    }

    /// <summary><paramref name="v"/> with its component along unit <paramref name="axis"/> taken out.</summary>
    public static Vector3 Perpendicular(Vector3 v, Vector3 axis) =>
        axis.LengthSquared() > 1e-8f ? v - axis * Vector3.Dot(v, axis) : v;

    /// <summary>How far into the push-off a bind is at <paramref name="progress"/> (0..1 over the bind): 0 while it
    /// snaps onto the socket, then eased up to 1.</summary>
    public static float PushShare(float progress)
    {
        float u = Math.Clamp((progress - SnapShare) / (1f - SnapShare), 0f, 1f);
        return u * u * (3f - 2f * u);
    }

    /// <summary>
    /// Where the block has pushed the bound blow at <paramref name="progress"/> (0..1 over the bind), from the
    /// <paramref name="socket"/>: <paramref name="side"/> is the unit direction out to the blocking limb's side,
    /// <paramref name="up"/> the world up, <paramref name="pivot"/> the middle between the fighters (Around turns about it),
    /// <paramref name="distance"/> how far (m) the push carries it and <paramref name="angle"/> (radians) how far round.
    /// </summary>
    public static Vector3 Deflect(BindDeflect kind, Vector3 socket, Vector3 side, Vector3 up, Vector3 pivot, float distance, float angle, float progress)
    {
        float u = PushShare(progress);
        if (u <= 0f) return socket;
        switch (kind)
        {
            case BindDeflect.Up:
                return socket + (up + side * 0.35f) * (distance * u);
            case BindDeflect.Down:
                return socket + (-up + side * 0.35f) * (distance * u);
            case BindDeflect.Around:
            {
                // Round the vertical through the middle of the fight, toward the block's side, and a little down.
                Vector3 arm = socket - pivot;
                Vector3 flat = arm - up * Vector3.Dot(arm, up);
                Vector3 tangent = Vector3.Cross(up, flat);
                float sign = Vector3.Dot(tangent, side) >= 0f ? 1f : -1f;
                var turn = Quaternion.CreateFromAxisAngle(up, sign * angle * u);
                return pivot + Vector3.Transform(arm, turn) - up * (distance * 0.25f * u);
            }
            default:
                return socket + side * (distance * u);
        }
    }

    /// <summary>The band a blow coming in at <paramref name="height"/> (m above the defender's feet) is in.</summary>
    public static AttackHeight BandOf(float height, float lowBelow, float highAbove) =>
        height < lowBelow ? AttackHeight.Low : height >= highAbove ? AttackHeight.High : AttackHeight.Mid;
}
