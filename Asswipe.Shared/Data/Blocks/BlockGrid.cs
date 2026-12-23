using Asswipe.Shared.Systems.Blocks;

namespace Asswipe.Shared.Data.Blocks;

/// <summary>
/// The blocks of one ship or station: 1 m cells in its own coordinates, kept in chunks of 16 x 16 x 16. Pure data;
/// in the game, change it through <see cref="BlockGridSystem"/>, which tells everyone else.
/// </summary>
public sealed class BlockGrid
{
    private readonly Dictionary<BlockCell, BlockChunk> _byPlace = new();
    private List<BlockChunk> _chunks = new();

    /// <summary>The block ids cells point at. The first is "nothing".</summary>
    public List<string> Palette { get; set; } = [string.Empty];

    public List<BlockChunk> Chunks
    {
        get => _chunks;
        set
        {
            _chunks = value ?? new();
            _byPlace.Clear();
            foreach (var chunk in _chunks) _byPlace[new BlockCell(chunk.X, chunk.Y, chunk.Z)] = chunk;
        }
    }

    public int BlockCount => _chunks.Sum(c => c.Filled);

    public Block this[BlockCell cell]
    {
        get
        {
            const int mask = BlockChunk.Size - 1;
            return ChunkAt(cell) is { } chunk ? chunk[cell.X & mask, cell.Y & mask, cell.Z & mask] : Block.Empty;
        }
        set
        {
            var chunk = ChunkAt(cell);
            if (chunk == null)
            {
                if (value.IsEmpty) return;
                chunk = new BlockChunk { X = cell.X >> BlockChunk.Bits, Y = cell.Y >> BlockChunk.Bits, Z = cell.Z >> BlockChunk.Bits };
                _chunks.Add(chunk);
                _byPlace[new BlockCell(chunk.X, chunk.Y, chunk.Z)] = chunk;
            }
            const int mask = BlockChunk.Size - 1;
            chunk[cell.X & mask, cell.Y & mask, cell.Z & mask] = value;
            if (chunk.Filled > 0) return;
            _chunks.Remove(chunk);
            _byPlace.Remove(new BlockCell(chunk.X, chunk.Y, chunk.Z));
        }
    }

    /// <summary>How whole a block is, 0..1.</summary>
    public double IntegrityAt(BlockCell cell)
    {
        const int mask = BlockChunk.Size - 1;
        return ChunkAt(cell)?.Integrity(cell.X & mask, cell.Y & mask, cell.Z & mask) ?? 1f;
    }

    /// <param name="seen">Whoever draws it has to draw it again.</param>
    public void SetIntegrity(BlockCell cell, float integrity, bool seen)
    {
        const int mask = BlockChunk.Size - 1;
        ChunkAt(cell)?.SetIntegrity(cell.X & mask, cell.Y & mask, cell.Z & mask, integrity, seen);
    }

    /// <summary>What more there is to know of a block (<see cref="BlockSkin"/>).</summary>
    public ushort DetailAt(BlockCell cell)
    {
        const int mask = BlockChunk.Size - 1;
        return ChunkAt(cell)?.Detail(cell.X & mask, cell.Y & mask, cell.Z & mask) ?? 0;
    }

    public void SetDetail(BlockCell cell, ushort detail)
    {
        const int mask = BlockChunk.Size - 1;
        ChunkAt(cell)?.SetDetail(cell.X & mask, cell.Y & mask, cell.Z & mask, detail);
    }

    public BlockChunk? ChunkAt(BlockCell cell) =>
        _byPlace.GetValueOrDefault(new BlockCell(cell.X >> BlockChunk.Bits, cell.Y >> BlockChunk.Bits, cell.Z >> BlockChunk.Bits));

    public string IdOf(Block block) => block.Type < Palette.Count ? Palette[block.Type] : string.Empty;

    /// <summary>The palette index of a block id, added when new.</summary>
    public int TypeOf(string id)
    {
        int type = Palette.IndexOf(id);
        if (type >= 0) return type;
        if (Palette.Count >= Block.MaxTypes) throw new InvalidOperationException($"A grid holds at most {Block.MaxTypes - 1} kinds of block.");
        Palette.Add(id);
        return Palette.Count - 1;
    }

    /// <summary>The box of whole chunks around every block: first cell inside, first cell past the end. Nothing is built outside it.</summary>
    public (BlockCell Min, BlockCell End) Bounds()
    {
        if (_chunks.Count == 0) return default;
        return (new BlockCell(_chunks.Min(c => c.X) << BlockChunk.Bits, _chunks.Min(c => c.Y) << BlockChunk.Bits, _chunks.Min(c => c.Z) << BlockChunk.Bits),
            new BlockCell(_chunks.Max(c => c.X) + 1 << BlockChunk.Bits, _chunks.Max(c => c.Y) + 1 << BlockChunk.Bits, _chunks.Max(c => c.Z) + 1 << BlockChunk.Bits));
    }
}
