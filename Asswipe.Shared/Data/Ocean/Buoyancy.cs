using System.Numerics;
using Asswipe.Shared.Prototypes.Ocean;

namespace Asswipe.Shared.Data.Ocean;

/// <summary>A part of something that floats.</summary>
/// <param name="At">Its middle, from the middle of the whole (m).</param>
/// <param name="Volume">m³.</param>
/// <param name="Reach">How far it goes up and down from its middle (m).</param>
public readonly record struct FloatPart(Vector3 At, float Volume, float Reach);

/// <summary>What water does to a part of a body.</summary>
public static class Buoyancy
{
    /// <summary>The push (kg m/s) for one step on a part that has <paramref name="mass"/> of the body's mass. It holds however light the body is: the water that
    /// has to move along with it makes it heavier.</summary>
    /// <param name="over">How high its middle is over the water (m).</param>
    /// <param name="moves">How fast it goes through the water (m/s).</param>
    /// <param name="pull">Gravity there (m/s²), which the physics adds by itself.</param>
    /// <param name="volume">Of the part (m³).</param>
    public static Vector3 Push(BuoyancyRulesPrototype rules, float over, Vector3 moves, Vector3 pull, float mass, float volume, float reach, float dt)
    {
        float under = Math.Clamp(0.5f - over / (2f * MathF.Max(reach, 1e-3f)), 0f, 1f);
        if (under <= 0f) return Vector3.Zero;
        float water = rules.Water * volume * under, heavy = mass + rules.Dragged * water;
        // What it is to be sped up by, less what gravity does.
        Vector3 push = pull * (mass * ((mass - water) / heavy - 1f) * dt);
        float area = MathF.Pow(volume, 2f / 3f) * under;
        float speed = MathF.Max(moves.Length(), 1e-3f);
        float holds = MathF.Min(0.5f * rules.Water * rules.Drag * area * speed / heavy, rules.MostBrake * under / speed) + rules.Damping * under;
        return push - moves * (mass * (1f - MathF.Exp(-holds * dt)));
    }

    /// <summary>The speed into the water (m/s) that a body takes without harm.</summary>
    /// <param name="along">How much its length points the way it falls: 0 flat, 1 feet or head first.</param>
    public static float Bears(BuoyancyRulesPrototype rules, float along) => float.Lerp(rules.BearsFlat, rules.BearsUpright, Math.Clamp(along, 0f, 1f));

    /// <summary>What moving water does to someone who stands in it: how much it speeds them up (m/s²), and how near it is to tipping them over their feet, 1 when it does.
    /// The deeper they stand, the more water pushes, the higher up, and the less weight keeps them down. Once their head is under, they don't stand any more, and nothing tips.</summary>
    /// <param name="deep">Of the water at their feet (m).</param>
    /// <param name="flows">How fast the water goes, level (m/s). It alone tips: who wades leans into it.</param>
    /// <param name="moves">How fast it goes past them (m/s).</param>
    /// <param name="pull">Gravity (m/s²).</param>
    public static (Vector3 Push, float Tips) Shove(BuoyancyRulesPrototype rules, float deep, Vector3 flows, Vector3 moves, float pull, float mass)
    {
        if (deep <= 0f || mass <= 0f || pull <= 0f) return default;
        float wet = MathF.Min(deep, rules.StandHeight);
        float thick = 0.5f * rules.Water * rules.Drag * rules.StandWidth * wet;
        Vector3 push = moves * (moves.Length() * thick / mass);
        if (deep >= rules.StandHeight) return (push, 0f);
        float weight = mass * pull * MathF.Max(1f - rules.Water / rules.Body * wet / rules.StandHeight, rules.Footing);
        return (push, flows.LengthSquared() * thick * wet * 0.5f / (weight * rules.Stance));
    }
}
