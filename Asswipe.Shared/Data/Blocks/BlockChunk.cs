namespace Asswipe.Shared.Data.Blocks;

/// <summary>16 x 16 x 16 cells of a <see cref="BlockGrid"/>. <see cref="X"/>, <see cref="Y"/> and <see cref="Z"/> count chunks, not cells.</summary>
public sealed class BlockChunk
{
    public const int Bits = 4;
    public const int Size = 1 << Bits;
    public const int CellCount = Size * Size * Size;

    public int X, Y, Z;

    private readonly ushort[] _cells = new ushort[CellCount];

    /// <summary>Cells that hold a block.</summary>
    public int Filled { get; private set; }

    /// <summary>Goes up with every change, for whoever keeps something built from this chunk.</summary>
    public int Revision { get; private set; }

    /// <summary>
    /// The cells as pairs of (how many, <see cref="Block.Value"/>), X fastest, then Z, then Y. This is what is sent to
    /// clients: most of a chunk is long runs of the same thing.
    /// </summary>
    public ushort[] Runs
    {
        get
        {
            var runs = new List<ushort>();
            for (int i = 0; i < CellCount;)
            {
                int start = i;
                while (i < CellCount && _cells[i] == _cells[start]) i++;
                runs.Add((ushort)(i - start));
                runs.Add(_cells[start]);
            }
            return runs.ToArray();
        }
        set
        {
            Array.Clear(_cells);
            int at = 0;
            for (int r = 0; value != null && r + 1 < value.Length; r += 2)
                for (int n = 0; n < value[r] && at < CellCount; n++) _cells[at++] = value[r + 1];
            Filled = _cells.Count(c => !new Block(c).IsEmpty);
            Revision++;
        }
    }

    /// <summary>How whole (0..1) its damaged blocks are, by their place in the chunk. Blocks that aren't here are whole.</summary>
    public Dictionary<ushort, float> Damaged { get; set; } = new();

    /// <summary>More about some blocks, by their place in the chunk, 0 where there is nothing to say. See <see cref="BlockSkin"/>.</summary>
    public Dictionary<ushort, ushort> Details { get; set; } = new();

    public BlockCell Origin => new(X << Bits, Y << Bits, Z << Bits);

    /// <summary>A cell by its place in the chunk (each 0 to 15).</summary>
    public Block this[int x, int y, int z]
    {
        get => new(_cells[Index(x, y, z)]);
        internal set
        {
            ref ushort cell = ref _cells[Index(x, y, z)];
            if (cell == value.Value) return;
            Filled += (value.IsEmpty ? 0 : 1) - (new Block(cell).IsEmpty ? 0 : 1);
            if (new Block(cell).Type != value.Type)
            {
                Damaged.Remove((ushort)Index(x, y, z));
                Details.Remove((ushort)Index(x, y, z));
            }
            cell = value.Value;
            Revision++;
        }
    }

    internal float Integrity(int x, int y, int z) => Damaged.GetValueOrDefault((ushort)Index(x, y, z), 1f);

    /// <param name="seen">Whoever draws the chunk has to draw it again.</param>
    internal void SetIntegrity(int x, int y, int z, float integrity, bool seen)
    {
        if (integrity >= 1f) Damaged.Remove((ushort)Index(x, y, z));
        else Damaged[(ushort)Index(x, y, z)] = integrity;
        if (seen) Revision++;
    }

    internal ushort Detail(int x, int y, int z) => Details.GetValueOrDefault((ushort)Index(x, y, z));

    internal void SetDetail(int x, int y, int z, ushort detail)
    {
        if (detail == 0) Details.Remove((ushort)Index(x, y, z));
        else Details[(ushort)Index(x, y, z)] = detail;
        Revision++;
    }

    private static int Index(int x, int y, int z) => x | z << Bits | y << 2 * Bits;
}
