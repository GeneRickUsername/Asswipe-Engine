using System.Numerics;
using Asswipe.Client.Engine;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Engine.Extensions;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// A full transform widget for the editors (position, rotation and optionally scale in one): three axis arrows that move
/// along X/Y/Z, a centre handle that moves in the camera plane, three rings that rotate about X/Y/Z and, with
/// <see cref="ShowScale"/>, three cube tips that scale along the edited object's own X/Y/Z plus an outer ring that scales
/// uniformly. Move and rotate axes follow the edited rotation (<see cref="Local"/>) or the world; scale axes are always
/// the object's own. It keeps a constant size on screen.
///
/// <para>Each frame: <see cref="Update"/> with the current pose (hover, grab, drag; it returns true and the new pose while
/// dragging), then <see cref="Draw"/>. Picking is in screen space (pixels from the projected handles); moving finds the
/// point on the grabbed axis closest to the mouse ray; rotating measures the mouse's angle around the gizmo's centre on
/// screen, so it works from any view, rings seen edge-on included.</para>
///
/// Used by the Animation Editor (IK effector targets) and the Weapon Editor (sockets).
/// </summary>
public sealed class TransformGizmo
{
    public enum Handle { None, MoveX, MoveY, MoveZ, MovePlane, RotateX, RotateY, RotateZ, ScaleX, ScaleY, ScaleZ, ScaleUniform }

    /// <summary>Size on screen as a fraction of the viewport height.</summary>
    public float ScreenSize = 0.13f;
    /// <summary>Axes follow the edited rotation (true) or the world axes (false).</summary>
    public bool Local = true;
    /// <summary>What "the world axes" are: on a planet, east, up and south where the thing is.</summary>
    public Quaternion Frame = Quaternion.Identity;
    public bool ShowMove = true, ShowRotate = true;
    /// <summary>Scale handles (off by default: only editors that pass a scale to <see cref="Update(ref Vector3D{double}, ref Quaternion, ref Vector3, Vector3D{double}, bool)"/> show them).</summary>
    public bool ShowScale;
    /// <summary>Which per-axis scale handles (bits 0..2 = X, Y, Z) are shown when <see cref="ShowScale"/> is set.</summary>
    public int ScaleAxes = 0b111;
    /// <summary>Snap steps (0 = off): metres for moves, degrees for turns, scale units (0.05 = 5%) for scaling.</summary>
    public float MoveSnap, RotateSnapDegrees, ScaleSnap;
    /// <summary>Smallest scale a drag can reach on any axis.</summary>
    public float MinScale = 0.05f;

    // Handle placement, in gizmo sizes: scale cube tips sit past the arrow heads, the uniform ring outside everything.
    private const float ScaleTip = 1.18f, UniformRing = 1.32f;
    public float PickRadiusPx = 9f;

    public Handle Hover { get; private set; }
    public Handle Active { get; private set; }
    public bool Dragging => Active != Handle.None;
    /// <summary>Last drag's movement (m) and turn (degrees) relative to its start (tests, status lines).</summary>
    public Vector3 DragDelta { get; private set; }
    public float DragAngleDegrees { get; private set; }
    /// <summary>Last scale drag's factor relative to its start (1 = unchanged).</summary>
    public float DragScaleFactor { get; private set; } = 1f;

    private Vector3D<double> _startPos;
    private Quaternion _startRot;
    private Vector3 _axis;
    private float _startAlong;
    private Vector3D<double> _planeOffset;
    private Vector3 _planeNormal;
    private float _startScreenAngle;
    private float _accumAngle;
    private float _lastScreenAngle;
    private float _sign;
    private Vector3 _startScale = Vector3.One;
    private float _startScreenDist;

    private static readonly Vector4[] AxisColors =
    {
        new(0.95f, 0.28f, 0.28f, 1f), new(0.35f, 0.9f, 0.35f, 1f), new(0.3f, 0.55f, 1f, 1f)
    };
    private static readonly Vector4 HotColor = new(1f, 0.85f, 0.2f, 1f);
    private static readonly Vector4 CenterColor = new(0.95f, 0.95f, 0.95f, 0.9f);

