using Silk.NET.Maths;
using System.Numerics;

namespace Asswipe.Shared.Data.Blocks;

/// <summary>One cell of a block grid: the cube from (X, Y, Z) to one metre further on each axis, in the grid's own coordinates.</summary>
public readonly record struct BlockCell(int X, int Y, int Z)
{
    public BlockCell Next(BlockSide side) => side switch
    {
        BlockSide.Down => new(X, Y - 1, Z),
        BlockSide.Up => new(X, Y + 1, Z),
        BlockSide.West => new(X - 1, Y, Z),
        BlockSide.East => new(X + 1, Y, Z),
        BlockSide.North => new(X, Y, Z - 1),
        _ => new(X, Y, Z + 1),
    };

    public Vector3 Corner => new(X, Y, Z);
    public Vector3 Center => new(X + 0.5f, Y + 0.5f, Z + 0.5f);

    public static BlockCell At(in Vector3D<double> world) => new((int)Math.Floor(world.X), (int)Math.Floor(world.Y), (int)Math.Floor(world.Z));

    /// <summary>Its lowest corner, as exact far out as in the middle of the world.</summary>
    public Vector3D<double> ExactCorner => new(X, Y, Z);

    public static BlockCell At(Vector3 local) => new((int)MathF.Floor(local.X), (int)MathF.Floor(local.Y), (int)MathF.Floor(local.Z));
}
