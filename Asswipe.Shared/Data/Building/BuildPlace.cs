using Silk.NET.Maths;
using System.Numerics;
using Asswipe.Shared.Data.Blocks;

namespace Asswipe.Shared.Data.Building;

/// <summary>Where someone works: on a side of a cell of a ship, on something loose, or on bare ground.</summary>
/// <param name="Grid">The ship; none on the ground or on an item.</param>
/// <param name="Item">The loose thing.</param>
/// <param name="Point">Where the hands go, in the world.</param>
/// <param name="Edge">On a ship: the edge of that side nearest to the point.</param>
/// <param name="Yaw">On the ground: which way the new ship lies.</param>
public readonly record struct BuildPlace(Entity Grid, BlockCell Cell, BlockSide Side, Entity Item, Vector3D<double> Point, float Yaw = 0f, BlockSide Edge = default)
{
    public bool OnGround => Grid == Entity.Null && Item == Entity.Null;
}
