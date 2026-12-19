namespace Asswipe.Shared.Items;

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

