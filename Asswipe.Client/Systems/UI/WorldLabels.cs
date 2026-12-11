using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.UI;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// Helpers for widgets pinned to points in the world (overhead tags, damage numbers): projecting with this frame's camera,
/// and moving an already laid-out widget tree to a new screen spot without waiting a frame for WidgetLayoutSystem.
/// </summary>
public static class WorldLabels
{
    /// <summary>
    /// Screen position (framebuffer px, +Y down) of a world point with the frame's view-projection, and its distance in front
    /// of the camera. False when it is behind the camera or there is no framebuffer.
    /// </summary>
    public static bool TryProject(Vector3D<double> world, out Vector2 screen, out float depth)
    {
        screen = default; depth = 0f;
        var viewport = new Vector2(Input.FramebufferSize.X, Input.FramebufferSize.Y);
        if (viewport.X <= 0 || viewport.Y <= 0) return false;
        Vector4 c = Vector4.Transform(new Vector4(world.ToFloat(), 1f), RenderFrameContext.ViewProjectionMatrix);
        if (c.W <= 0.05f || !float.IsFinite(c.W)) return false;
        screen = new Vector2((c.X / c.W + 1f) * 0.5f * viewport.X, (c.Y / c.W + 1f) * 0.5f * viewport.Y);
        depth = c.W;
        return float.IsFinite(screen.X) && float.IsFinite(screen.Y);
    }

    /// <summary>True when a rect overlaps the framebuffer.</summary>
    public static bool OnScreen(Vector2 topLeft, Vector2 size)
    {
        var viewport = new Vector2(Input.FramebufferSize.X, Input.FramebufferSize.Y);
        return topLeft.X + size.X >= 0f && topLeft.Y + size.Y >= 0f && topLeft.X <= viewport.X && topLeft.Y <= viewport.Y;
    }

    /// <summary>
    /// Moves a laid-out widget and its subtree so its computed top-left is <paramref name="topLeft"/> (this frame's draw),
    /// and stores the matching <see cref="WidgetRectComponent.Position"/> for the next layout (anchors at the top-left).
    /// </summary>
    public static void MoveTo(Entity widget, Vector2 topLeft, Vector2 position)
    {
        if (!widget.IsAlive() || !widget.Has<WidgetRectComponent>()) return;
        ref var rect = ref widget.Get<WidgetRectComponent>();
        rect.Position = position;
        Shift(widget, topLeft - rect.ComputedPosition);
    }

    private static void Shift(Entity widget, Vector2 delta)
    {
        if (delta == Vector2.Zero) return;
        ref var rect = ref widget.Get<WidgetRectComponent>();
        rect.ComputedPosition += delta;
        if (!widget.Has<WidgetComponent>()) return;
        foreach (var child in widget.Get<WidgetComponent>().Children)
            if (child.IsAlive() && child.Has<WidgetRectComponent>()) Shift(child, delta);
    }
}
