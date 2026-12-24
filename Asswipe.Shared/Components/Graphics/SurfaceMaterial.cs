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
    /// <summary>Light goes through, and bends once for each piece of it (<see cref="MaterialSlot.Bend"/>). Colour A is what of each colour a piece lets
    /// through; the other colours aren't used.</summary>
    Glass = 5,
}


