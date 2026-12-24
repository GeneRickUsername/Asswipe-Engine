using System.Numerics;
using Asswipe.Shared.Prototypes.Blocks;

namespace Asswipe.Shared.Data.Blocks;

/// <summary>A block as it sits in the grid: turned to its side, open or shut.</summary>
public sealed class BlockShape
{
    public readonly record struct Box(Vector3 Min, Vector3 Max, Vector4 Color, bool Collide, bool Visible, bool Glass = false);

    public static readonly BlockShape Nothing = new();

    public bool Solid { get; private init; }
    /// <summary>Sides air can't pass, one bit each (<see cref="BlockSides.Bit"/>).</summary>
    public byte Sealed { get; private init; }
    /// <summary>Those of <see cref="Sealed"/> that let a little through, and how much each: m^2.</summary>
    public byte Leaks { get; private init; }
    public float LeakArea { get; private init; }
    /// <summary>Sides that are an open door.</summary>
    public byte Doorway { get; private init; }
    public Box[] Boxes { get; private init; } = [];
    /// <summary>Axes (bit 0 = X, 1 = Y, 2 = Z) along which equal neighbours join into one box.</summary>
    public byte JoinAxes { get; private init; }

    /// <summary>Of the bead a weld leaves (m).</summary>
    private const float BeadHeight = 0.1f, BeadWidth = 0.05f;

    public static BlockShape Of(BlockPrototype block, BlockSide facing, bool open, ushort detail = 0)
    {
        open &= block.Door;
        byte sides = 0, leaks = 0;
        var skin = block.Covers ? new BlockSkin(detail) : default;
        int gaps = BlockSeams.Edges;
        foreach (var side in block.Sealed) sides |= side.Turn(facing).Bit();

        var boxes = block.Boxes.Where(b => !(open && b.Leaf)).Select(b =>
        {
            Vector3 half = new(0.5f);
            Vector3 a = BlockSides.Turn(b.Min - half, facing) + half, c = BlockSides.Turn(b.Max - half, facing) + half;
            return new Box(Vector3.Min(a, c), Vector3.Max(a, c), b.Color, b.Collide, b.Visible, b.Glass);
        }).ToArray();
        if (block.Solid && boxes.Length == 0) boxes = [new Box(Vector3.Zero, Vector3.One, block.Color, true, true)];

        // The sheets on a girder. One that isn't welded leaks.
        if (block.Covers)
        {
            sides |= skin.Covers;
            leaks = (byte)(skin.Covers & ~skin.Welds);
            for (int s = 0; s < BlockSides.Count; s++)
            {
                var side = (BlockSide)s;
                if (!skin.Covered(side)) continue;
                Vector3 half = new(0.5f), a = BlockSides.Turn(-half, side) + half, c = BlockSides.Turn(new Vector3(0.5f, block.CoverThickness - 0.5f, 0.5f), side) + half;
                Vector4 color = skin.Welded(side) ? block.WeldedColor : block.CoverColor;
                boxes = [.. boxes, new Box(Vector3.Min(a, c), Vector3.Max(a, c), color, true, true)];
            }
        }

        // A plate with seams, and a bead along each that is welded.
        else if (block.Seams > 0f)
        {
            gaps -= BitOperations.PopCount((uint)(detail & BlockSeams.All(facing)));
            if (gaps > 0) leaks = sides;
            for (int s = 0; s < BlockSides.Count; s++)
            {
                var side = (BlockSide)s;
                if ((detail & BlockSeams.All(facing) & side.Bit()) == 0) continue;
                Vector3 min = Vector3.Zero, max = Vector3.One;
                foreach (var (against, thick) in new[] { (facing, BeadHeight), (side, BeadWidth) })
                {
                    Vector3 cut = against.Normal() * (1f - thick);
                    max += Vector3.Min(cut, Vector3.Zero);
                    min += Vector3.Max(cut, Vector3.Zero);
                }
                boxes = [.. boxes, new Box(min, max, block.WeldedColor, false, true)];
            }
        }

        byte join = 0;
        for (int axis = 0; axis < 3; axis++)
            if (boxes.All(b => b.Min[axis] <= 0.0001f && b.Max[axis] >= 0.9999f)) join |= (byte)(1 << axis);

        return new BlockShape
        {
            Solid = block.Solid,
            Sealed = block.Solid ? BlockSides.All : open ? (byte)0 : sides,
            Leaks = block.Solid || open ? (byte)0 : leaks,
            LeakArea = block.Seams * gaps,
            Doorway = open && !block.Solid ? sides : (byte)0,
            Boxes = boxes,
            JoinAxes = join,
        };
    }
}
