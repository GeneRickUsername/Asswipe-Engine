using System.Numerics;
using Asswipe.Client.Engine;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Engine.Extensions;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>Dots on the balls of a clay part: drag one to bend or stretch the part, and scroll over it to make it thicker or thinner.</summary>
public sealed class ClayHandles
{
    private const float PickPixels = 11f, DotSize = 9f;

    private int _hover = -1, _held = -1;
    private Vector3D<double> _grip;

    /// <summary>The mouse is on a dot, so the camera and the picking leave it alone.</summary>
    public bool HasMouse => _held >= 0 || _hover >= 0;

    public void Drop() => _hover = _held = -1;

    /// <summary>True when a ball changes: where it goes, and how many notches the wheel turned.</summary>
    public bool Update(IReadOnlyList<Vector3D<double>> balls, Vector3 forward, bool allow, out int ball, out Vector3D<double> to, out float notches)
    {
        (ball, to, notches) = (-1, default, 0f);
        if (_held >= balls.Count || !Input.IsMouseButtonDown(MouseButton.Left)) _held = -1;
        if (_held < 0) _hover = allow ? Nearest(balls) : -1;
        if (_hover < 0 || _hover >= balls.Count) return false;

        ball = _hover;
        to = balls[ball];
        notches = Input.ScrollDelta.Y;
        bool changed = MathF.Abs(notches) > 1e-4f;
        // It moves along the screen, as deep in it as it was.
        if (!EditorViewport.TryMouseRay(out var from, out var way) || !(Vector3.Dot(way, forward) > 1e-4f)) return changed;
        var under = from + (way * (Vector3.Dot((to - from).ToFloat(), forward) / Vector3.Dot(way, forward))).ToDouble();
        if (Input.IsMouseButtonPressed(MouseButton.Left)) (_held, _grip) = (ball, to - under);
        if (_held < 0) return changed;
        bool moved = (under + _grip - to).LengthSquared > 1e-10;
        to = under + _grip;
        return changed || moved;
    }

    private static int Nearest(IReadOnlyList<Vector3D<double>> balls)
    {
        (float best, int found) = (PickPixels, -1);
        for (int i = 0; i < balls.Count; i++)
            if (EditorViewport.TryProject(balls[i], out var at) && Vector2.Distance(at, Input.MousePosition) is var off && off < best) (best, found) = (off, i);
        return found;
    }

    public void Draw(OverlayPen pen, IReadOnlyList<Vector3D<double>> balls, Vector4 color)
    {
        for (int i = 0; i < balls.Count; i++) pen.Point(balls[i], i == _hover ? Vector4.One : color, i == _hover ? DotSize * 1.4f : DotSize);
    }
}
