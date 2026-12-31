using System.Numerics;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>A corner of a triangle of a <see cref="PartSkin"/>: a point, and what the two sides of a UV seam don't share there.</summary>
/// <param name="Area">Which area of the creature's UV map it is in.</param>
public readonly record struct PartCorner(int Point, Vector3 Normal, Vector2 Uv, Vector2 Slot, Vector2 Detail, int Area)
{
    public static PartCorner Between(in PartCorner a, in PartCorner b, float t, int point) => new(point, Vector3.Lerp(a.Normal, b.Normal, t),
        Vector2.Lerp(a.Uv, b.Uv, t), a.Slot, Vector2.Lerp(a.Detail, b.Detail, t), a.Area);
}
