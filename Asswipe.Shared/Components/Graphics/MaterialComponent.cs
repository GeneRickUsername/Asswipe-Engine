using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;
using Silk.NET.Vulkan;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Graphics;

public struct MaterialComponent : IComponent
{
    public ProtoId<DescriptorSetPrototype> DescriptorSetPrototype;
    /// <summary>
    /// The client's GPU handle, built by <c>MaterialLoadSystem</c>. A property, not a field, so replication (which
    /// copies public fields) never sends it or overwrites the client's own.
    /// </summary>
    [YamlIgnore]
    public DescriptorSet DescriptorSet { get; set; }
    // Generic list of resource targets (e.g., texture paths, buffer IDs, etc.)
    // Indexed to match the binding order defined in the DescriptorSetPrototype YAML
    public List<string>? ResourcePaths;

    /// <summary>
    /// Per-instance surface materials for the g-buffer pass. UV1.x goes from 0 to 1 over the slots: a triangle
    /// uses <c>Slots[UV1.x * Count]</c>. Uploaded every frame next to the instance's world matrix, so entities with different materials still
    /// draw in one instanced call. Null or empty: the mesh draws the old way (albedo texture times vertex colour).
    /// </summary>
    public List<MaterialSlot>? Slots;
}
