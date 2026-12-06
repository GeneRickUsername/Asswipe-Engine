using System.Reflection;
using Arch.Core;

namespace Asswipe.Shared.Engine;

public enum ExecutionPhase
{
    PrePhysics,
    Main,
    Physics,
    PostPhysics,
    Render,
    Shadow,

    /// <summary>
    /// Screen-space passes recorded after <see cref="Render"/> into the same frame command buffer
    /// (e.g. widgets drawn on top of the lit swapchain image).
    /// </summary>
    Overlay
}

