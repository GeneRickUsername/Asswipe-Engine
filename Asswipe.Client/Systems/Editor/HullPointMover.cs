using System.Numerics;
using Asswipe.Client.Engine;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Craft;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>Reshapes a hull in the Hull Editor: a click picks one of its corners, and arrows drag it. The other side follows.</summary>
public sealed class HullPointMover
{
    private const float PickPixels = 16f, SamePlace = 0.02f;
    private static readonly Vector4 LineColor = new(0.28f, 0.90f, 1f, 0.5f), PointColor = new(1f, 0.68f, 0.18f, 0.95f);

    private readonly TransformGizmo _gizmo = new() { ShowRotate = false };
    private int _picked = -1;

    public bool On { get; private set; }
    public bool Dragging => _gizmo.Dragging;

    public void Turn(bool on) => (On, _picked) = (on, -1);

    /// <summary>True when the mouse was used.</summary>
    public bool Update(HullCage cage, Vector3D<double> origin, Vector3D<double> eye, bool allow)
    {
        if (_picked >= cage.Vertices.Count) _picked = -1;
        if (_picked >= 0)
        {
            var at = origin + cage.Vertices[_picked].Position.ToDouble();
            var turn = Quaternion.Identity;
            if (_gizmo.Update(ref at, ref turn, eye, allow)) Move(cage, _picked, (at - origin).ToFloat());
            if (_gizmo.Dragging || _gizmo.Hover != TransformGizmo.Handle.None) return true;
        }
        if (!allow || !Input.IsMouseButtonPressed(MouseButton.Left)) return false;
        (float best, int found) = (PickPixels, -1);
        for (int i = 0; i < cage.Vertices.Count; i++)
            if (EditorViewport.TryProject(origin + cage.Vertices[i].Position.ToDouble(), out var screen) && Vector2.Distance(screen, Input.MousePosition) is var off && off < best) (best, found) = (off, i);
        _picked = found;
        return found >= 0;
    }

    /// <summary>Moves a corner, and the one on the other side if there is one.</summary>
    public static void Move(HullCage cage, int index, Vector3 to)
    {
        var was = cage.Vertices[index].Position;
        var flip = new Vector3(-1f, 1f, 1f);
        for (int i = 0; i < cage.Vertices.Count; i++)
        {
            var v = cage.Vertices[i];
            if (i == index) v.Position = MathF.Abs(was.X) < SamePlace ? to with { X = was.X } : to;
            else if (MathF.Abs(was.X) >= SamePlace && Vector3.Distance(v.Position, was * flip) < SamePlace) v.Position = to * flip;
            else continue;
            cage.Vertices[i] = v;
        }
        cage.MarkDirty();
    }

    public void Draw(OverlayPen pen, HullCage cage, Vector3D<double> origin, Vector3D<double> eye)
    {
        foreach (var face in cage.Faces)
            for (int i = 0; i < face.Vertices.Length; i++)
            {
                int a = face.Vertices[i], b = face.Vertices[(i + 1) % face.Vertices.Length];
                // Most edges have a face on both sides.
                if (a < b) pen.Line(origin + cage.Vertices[a].Position.ToDouble(), origin + cage.Vertices[b].Position.ToDouble(), LineColor, 1.4f);
            }
        for (int i = 0; i < cage.Vertices.Count; i++) pen.Point(origin + cage.Vertices[i].Position.ToDouble(), i == _picked ? Vector4.One : PointColor, i == _picked ? 12f : 8f);
        if (_picked >= 0 && _picked < cage.Vertices.Count) _gizmo.Draw(pen, origin + cage.Vertices[_picked].Position.ToDouble(), Quaternion.Identity, eye);
    }
}
