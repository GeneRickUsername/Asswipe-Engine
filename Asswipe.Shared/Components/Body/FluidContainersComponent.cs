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
    /// The organ it lives in (<see cref="OrganKind.Other"/>: none). BodySystem attaches the container to that organ's
    /// entity when it spawns the organs (<see cref="FluidContainer.Attached"/>).
    /// </summary>
    public OrganKind Organ { get; set; } = OrganKind.Other;
    /// <summary>
    /// A breached container leaks: each second it loses <see cref="LeakRate"/> × (1 − <see cref="FluidContainer.Integrity"/>)
    /// of what it holds, into <see cref="LeakInto"/> (as far as there is room) or, with none, out of the body.
    /// </summary>
    public float LeakRate { get; set; } = 0.05f;
    public string LeakInto { get; set; } = string.Empty;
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
    /// <summary>
    /// The entity the container is part of (an organ), or <see cref="Entity.Null"/>. Each tick FluidSystem asks it how
    /// whole the container is (<see cref="FluidContainerIntegrityEvent"/>, raised on it), so it never searches for it.
    /// </summary>
    public Entity Attached = Entity.Null;
    /// <summary>How whole it is, 0 (torn open) .. 1 (sealed), as of the last tick.</summary>
    public float Integrity = 1f;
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
/// Fluid containers (<c>- type: FluidContainers</c>): the stomach, the bloodstream, the spinal cavity, each holding litres
/// of <see cref="Asswipe.Shared.Prototypes.Body.FluidPrototype"/>s. FluidSystem (shared) ticks them once a second as
/// containers only: fluids in one container react, a container with <c>absorbInto</c> passes its absorbable fluids on, one
/// inside a damaged organ leaks, and fluids a container makes refill. What a body does with them is other components:
/// <see cref="BloodstreamComponent"/> (the blood) and <see cref="MetabolizerComponent"/> (the fluids' effects), handled by
/// BodyFluidSystem when FluidSystem raises <see cref="FluidTickEvent"/>.
/// </summary>
public struct FluidContainersComponent : IComponent
{
    public const string Stomach = "Stomach";
    public const string Bloodstream = "Bloodstream";
    public const string SpinalCavity = "SpinalCavity";

    public const string OxygenatedBlood = BloodstreamComponent.OxygenatedBlood;
    public const string DeoxygenatedBlood = BloodstreamComponent.DeoxygenatedBlood;
    public const string Water = "Water";
    public const string Nutrients = "Nutrients";

    public List<FluidContainerDefinition> Containers;

    [YamlIgnore] public List<FluidContainer>? Live;
    [YamlIgnore] public float TickTimer;

    public FluidContainersComponent()
    {
        Containers = new List<FluidContainerDefinition>();
        Live = null;
        TickTimer = 0f;
    }

    /// <summary>The live container called <paramref name="id"/>, or null.</summary>
    public readonly FluidContainer? Get(string id)
    {
        if (Live == null) return null;
        foreach (var c in Live) if (string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)) return c;
        return null;
    }
}

/// <summary>
/// Raised on an entity with <see cref="FluidContainersComponent"/> by FluidSystem after each fluid tick's container work
/// (reactions, absorption, leaks, production), for whatever else the entity does with its fluids (BodyFluidSystem).
/// </summary>
public record struct FluidTickEvent(float Dt, bool Dead);

/// <summary>
/// Raised by FluidSystem on a container's <see cref="FluidContainer.Attached"/> entity each tick: handlers lower
/// <see cref="Integrity"/> by how damaged the thing holding the container is (an organ: its function).
/// </summary>
public record struct FluidContainerIntegrityEvent(FluidContainer Container)
{
    public float Integrity = 1f;
}
