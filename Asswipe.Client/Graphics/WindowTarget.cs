using Asswipe.Client.Graphics.Vulkan;

namespace Asswipe.Client.Graphics;

public class WindowTarget : IDisposable
{
    public VulkanSwapchain Swapchain;

    // Track dimensions manually
    private uint _width;
    private uint _height;

    public WindowTarget(VulkanContext vulkan, uint width, uint height)
    {
        _width = width;
        _height = height;
        Swapchain = new VulkanSwapchain(vulkan, width, height);
    }

    public void Resize(uint width, uint height)
    {
        if (width == 0 || height == 0) return;

        if (_width != width || _height != height)
        {
            _width = width;
            _height = height;
            Swapchain.SetDimensions(width, height);
        }
    }

    public void Dispose()
    {
        Swapchain.Dispose();
    }
}