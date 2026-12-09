using Asswipe.Engine;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Components.Graphics;

public struct MaterialComponent : IComponent
{
    public ProtoId<DescriptorSetPrototype> DescriptorSetPrototype;
    public DescriptorSet DescriptorSet;
    // Generic list of resource targets (e.g., texture paths, buffer IDs, etc.)
    // Indexed to match the binding order defined in the DescriptorSetPrototype YAML
    public string[] ResourcePaths;

    /// <summary>
    /// Per-instance surface materials for the g-buffer pass. A triangle uses <c>Slots[UV1.x]</c> (clamped to the last
    /// slot). Uploaded every frame next to the instance's world matrix, so entities with different materials still
    /// draw in one instanced call. Null or empty: the mesh draws the old way (albedo texture times vertex colour).
    /// </summary>
    public MaterialSlot[]? Slots;
}
