using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Pipes;

/// <summary>One pipe part in one cell. A cell holds at most one for each state, beside whatever block is there.</summary>
public sealed class PipePart
{
    public int X, Y, Z;
    /// <summary>The <c>pipePart</c> prototype.</summary>
    public string Part = string.Empty;
    public SubstanceState Carries;
    /// <summary>Sides with an end on them, one bit each. An end with none against it is broken, and leaks.</summary>
    public byte Ends;
    /// <summary>The way a pump carries, or a vent opens.</summary>
    public BlockSide Facing;
    public bool On = true;

    public BlockCell Cell => new(X, Y, Z);
    public bool HasEnd(BlockSide side) => (Ends & side.Bit()) != 0;
}
