using Asswipe.Shared.Graphics.Vulkan;
using Silk.NET.Windowing;

namespace Asswipe.Client.Graphics;

public class WindowTarget : IDisposable
{
    public IWindow Window { get; }
    public VulkanSwapchain Swapchain { get; }

    public WindowTarget(VulkanContext context, IWindow window)
    {
        Window = window;
        Swapchain = new VulkanSwapchain(context, window);

        Window.FramebufferResize += size =>
        {
            if (Swapchain != null) Swapchain.IsSizeDirty = true;
        };
    }

    public void Dispose()
    {
        Swapchain.Dispose();
        Window.Dispose();
    }
}
