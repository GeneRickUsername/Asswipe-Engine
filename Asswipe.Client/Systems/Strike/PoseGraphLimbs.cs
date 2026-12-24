using Asswipe.Client.Systems.Animation;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>Resolve the primary strike contact in authored order. Keep explicit limbs for poses without contacts.</summary>
internal static class PoseGraphLimbs
{
    private static readonly AttackLimb[] Limbs = Enum.GetValues<AttackLimb>();

    public static bool Sync(CombatWeaponPrototype weapon, StrikePoseSystem poses)
    {
        bool changed = false;
        foreach (var node in weapon.PoseGraph)
        {
            if (node.Stage is not (PoseStage.Strike or PoseStage.Windup)) continue;
            var limb = Resolve(node, poses);
            if (limb == null && node.Stage == PoseStage.Windup && weapon.AutoStrike(node) is { } strike)
                limb = Resolve(strike, poses) ?? strike.Limb;
            if (limb is not { } resolved || node.Limb == resolved) continue;
            node.Limb = resolved;
            changed = true;
        }
        return changed;
    }

    private static AttackLimb? Resolve(AttackDefinition node, StrikePoseSystem poses)
    {
        if (poses.PoseStrikeOf(node) is not { } strike) return null;
        if (strike.ActiveTarget() is { Length: > 0 } target)
            foreach (var limb in Limbs)
                if (AttackAnimationSystem.EffectorBone(limb) == target) return limb;
        foreach (var contact in strike.Effectors)
            foreach (var limb in Limbs)
                if (AttackAnimationSystem.EffectorBone(limb) == contact.Bone) return limb;
        return null;
    }
}
