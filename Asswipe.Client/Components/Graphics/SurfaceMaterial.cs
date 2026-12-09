using System.Numerics;

namespace Asswipe.Client.Components.Graphics;

/// <summary>
/// Surface types the g-buffer shader knows how to shade. The value is also the layer of the material detail texture
/// array (<c>Assets/Textures/Materials/&lt;name&gt;.png</c>), so keep the order in step with
/// <see cref="Asswipe.Client.Managers.VulkanMaterialManager.SurfaceMaterialNames"/> and <c>gbuffer.frag</c>.
/// </summary>
public enum SurfaceMaterial : uint
{
    Flesh = 0,
    Metal = 1,
    Leather = 2,
    Wood = 3,
    Plastic = 4,
}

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
