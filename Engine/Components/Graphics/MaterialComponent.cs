using Asswipe.Engine.Prototypes;
using Asswipe.Engine.YAML;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Components.Graphics;

public struct MaterialComponent : IComponent
{
    public ProtoId<DescriptorSetPrototype> DescriptorSetPrototype;
    public DescriptorSet DescriptorSet;
    // Generic list of resource targets (e.g., texture paths, buffer IDs, etc.)
    // Indexed to match the binding order defined in the DescriptorSetPrototype YAML
    public string[] ResourcePaths;
}