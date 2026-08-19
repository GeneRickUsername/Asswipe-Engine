using Silk.NET.Vulkan;

namespace Asswipe.Engine.Graphics.Vulkan;

public sealed class VulkanTextureAsset : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;

    public Image Image { get; }
    public DeviceMemory Memory { get; }
    public ImageView ImageView { get; }
    public Sampler Sampler { get; }

    public VulkanTextureAsset(Vk vk, Device device, Image image, DeviceMemory memory, ImageView imageView, Sampler sampler)
    {
        _vk = vk; _device = device;
        Image = image; Memory = memory; ImageView = imageView; Sampler = sampler;
    }

    public unsafe void Dispose()
    {
        _vk.DestroySampler(_device, Sampler, null);
        _vk.DestroyImageView(_device, ImageView, null);
        _vk.DestroyImage(_device, Image, null);
        _vk.FreeMemory(_device, Memory, null);
    }
}

// --- VulkanMaterialAsset.cs ---
public sealed class VulkanMaterialAsset : IDisposable
{
    public DescriptorSet MaterialDescriptorSet { get; }
    public uint AlbedoTextureId { get; }
    public uint NormalTextureId { get; }

    public VulkanMaterialAsset(DescriptorSet descriptorSet, uint albedoId, uint normalId)
    {
        MaterialDescriptorSet = descriptorSet;
        AlbedoTextureId = albedoId;
        NormalTextureId = normalId;
    }

    public void Dispose() { /* Descriptor sets are freed via pool reset */ }
}