    /// <summary>World length of the gizmo's arrows at <paramref name="pos"/> (constant on screen).</summary>
    public float WorldSize(Vector3D<double> pos, Vector3D<double> eye)
    {
        float dist = (float)(pos - eye).Length;
        // 45 deg vertical field of view in the editors: half height on screen = dist * tan(22.5 deg).
        return MathF.Max(0.02f, dist * 2f * 0.4142f * ScreenSize);
    }

    public Vector3 Axis(int i, Quaternion rot)
    {
        Vector3 unit = i == 0 ? Vector3.UnitX : i == 1 ? Vector3.UnitY : Vector3.UnitZ;
        return Local ? Vector3.Normalize(Vector3.Transform(unit, rot)) : Vector3.Transform(unit, Frame);
    }

    /// <summary>
    /// Hover, grab and drag. <paramref name="allowInput"/> false (UI under the mouse, another drag) only hovers off.
    /// Returns true when the pose changed this frame.
    /// </summary>
    public bool Update(ref Vector3D<double> pos, ref Quaternion rot, Vector3D<double> eye, bool allowInput)
    {
        var scale = Vector3.One;
        return Update(ref pos, ref rot, ref scale, eye, allowInput);
    }

    /// <summary>
    /// As <see cref="Update(ref Vector3D{double}, ref Quaternion, Vector3D{double}, bool)"/>, with a scale the scale handles
    /// edit (shown when <see cref="ShowScale"/> is set). Returns true when the pose or the scale changed this frame.
    /// </summary>
    public bool Update(ref Vector3D<double> pos, ref Quaternion rot, ref Vector3 scale, Vector3D<double> eye, bool allowInput)
    {
        if (!Dragging) Hover = allowInput ? Pick(pos, rot, eye) : Handle.None;

        if (!Dragging)
        {
            if (allowInput && Hover != Handle.None && Input.IsMouseButtonPressed(MouseButton.Left)) Begin(Hover, pos, rot, eye, scale);
            return false;
        }

        if (!Input.IsMouseButtonDown(MouseButton.Left)) { Active = Handle.None; return false; }
        return Drag(ref pos, ref rot, ref scale, eye);
    }

    /// <summary>Starts a drag on a handle (tests can drive a gizmo without clicking it).</summary>
    public void Begin(Handle handle, Vector3D<double> pos, Quaternion rot, Vector3D<double> eye, Vector3? scale = null)
    {
        Active = handle;
        _startPos = pos;
        _startRot = Quaternion.Normalize(rot);
        _startScale = scale ?? Vector3.One;
        DragDelta = Vector3.Zero;
        DragAngleDegrees = 0f;
        DragScaleFactor = 1f;
        EditorViewport.TryMouseRay(out var ro, out var rd);
        switch (handle)
        {
            case Handle.ScaleX:
            case Handle.ScaleY:
            case Handle.ScaleZ:
                _axis = ScaleAxis(handle - Handle.ScaleX, _startRot);
                _startAlong = ClosestAlongAxis(pos, _axis, ro, rd);
                break;
            case Handle.ScaleUniform:
                EditorViewport.TryProject(pos, out var sc, 100f);
                _startScreenDist = MathF.Max(4f, Vector2.Distance(Input.MousePosition, sc));
                break;
            case Handle.MoveX:
            case Handle.MoveY:
            case Handle.MoveZ:
                _axis = Axis(handle - Handle.MoveX, _startRot);
                _startAlong = ClosestAlongAxis(pos, _axis, ro, rd);
                break;
            case Handle.MovePlane:
                _planeNormal = Vector3.Normalize((eye - pos).ToFloat());
                _planeOffset = IntersectPlane(ro, rd, pos, _planeNormal, out var hit) ? pos - hit : Vector3D<double>.Zero;
                break;
            default:
                _axis = Axis(handle - Handle.RotateX, _startRot);
                EditorViewport.TryProject(pos, out var c, 100f);
                _startScreenAngle = _lastScreenAngle = MathF.Atan2(Input.MousePosition.Y - c.Y, Input.MousePosition.X - c.X);
                _accumAngle = 0f;
                // Screen y points down; turning counter-clockwise about an axis that points at the camera is clockwise on screen.
                _sign = Vector3.Dot(_axis, (eye - pos).ToFloat()) >= 0f ? -1f : 1f;
                break;
        }
    }

