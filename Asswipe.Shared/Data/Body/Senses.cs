namespace Asswipe.Shared.Data.Body;

/// <summary>How well a body sees or hears on each side: 0 (not at all) to 1.</summary>
public readonly record struct Senses(float Left, float Right)
{
    public static readonly Senses Whole = new(1f, 1f);

    public float Best => MathF.Max(Left, Right);

    /// <summary>This, but no further than <paramref name="most"/> from what it was.</summary>
    public Senses From(Senses before, float most) =>
        new(before.Left + Math.Clamp(Left - before.Left, -most, most), before.Right + Math.Clamp(Right - before.Right, -most, most));
}
