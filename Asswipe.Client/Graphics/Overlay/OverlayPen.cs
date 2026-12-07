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
/// Is anything solid between the camera and a point? <paramref name="origin"/> is where the view ray to the point leaves
/// the near plane, <paramref name="direction"/> is unit length and <paramref name="distance"/> is how far along it the
/// point is. Return true when a mesh (or its collision proxy) is hit before the point.
/// </summary>
public delegate bool OverlayOcclusionTest(Vector3D<double> origin, Vector3 direction, float distance);

/// <summary>
/// Draws 3D overlays (editor wireframes, skeleton links, IK targets, aim and lane lines) as screen-space <b>lines</b>
/// on a widget's <see cref="WidgetCanvasComponent"/>, and switches to <b>points</b> only where a line passes behind a mesh.
///
/// <para>Each segment is clipped to the near plane, projected, and sampled every <see cref="SampleSpacingPx"/> pixels
/// on screen. Every sample is tested with the <see cref="Occlusion"/> callback (a ray from the near plane to the sample).
/// Runs of visible samples are drawn as one line (ending halfway to the first hidden sample); hidden stretches are drawn
/// as a dotted trail every <see cref="OccludedDotSpacingPx"/> pixels, slightly dimmed. With no occlusion callback every
/// segment is a plain line.</para>
///
/// <para>The caller picks the occluders: <see cref="OverlayOcclusion"/> builds the usual callback (map geometry and
/// terrain through the world ray query, characters through their bone colliders).</para>
/// </summary>
public sealed class OverlayPen
{
    public float SampleSpacingPx = 6f;
    public float OccludedDotSpacingPx = 9f;
    public int MaxSamples = 96;
    /// <summary>Colour multiplier (alpha) for the occluded dots.</summary>
    public float OccludedAlpha = 0.8f;
    /// <summary>Occluded dots are this much larger than the line is thick, so they read at a glance.</summary>
    public float OccludedDotScale = 1.6f;
    /// <summary>A hit this close to the sample (m, plus 0.4% of the distance) still counts as visible (surface lines).</summary>
    public float SurfaceTolerance = 0.012f;

    public OverlayOcclusionTest? Occlusion;

    private Entity _canvas = Entity.Null;
    private List<CanvasPrimitive>? _items;
    private Matrix4x4 _viewProj;
    private Matrix4x4 _inverseViewProj;
    private bool _haveInverse;
    private Vector2 _viewport;
    private readonly List<(Vector2 Screen, bool Hidden)> _samples = new();

    /// <summary>Stats for the last frame (tests, debug): lines and dots emitted, samples tested and found hidden.</summary>
    public int LineCount, DotCount, SamplesTested, SamplesHidden;

    public Entity Canvas => _canvas;

    /// <summary>Starts a frame on <paramref name="canvas"/> (adds its canvas component if needed) and clears last frame's shapes.</summary>
    public bool Begin(EntitySystem owner, Entity canvas, OverlayOcclusionTest? occlusion = null)
    {
        _canvas = canvas;
        Occlusion = occlusion;
        LineCount = DotCount = SamplesTested = SamplesHidden = 0;
        _items = null;
        if (!canvas.IsAlive()) return false;
        if (!canvas.Has<WidgetCanvasComponent>()) owner.AddComponent(canvas, new WidgetCanvasComponent());
        ref var c = ref canvas.Get<WidgetCanvasComponent>();
        c.Items ??= new List<CanvasPrimitive>();
        c.Items.Clear();
        _items = c.Items;

        _viewProj = RenderFrameContext.ViewProjectionMatrix;
        _haveInverse = Matrix4x4.Invert(_viewProj, out _inverseViewProj);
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
        Vector4 c = Clip(world.ToFloat());
        if (c.W <= 1e-4f || !float.IsFinite(c.W)) return false;
        screen = ToScreen(c);
        return true;
    }