    private bool Drag(ref Vector3D<double> pos, ref Quaternion rot, ref Vector3 scale, Vector3D<double> eye)
    {
        if (!EditorViewport.TryMouseRay(out var ro, out var rd)) return false;
        switch (Active)
        {
            case Handle.ScaleX:
            case Handle.ScaleY:
            case Handle.ScaleZ:
            {
                // Dragging the cube tip twice as far from the centre doubles that axis.
                float along = ClosestAlongAxis(_startPos, _axis, ro, rd);
                float reference = WorldSize(_startPos, eye) * ScaleTip;
                float factor = 1f + (along - _startAlong) / reference;
                if (!float.IsFinite(factor)) return false;
                int i = Active - Handle.ScaleX;
                scale = _startScale;
                SetComponent(ref scale, i, SnapScale(Component(_startScale, i) * factor));
                DragScaleFactor = Component(scale, i) / MathF.Max(1e-6f, Component(_startScale, i));
                return true;
            }
            case Handle.ScaleUniform:
            {
                if (!EditorViewport.TryProject(_startPos, out var c, 100f)) return false;
                float factor = Vector2.Distance(Input.MousePosition, c) / _startScreenDist;
                if (!float.IsFinite(factor)) return false;
                // Snap the largest axis; the others keep their proportions.
                float big = MathF.Max(_startScale.X, MathF.Max(_startScale.Y, _startScale.Z));
                float snapped = SnapScale(big * factor);
                factor = snapped / MathF.Max(1e-6f, big);
                scale = Vector3.Max(_startScale * factor, new Vector3(MinScale));
                DragScaleFactor = factor;
                return true;
            }
            case Handle.MoveX:
            case Handle.MoveY:
            case Handle.MoveZ:
            {
                float along = ClosestAlongAxis(_startPos, _axis, ro, rd) - _startAlong;
                if (MoveSnap > 0f) along = MathF.Round(along / MoveSnap) * MoveSnap;
                if (!float.IsFinite(along)) return false;
                DragDelta = _axis * along;
                pos = _startPos + DragDelta.ToDouble();
                return true;
            }
            case Handle.MovePlane:
            {
                if (!IntersectPlane(ro, rd, _startPos, _planeNormal, out var hit)) return false;
                var p = hit + _planeOffset;
                Vector3 d = (p - _startPos).ToFloat();
                if (MoveSnap > 0f)
                {
                    var flat = Vector3.Transform(d, Quaternion.Conjugate(Frame));
                    d = Vector3.Transform(new Vector3(MathF.Round(flat.X / MoveSnap), MathF.Round(flat.Y / MoveSnap), MathF.Round(flat.Z / MoveSnap)) * MoveSnap, Frame);
                }
                DragDelta = d;
                pos = _startPos + d.ToDouble();
                return true;
            }
            default:
            {
                if (!EditorViewport.TryProject(_startPos, out var c, 100f)) return false;
                float a = MathF.Atan2(Input.MousePosition.Y - c.Y, Input.MousePosition.X - c.X);
                float step = a - _lastScreenAngle;
                while (step > MathF.PI) step -= MathF.Tau;
                while (step < -MathF.PI) step += MathF.Tau;
                _accumAngle += step;
                _lastScreenAngle = a;
                float angle = _accumAngle * _sign;
                if (RotateSnapDegrees > 0f)
                {
                    float snap = RotateSnapDegrees * MathF.PI / 180f;
                    angle = MathF.Round(angle / snap) * snap;
                }
                DragAngleDegrees = angle * 180f / MathF.PI;
                rot = Quaternion.Normalize(Quaternion.Concatenate(_startRot, Quaternion.CreateFromAxisAngle(_axis, angle)));
                return true;
            }
        }
    }

