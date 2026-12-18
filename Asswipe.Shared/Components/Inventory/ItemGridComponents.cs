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

public readonly record struct GridEntry(Entity Item, int X, int Y, int W, int H);

/// <summary>
/// Fills a container with entities when its owner spawns (<c>- type: PopulateContainer</c>, <c>items: [Sword]</c>). The
/// base prototype stays empty and a filled prototype parents off it and adds this: a scabbard that holds a sword. An item
/// that does not fit (a full container) is not inserted; it stays spawned in the world.
/// </summary>
public struct PopulateContainerComponent : IComponent
{
    public List<string> Items;
    [YamlIgnore] public bool Done;

    public PopulateContainerComponent()
    {
        Items = new List<string>();
    }
}
