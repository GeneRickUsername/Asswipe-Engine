using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Engine;
using Silk.NET.Windowing;

namespace Asswipe.Client.Graphics;

public class WindowTarget : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;

    public IWindow Window;
    public VulkanSwapchain Swapchain;

    public WindowTarget(IWindow window)
    {
        Window = window;
    }

    public void Initialize()
    {
        Swapchain = new VulkanSwapchain(_vulkan, Window);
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
