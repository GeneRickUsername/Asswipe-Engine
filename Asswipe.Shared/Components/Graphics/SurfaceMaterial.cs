namespace Asswipe.Shared.Components.Graphics;

/// <summary>
/// Surface types the g-buffer shader knows how to shade. The value is also the layer of the material detail texture
/// array (<c>Assets/Textures/Materials/&lt;name&gt;.png</c>), so keep the order in step with
/// <c>VulkanMaterialManager.SurfaceMaterialNames</c> and <c>gbuffer.frag</c>.
/// </summary>
public enum SurfaceMaterial : uint
{
    Flesh = 0,
    Metal = 1,
    Leather = 2,
    Wood = 3,
    Plastic = 4,
    /// <summary>Light goes through, and bends once for each piece of it (<see cref="MaterialSlot.Ior"/>). Colour A is what of each colour a piece lets
    /// through; the other colours aren't used.</summary>
    Glass = 5,
    /// <summary>Hand-troweled adobe, lime stucco, and wattle-and-daub (chalky matte mineral surface with raw clay under damage).</summary>
    Plaster = 6,
    /// <summary>Quarry-cut stone, cobblestone, flagstone, and fired clay tiles (mineral grain with worn-top polish).</summary>
    Stone = 7,
    /// <summary>Trodden village mud and damp alley dirt (matte clods interspersed with glossy wet puddle ruts).</summary>
    Mud = 8,
    /// <summary>Woven threads: shirts, pants, bags.</summary>
    Cloth = 9,
    /// <summary>Rings of iron through each other. Colour B is the dark between them.</summary>
    Mail = 10,
}


