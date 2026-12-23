using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Network;
using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Blocks;

/// <summary>
/// Blocks drawn as text, for maps and ship files (<c>- type: BlockLayout</c>). Made into a <see cref="BlockGridComponent"/>
/// when it spawns. A letter without a legend entry is an empty cell.
/// </summary>
[NotReplicated]
public struct BlockLayoutComponent : IComponent
{
    /// <summary>What each letter stands for.</summary>
    public Dictionary<string, BlockLegend> Legend = new();
    /// <summary>One list of rows for each metre up, lowest first. Rows go south (+Z), letters go east (+X).</summary>
    public List<List<string>> Floors = new();

    public BlockLayoutComponent() { }
}

public sealed class BlockLegend
{
    public ProtoId<BlockPrototype> Block { get; set; }
    /// <summary>The side it sits against.</summary>
    public BlockSide Facing { get; set; } = BlockSide.Down;
    public bool Open { get; set; }
}
