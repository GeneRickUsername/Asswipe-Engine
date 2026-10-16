using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Vulkan;

public sealed class VulkanMaterialAsset : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly DescriptorPool _descriptorPool;

    public DescriptorSet MaterialDescriptorSet { get; private set; }
    public uint AlbedoTextureId { get; private set; }
    public uint NormalTextureId { get; private set; }

    public int RefCount { get; private set; } = 1;

    public VulkanMaterialAsset(
        Vk vk,
        Device device,
        DescriptorPool descriptorPool,
        DescriptorSet descriptorSet,
        uint albedoId,
        uint normalId)
    {
        _vk = vk;
        _device = device;
        _descriptorPool = descriptorPool;
        MaterialDescriptorSet = descriptorSet;
        AlbedoTextureId = albedoId;
        NormalTextureId = normalId;
    }

    public void AddRef() => RefCount++;
    public int ReleaseRef() => --RefCount;

    public void Dispose()
    {
        unsafe
        {
            // Free descriptor set explicitly if pool isn't using VK_DESCRIPTOR_POOL_CREATE_FREE_DESCRIPTOR_SET_BIT
            if (MaterialDescriptorSet.Handle != 0 && _descriptorPool.Handle != 0)
            {
                var ds = MaterialDescriptorSet;
                _vk.FreeDescriptorSets(_device, _descriptorPool, 1, &ds);
            }
        }
    }
}
