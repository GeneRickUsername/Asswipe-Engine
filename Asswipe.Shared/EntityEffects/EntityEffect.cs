using Asswipe.Shared.YAML;
using Asswipe.Shared.Systems.EntityEffects;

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


