using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Graphics.Overlay;

/// <summary>
/// Draws 3D overlays (editor wireframes, skeleton links, IK targets, aim and lane lines) as screen-space <b>lines</b>
/// on a widget's <see cref="WidgetCanvasComponent"/>.
///
/// <para>Each segment is clipped to the near plane, projected and emitted as one line primitive. There is no visibility
/// test: overlays draw on top of everything, so a line costs two projections whatever is in front of it. (Ray-testing
/// samples along every line against map geometry and bone colliders to swap hidden stretches for dots cost several ms a
/// frame with a few rigs on screen, and was removed.)</para>
/// </summary>
public sealed class OverlayPen
{
    private Entity _canvas = Entity.Null;
    private List<CanvasPrimitive>? _items;
    private Matrix4x4 _viewProj;
    private Vector2 _viewport;

    /// <summary>Stats for the last frame (tests, debug): lines and dots emitted.</summary>
    public int LineCount, DotCount;

    public Entity Canvas => _canvas;

    /// <summary>Starts a frame on <paramref name="canvas"/> (adds its canvas component if needed) and clears last frame's shapes.</summary>
    public bool Begin(EntitySystem owner, Entity canvas)
    {
        _canvas = canvas;
        LineCount = DotCount = 0;
        _items = null;
        if (!canvas.IsAlive()) return false;
        if (!canvas.Has<WidgetCanvasComponent>()) owner.AddComponent(canvas, new WidgetCanvasComponent());
        ref var c = ref canvas.Get<WidgetCanvasComponent>();
        c.Items ??= new List<CanvasPrimitive>();
        c.Items.Clear();
        _items = c.Items;

        _viewProj = RenderFrameContext.ViewProjectionFrom(RenderFrameContext.Eye);
        _viewport = new Vector2(Input.FramebufferSize.X, Input.FramebufferSize.Y);
        return true;
    }

    /// <summary>Clears the canvas (nothing drawn this frame).</summary>
    public static void Clear(Entity canvas)
    {
        if (canvas.IsAlive() && canvas.Has<WidgetCanvasComponent>()) canvas.Get<WidgetCanvasComponent>().Items?.Clear();
    }

    // ---------------------------------------------------------------------------------------------------------
    // Projection
    // ---------------------------------------------------------------------------------------------------------

    private Vector4 Clip(Vector3 world) => Vector4.Transform(new Vector4(world, 1f), _viewProj);

    private Vector2 ToScreen(Vector4 clip) =>
        new((clip.X / clip.W + 1f) * 0.5f * _viewport.X, (clip.Y / clip.W + 1f) * 0.5f * _viewport.Y);

