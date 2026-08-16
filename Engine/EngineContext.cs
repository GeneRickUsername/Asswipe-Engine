using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.YAML;
using Silk.NET.Vulkan;

namespace Asswipe.Engine;
public class EngineContext
{
    public Vk Vk { get; init; } = null!;
    public VulkanMeshManager MeshManager { get; init; } = null!;
    public PrototypeManager PrototypeManager { get; init; } = null!;
    public ComponentRegistry ComponentRegistry { get; init; } = null!;
};