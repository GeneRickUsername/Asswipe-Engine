using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;
using Silk.NET.Vulkan;

namespace Asswipe.Shared.Components.Graphics;

public struct MaterialComponent : IComponent
{
    public ProtoId<DescriptorSetPrototype> DescriptorSetPrototype;
    public DescriptorSet DescriptorSet;
    // Generic list of resource targets (e.g., texture paths, buffer IDs, etc.)
    // Indexed to match the binding order defined in the DescriptorSetPrototype YAML
    public string[] ResourcePaths;
}
