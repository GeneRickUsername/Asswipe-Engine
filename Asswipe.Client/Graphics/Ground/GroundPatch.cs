namespace Asswipe.Client.Graphics.Ground;

/// <summary>A square of a planet's ground: one side of the cube cut in half <paramref name="Level"/> times.</summary>
public readonly record struct GroundPatch(int Side, int Level, int X, int Y)
{
    public GroundPatch Quarter(int i) => new(Side, Level + 1, X * 2 + (i & 1), Y * 2 + (i >> 1));
}