    /// <summary>Scale axes are always the object's own (scale is stored in its frame).</summary>
    public static Vector3 ScaleAxis(int i, Quaternion rot) =>
        Vector3.Normalize(Vector3.Transform(i == 0 ? Vector3.UnitX : i == 1 ? Vector3.UnitY : Vector3.UnitZ, rot));

    private float SnapScale(float v)
    {
        if (ScaleSnap > 0f) v = MathF.Round(v / ScaleSnap) * ScaleSnap;
        return MathF.Max(MinScale, v);
    }

    private static float Component(Vector3 v, int i) => i == 0 ? v.X : i == 1 ? v.Y : v.Z;

    private static void SetComponent(ref Vector3 v, int i, float value)
    {
        if (i == 0) v.X = value; else if (i == 1) v.Y = value; else v.Z = value;
    }

    /// <summary>Rotates the pose by <paramref name="degrees"/> about one of the gizmo's axes (nudge buttons).</summary>
    public Quaternion Turn(Quaternion rot, int axis, float degrees) =>
        Quaternion.Normalize(Quaternion.Concatenate(rot, Quaternion.CreateFromAxisAngle(Axis(axis, rot), degrees * MathF.PI / 180f)));

    // -------------------------------------------------------------------------------------------------------------
    // Picking
    // -------------------------------------------------------------------------------------------------------------

    private Handle Pick(Vector3D<double> pos, Quaternion rot, Vector3D<double> eye)
    {
        if (!EditorViewport.TryProject(pos, out var center, 100f)) return Handle.None;
        Vector2 mouse = Input.MousePosition;
        float size = WorldSize(pos, eye);
        Handle best = Handle.None;
        float bestDist = PickRadiusPx;

        if (ShowMove && Vector2.Distance(mouse, center) < PickRadiusPx + 2f) return Handle.MovePlane;

        if (ShowScale)
        {
            // The cube tips win over the arrows and rings they sit next to.
            for (int i = 0; i < 3; i++)
            {
                if ((ScaleAxes & (1 << i)) == 0) continue;
                var tip = pos + (ScaleAxis(i, rot) * size * ScaleTip).ToDouble();
                if (EditorViewport.TryProject(tip, out var s, 100f) && Vector2.Distance(mouse, s) < PickRadiusPx + 3f) return Handle.ScaleX + i;
            }
        }

        if (ShowMove)
        {
            for (int i = 0; i < 3; i++)
            {
                var tip = pos + (Axis(i, rot) * size).ToDouble();
                if (!EditorViewport.TryProject(tip, out var s, 100f)) continue;
                float d = DistanceToSegment(mouse, center + (s - center) * 0.2f, s);
                if (d < bestDist) { bestDist = d; best = Handle.MoveX + i; }
            }
        }

        if (ShowRotate)
        {
            float r = size * 0.8f;
            for (int i = 0; i < 3; i++)
            {
                Vector3 n = Axis(i, rot);
                RingBasis(n, out var u, out var v);
                Vector2 prev = default;
                bool havePrev = false;
                for (int k = 0; k <= 32; k++)
                {
                    float a = MathF.Tau * k / 32;
                    var p = pos + ((MathF.Cos(a) * u + MathF.Sin(a) * v) * r).ToDouble();
                    if (!EditorViewport.TryProject(p, out var s, 100f)) { havePrev = false; continue; }
                    if (havePrev)
                    {
                        float d = DistanceToSegment(mouse, prev, s);
                        if (d < bestDist) { bestDist = d; best = Handle.RotateX + i; }
                    }
                    prev = s;
                    havePrev = true;
                }
            }
        }
        if (ShowScale && UniformRingScreen(pos, eye, out var ringCenter, out float ringRadius))
        {
            float d = MathF.Abs(Vector2.Distance(mouse, ringCenter) - ringRadius);
            if (d < bestDist) { bestDist = d; best = Handle.ScaleUniform; }
        }
        return best;
    }

