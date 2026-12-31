using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Spills;

/// <summary>Six cardinal directions for floor spill flow, powder piles, and continuous vehicle heading.</summary>
public enum CardinalSide : byte
{
    Down = 0, Up = 1,
    West = 2, East = 3,
    North = 4, South = 5,
}

public static class CardinalSides
{
    public const int Count = 6;
    public const byte All = 0b111111;

    public static CardinalSide Opposite(this CardinalSide side) => (CardinalSide)((byte)side ^ 1);
    public static byte Bit(this CardinalSide side) => (byte)(1 << (byte)side);

    public static Vector3 Normal(this CardinalSide side) => side switch
    {
        CardinalSide.Down => -Vector3.UnitY,
        CardinalSide.Up => Vector3.UnitY,
        CardinalSide.West => -Vector3.UnitX,
        CardinalSide.East => Vector3.UnitX,
        CardinalSide.North => -Vector3.UnitZ,
        _ => Vector3.UnitZ,
    };

    public static CardinalSide Nearest(Vector3 direction)
    {
        Vector3 a = Vector3.Abs(direction);
        if (a.Y >= a.X && a.Y >= a.Z) return direction.Y < 0f ? CardinalSide.Down : CardinalSide.Up;
        if (a.X >= a.Z) return direction.X < 0f ? CardinalSide.West : CardinalSide.East;
        return direction.Z < 0f ? CardinalSide.North : CardinalSide.South;
    }
}

/// <summary>One 1 m world-space tile for floor spill puddles and powder piles.</summary>
public readonly record struct SpillCell(int X, int Y, int Z)
{
    public SpillCell Next(CardinalSide side) => side switch
    {
        CardinalSide.Down => new(X, Y - 1, Z),
        CardinalSide.Up => new(X, Y + 1, Z),
        CardinalSide.West => new(X - 1, Y, Z),
        CardinalSide.East => new(X + 1, Y, Z),
        CardinalSide.North => new(X, Y, Z - 1),
        _ => new(X, Y, Z + 1),
    };

    public Vector3 Corner => new(X, Y, Z);
    public Vector3 Center => new(X + 0.5f, Y + 0.5f, Z + 0.5f);
    public Vector3D<double> ExactCorner => new(X, Y, Z);

    public static SpillCell At(in Vector3D<double> world) => new((int)Math.Floor(world.X), (int)Math.Floor(world.Y), (int)Math.Floor(world.Z));
    public static SpillCell At(Vector3 local) => new((int)MathF.Floor(local.X), (int)MathF.Floor(local.Y), (int)MathF.Floor(local.Z));
}
