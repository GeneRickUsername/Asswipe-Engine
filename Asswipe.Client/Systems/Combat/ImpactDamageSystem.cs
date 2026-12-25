using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Body;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Damage from a body smashing into something (falls, being thrown into walls), or something big into it, such as a car. Armor is not
/// consulted: the body takes it as a blow (bruised organs near the impact, a head knock concusses the brain). An impact that destroys
/// the brain sends a lethal <see cref="CharacterHitEvent"/> so the body goes limp.
/// </summary>
public sealed class ImpactDamageSystem : EntitySystem
{
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private BodySystem _body = default!;
    [Dependency] private BodyLayerSystem _layers = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -56;

    [Event]
    public void OnRagdollImpact(ref RagdollImpactEvent impact)
    {
        Entity target = impact.Target;
        if (impact.Damage <= 0f || !SkeletonHierarchy.IsAlive(target)) return;
        if (LimbSystem.Absorb(target, impact.Bone, impact.Damage) <= 0f || BodySystem.IsDead(target) && impact.Harm == null) return;
        bool wasDying = _body.IsDeadOrDying(target);

        var harm = Proto.TryIndex<DamagePrototype>(impact.Harm ?? DamagePrototype.Crushing);
        var result = new DamageResult { Outcome = PenetrationOutcome.Unarmored, BodyDamage = impact.Damage, PlateWear = Array.Empty<float>(), Wound = harm?.Wound ?? WoundKind.Crushing, Harm = harm };
        if (harm != null && _layers.PartOf(target, impact.Bone) is { } part)
        {
            result.Layers = _layers.Blow(target, impact.Bone, part, harm, impact.Damage, _damage.LocalNormal(target, impact.Bone, -impact.Direction));
            result.BodyDamage = result.Layers.Total;
        }
        // One that opens the skin bleeds like any other wound.
        if (WoundRules.IsOpen(result.Wound))
        {
            var hit = new CharacterHitEvent(target, impact.Bone, impact.Point, impact.Direction, 0f, result.BodyDamage, HitFlags.None, result.Wound, Bleeds: harm?.Bleeds ?? 1f);
            EventBus.Send(ref hit);
        }
        var dealt = new DamageDealtEvent(target, Entity.Null, impact.Bone, impact.Zone, DamageType.Blunt, result);
        EventBus.Send(ref dealt);
        if (!wasDying && _body.IsDeadOrDying(target)) DamageSystem.SendLethal(target, impact.Bone, impact.Point, impact.Direction, result.BodyDamage);
        if (result.Layers is not { Severed: true } || LimbConditionComponent.LimbOf(impact.Bone) is not { } limb) return;
        var severed = new LimbSeveredEvent(limb, impact.Bone, impact.Point, -impact.Direction);
        EventBus.Raise(target, ref severed);
    }
}
