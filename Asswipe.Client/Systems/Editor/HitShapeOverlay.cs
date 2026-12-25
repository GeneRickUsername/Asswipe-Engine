using System.Numerics;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>Draws a weapon's hit shapes in the Weapon Editor.</summary>
public static class HitShapeOverlay
{
    public delegate bool SocketAt(int index, out Vector3D<double> position, out Quaternion rotation);

    private static readonly Vector4 ShapeColor = new(1f, 0.55f, 0.15f, 0.6f);
    private static readonly Vector4 ShapeActiveColor = new(1f, 0.95f, 0.2f, 1f);

    /// <summary>The weapon's hit shapes in the viewport: the swing's capsules and points, the selected one bright and thick.</summary>
    public static void Draw(OverlayPen pen, WeaponDefinitionPrototype def, int selected, SocketAt at)
    {
        for (int i = 0; i < def.HitShapes.Count; i++)
        {
            var h = def.HitShapes[i];
            int a = def.Sockets.FindIndex(s => string.Equals(s.Name, h.From, StringComparison.OrdinalIgnoreCase));
            if (a < 0 || !at(a, out var pa, out _)) continue;
            var pb = pa;
            if (!h.IsPoint)
            {
                int b = def.Sockets.FindIndex(s => string.Equals(s.Name, h.To, StringComparison.OrdinalIgnoreCase));
                if (b < 0 || !at(b, out pb, out _)) continue;
            }
            bool active = i == selected;
            var color = active ? ShapeActiveColor : ShapeColor;
            float width = active ? 3f : 1.5f;
            Vector3 axis = (pb - pa).ToFloat();
            axis = axis.LengthSquared() > 1e-8f ? Vector3.Normalize(axis) : Vector3.UnitY;
            Vector3 u = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            Vector3 v = Vector3.Cross(axis, u);
            float r = h.Radius;
            if (!h.IsPoint)
            {
                // The sides of the capsule and rings at both ends and the middle.
                foreach (var d in new[] { u, -u, v, -v })
                    pen.Line(pa + (d * r).ToDouble(), pb + (d * r).ToDouble(), color, width);
            }
            foreach (var c in h.IsPoint ? new[] { pa } : new[] { pa, pb, pa + (pb - pa) * 0.5 })
                for (int k = 0; k < 16; k++)
                {
                    float a0 = k * MathF.Tau / 16f, a1 = (k + 1) * MathF.Tau / 16f;
                    pen.Line(c + ((u * MathF.Cos(a0) + v * MathF.Sin(a0)) * r).ToDouble(), c + ((u * MathF.Cos(a1) + v * MathF.Sin(a1)) * r).ToDouble(), color, width);
                }
            pen.Point(pa, color, active ? 8f : 5f);
            if (!h.IsPoint) pen.Point(pb, color, active ? 8f : 5f);
        }
    }
}