    /// <summary>The uniform scale ring faces the camera: its centre and radius on screen.</summary>
    private bool UniformRingScreen(Vector3D<double> pos, Vector3D<double> eye, out Vector2 center, out float radius)
    {
        radius = 0f;
        if (!EditorViewport.TryProject(pos, out center, 100f)) return false;
        CameraBasis(pos, eye, out var u, out _);
        if (!EditorViewport.TryProject(pos + (u * WorldSize(pos, eye) * UniformRing).ToDouble(), out var edge, 100f)) return false;
        radius = Vector2.Distance(center, edge);
        return true;
    }

    private static void CameraBasis(Vector3D<double> pos, Vector3D<double> eye, out Vector3 u, out Vector3 v)
    {
        Vector3 toEye = (eye - pos).ToFloat();
        RingBasis(toEye.LengthSquared() > 1e-8f ? Vector3.Normalize(toEye) : Vector3.UnitZ, out u, out v);
    }

    /// <summary>Screen position (px) of a handle, for tests that want to click one.</summary>
    public bool HandleScreenPoint(Handle handle, Vector3D<double> pos, Quaternion rot, Vector3D<double> eye, out Vector2 screen)
    {
        float size = WorldSize(pos, eye);
        Vector3D<double> world = handle switch
        {
            Handle.MoveX or Handle.MoveY or Handle.MoveZ => pos + (Axis(handle - Handle.MoveX, rot) * size * 0.75f).ToDouble(),
            Handle.RotateX or Handle.RotateY or Handle.RotateZ => RingPoint(handle - Handle.RotateX),
            Handle.ScaleX or Handle.ScaleY or Handle.ScaleZ => pos + (ScaleAxis(handle - Handle.ScaleX, rot) * size * ScaleTip).ToDouble(),
            Handle.ScaleUniform => UniformPoint(),
            _ => pos
        };
        return EditorViewport.TryProject(world, out screen, 100f);

        Vector3D<double> RingPoint(int i)
        {
            // The point of the ring that is furthest from the centre on screen (never edge-on behind the centre).
            RingBasis(Axis(i, rot), out var u, out var v);
            EditorViewport.TryProject(pos, out var c, 100f);
            Vector3D<double> bestP = pos;
            float bestD = -1f;
            for (int k = 0; k < 32; k++)
            {
                float a = MathF.Tau * k / 32;
                var p = pos + ((MathF.Cos(a) * u + MathF.Sin(a) * v) * size * 0.8f).ToDouble();
                if (EditorViewport.TryProject(p, out var s, 100f) && Vector2.Distance(s, c) > bestD) { bestD = Vector2.Distance(s, c); bestP = p; }
            }
            return bestP;
        }

        Vector3D<double> UniformPoint()
        {
            CameraBasis(pos, eye, out var u, out var v);
            return pos + (Vector3.Normalize(u + v) * size * UniformRing).ToDouble();
        }
    }

    // -------------------------------------------------------------------------------------------------------------
    // Drawing
    // -------------------------------------------------------------------------------------------------------------

