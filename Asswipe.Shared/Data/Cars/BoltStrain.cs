namespace Asswipe.Shared.Data.Cars;

/// <summary>How hard something pulls at its bolts, and what that does to them. It comes out the same however long a tick is.</summary>
/// <param name="Force">The pull now (N): hits die down over a moment.</param>
/// <param name="Peak">The hardest pull (N) of the hit that goes on.</param>
public readonly record struct BoltStrain(float Force = 0f, float Peak = 0f)
{
    /// <param name="impulse">What it was pushed with in this step (Ns).</param>
    /// <param name="gives">Seconds a hit is spread over.</param>
    /// <param name="holds">What the bolts take without harm (N), and what breaks whole ones at once.</param>
    /// <param name="harm">What this step does to them, as a share of what they can take.</param>
    public BoltStrain Step(float impulse, float dt, float gives, float holds, float breaks, out float harm)
    {
        float force = Force * MathF.Exp(-dt / gives) + impulse / gives;
        harm = 0f;
        if (force <= holds) return new BoltStrain(force);
        // One hit counts once, as hard as it gets.
        float from = MathF.Max(holds, Peak);
        if (force > from) harm = (force - from) / MathF.Max(1f, breaks - holds);
        return new BoltStrain(force, MathF.Max(from, force));
    }
}
