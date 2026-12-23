using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Body;

/// <summary>
/// Hurts the parts of a body that too little or too much pressure can reach (<see cref="PressureLimitsComponent"/>): bare
/// limbs, what the nose and mouth lead to, and what lies behind an open wound.
/// </summary>
public sealed class BodyPressureSystem : EntitySystem
{
    private const string Cause = "pressure";

    /// <summary>Damage a second that this pressure does to a part that can bear least..most.</summary>
    public static float Harm(in PressureLimitsComponent limits, float pressure, float least, float most) => limits.Damage *
        (pressure < least ? (least - pressure) / least : pressure > most ? (pressure - most) / MathF.Max(1f, most) : 0f);

    [Event]
    private void OnAir(Entity<PressureLimitsComponent> ent, ref AirFeltEvent args)
    {
        var body = ent.Owner;
        if (body.Has<DeadComponent>()) return;
        ref var limits = ref ent.Comp;
        var worn = WornGear.Protection(Core.World, body);
        float outside = args.Outside.Pressure, seconds = args.Seconds;

        float dealt = 0f;
        if (body.Has<LimbConditionComponent>())
        {
            ref var state = ref body.Get<LimbConditionComponent>();
            foreach (var (limb, bones) in limits.Limbs) dealt += HurtLimb(ref state, limb, bones, limits, worn, outside, seconds);
        }
        dealt += HurtOrgans(body, limits, worn, outside, seconds);
        limits.Hurting = dealt / MathF.Max(1e-3f, seconds);
        dealt += Burst(body, ref limits, worn, args.Breathed.Pressure);

        limits.Ache = dealt > 0f ? limits.Ache + dealt * limits.Pain : 0f;
        if (limits.Ache < limits.PainBlow || !body.Has<NerveComponent>()) return;
        body.Get<NerveComponent>().PendingPain += limits.Ache;
        limits.Ache = 0f;
    }

    /// <summary>Damage a second to a place, with whatever covers it.</summary>
    private static float HarmAt(string place, in PressureLimitsComponent limits, List<PressureProtectionComponent> worn, float pressure)
    {
        float least = limits.Least, most = limits.Most;
        foreach (var p in worn)
        {
            if (!p.Protects(place)) continue;
            least = MathF.Min(least, p.Least);
            most = MathF.Max(most, p.Most);
        }
        return Harm(limits, pressure, least, most);
    }

    private static float HurtLimb(ref LimbConditionComponent state, Limb limb, List<string> bones, in PressureLimitsComponent limits,
        List<PressureProtectionComponent> worn, float pressure, float seconds)
    {
        float worst = 0f;
        int bare = 0;
        foreach (string bone in bones)
        {
            float harm = HarmAt(bone, limits, worn, pressure);
            if (harm <= 0f) continue;
            bare++;
            worst = MathF.Max(worst, harm);
        }
        // A lost glove costs the hand, not the arm.
        float before = state.Damage(limb), costs = state.MaxDamage * bare / MathF.Max(1, bones.Count);
        if (worst <= 0f || before >= costs) return 0f;
        // It doesn't heal while this goes on, so what it heals by itself is put back.
        float dealt = worst * seconds;
        state.Hurt(limb, MathF.Min(costs - before, dealt + MathF.Max(0f, state.HealRate) * seconds));
        return dealt;
    }

    private static float HurtOrgans(Entity body, in PressureLimitsComponent limits, List<PressureProtectionComponent> worn, float pressure, float seconds)
    {
        float dealt = 0f;
        foreach (var organ in BodyFluidSystem.Organs(body))
        {
            if (!SkeletonHierarchy.IsAlive(organ) || !organ.Has<OrganComponent>()) continue;
            var kind = organ.Get<OrganComponent>().Kind;
            if (limits.Organs.Find(o => o.Kind == kind) is not { } way) continue;
            float harm = way.ThroughMouth ? HarmAt(PressureLimitsComponent.Mouth, limits, worn, pressure) : 0f;
            if (Open(body, way.Behind, limits)) harm = MathF.Max(harm, HarmAt(way.Behind, limits, worn, pressure));
            dealt += OrganWork.Wear(organ, harm * way.Strength * seconds, Cause);
        }
        return dealt;
    }

    /// <summary>Whether a deep wound that nobody presses on is open at this bone.</summary>
    private static bool Open(Entity body, string bone, in PressureLimitsComponent limits)
    {
        if (bone.Length == 0 || !body.Has<CirculationComponent>() || body.Get<CirculationComponent>().Bleeds is not { } bleeds) return false;
        foreach (var bleed in bleeds)
            if (bleed.Bone == bone && bleed.Kind != WoundKind.Crushing && bleed.Rate >= limits.WoundOpensAt && bleed.Press < limits.WoundPressedShut) return true;
        return false;
    }

    /// <summary>Lungs that nothing seals burst when the pressure falls away at once.</summary>
    private static float Burst(Entity body, ref PressureLimitsComponent limits, List<PressureProtectionComponent> worn, float felt)
    {
        float before = limits.Felt;
        limits.Felt = felt;
        if (before <= 0f || felt >= before * (1f - limits.SuddenLoss) || worn.Any(p => p.Protects(PressureLimitsComponent.Mouth))) return 0f;
        float dealt = 0f;
        foreach (var organ in BodyFluidSystem.Organs(body))
            if (SkeletonHierarchy.IsAlive(organ) && organ.Has<LungComponent>()) dealt += OrganWork.Wear(organ, limits.Burst, Cause);
        return dealt;
    }
}