    public void Draw(OverlayPen pen, Vector3D<double> pos, Quaternion rot, Vector3D<double> eye)
    {
        float size = WorldSize(pos, eye);
        Handle hot = Dragging ? Active : Hover;

        if (ShowRotate)
        {
            for (int i = 0; i < 3; i++)
            {
                RingBasis(Axis(i, rot), out var u, out var v);
                bool isHot = hot == Handle.RotateX + i;
                var color = isHot ? HotColor : AxisColors[i] with { W = 0.8f };
                pen.Circle(pos, u, v, size * 0.8f, color, 40, isHot ? 3f : 1.8f);
            }
        }

        if (ShowMove)
        {
            for (int i = 0; i < 3; i++)
            {
                bool isHot = hot == Handle.MoveX + i;
                pen.Arrow(pos + (Axis(i, rot) * size * 0.2f).ToDouble(), pos + (Axis(i, rot) * size).ToDouble(), isHot ? HotColor : AxisColors[i], isHot ? 3.5f : 2.5f, size * 0.18f);
            }
            pen.Point(pos, hot == Handle.MovePlane ? HotColor : CenterColor, 9f);
        }

        if (ShowScale)
        {
            for (int i = 0; i < 3; i++)
            {
                if ((ScaleAxes & (1 << i)) == 0) continue;
                bool isHot = hot == Handle.ScaleX + i;
                var color = isHot ? HotColor : AxisColors[i];
                Vector3 a = ScaleAxis(i, rot);
                var tip = pos + (a * size * ScaleTip).ToDouble();
                // A thin stem from the arrow head (or the centre with no arrows) out to the cube.
                pen.Line(pos + (a * size * (ShowMove ? 1f : 0.2f)).ToDouble(), tip, color with { W = 0.7f }, isHot ? 2.5f : 1.5f);
                Cube(pen, tip, rot, size * 0.06f, color, isHot ? 2.5f : 1.8f);
            }
            CameraBasis(pos, eye, out var cu, out var cv);
            pen.Circle(pos, cu, cv, size * UniformRing, hot == Handle.ScaleUniform ? HotColor : CenterColor with { W = 0.55f }, 48,
                hot == Handle.ScaleUniform ? 3f : 1.5f);
        }
    }

    private static void Cube(OverlayPen pen, Vector3D<double> c, Quaternion rot, float half, Vector4 color, float thickness)
    {
        Span<Vector3D<double>> k = stackalloc Vector3D<double>[8];
        for (int n = 0; n < 8; n++)
            k[n] = c + Vector3.Transform(new Vector3((n & 1) != 0 ? half : -half, (n & 2) != 0 ? half : -half, (n & 4) != 0 ? half : -half), rot).ToDouble();
        ReadOnlySpan<(int, int)> edges = stackalloc (int, int)[] { (0, 1), (2, 3), (4, 5), (6, 7), (0, 2), (1, 3), (4, 6), (5, 7), (0, 4), (1, 5), (2, 6), (3, 7) };
        foreach (var (a, b) in edges) pen.Line(k[a], k[b], color, thickness);
        pen.Point(c, color, 7f);
    }

    // -------------------------------------------------------------------------------------------------------------
    // Math
    // -------------------------------------------------------------------------------------------------------------

    private static void RingBasis(Vector3 n, out Vector3 u, out Vector3 v)
    {
        u = Vector3.Normalize(Vector3.Cross(n, MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        v = Vector3.Cross(n, u);
    }

    /// <summary>Parameter along the axis line (through <paramref name="origin"/>) of its point closest to the ray.</summary>
    private static float ClosestAlongAxis(Vector3D<double> origin, Vector3 axis, Vector3D<double> rayOrigin, Vector3 rayDir)
    {
        Vector3 w = (origin - rayOrigin).ToFloat();
        float a = Vector3.Dot(axis, axis), b = Vector3.Dot(axis, rayDir), c = Vector3.Dot(rayDir, rayDir);
        float d = Vector3.Dot(axis, w), e = Vector3.Dot(rayDir, w);
        float denom = a * c - b * b;
        if (MathF.Abs(denom) < 1e-6f) return 0f; // looking straight down the axis
        return (b * e - c * d) / denom;
    }

    private static bool IntersectPlane(Vector3D<double> origin, Vector3 dir, Vector3D<double> planePoint, Vector3 normal, out Vector3D<double> hit)
    {
        hit = planePoint;
        float denom = Vector3.Dot(normal, dir);
        if (MathF.Abs(denom) < 1e-5f) return false;
        double t = Vector3D.Dot(planePoint - origin, normal.ToDouble()) / denom;
        if (t < 0) return false;
        hit = origin + dir.ToDouble() * t;
        return true;
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float len2 = ab.LengthSquared();
        float t = len2 > 1e-6f ? Math.Clamp(Vector2.Dot(p - a, ab) / len2, 0f, 1f) : 0f;
        return Vector2.Distance(p, a + ab * t);
    }
}
