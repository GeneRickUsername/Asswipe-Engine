using Asswipe.Client.Graphics.Vulkan;
using Silk.NET.Windowing;

namespace Asswipe.Client.Graphics;

public class WindowTarget : IDisposable
{

    public IWindow Window;
    public VulkanSwapchain Swapchain;

    public WindowTarget(VulkanContext vulkan, IWindow window)
    {
        Window = window;
        Swapchain = new VulkanSwapchain(vulkan, Window);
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
