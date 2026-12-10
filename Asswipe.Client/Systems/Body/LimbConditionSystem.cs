using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Keeps each character's <see cref="LimbConditionComponent"/>: body damage that lands on an arm or a leg adds to that
/// limb and heals slowly; pain and fading consciousness set the motor gain every muscle is scaled by. Characters that fight
/// (they have a <see cref="NerveComponent"/> and move) get the component on their first limb hit. What the condition does is
/// read elsewhere: BalanceSystem (limp, buckle, sag, collapse, step reach), CombatActionSystem (strike and guard power per
/// arm), RagdollSystem (muscle per body).
/// Runs at Main / -60 (its effects are read next frame).
/// </summary>
public sealed class LimbConditionSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    /// <summary>Share of the muscle pain takes at <see cref="NerveComponent.RagdollPain"/> (it starts at a third of it).</summary>
    public float PainMuscleLoss { get; set; } = 0.6f;
    /// <summary>Share of the muscle a fading consciousness takes (at none).</summary>
    public float ShockMuscleLoss { get; set; } = 0.5f;

    private readonly QueryDescription _query = new QueryDescription().WithAll<LimbConditionComponent>();
    private readonly List<Entity> _scratch = new();

    /// <summary>Last limb damage taken (tests): who, which limb, how much.</summary>
    public (Entity Target, Limb Limb, float Damage)? LastLimbHit { get; private set; }

    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        Entity rig = ev.Target;
        if (!SkeletonHierarchy.IsAlive(rig) || ev.Result.BodyDamage <= 0f) return;
        if (LimbConditionComponent.LimbOf(ev.Bone ?? string.Empty, ev.Zone) is not { } limb) return;
        if (!rig.Has<LimbConditionComponent>())
        {
            if (!rig.Has<NerveComponent>() || !rig.Has<CombatMovementComponent>()) return;
            AddComponent(rig, new LimbConditionComponent());
        }
        ref var c = ref rig.Get<LimbConditionComponent>();
        float d = ev.Result.BodyDamage;
        switch (limb)
        {
            case Limb.ArmL: c.ArmL += d; break;
            case Limb.ArmR: c.ArmR += d; break;
            case Limb.LegL: c.LegL += d; break;
            default: c.LegR += d; break;
        }
        LastLimbHit = (rig, limb, d);
    }

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        _scratch.Clear();
        Core.World.Query(in _query, (Entity e) => _scratch.Add(e));
        foreach (var rig in _scratch)
        {
            ref var c = ref rig.Get<LimbConditionComponent>();
            float heal = MathF.Max(0f, c.HealRate) * deltaTime;
            c.ArmL = MathF.Max(0f, c.ArmL - heal);
            c.ArmR = MathF.Max(0f, c.ArmR - heal);
            c.LegL = MathF.Max(0f, c.LegL - heal);
            c.LegR = MathF.Max(0f, c.LegR - heal);

            float gain = 1f;
            if (rig.Has<NerveComponent>())
            {
                var n = rig.Get<NerveComponent>();
                float limit = MathF.Max(1f, n.RagdollPain);
                gain *= 1f - PainMuscleLoss * SmoothStep(limit * 0.33f, limit, n.Pain);
                gain *= 1f - ShockMuscleLoss * (1f - Math.Clamp(n.Consciousness, 0f, 1f));
            }
            if (rig.Has<DeadComponent>()) gain = 0f;
            c.MotorGain = Math.Clamp(gain, 0f, 1f);
        }
    }

    /// <summary>Heals every limb (respawn, editor reset).</summary>
    public void Restore(Entity rig)
    {
        if (!rig.IsAlive() || !rig.Has<LimbConditionComponent>()) return;
        ref var c = ref rig.Get<LimbConditionComponent>();
        c.ArmL = c.ArmR = c.LegL = c.LegR = 0f;
        c.BuckleL = c.BuckleR = 0f;
        c.MotorGain = 1f;
    }

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / MathF.Max(1e-4f, b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
