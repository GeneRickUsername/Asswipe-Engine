using System.Numerics;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Movement;

/// <summary>A lane track's frame in world space (floats, relative to the track origin).</summary>
public readonly record struct TrackFrame(Vector3 Along, Vector3 Across, Vector3 Up, LaneTrackComponent Track)
{
    /// <summary>Offset of lane <paramref name="lane"/> from the track origin along <see cref="Across"/>.</summary>
    public float LaneOffset(int lane) => (lane - (Track.LaneCount - 1) * 0.5f) * Track.LaneWidth;

    public int NearestLane(float acrossOffset) =>
        Math.Clamp((int)MathF.Round(acrossOffset / MathF.Max(0.01f, Track.LaneWidth) + (Track.LaneCount - 1) * 0.5f), 0, Math.Max(0, Track.LaneCount - 1));

    public int ClampLane(int lane) => Math.Clamp(lane, 0, Math.Max(0, Track.LaneCount - 1));

    /// <summary>Along/across coordinates of a point relative to the track origin.</summary>
    public (float Along, float Across) Project(Vector3 relative) => (Vector3.Dot(relative, Along), Vector3.Dot(relative, Across));

    public static TrackFrame From(Quaternion rotation, in LaneTrackComponent track) =>
        new(Vector3.Transform(Vector3.UnitX, rotation), Vector3.Transform(Vector3.UnitZ, rotation), Vector3.Transform(Vector3.UnitY, rotation), track);
}

public static class LaneMath
{
    /// <summary>True when <paramref name="relative"/> (point minus zone centre) is inside the rotated box.</summary>
    public static bool InsideZone(Vector3 relative, Quaternion zoneRotation, Vector3 halfExtents)
    {
        Vector3 local = Vector3.Transform(relative, Quaternion.Inverse(zoneRotation));
        return MathF.Abs(local.X) <= halfExtents.X && MathF.Abs(local.Y) <= halfExtents.Y && MathF.Abs(local.Z) <= halfExtents.Z;
    }

    /// <summary>Moves <paramref name="current"/> toward <paramref name="target"/> by at most <paramref name="maxDelta"/>.</summary>
    public static float MoveTowards(float current, float target, float maxDelta) =>
        MathF.Abs(target - current) <= maxDelta ? target : current + MathF.Sign(target - current) * maxDelta;

    public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDelta)
    {
        Vector3 d = target - current;
        float len = d.Length();
        return len <= maxDelta || len < 1e-6f ? target : current + d / len * maxDelta;
    }

    /// <summary>Rotation about <paramref name="up"/> by <paramref name="yaw"/> radians, from a frame whose forward is <paramref name="forward0"/>.</summary>
    public static Quaternion YawRotation(Vector3 up, float yaw) => Quaternion.CreateFromAxisAngle(up, yaw);

    public static float WrapAngle(float a)
    {
        while (a > MathF.PI) a -= MathF.Tau;
        while (a < -MathF.PI) a += MathF.Tau;
        return a;
    }
}
