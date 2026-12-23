using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Systems.Blocks;

namespace Asswipe.Shared.Components.Blocks;

/// <summary>
/// A ship or station made of 1 m blocks (<c>- type: BlockGrid</c>). The entity's Transform is the low corner of cell
/// (0, 0, 0) and turns the whole grid. Change blocks through <see cref="BlockGridSystem"/>.
/// </summary>
public struct BlockGridComponent : IComponent
{
    public BlockGrid Grid = new();

    public BlockGridComponent() { }
}