    /// <summary>Is the world point hidden behind a mesh (per <see cref="Occlusion"/>)?</summary>
    public bool IsHidden(Vector3 world)
    {
        if (Occlusion == null || !_haveInverse) return false;
        Vector4 c = Clip(world);
        if (c.W <= 1e-4f) return false;
        // The view ray through this point leaves the near plane where the same NDC x/y has depth 0.
        Vector4 n = Vector4.Transform(new Vector4(c.X / c.W, c.Y / c.W, 0f, 1f), _inverseViewProj);
        if (MathF.Abs(n.W) < 1e-9f) return false;
        Vector3 near = new Vector3(n.X, n.Y, n.Z) / n.W;
        Vector3 d = world - near;
        float dist = d.Length();
        if (dist < 1e-3f || !float.IsFinite(dist)) return false;
        float slack = SurfaceTolerance + dist * 0.004f;
        if (dist <= slack) return false;
        SamplesTested++;
        bool hidden = Occlusion(near.ToDouble(), d / dist, dist - slack);
        if (hidden) SamplesHidden++;
        return hidden;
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

    /// <summary>A point marker that is drawn hollow-dim when a mesh hides it.</summary>
    public void Marker(Vector3D<double> world, Vector4 color, float size = 6f)
    {
        if (!TryProject(world, out Vector2 s)) return;
        bool hidden = IsHidden(world.ToFloat());
        EmitDot(s, size, hidden ? color with { W = color.W * OccludedAlpha * 0.75f } : color);
    }

    /// <summary>
    /// A world-space segment: a line where it can be seen, points where it runs behind a mesh. Segments behind the camera
    /// are clipped at the near plane.
    /// </summary>
    public void Line(Vector3D<double> a, Vector3D<double> b, Vector4 color, float thickness = 2f)
    {
        if (_items == null || _viewport.X <= 0 || _viewport.Y <= 0) return;
        Vector3 wa = a.ToFloat(), wb = b.ToFloat();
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

        if (Occlusion == null)
        {
            EmitLine(sa, sb, thickness, color);
            return;
        }

        float screenLen = Vector2.Distance(sa, sb);
        int n = Math.Clamp((int)MathF.Ceiling(screenLen / MathF.Max(1f, SampleSpacingPx)), 1, MaxSamples);
        _samples.Clear();
        for (int i = 0; i <= n; i++)
        {
            // Even steps on screen: the world parameter of screen fraction s is perspective-corrected.
            float t = ScreenToSegmentParameter(ca.W, cb.W, i / (float)n);
            Vector3 w = Vector3.Lerp(wa, wb, t);
            _samples.Add((ToScreen(Vector4.Lerp(ca, cb, t)), IsHidden(w)));
        }

        // Visible runs -> lines; hidden runs -> dotted trail.
        Vector4 dim = color with { W = color.W * OccludedAlpha };
        float dotSize = MathF.Max(2.5f, thickness * OccludedDotScale);
        int iRun = 0;
        float sinceDot = float.MaxValue;
        while (iRun < _samples.Count)
        {
            bool hidden = _samples[iRun].Hidden;
            int j = iRun;
            while (j + 1 < _samples.Count && _samples[j + 1].Hidden == hidden) j++;

            if (!hidden)
            {
                // Extend halfway into the neighbouring hidden samples so the line meets the dots.
                Vector2 start = iRun > 0 ? (_samples[iRun - 1].Screen + _samples[iRun].Screen) * 0.5f : _samples[iRun].Screen;
                Vector2 end = j + 1 < _samples.Count ? (_samples[j].Screen + _samples[j + 1].Screen) * 0.5f : _samples[j].Screen;
                EmitLine(start, end, thickness, color);
                sinceDot = float.MaxValue;
            }
            else
            {
                for (int k = iRun; k <= j; k++)
                {
                    float step = k > iRun ? Vector2.Distance(_samples[k].Screen, _samples[k - 1].Screen) : 0f;
                    sinceDot = sinceDot == float.MaxValue ? float.MaxValue : sinceDot + step;
                    if (sinceDot >= OccludedDotSpacingPx || k == j && sinceDot > OccludedDotSpacingPx * 0.5f)
                    {
                        EmitDot(_samples[k].Screen, dotSize, dim);
                        sinceDot = 0f;
                    }
                }
            }
            iRun = j + 1;
        }
    }

    /// <summary>World parameter (0..1) of the point a fraction <paramref name="s"/> of the way along the projected segment.</summary>
    public static float ScreenToSegmentParameter(float wa, float wb, float s)
    {
        float d = s * wa + (1f - s) * wb;
        return MathF.Abs(d) < 1e-9f ? s : Math.Clamp(s * wa / d, 0f, 1f);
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
