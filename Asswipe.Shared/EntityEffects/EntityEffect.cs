using Asswipe.Shared.Components.Body;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.EntityEffects;

/// <summary>
/// Something that happens to an entity, as data (SS14's entity effects). A fluid lists them
/// (<see cref="Asswipe.Shared.Prototypes.Body.FluidPrototype.Effects"/>) and BodyFluidSystem applies them to the body that
/// holds the fluid each tick; anything else can apply one through <see cref="EntityEffectSystem"/>.
/// <para>
/// An effect does nothing by itself: applying it raises <see cref="EntityEffectEvent{T}"/> on the target, and whichever
/// systems handle that event for the target's components do the work, with a directed handler:
/// <code>
/// [Event]
/// private void OnHealBody(Entity&lt;BodyComponent&gt; ent, ref EntityEffectEvent&lt;HealBody&gt; args) { ... }
/// </code>
/// so a target without the component is left alone.
/// </para>
/// In YAML an effect is a map whose <c>type</c> names the class (<c>- type: HealBody</c>), with its fields beside it.
/// </summary>
[YamlPolymorphic]
public abstract class EntityEffect
{
    /// <summary>All must hold for the effect to apply.</summary>
    public List<EntityEffectCondition> Conditions { get; set; } = new();

    /// <summary>Chance (0..1) it applies when its conditions hold.</summary>
    public float Probability { get; set; } = 1f;

    /// <summary>Raises this effect's <see cref="EntityEffectEvent{T}"/> on <paramref name="target"/> (conditions already checked).</summary>
    public abstract void RaiseEvent(Entity target, in EntityEffectArgs args);
}

/// <summary>Base of every concrete effect: raises <see cref="EntityEffectEvent{T}"/> with itself as the payload.</summary>
public abstract class EntityEffect<T> : EntityEffect where T : EntityEffect<T>
{
    public override void RaiseEvent(Entity target, in EntityEffectArgs args)
    {
        var ev = new EntityEffectEvent<T>((T)this, args);
        EventBus.Raise(target, ref ev);
    }
}

/// <summary>Raised (directed) on an effect's target when it applies: the effect's data and what it was applied with.</summary>
public struct EntityEffectEvent<T>(T effect, EntityEffectArgs args) where T : EntityEffect<T>
{
    public readonly T Effect = effect;
    public readonly EntityEffectArgs Args = args;
}

/// <summary>
/// What an effect is applied with. From a fluid: the container it is in, the fluid and how much of it there is.
/// <see cref="Scale"/> multiplies rates (the seconds of the fluid tick); 1 for a one-off.
/// </summary>
public readonly record struct EntityEffectArgs(Entity Target, float Scale = 1f, FluidContainer? Container = null, string? Fluid = null, float Quantity = 0f)
{
    /// <summary>Litres of <see cref="Fluid"/> left in <see cref="Container"/> now (handlers before this one may have used some).</summary>
    public float Available => Container != null && Fluid != null ? Container.Get(Fluid) : Quantity;
}

/// <summary>A test an effect makes before it applies (<see cref="EntityEffect.Conditions"/>).</summary>
[YamlPolymorphic]
public abstract class EntityEffectCondition
{
    /// <summary>Applies when the test fails instead.</summary>
    public bool Inverted { get; set; }

    public bool Holds(in EntityEffectArgs args) => Test(args) != Inverted;

    protected abstract bool Test(in EntityEffectArgs args);
}
