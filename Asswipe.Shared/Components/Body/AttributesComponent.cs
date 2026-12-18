using Arch.Core.Extensions;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// Attribute scores (<c>- type: Attributes</c>). A baseline human is 1001 in each. Strength runs on a log scale of max
/// deadlift: 101 is a gnat (about 32 lb), 1001 a baseline human (about 130 lb), 2051 a superhuman (675 lb).
/// Agility scales speed (attacks, guard raises, footwork); strength scales force (clashes, knockback, damage);
/// constitution scales organ toughness and pain tolerance.
/// </summary>
public struct AttributesComponent : IComponent
{
    public const int Baseline = 1001;

    public int Strength;
    public int Agility;
    public int Constitution;

    public AttributesComponent()
    {
        Strength = Baseline;
        Agility = Baseline;
        Constitution = Baseline;
    }

    /// <summary>Max deadlift in pounds for a strength score (32 lb at 101, 675 lb at 2051).</summary>
    public static float DeadliftPounds(int strength)
        => 32f * MathF.Exp((strength - 101) * MathF.Log(675f / 32f) / 1950f);

    /// <summary>Force multiplier relative to a baseline human (1 at 1001, about 0.25 at 101, about 5.2 at 2051).</summary>
    public static float StrengthFactor(int strength) => DeadliftPounds(strength) / DeadliftPounds(Baseline);

    /// <summary>Speed multiplier (1 at 1001, about 0.67 at 101, 1.6 at 2051).</summary>
    public static float AgilityFactor(int agility)
        => MathF.Exp((agility - Baseline) * MathF.Log(1.6f) / 1050f);

    /// <summary>Toughness multiplier for pain and organ damage (1 at 1001, about 0.5 at 101, 3 at 2051).</summary>
    public static float ConstitutionFactor(int constitution)
        => MathF.Exp((constitution - Baseline) * MathF.Log(3f) / 1050f);

    public readonly float StrengthScale => StrengthFactor(Strength);
    public readonly float AgilityScale => AgilityFactor(Agility);
    public readonly float ConstitutionScale => ConstitutionFactor(Constitution);

    /// <summary>Factors for any entity (1 when it has no attributes).</summary>
    public static float StrengthOf(Entity e) => e.IsAlive() && e.Has<AttributesComponent>() ? e.Get<AttributesComponent>().StrengthScale : 1f;
    public static float AgilityOf(Entity e) => e.IsAlive() && e.Has<AttributesComponent>() ? e.Get<AttributesComponent>().AgilityScale : 1f;
    /// <summary>The raw Constitution score (1001 when the entity has no attributes): what the pain and oxygen rolls compare to.</summary>
    public static float ConstitutionScoreOf(Entity e) => e.IsAlive() && e.Has<AttributesComponent>() ? e.Get<AttributesComponent>().Constitution : Baseline;
    /// <summary>Strength score over the baseline (1 at 1001, linear): what bracing and muscular damping scale with.</summary>
    public static float StrengthLinearOf(Entity e) => (e.IsAlive() && e.Has<AttributesComponent>() ? e.Get<AttributesComponent>().Strength : Baseline) / (float)Baseline;
    public static float ConstitutionOf(Entity e) => e.IsAlive() && e.Has<AttributesComponent>() ? e.Get<AttributesComponent>().ConstitutionScale : 1f;
}
