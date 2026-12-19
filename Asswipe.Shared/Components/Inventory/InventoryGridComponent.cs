using Asswipe.Shared.Items;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>
/// A container's grid (<c>- type: InventoryGrid</c>): a bag, a pouch, a character's inventory. The grid size is set here;
/// the cells an item takes are set by its <see cref="ItemComponent"/>. Opening it takes <see cref="OpenSize"/>'s time.
/// </summary>
public struct InventoryGridComponent : IComponent
{
    public int Width;
    public int Height;
    /// <summary>The bag's own size, which sets how long it takes to open.</summary>
    public ItemSize OpenSize;
    /// <summary>What sits in the grid now (entity and top-left cell).</summary>
    [YamlIgnore] public List<GridEntry>? Entries;
    [YamlIgnore] public ItemGrid? Grid;

    public InventoryGridComponent()
    {
        Width = 4;
        Height = 4;
        OpenSize = ItemSize.Medium;
    }

    public ItemGrid GridOf() => Grid ??= new ItemGrid(Width, Height);
}

