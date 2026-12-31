namespace Asswipe.Shared.Data.Spills;

/// <summary>How much a body can still have spilled: what it held, and what it makes again. A new body starts over.</summary>
public sealed class SpillBudget(Entity body, float holds)
{
    public Entity Body { get; } = body;
    /// <summary>Litres.</summary>
    public float Left { get; private set; } = holds;

    public void Refill(float litres) => Left = MathF.Min(holds, Left + litres);

    /// <summary>Takes up to this many litres and returns how many there were.</summary>
    public float Take(float litres)
    {
        if (!(litres > 0f)) return 0f;
        float taken = MathF.Min(litres, Left);
        Left -= taken;
        return taken;
    }
}
