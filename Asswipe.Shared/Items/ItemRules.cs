namespace Asswipe.Shared.Items;

/// <summary>How big an item is for handling: how long it takes to draw or stow.</summary>
public enum ItemSize : byte { Small, Medium, Large, Huge }

/// <summary>Handling times and interaction rules from the Items and inventory design.</summary>
public static class ItemRules
{
    /// <summary>Seconds to draw or stow an item: 0.5 small (pistol, knife), 1 medium, 2 large, more for bigger.</summary>
    public static float HandlingSeconds(ItemSize size) => size switch
    {
        ItemSize.Small => 0.5f,
        ItemSize.Medium => 1f,
        ItemSize.Large => 2f,
        _ => 3f,
    };

    /// <summary>Seconds to open a bag: 1 to 2, by the bag's size.</summary>
    public static float BagOpenSeconds(ItemSize bagSize) => bagSize switch
    {
        ItemSize.Small => 1f,
        ItemSize.Medium => 1.5f,
        _ => 2f,
    };

    /// <summary>Time to get an item: its own handling time, plus opening the bag when it is inside one (the only cost of
    /// keeping it there).</summary>
    public static float RetrieveSeconds(ItemSize item, ItemSize? inBag) =>
        HandlingSeconds(item) + (inBag is ItemSize bag ? BagOpenSeconds(bag) : 0f);

    /// <summary>Alt interaction needs free hands and, for something in the world, an arm's length.</summary>
    public static bool CanInteract(bool handsFull, float distance, float armLength) => !handsFull && distance <= armLength;

    /// <summary>A weapon in hand has to be stowed before a bag can be opened: the time that costs.</summary>
    public static float StowFirstSeconds(ItemSize held) => HandlingSeconds(held);
}

/// <summary>An item grid: which cells are taken. A bag's size comes from its inventory component and an item's footprint
/// from its item component.</summary>
public sealed class ItemGrid
{
    private readonly bool[,] _taken;
    public int Width { get; }
    public int Height { get; }

    public ItemGrid(int width, int height)
    {
        Width = Math.Max(0, width);
        Height = Math.Max(0, height);
        _taken = new bool[Width, Height];
    }

    public bool Fits(int x, int y, int w, int h)
    {
        if (w <= 0 || h <= 0 || x < 0 || y < 0 || x + w > Width || y + h > Height) return false;
        for (int i = x; i < x + w; i++)
            for (int j = y; j < y + h; j++)
                if (_taken[i, j]) return false;
        return true;
    }

    public void Fill(int x, int y, int w, int h, bool taken)
    {
        for (int i = x; i < x + w; i++)
            for (int j = y; j < y + h; j++)
                _taken[i, j] = taken;
    }

    /// <summary>Puts a w by h item at the first free spot (row by row). False when it does not fit: the insertion fails.</summary>
    public bool TryPlace(int w, int h, out int x, out int y)
    {
        for (y = 0; y + h <= Height; y++)
            for (x = 0; x + w <= Width; x++)
                if (Fits(x, y, w, h)) { Fill(x, y, w, h, true); return true; }
        x = y = -1;
        return false;
    }

    public void Remove(int x, int y, int w, int h) => Fill(x, y, w, h, false);

    public int FreeCells()
    {
        int n = 0;
        foreach (var t in _taken) if (!t) n++;
        return n;
    }
}
