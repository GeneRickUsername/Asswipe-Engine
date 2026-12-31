using System.Numerics;

namespace Asswipe.Shared.Weapons;

/// <summary>Visual fabrication style for the optional Shell-Glue Spine shroud wrapping complex/multi-barrel weapons.</summary>
public enum ShellSpineStyle : byte
{
    None = 0,
    /// <summary>Welded sheet-metal / stamped housing with crisp bevels.</summary>
    Stamped,
    /// <summary>Billet-machined faceted chassis with structural ribs.</summary>
    Machined,
    /// <summary>Organic grown-metal SDF skin seamlessly flowing over internals.</summary>
    Grown
}

/// <summary>
/// Optional outer receiver shroud ("Shell-Glue Spine") that wraps complex or multi-barrel weapon internals.
/// Functional parts (optics, suppressors, magazines, grips) still snap directly to rails/barrels/receivers —
/// the spine acts purely as outer-shell glue.
/// </summary>
public sealed class WeaponShellSpineSpec
{
    public ShellSpineStyle Style = ShellSpineStyle.None;
    /// <summary>Extra radial padding (m) around wrapped barrels/receivers.</summary>
    public float Padding = 0.012f;
    /// <summary>Smooth-min blending radius (m) for organic / metaball-like shroud transitions.</summary>
    public float BlendRadius = 0.022f;
    /// <summary>Optional control points defining the shell spine envelope in weapon-local coordinates.</summary>
    public List<Vector3> ControlPoints = new();
    /// <summary>Per-node XYZ ellipsoid scale matching <see cref="ControlPoints"/> (defaults to 1,1,1 when shorter).</summary>
    public List<Vector3> ControlScales = new();
}

/// <summary>One modular 3D part placed onto a weapon in the Workbench (saved into the weapon prototype YAML).</summary>
public sealed class ModularWeaponPartSpec
{
    public string Label = string.Empty;
    public string MeshPath = string.Empty;
    public Vector3 Position;
    public Quaternion Rotation = Quaternion.Identity;
    public Vector3 Scale = Vector3.One;
}

/// <summary>
/// Hard-surface floater seam-welding and Shell-Glue Spine SDF helpers for the unified Arms Workbench.
/// Allows modular weapon parts (handles, grips, crossguards, stocks, barrels) to project their open
/// boundary skirt onto the parent receiver and adopt its surface normals for a seamless look.
/// </summary>
public static class WeaponSeamWelder
{
    /// <summary>
    /// Projects a part's open boundary vertices onto a parent surface AABB/capsule and transfers
    /// smoothed surface normals so the seam reads as a continuous machined/forged/grown transition.
    /// </summary>
    public static void ProjectBoundarySkirt(
        Span<Vector3> skirtPositions,
        Span<Vector3> skirtNormals,
        Vector3 parentMin,
        Vector3 parentMax,
        float blendStrength = 0.85f)
    {
        Vector3 center = (parentMin + parentMax) * 0.5f;
        Vector3 half = Vector3.Max((parentMax - parentMin) * 0.5f, new Vector3(1e-4f));

        for (int i = 0; i < skirtPositions.Length; i++)
        {
            Vector3 p = skirtPositions[i];
            Vector3 clamped = Vector3.Clamp(p, parentMin, parentMax);
            Vector3 rel = (clamped - center) / half;

            // Dominant face normal on the parent surface
            Vector3 parentNormal;
            float ax = MathF.Abs(rel.X), ay = MathF.Abs(rel.Y), az = MathF.Abs(rel.Z);
            if (ax >= ay && ax >= az) parentNormal = new Vector3(MathF.Sign(rel.X), 0f, 0f);
            else if (ay >= az) parentNormal = new Vector3(0f, MathF.Sign(rel.Y), 0f);
            else parentNormal = new Vector3(0f, 0f, MathF.Sign(rel.Z));

            skirtPositions[i] = Vector3.Lerp(p, clamped, blendStrength);
            if (i < skirtNormals.Length)
            {
                Vector3 blended = Vector3.Lerp(skirtNormals[i], parentNormal, blendStrength);
                skirtNormals[i] = blended.LengthSquared() > 1e-6f ? Vector3.Normalize(blended) : parentNormal;
            }
        }
    }

    /// <summary>
    /// Smooth-minimum (polynomial smin) used by the Shell-Glue Spine to wrap multiple barrels/receivers
    /// into a single cohesive outer housing.
    /// </summary>
    public static float SmoothMin(float a, float b, float k)
    {
        if (k <= 1e-5f) return MathF.Min(a, b);
        float h = Math.Clamp(0.5f + 0.5f * (b - a) / k, 0f, 1f);
        return b * (1f - h) + a * h - k * h * (1f - h);
    }

    /// <summary>Computes the outer shroud bounds wrapping a set of child component bounding boxes.</summary>
    public static (Vector3 Min, Vector3 Max) ComputeShroudBounds(ReadOnlySpan<(Vector3 Min, Vector3 Max)> parts, float padding)
    {
        if (parts.Length == 0) return (new Vector3(-0.02f, -0.02f, -0.08f), new Vector3(0.02f, 0.03f, 0.14f));
        Vector3 min = parts[0].Min;
        Vector3 max = parts[0].Max;
        for (int i = 1; i < parts.Length; i++)
        {
            min = Vector3.Min(min, parts[i].Min);
            max = Vector3.Max(max, parts[i].Max);
        }
        Vector3 pad = new(MathF.Max(0.002f, padding));
        return (min - pad, max + pad);
    }
}
