using System.Numerics;

namespace Asswipe.Shared.Components.Graphics;

/// <summary>
/// One material slot of a mesh. Triangles pick a slot through UV1.x; the shader resolves the surface type and blends
/// the three colours through the detail texture's masks (R = colour B weight, G = colour C weight, B = grain).
/// </summary>
public struct MaterialSlot
{
    public SurfaceMaterial Type;

    /// <summary>Base colour (linear RGB, 0..1).</summary>
    public Vector3 ColorA;

    /// <summary>Second colour, painted where the detail texture's red mask is set (stripes, veins, grain, trim).</summary>
    public Vector3 ColorB;

    /// <summary>Third colour, painted where the detail texture's green mask is set (spots, knots, wear patches).</summary>
    public Vector3 ColorC;

    /// <summary>0..1. Grime and stains over the whole surface: darkens, desaturates and dulls it.</summary>
    public float Dirty;

    /// <summary>0..1. Scratches, cuts and dents (masked by the damage layer of the effect texture on UV0).</summary>
    public float Damage;

    /// <summary>0..1. Dirt and mud caked on (masked by the dirt layer of the effect texture on UV0).</summary>
    public float Dirt;

    /// <summary>How brightly it shines in its own colour, as <see cref="GlowComponent.Strength"/>. 0: not at all.</summary>
    public float Glow;

    public MaterialSlot(SurfaceMaterial type, Vector3 colorA, Vector3 colorB, Vector3 colorC, float dirty = 0f, float damage = 0f, float dirt = 0f)
    {
        Type = type;
        ColorA = colorA;
        ColorB = colorB;
        ColorC = colorC;
        Dirty = dirty;
        Damage = damage;
        Dirt = dirt;
    }
}

