using System.Numerics;
using Asswipe.Client.Engine;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Engine.Extensions;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// A full transform widget for the editors (position and rotation in one): three axis arrows that move along X/Y/Z,
/// a centre handle that moves in the camera plane, and three rings that rotate about X/Y/Z. Axes follow the edited
/// rotation (<see cref="Local"/>) or the world. It keeps a constant size on screen.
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
    public enum Handle { None, MoveX, MoveY, MoveZ, MovePlane, RotateX, RotateY, RotateZ }

    /// <summary>Size on screen as a fraction of the viewport height.</summary>
    public float ScreenSize = 0.13f;
    /// <summary>Axes follow the edited rotation (true) or the world axes (false).</summary>
    public bool Local = true;
    public bool ShowMove = true, ShowRotate = true;
    /// <summary>Snap steps (0 = off): metres for moves, degrees for turns.</summary>
    public float MoveSnap, RotateSnapDegrees;
    public float PickRadiusPx = 9f;

    public Handle Hover { get; private set; }
    public Handle Active { get; private set; }
    public bool Dragging => Active != Handle.None;
    /// <summary>Last drag's movement (m) and turn (degrees) relative to its start (tests, status lines).</summary>
    public Vector3 DragDelta { get; private set; }
    public float DragAngleDegrees { get; private set; }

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
        return Local ? Vector3.Normalize(Vector3.Transform(unit, rot)) : unit;
    }

    /// <summary>
    /// Hover, grab and drag. <paramref name="allowInput"/> false (UI under the mouse, another drag) only hovers off.
    /// Returns true when the pose changed this frame.
    /// </summary>
    public bool Update(ref Vector3D<double> pos, ref Quaternion rot, Vector3D<double> eye, bool allowInput)
    {
        if (!Dragging) Hover = allowInput ? Pick(pos, rot, eye) : Handle.None;

        if (!Dragging)
        {
            if (allowInput && Hover != Handle.None && Input.IsMouseButtonPressed(MouseButton.Left)) Begin(Hover, pos, rot, eye);
            return false;
        }

        if (!Input.IsMouseButtonDown(MouseButton.Left)) { Active = Handle.None; return false; }
        return Drag(ref pos, ref rot, eye);
    }

    /// <summary>Starts a drag on a handle (tests can drive a gizmo without clicking it).</summary>
    public void Begin(Handle handle, Vector3D<double> pos, Quaternion rot, Vector3D<double> eye)
    {
        Active = handle;
        _startPos = pos;
        _startRot = Quaternion.Normalize(rot);
        DragDelta = Vector3.Zero;
        DragAngleDegrees = 0f;
        EditorViewport.TryMouseRay(out var ro, out var rd);
        switch (handle)
        {
            case Handle.MoveX: case Handle.MoveY: case Handle.MoveZ:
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

    private bool Drag(ref Vector3D<double> pos, ref Quaternion rot, Vector3D<double> eye)
    {
        if (!EditorViewport.TryMouseRay(out var ro, out var rd)) return false;
        switch (Active)
        {
            case Handle.MoveX: case Handle.MoveY: case Handle.MoveZ:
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
                if (MoveSnap > 0f) d = new Vector3(MathF.Round(d.X / MoveSnap), MathF.Round(d.Y / MoveSnap), MathF.Round(d.Z / MoveSnap)) * MoveSnap;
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
        return best;
    }

    /// <summary>Screen position (px) of a handle, for tests that want to click one.</summary>
    public bool HandleScreenPoint(Handle handle, Vector3D<double> pos, Quaternion rot, Vector3D<double> eye, out Vector2 screen)
    {
        float size = WorldSize(pos, eye);
        Vector3D<double> world = handle switch
        {
            Handle.MoveX or Handle.MoveY or Handle.MoveZ => pos + (Axis(handle - Handle.MoveX, rot) * size * 0.75f).ToDouble(),
            Handle.RotateX or Handle.RotateY or Handle.RotateZ => RingPoint(handle - Handle.RotateX),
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
    }

    // -------------------------------------------------------------------------------------------------------------
    // Drawing
    // -------------------------------------------------------------------------------------------------------------

    public void Draw(OverlayPen pen, Vector3D<double> pos, Quaternion rot, Vector3D<double> eye)
    {
        var saved = pen.Occlusion;
        pen.Occlusion = null; // the gizmo is always on top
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
        pen.Occlusion = saved;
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
