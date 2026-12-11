using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>One fluid container of a body plan, as authored (<see cref="FluidContainersComponent.Containers"/>).</summary>
public sealed class FluidContainerDefinition
{
    /// <summary>Its name: <see cref="FluidContainersComponent.Stomach"/>, <see cref="FluidContainersComponent.Bloodstream"/>, ...</summary>
    public string Id { get; set; } = string.Empty;
    /// <summary>Litres it can hold.</summary>
    public float Capacity { get; set; } = 1f;
    /// <summary>Fluid id → litres it starts (and is restored) with.</summary>
    public Dictionary<string, float> Contents { get; set; } = new();
    /// <summary>
    /// The organ it lives in (<see cref="OrganKind.Other"/>: none). A damaged organ leaks: each second it loses
    /// <see cref="LeakRate"/> × (1 − the organ's function) of what it holds, and a corrosive fluid that leaks hurts.
    /// </summary>
    public OrganKind Organ { get; set; } = OrganKind.Other;
    public float LeakRate { get; set; } = 0.05f;
    /// <summary>Container its absorbable fluids pass into (the stomach into the bloodstream), and the share per second.</summary>
    public string AbsorbInto { get; set; } = string.Empty;
    public float AbsorbRate { get; set; } = 0.01f;
    /// <summary>Fluid id → litres per second the body makes of it while the container is below its starting amount.</summary>
    public Dictionary<string, float> Produce { get; set; } = new();
}

/// <summary>A live fluid container: what is in it now.</summary>
public sealed class FluidContainer
{
    public string Id = string.Empty;
    public float Capacity;
    public FluidContainerDefinition Definition = new();
    /// <summary>Fluid id → litres.</summary>
    public readonly Dictionary<string, float> Contents = new(StringComparer.Ordinal);

    public float Volume
    {
        get { float v = 0f; foreach (var l in Contents.Values) v += l; return v; }
    }

    public float Get(string fluid) => Contents.TryGetValue(fluid, out var l) ? l : 0f;

    /// <summary>Adds litres of a fluid (negative takes; never below zero). Returns the change made.</summary>
    public float Add(string fluid, float litres)
    {
        float have = Get(fluid);
        float next = MathF.Max(0f, have + litres);
        if (next <= 1e-7f) Contents.Remove(fluid); else Contents[fluid] = next;
        return next - have;
    }

    /// <summary>Takes the same share of everything in it (bleeding, a leak). Returns litres taken.</summary>
    public float RemoveShare(float share)
    {
        share = Math.Clamp(share, 0f, 1f);
        if (share <= 0f) return 0f;
        float taken = 0f;
        foreach (var id in Contents.Keys.ToList()) taken -= Add(id, -Contents[id] * share);
        return taken;
    }

    public void Reset()
    {
        Contents.Clear();
        Capacity = Definition.Capacity;
        foreach (var (id, litres) in Definition.Contents) if (litres > 0f) Contents[id] = litres;
    }
}

/// <summary>
/// The body's fluids (<c>- type: FluidContainers</c>): the stomach, the bloodstream and the spinal cavity, each a container
/// of <see cref="Asswipe.Shared.Prototypes.Body.FluidPrototype"/> litres. FluidSystem (shared) ticks them once a second:
/// fluids in one container react, the stomach passes what it can absorb into the bloodstream, a damaged organ leaks, the
/// bloodstream follows CirculationSystem's blood (bleeding drains every fluid in it, its oxygen splits the blood into
/// oxygenated and deoxygenated), blood regenerates from water and nutrients, and nutrients heal hurt limbs and organs.
/// </summary>
public struct FluidContainersComponent : IComponent
{
    public const string Stomach = "Stomach";
    public const string Bloodstream = "Bloodstream";
    public const string SpinalCavity = "SpinalCavity";

    public const string OxygenatedBlood = "OxygenatedBlood";
    public const string DeoxygenatedBlood = "DeoxygenatedBlood";
    public const string Water = "Water";
    public const string Nutrients = "Nutrients";

    public List<FluidContainerDefinition> Containers;

    /// <summary>Litres of blood the body makes per second while it is short (it needs water and nutrients for it).</summary>
    public float BloodRegenRate;
    /// <summary>Litres of water and of nutrients used per litre of blood made.</summary>
    public float WaterPerBlood;
    public float NutrientsPerBlood;
    /// <summary>With no water or nutrients left, blood still comes back at this share of the rate (the body's reserves).</summary>
    public float ReserveRegenShare;
    /// <summary>Damage healed per second, shared over hurt limbs and organs, while there are nutrients in the blood...</summary>
    public float NutrientHealRate;
    /// <summary>...using this many litres of nutrients per point healed.</summary>
    public float NutrientsPerHeal;

    [YamlIgnore] public List<FluidContainer>? Live;
    [YamlIgnore] public float TickTimer;
    /// <summary>Damage the nutrients healed in the last tick (tests, readout).</summary>
    [YamlIgnore] public float LastHealed;
    /// <summary>Blood made in the last tick (litres).</summary>
    [YamlIgnore] public float LastRegen;

    public FluidContainersComponent()
    {
        Containers = new List<FluidContainerDefinition>();
        BloodRegenRate = 0.002f;
        WaterPerBlood = 0.5f;
        NutrientsPerBlood = 0.05f;
        ReserveRegenShare = 0.25f;
        NutrientHealRate = 0.3f;
        NutrientsPerHeal = 0.0005f;
        Live = null;
        TickTimer = 0f;
        LastHealed = 0f;
        LastRegen = 0f;
    }

    /// <summary>The live container called <paramref name="id"/>, or null.</summary>
    public readonly FluidContainer? Get(string id)
    {
        if (Live == null) return null;
        foreach (var c in Live) if (string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)) return c;
        return null;
    }
}
