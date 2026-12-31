using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Physics;

/// <summary>
/// A <see cref="BoxTree{T}"/> for each patch of the world that has something in it. Each counts from the middle of its own patch, so
/// boxes far out are as exact as those near the middle of the world, and patches nobody is in cost next to nothing.
/// </summary>
public sealed class PatchedBoxTree<T>
{
    /// <summary>What a float is off by at most in a patch (m). A box is made that much bigger.</summary>
    private const float Rounding = 1e-3f;

    private readonly (Vector3D<double> Middle, BoxTree<T> Tree)[] _patches;

    /// <param name="items">Where the middle of each box is, and half its size along the axes of the world.</param>
    public PatchedBoxTree(IEnumerable<(Vector3D<double> Center, Vector3 Half, T Item)> items)
    {
        _patches = (
            from item in items
            let place = PatchPlace.Of(item.Center)
            group (place.Offset - item.Half - new Vector3(Rounding), place.Offset + item.Half + new Vector3(Rounding), item.Item) by (place.X, place.Y, place.Z) into patch
            select (new Vector3D<double>(patch.Key.X, patch.Key.Y, patch.Key.Z) * PatchPlace.Width, new BoxTree<T>(patch))).ToArray();
    }

    public int Patches => _patches.Length;

    /// <summary>As <see cref="BoxTree{T}.Cast"/>. A tree whose boxes are all off the path is done after one look.</summary>
    public void Cast(in Vector3D<double> origin, Vector3 direction, float distance, Func<T, float, float> hit)
    {
        float left = distance;
        float Shorter(T item, float now) => left = MathF.Min(left, hit(item, now));
        foreach (var (middle, tree) in _patches) tree.Cast((origin - middle).ToFloat(), direction, left, Shorter);
    }
}
