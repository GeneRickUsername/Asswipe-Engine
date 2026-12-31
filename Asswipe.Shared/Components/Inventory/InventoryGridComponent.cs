using System.Numerics;
using Asswipe.Shared.Items;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>
/// A container's grid (<c>- type: InventoryGrid</c>): a bag, a pouch, a character's inventory. The grid size is set here;
/// the cells an item takes are set by its <see cref="ItemComponent"/>. Opening it takes <see cref="OpenSeconds"/>.
/// </summary>
public struct InventoryGridComponent : IComponent
{
    public bool IsOpen;
    [YamlIgnore] public Entity OpenedBy = Entity.Null;
    public int Width;
    public int Height;
    /// <summary>Seconds it takes to open.</summary>
    public float OpenSeconds;
    /// <summary>Local offset (m) of the bag pouch's clickable open/close latch socket relative to the piece origin.</summary>
    public Vector3 PouchOffset;
    /// <summary>What sits in the grid now (entity and top-left cell).</summary>
    [YamlIgnore] public List<GridEntry>? Entries;
    [YamlIgnore] public ItemGrid? Grid;

    public InventoryGridComponent()
    {
        Width = 4;
        Height = 4;
        OpenSeconds = 1f;
    }

    public readonly GridEntry? At(int x, int y)
    {
        if (Entries != null)
            foreach (var entry in Entries)
                if (x >= entry.X && x < entry.X + entry.W && y >= entry.Y && y < entry.Y + entry.H) return entry;
        return null;
    }

    public bool Insert(Entity item, int x, int y, int width, int height)
    {
        if (!GridOf().Fits(x, y, width, height) || Entries?.Any(entry => entry.Item == item) == true) return false;
        GridOf().Fill(x, y, width, height, true);
        (Entries ??= []).Add(new GridEntry(item, x, y, width, height));
        return true;
    }

    public void Remove(Entity item)
    {
        if (Entries == null) return;
        int index = Entries.FindIndex(entry => entry.Item == item);
        if (index < 0) return;
        var entry = Entries[index];
        GridOf().Remove(entry.X, entry.Y, entry.W, entry.H);
        Entries.RemoveAt(index);
    }

    public ItemGrid GridOf() => Grid ??= new ItemGrid(Width, Height);
}

