using System.Numerics;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Shared.Prototypes.Combat;

public class ArmorPlateDefinition
{
    public string Name = "Plate";

    /// <summary>Bone whose collider carries the plate. Empty: every collider in <see cref="Zones"/>.</summary>
    public string Bone = string.Empty;

    /// <summary>Hit zones covered when <see cref="Bone"/> is empty (e.g. both forearms as one bracer entry).</summary>
    public List<HitZone> Zones = new();

    /// <summary>Plate facing, in the bone's rotation frame (e.g. +Z for a breastplate on a +Z-forward rig).</summary>
    public Vector3 Normal = Vector3.UnitZ;

    /// <summary>Half-angle (degrees) of the covered cone around <see cref="Normal"/>. 180 wraps the whole collider.</summary>
    public float CoverageDegrees = 70f;

    /// <summary>Extra slope (degrees) the plate adds to every hit's obliquity (sloped/curved plates deflect more).</summary>
    public float AngleDegrees = 0f;

    /// <summary>Higher is further out. Overlapping plates are resolved outermost first.</summary>
    public int Order = 0;

    /// <summary>Layers, outermost first.</summary>
    public List<ArmorLayerDefinition> Layers = new();

    public bool Covers(string bone, HitZone zone) =>
        Bone.Length > 0 ? string.Equals(Bone, bone, StringComparison.Ordinal) : Zones.Contains(zone);

    /// <summary>True when an outward surface normal (bone frame) lies inside the covered cone.</summary>
    public bool CoversNormal(Vector3 localNormal) => InCone(localNormal, Normal, CoverageDegrees);

    /// <summary>True when a normal is within so many degrees of a facing.</summary>
    public static bool InCone(Vector3 normal, Vector3 facing, float degrees)
    {
        if (degrees >= 179.9f) return true;
        Vector3 n = facing.LengthSquared() > 1e-8f ? Vector3.Normalize(facing) : Vector3.UnitZ;
        return Vector3.Dot(Vector3.Normalize(normal), n) >= MathF.Cos(degrees * MathF.PI / 180f);
    }

    public float TotalThicknessMm => Layers.Sum(l => l.ThicknessMm);
}

