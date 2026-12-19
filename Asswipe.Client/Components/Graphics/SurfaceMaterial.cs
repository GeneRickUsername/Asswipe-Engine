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


