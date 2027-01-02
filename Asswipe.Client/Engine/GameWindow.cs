using Silk.NET.Core.Native;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;

namespace Asswipe.Client.Engine;

/// <summary>
/// Owns the GLFW window (via Silk.NET.Windowing's GLFW backend) and its input context.
///
/// GLFW lifecycle used by <see cref="EngineApp"/>:
///   create window (no client API, Vulkan surface) -> register callbacks ->
///   loop { PollEvents (glfwPollEvents) -> update -> render/present (vkQueuePresentKHR acts as the swap) } ->
///   destroy window.
/// </summary>
public sealed class GameWindow : EngineClass, IDisposable
{
    public IWindow Window { get; }
    public IInputContext InputContext { get; private set; } = null!;

    /// <summary>Framebuffer size in pixels (what the swapchain should match).</summary>
    public Vector2D<int> FramebufferSize => Window.FramebufferSize;

    /// <summary>Window size in screen coordinates.</summary>
    public Vector2D<int> Size => Window.Size;

    public bool ShouldClose => Window.IsClosing;

    /// <summary>Raised from the GLFW framebuffer-size callback.</summary>
    public event Action<Vector2D<int>>? FramebufferResized;

    /// <summary>Raised from the GLFW window-close callback.</summary>
    public event Action? CloseRequested;

    public GameWindow(int width, int height, string title)
    {
        Silk.NET.Windowing.Glfw.GlfwWindowing.Use();

        var options = WindowOptions.DefaultVulkan with
        {
            Size = new Vector2D<int>(width, height),
            Title = title,
            IsEventDriven = false,
            ShouldSwapAutomatically = false,
            VSync = false // Present mode is owned by the Vulkan swapchain.
        };

        Window = Silk.NET.Windowing.Window.Create(options);
    }

    /// <summary>Creates the native GLFW window and registers callbacks. Must run on the main thread.</summary>
    public void Initialize()
    {
        Window.Initialize();

        if (Window.VkSurface == null)
            throw new PlatformNotSupportedException("[GameWindow] GLFW reports that Vulkan is not supported on this platform.");

        Window.FramebufferResize += OnFramebufferResize;
        Window.FocusChanged += OnFocusChanged;
        Window.Closing += OnClosing;

        InputContext = Window.CreateInput();
        Input.Attach(InputContext);
        Input.SetWindowFocused(QueryGlfwFocused());
        Input.SetFramebufferSize(Window.FramebufferSize, Window.Size);

        LogInfo($"GLFW window created ({Window.Size.X}x{Window.Size.Y}, framebuffer {Window.FramebufferSize.X}x{Window.FramebufferSize.Y}).");
    }

    /// <summary>glfwPollEvents: dispatches key/char/mouse/scroll/resize/close callbacks for this frame.</summary>
    public void PollEvents() => Window.DoEvents();

    public void RequestClose() => Window.Close();

    /// <summary>Instance extensions GLFW needs to create a VkSurfaceKHR (glfwGetRequiredInstanceExtensions).</summary>
    public unsafe string[] GetRequiredInstanceExtensions()
    {
        byte** names = Window.VkSurface!.GetRequiredExtensions(out uint count);
        return SilkMarshal.PtrToStringArray((nint)names, (int)count);
    }

    /// <summary>glfwCreateWindowSurface.</summary>
    public unsafe SurfaceKHR CreateSurface(Instance instance)
    {
        return Window.VkSurface!.Create<AllocationCallbacks>(instance.ToHandle(), null).ToSurface();
    }

    private unsafe bool QueryGlfwFocused()
    {
        try
        {
            if (Window.Handle == nint.Zero) return false;
            var glfw = Silk.NET.GLFW.GlfwProvider.GLFW.Value;
            return glfw.GetWindowAttrib((Silk.NET.GLFW.WindowHandle*)Window.Handle, Silk.NET.GLFW.WindowAttributeGetter.Focused);
        }
        catch
        {
            return true;
        }
    }

    private void OnFocusChanged(bool focused) => Input.SetWindowFocused(focused);

    private void OnFramebufferResize(Vector2D<int> size)
    {
        Input.SetFramebufferSize(size, Window.Size);
        FramebufferResized?.Invoke(size);
    }

    private void OnClosing() => CloseRequested?.Invoke();

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Input.Detach();
        InputContext?.Dispose();
        Window.FramebufferResize -= OnFramebufferResize;
        Window.FocusChanged -= OnFocusChanged;
        Window.Closing -= OnClosing;
        Window.Reset();
        Window.Dispose();
    }
}
