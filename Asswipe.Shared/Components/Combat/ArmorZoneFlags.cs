using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Granular non-exclusive body sub-zone coverage flags for modular armor layering.
/// Two armor items can be worn simultaneously whenever <c>(worn &amp; candidate) == ArmorZoneFlags.None</c>
/// (for example, a Skull Cap covering <see cref="HeadCrown"/>|<see cref="HeadBack"/> + a Gas Mask covering <see cref="HeadFace"/>|<see cref="HeadJaw"/>).
/// </summary>
[Flags]
public enum ArmorZoneFlags : uint
{
    None       = 0,
    // Head sub-zones
    HeadCrown  = 1u << 0,
    HeadBack   = 1u << 1,
    HeadFace   = 1u << 2,
    HeadJaw    = 1u << 3,
    HeadEars   = 1u << 4,
    // Torso sub-zones
    TorsoFront = 1u << 5,
    TorsoBack  = 1u << 6,
    TorsoSideL = 1u << 7,
    TorsoSideR = 1u << 8,
    Neck       = 1u << 9,
    Pelvis     = 1u << 10,
    // Limb sub-zones
    ShoulderL  = 1u << 11,
    ShoulderR  = 1u << 12,
    ArmL       = 1u << 13,
    ArmR       = 1u << 14,
    LegL       = 1u << 15,
    LegR       = 1u << 16,

    // Common presets
    SkullCap   = HeadCrown | HeadBack,
    GasMask    = HeadFace | HeadJaw,
    FullHelmet = HeadCrown | HeadBack | HeadFace | HeadJaw | HeadEars,
    Cuirass    = TorsoFront | TorsoBack | TorsoSideL | TorsoSideR
}

/// <summary>
/// Auto-generated oriented convex hull for a sculpted or non-uniformly scaled armor piece.
/// Enables fast ballistic ray intersection with accurate surface obliquity and independent per-piece damage layers.
/// </summary>
public readonly struct ArmorConvexHull
{
    public readonly Vector3 Center;
    public readonly Vector3 HalfExtents;
    public readonly Quaternion Rotation;
    public readonly float ThicknessMm;
    public readonly string MaterialId;

    public ArmorConvexHull(Vector3 center, Vector3 halfExtents, Quaternion rotation, float thicknessMm, string materialId)
    {
        Center = center;
        HalfExtents = Vector3.Max(halfExtents, new Vector3(0.005f));
        Rotation = rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(rotation) : Quaternion.Identity;
        ThicknessMm = MathF.Max(0.5f, thicknessMm);
        MaterialId = materialId;
    }

    /// <summary>Returns true if a candidate armor item does not conflict with already-occupied sub-zones.</summary>
    public static bool CanWearTogether(ArmorZoneFlags occupied, ArmorZoneFlags candidate) =>
        (occupied & candidate) == ArmorZoneFlags.None;

    /// <summary>Auto-generates a tight convex hull from an <see cref="ArmorHarnessPart"/> and its non-uniform XYZ scale.</summary>
    public static ArmorConvexHull FromPart(ArmorHarnessPart part, Vector3 baseHalfExtents, float thicknessMm = 12f, string materialId = "Steel")
    {
        Vector3 scaled = Vector3.Max(Vector3.Abs(part.Scale), new Vector3(0.05f)) * baseHalfExtents;
        return new ArmorConvexHull(part.Offset, scaled, part.SafeRotation, thicknessMm, materialId);
    }

    /// <summary>
    /// Intersects a ray against this armor piece's oriented convex hull, returning entry distance, surface normal,
    /// and obliquity-adjusted effective armor thickness (mm) for ballistic penetration checks.
    /// </summary>
    public bool Raycast(Vector3 rayOrigin, Vector3 rayDir, float maxDist, out float hitDist, out Vector3 hitNormal, out float effectiveThicknessMm)
    {
        hitDist = 0f;
        hitNormal = Vector3.UnitY;
        effectiveThicknessMm = ThicknessMm;

        Quaternion invRot = Quaternion.Conjugate(Rotation);
        Vector3 o = Vector3.Transform(rayOrigin - Center, invRot);
        Vector3 d = Vector3.Transform(rayDir, invRot);

        float tMin = 0f;
        float tMax = maxDist;
        Vector3 localNormal = Vector3.Zero;

        for (int axis = 0; axis < 3; axis++)
        {
            float orig = axis == 0 ? o.X : axis == 1 ? o.Y : o.Z;
            float dir = axis == 0 ? d.X : axis == 1 ? d.Y : d.Z;
            float ext = axis == 0 ? HalfExtents.X : axis == 1 ? HalfExtents.Y : HalfExtents.Z;

            if (MathF.Abs(dir) < 1e-6f)
            {
                if (orig < -ext || orig > ext) return false;
            }
            else
            {
                float inv = 1f / dir;
                float t1 = (-ext - orig) * inv;
                float t2 = (ext - orig) * inv;
                float sign = -1f;
                if (t1 > t2) { (t1, t2) = (t2, t1); sign = 1f; }
                if (t1 > tMin)
                {
                    tMin = t1;
                    localNormal = axis == 0 ? new Vector3(sign, 0, 0) : axis == 1 ? new Vector3(0, sign, 0) : new Vector3(0, 0, sign);
                }
                if (t2 < tMax) tMax = t2;
                if (tMin > tMax) return false;
            }
        }

        if (tMin < 0f || tMin > maxDist) return false;
        hitDist = tMin;
        hitNormal = localNormal.LengthSquared() > 1e-6f
            ? Vector3.Normalize(Vector3.Transform(localNormal, Rotation))
            : -Vector3.Normalize(rayDir);
        float cosTheta = MathF.Max(0.12f, MathF.Abs(Vector3.Dot(Vector3.Normalize(rayDir), hitNormal)));
        effectiveThicknessMm = ThicknessMm / cosTheta;
        return true;
    }
}
