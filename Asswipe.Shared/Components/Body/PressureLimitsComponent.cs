using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// What pressure a body can bear, and how it gets at each part (<c>- type: PressureLimits</c>). BodyPressureSystem hurts the
/// parts it reaches. What the body wears or its own hide can hold it off (<see cref="PressureProtectionComponent"/>). A body
/// without this doesn't mind any pressure.
/// </summary>
public struct PressureLimitsComponent : IComponent
{
    /// <summary>The nose and mouth, as a place that can be covered. Every other place is a bone.</summary>
    public const string Mouth = "Mouth";

    /// <summary>kPa between which nothing is hurt.</summary>
    public float Least = 6f, Most = 400f;
    /// <summary>Damage a second in vacuum, or at twice <see cref="Most"/>. In between it grows evenly from none at the limit.</summary>
    public float Damage = 0.5f;
    /// <summary>Pain per point of damage. It gathers until it is worth <see cref="PainBlow"/>, then it hurts as one blow.</summary>
    public float Pain = 1f, PainBlow = 25f;

    /// <summary>Losing more than this share of the pressure from one breath to the next bursts lungs that nothing seals.</summary>
    public float SuddenLoss = 0.5f;
    /// <summary>Damage that does to each lung.</summary>
    public float Burst = 10f;

    /// <summary>A bleeding cut or hole at least this bad (litres a second) lets pressure in, until something covers it.</summary>
    public float WoundOpensAt = 0.02f;
    /// <summary>How hard (0..1) a hand has to press on a wound to cover it.</summary>
    public float WoundPressedShut = 0.5f;

    /// <summary>The bones of each limb. Bare ones are hurt, and can cost the limb no more than their share of it.</summary>
    public Dictionary<Limb, List<string>> Limbs = new();
    public List<OrganPressure> Organs = new();

    /// <summary>What the lungs last felt (kPa); less than 0 before the first breath.</summary>
    [YamlIgnore] public float Felt = -1f;
    /// <summary>Pain that is still gathering.</summary>
    [YamlIgnore] public float Ache;
    /// <summary>Damage a second it takes from pressure now, all parts together.</summary>
    [YamlIgnore] public float Hurting;

    public PressureLimitsComponent() { }

    /// <summary>Whether pressure can get at anything through this place.</summary>
    public readonly bool Knows(string place) =>
        place == Mouth || Organs.Exists(o => o.Behind == place) || Limbs.Values.Any(bones => bones.Contains(place));
}

/// <summary>How pressure gets at one kind of organ.</summary>
public sealed class OrganPressure
{
    public OrganKind Kind;
    /// <summary>The nose and mouth lead to it.</summary>
    public bool ThroughMouth;
    /// <summary>The bone it lies behind: a deep wound there leads to it too.</summary>
    public string Behind = string.Empty;
    /// <summary>How much of the damage reaches it (0..1).</summary>
    public float Strength = 1f;
}
