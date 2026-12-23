namespace Asswipe.Shared.Data.Blocks;

/// <summary>Turns a chunk into as few boxes as it can: equal neighbours whose boxes touch become one long, wide or thick box.</summary>
public static class BlockBoxes
{
    private const int Size = BlockChunk.Size;

    /// <summary>How dark a block is just before it breaks.</summary>
    private const float Darkest = 0.35f;

    /// <summary>The chunk's boxes in the grid's coordinates, for drawing and collision.</summary>
    public static List<BlockShape.Box> Build(BlockGrid grid, BlockChunk chunk, BlockCatalog catalog)
    {
        var boxes = new List<BlockShape.Box>();
        var done = new bool[Size, Size, Size];
        var origin = chunk.Origin.Corner;
        for (int y = 0; y < Size; y++)
        for (int z = 0; z < Size; z++)
        for (int x = 0; x < Size; x++)
        {
            var block = chunk[x, y, z];
            if (block.IsEmpty || done[x, y, z]) continue;
            var shape = catalog.ShapeOf(grid, block, chunk.Detail(x, y, z));

            // A damaged block is a box of its own, darker the worse it is.
            float whole = chunk.Integrity(x, y, z), light = Darkest + (1f - Darkest) * whole;

            int ex = x + 1, ey = y + 1, ez = z + 1;
            bool Same(int x0, int x1, int y0, int y1, int z0, int z1)
            {
                for (int j = y0; j < y1; j++)
                for (int k = z0; k < z1; k++)
                for (int i = x0; i < x1; i++)
                    if (done[i, j, k] || chunk[i, j, k] != block || chunk.Integrity(i, j, k) != whole || chunk.Detail(i, j, k) != chunk.Detail(x, y, z)) return false;
                return true;
            }
            if ((shape.JoinAxes & 1) != 0) while (ex < Size && Same(ex, ex + 1, y, ey, z, ez)) ex++;
            if ((shape.JoinAxes & 4) != 0) while (ez < Size && Same(x, ex, y, ey, ez, ez + 1)) ez++;
            if ((shape.JoinAxes & 2) != 0) while (ey < Size && Same(x, ex, ey, ey + 1, z, ez)) ey++;

            for (int j = y; j < ey; j++)
            for (int k = z; k < ez; k++)
            for (int i = x; i < ex; i++) done[i, j, k] = true;

            var first = origin + new System.Numerics.Vector3(x, y, z);
            var last = origin + new System.Numerics.Vector3(ex - 1, ey - 1, ez - 1);
            foreach (var box in shape.Boxes) boxes.Add(box with
            {
                Min = first + box.Min, Max = last + box.Max,
                Color = new(box.Color.X * light, box.Color.Y * light, box.Color.Z * light, box.Color.W),
            });
        }
        return boxes;
    }
}
