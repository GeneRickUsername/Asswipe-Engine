using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Vulkan;

public sealed class VulkanTextureAsset : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;

    public Image Image { get; }
    public DeviceMemory Memory { get; }
    public ImageView ImageView { get; }
    public Sampler Sampler { get; }

    public int RefCount { get; private set; } = 1;
    public Format Format { get; }

    public VulkanTextureAsset(Vk vk, Device device, Image image, DeviceMemory memory, ImageView imageView, Sampler sampler, Format format)
    {
        _vk = vk;
        _device = device;
        Image = image;
        Memory = memory;
        ImageView = imageView;
        Sampler = sampler;
        Format = format;
    }

    public void AddRef() => RefCount++;
    public int ReleaseRef() => --RefCount;

    public unsafe void Dispose()
    {
        if (Sampler.Handle != 0) _vk.DestroySampler(_device, Sampler, null);
        if (ImageView.Handle != 0) _vk.DestroyImageView(_device, ImageView, null);
        if (Image.Handle != 0) _vk.DestroyImage(_device, Image, null);
        if (Memory.Handle != 0) _vk.FreeMemory(_device, Memory, null);
    }
}
