using System.Numerics;
using Asswipe.Shared.Machines;

namespace Asswipe.Shared.Data.Machines;

/// <summary>
/// Where a chip's pins are. A chip is a rectangle of small squares; each square on its edge has a pin, except the corners.
/// Pins are counted clockwise from the notch, which is at the top left until the chip is turned.
/// </summary>
public static class ChipLayout
{
    /// <summary>One small square (m).</summary>
    public const float Square = 0.025f;

    public static int PinCount(int width, int height) => 2 * Math.Max(0, width - 2) + 2 * Math.Max(0, height - 2);

    /// <summary>Each pin's place from the chip's middle (m, right and up), turned clockwise by quarter turns.</summary>
    public static List<Vector2> Pins(int width, int height, int turn)
    {
        var squares = new List<(int X, int Y)>();
        for (int x = 1; x < width - 1; x++) squares.Add((x, 0));
        for (int y = 1; y < height - 1; y++) squares.Add((width - 1, y));
        for (int x = width - 2; x > 0; x--) squares.Add((x, height - 1));
        for (int y = height - 2; y > 0; y--) squares.Add((0, y));
        return squares.Select(s => Turned(new Vector2((s.X - (width - 1) / 2f) * Square, ((height - 1) / 2f - s.Y) * Square), turn)).ToList();
    }

    /// <summary>The chip's size (m) as it lies on the board.</summary>
    public static Vector2 Size(int width, int height, int turn) => (turn & 1) == 0 ? new Vector2(width, height) * Square : new Vector2(height, width) * Square;

    /// <summary>How many of the board's cells it takes, across and down.</summary>
    public static (int Across, int Down) Cells(int width, int height, int turn)
    {
        var size = Size(width, height, turn);
        return ((int)MathF.Ceiling(size.X / BoardEditing.CellSize.X - 1e-3f), (int)MathF.Ceiling(size.Y / BoardEditing.CellSize.Y - 1e-3f));
    }

    public static Vector2 Turned(Vector2 at, int turn)
    {
        for (int i = turn & 3; i > 0; i--) at = new Vector2(at.Y, -at.X);
        return at;
    }
}
