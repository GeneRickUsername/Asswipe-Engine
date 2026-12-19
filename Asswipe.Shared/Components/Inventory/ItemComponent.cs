using Asswipe.Shared.Items;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>An item's own data (<c>- type: Item</c>): its handling size and the cells it takes in a grid.</summary>
public struct ItemComponent : IComponent
{
    public ItemSize Size;
    public int CellsWide;
    public int CellsHigh;

    public ItemComponent()
    {
        Size = ItemSize.Small;
        CellsWide = 1;
        CellsHigh = 1;
    }
}

