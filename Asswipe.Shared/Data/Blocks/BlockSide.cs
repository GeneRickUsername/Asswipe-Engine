using System.Numerics;

namespace Asswipe.Shared.Data.Blocks;

/// <summary>A cell's six sides. Opposite sides are one bit apart (<see cref="BlockSides.Opposite"/>).</summary>
public enum BlockSide : byte
{
    Down = 0, Up = 1,
    West = 2, East = 3,
    North = 4, South = 5,
}

public static class BlockSides
{
    public const int Count = 6;
    public const byte All = 0b111111;

    public static BlockSide Opposite(this BlockSide side) => (BlockSide)((byte)side ^ 1);
    public static byte Bit(this BlockSide side) => (byte)(1 << (byte)side);

    public static Vector3 Normal(this BlockSide side) => side switch
    {
        BlockSide.Down => -Vector3.UnitY,
        BlockSide.Up => Vector3.UnitY,
        BlockSide.West => -Vector3.UnitX,
        BlockSide.East => Vector3.UnitX,
        BlockSide.North => -Vector3.UnitZ,
        _ => Vector3.UnitZ,
    };

    /// <summary>The side a direction points at most.</summary>
    public static BlockSide Nearest(Vector3 direction)
    {
        Vector3 a = Vector3.Abs(direction);
        if (a.Y >= a.X && a.Y >= a.Z) return direction.Y < 0f ? BlockSide.Down : BlockSide.Up;
        if (a.X >= a.Z) return direction.X < 0f ? BlockSide.West : BlockSide.East;
        return direction.Z < 0f ? BlockSide.North : BlockSide.South;
    }

    /// <summary>
    /// A block is authored as if it sat on the floor. Set against <paramref name="facing"/> instead, a direction in its own
    /// frame becomes this one in the grid's. On a wall its X stays level and its Z points up.
    /// </summary>
    public static Vector3 Turn(Vector3 v, BlockSide facing)
    {
        var (x, y, z) = facing switch
        {
            BlockSide.Down => (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ),
            BlockSide.Up => (Vector3.UnitX, -Vector3.UnitY, -Vector3.UnitZ),
            BlockSide.West => (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY),
            BlockSide.East => (-Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY),
            BlockSide.North => (-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
            _ => (Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY),
        };
        return x * v.X + y * v.Y + z * v.Z;
    }

    public static BlockSide Turn(this BlockSide side, BlockSide facing) => Nearest(Turn(side.Normal(), facing));
}