    /// <summary>Screen position (framebuffer px) of a world point, when it is in front of the camera.</summary>
    public bool TryProject(Vector3D<double> world, out Vector2 screen)
    {
        screen = default;
        if (_viewport.X <= 0 || _viewport.Y <= 0) return false;
        Vector4 c = Clip((world - RenderFrameContext.Eye).ToFloat());
        if (c.W <= 1e-4f || !float.IsFinite(c.W)) return false;
        screen = ToScreen(c);
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Shapes
    // ---------------------------------------------------------------------------------------------------------

    private void EmitLine(Vector2 a, Vector2 b, float thickness, Vector4 color)
    {
        if (_items == null) return;
        _items.Add(new CanvasPrimitive { Kind = CanvasPrimitiveKind.Line, A = a, B = b, Size = thickness, Color = color });
        LineCount++;
    }

    private void EmitDot(Vector2 p, float size, Vector4 color)
    {
        if (_items == null) return;
        if (p.X < -size || p.Y < -size || p.X > _viewport.X + size || p.Y > _viewport.Y + size) return;
        _items.Add(new CanvasPrimitive { Kind = CanvasPrimitiveKind.Dot, A = p, Size = size, Color = color });
        DotCount++;
    }

    /// <summary>A point marker: a filled dot (always drawn; it is a marker, not a line).</summary>
    public void Point(Vector3D<double> world, Vector4 color, float size = 6f)
    {
        if (TryProject(world, out Vector2 s)) EmitDot(s, size, color);
    }

    /// <summary>
    /// A world-space segment, drawn as one screen-space line. Segments behind the camera are clipped at the near plane.
    /// </summary>
    public void Line(Vector3D<double> a, Vector3D<double> b, Vector4 color, float thickness = 2f)
    {
        if (_items == null || _viewport.X <= 0 || _viewport.Y <= 0) return;
        Vector3 wa = (a - RenderFrameContext.Eye).ToFloat(), wb = (b - RenderFrameContext.Eye).ToFloat();
        Vector4 ca = Clip(wa), cb = Clip(wb);
        const float nearW = 1e-3f;
        if (ca.W <= nearW && cb.W <= nearW) return;
        // Clip to w > nearW.
        if (ca.W <= nearW || cb.W <= nearW)
        {
            float t = (nearW - ca.W) / (cb.W - ca.W);
            Vector3 w = Vector3.Lerp(wa, wb, t);
            Vector4 cw = Vector4.Lerp(ca, cb, t);
            if (ca.W <= nearW) { wa = w; ca = cw; } else { wb = w; cb = cw; }
        }

        Vector2 sa = ToScreen(ca), sb = ToScreen(cb);
        if (!float.IsFinite(sa.X) || !float.IsFinite(sb.X)) return;
        // Entirely off one side of the screen: nothing to draw.
        float m = 8f + thickness;
        if ((sa.X < -m && sb.X < -m) || (sa.Y < -m && sb.Y < -m) || (sa.X > _viewport.X + m && sb.X > _viewport.X + m) || (sa.Y > _viewport.Y + m && sb.Y > _viewport.Y + m))
            return;

        EmitLine(sa, sb, thickness, color);
    }

    /// <summary>Connected segments through <paramref name="points"/> (closed when asked).</summary>
    public void Polyline(ReadOnlySpan<Vector3D<double>> points, Vector4 color, float thickness = 2f, bool closed = false)
    {
        for (int i = 1; i < points.Length; i++) Line(points[i - 1], points[i], color, thickness);
        if (closed && points.Length > 2) Line(points[^1], points[0], color, thickness);
    }

    /// <summary>A circle (or arc) of <paramref name="radius"/> around <paramref name="center"/> in the plane spanned by u/v.</summary>
    public void Circle(Vector3D<double> center, Vector3 u, Vector3 v, float radius, Vector4 color, int segments = 24, float thickness = 2f,
        float arcStart = 0f, float arc = MathF.Tau)
    {
        int n = Math.Max(3, segments);
        Vector3D<double> prev = center + ((MathF.Cos(arcStart) * u + MathF.Sin(arcStart) * v) * radius).ToDouble();
        for (int i = 1; i <= n; i++)
        {
            float a = arcStart + arc * i / n;
            var p = center + ((MathF.Cos(a) * u + MathF.Sin(a) * v) * radius).ToDouble();
            Line(prev, p, color, thickness);
            prev = p;
        }
    }

    /// <summary>An arrow: shaft plus a two-stroke head that faces the camera's side.</summary>
    public void Arrow(Vector3D<double> from, Vector3D<double> to, Vector4 color, float thickness = 2f, float headLength = 0.08f)
    {
        Line(from, to, color, thickness);
        Vector3 d = (to - from).ToFloat();
        float len = d.Length();
        if (len < 1e-4f) return;
        d /= len;
        Vector3 side = Vector3.Cross(d, MathF.Abs(d.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        side = Vector3.Normalize(side);
        float h = MathF.Min(headLength, len * 0.4f);
        Line(to, to - (d * h - side * h * 0.45f).ToDouble(), color, thickness);
        Line(to, to - (d * h + side * h * 0.45f).ToDouble(), color, thickness);
    }

    /// <summary>A small RGB axis tripod for a transform (X red, Y green, Z blue).</summary>
    public void Axes(Vector3D<double> origin, Quaternion rotation, float length, float thickness = 2f, float alpha = 1f)
    {
        Line(origin, origin + (Vector3.Transform(Vector3.UnitX, rotation) * length).ToDouble(), new Vector4(0.95f, 0.25f, 0.25f, alpha), thickness);
        Line(origin, origin + (Vector3.Transform(Vector3.UnitY, rotation) * length).ToDouble(), new Vector4(0.35f, 0.9f, 0.35f, alpha), thickness);
        Line(origin, origin + (Vector3.Transform(Vector3.UnitZ, rotation) * length).ToDouble(), new Vector4(0.3f, 0.55f, 1f, alpha), thickness);
    }
}
