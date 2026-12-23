using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Systems.Pipes;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Pipes;

namespace Asswipe.Shared.Data.Pipes;

/// <summary>
/// The pipes of one ship or station, in the cells of its block grid. Pure data; in the game, change it through
/// <see cref="PipeSystem"/>, which tells everyone else.
/// </summary>
public sealed class PipeGrid
{
    private readonly Dictionary<(BlockCell Cell, SubstanceState Carries), PipePart> _at = new();
    private List<PipePart> _parts = new();

    public List<PipePart> Parts
    {
        get => _parts;
        set
        {
            _parts = value ?? new();
            _at.Clear();
            foreach (var part in _parts) _at[(part.Cell, part.Carries)] = part;
            Revision++;
        }
    }

    /// <summary>Goes up with every change, for whoever keeps something built from this.</summary>
    public int Revision { get; private set; }

    public PipePart? At(BlockCell cell, SubstanceState carries) => _at.GetValueOrDefault((cell, carries));

    /// <summary>The part whose end meets this one's end on a side.</summary>
    public PipePart? Joined(PipePart part, BlockSide side) =>
        part.HasEnd(side) && At(part.Cell.Next(side), part.Carries) is { } next && next.HasEnd(side.Opposite()) ? next : null;

    /// <summary>
    /// Adds a part and joins it to the parts beside it on <paramref name="sides"/>. Ends left behind by a broken pipe are
    /// joined on any side. Returns the parts that changed, itself first; none when the cell is taken.
    /// </summary>
    public List<PipePart> Place(BlockCell cell, PipePartPrototype kind, BlockSide facing, Func<string, PipePartPrototype?> find, byte sides = BlockSides.All)
    {
        var changed = new List<PipePart>();
        if (At(cell, kind.Carries) != null) return changed;
        var part = new PipePart { X = cell.X, Y = cell.Y, Z = cell.Z, Part = kind.ID, Carries = kind.Carries, Facing = facing };
        Set(part);
        changed.Add(part);
        for (int s = 0; s < BlockSides.Count; s++)
        {
            var side = (BlockSide)s;
            if (At(cell.Next(side), kind.Carries) is { } next && ((sides & side.Bit()) != 0 || next.HasEnd(side.Opposite())) && Join(part, side, find)) changed.Add(next);
        }
        return changed;
    }

    /// <summary>Gives a part and the one beside it ends that meet. False when either has no place for one.</summary>
    public bool Join(PipePart part, BlockSide side, Func<string, PipePartPrototype?> find)
    {
        var back = side.Opposite();
        if (At(part.Cell.Next(side), part.Carries) is not { } next) return false;
        if (find(part.Part)?.Joins(side, part.Facing) != true || find(next.Part)?.Joins(back, next.Facing) != true) return false;
        part.Ends |= side.Bit();
        next.Ends |= back.Bit();
        Revision++;
        return true;
    }

    /// <summary>Puts a part in its cell, in place of what was there.</summary>
    public void Set(PipePart part)
    {
        Remove(part.Cell, part.Carries);
        _parts.Add(part);
        _at[(part.Cell, part.Carries)] = part;
        Revision++;
    }

    /// <summary>Takes a part away. The ends that met it stay, open.</summary>
    public PipePart? Remove(BlockCell cell, SubstanceState carries)
    {
        if (!_at.Remove((cell, carries), out var part)) return null;
        _parts.Remove(part);
        Revision++;
        return part;
    }
}
