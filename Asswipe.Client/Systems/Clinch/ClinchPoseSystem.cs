using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>Puts the arms that hold an opponent, and the one on its way to, on their sockets (GripSystem, ClinchSystem).</summary>
public sealed class ClinchPoseSystem : EntitySystem
{
    [Dependency] private GripSystem _grips = default!;
    [Dependency] private CombatWeaponrySystem _weaponry = default!;

    [Event]
    public void OnPose(ref PoseEvaluationEvent ev)
    {
        Entity rig = ev.RootEntity;
        if (ev.Stage != PoseEvaluationStage.IkPriority || !rig.Has<ClinchComponent>() || !rig.Has<CombatActionComponent>()) return;
        foreach (var g in _grips.Grips)
        {
            if (g.Holder == rig && GripSystem.TrySocket(g.Held, g.Socket, out var at))
                CloseQuarters.PlaceHand(ev, g.LeftHand, at, 1f);
            else if (g.Held == rig && SkeletonHierarchy.IsAlive(g.Hand) && CombatRules.IsArm(g.Socket.Bone))
            {
                // Pin the defender's gripped arm toward the grappler's hand so it doesn't animate freely while held.
                bool heldLeft = CombatRules.IsLeftBone(g.Socket.Bone);
                var holderHandPos = SkeletonHierarchy.ComputeWorldMatrix(g.Hand).GetTranslation();
                CloseQuarters.PlaceHand(ev, heldLeft, holderHandPos, 0.85f);
            }
        }
        if (Reaching(rig, out bool left, out var target, out float weight)) CloseQuarters.PlaceHand(ev, left, target, weight);
    }

    /// <summary>The hand that is going for a socket: a grab, or a grip move.</summary>
    private bool Reaching(Entity rig, out bool left, out Vector3D<double> target, out float weight)
    {
        left = false; target = default; weight = 0f;
        if (rig.Has<GrabReachComponent>())
        {
            var reach = rig.Get<GrabReachComponent>();
            if (!SkeletonHierarchy.IsAlive(reach.Hand) || !GripSystem.TrySocket(reach.Target, reach.Socket, out target)) return false;
            left = reach.Hand.Get<HandComponent>().Left;
            weight = Math.Clamp(reach.Time / MathF.Max(1e-3f, rig.Get<ClinchComponent>().GrabTime), 0f, 1f);
            return true;
        }
        ref readonly var a = ref rig.Get<CombatActionComponent>();
        if (a.ClinchWith == Entity.Null || a.State is not (CombatActionState.Windup or CombatActionState.Active) || !a.ClinchWith.Has<ClinchComponent>()) return false;
        if (CombatRules.CurrentAttack(_weaponry.CurrentWeapon(rig), a) is not { Kind: MoveKind.Grip } atk
            || a.ClinchWith.Get<ClinchComponent>().Socket(atk.Socket) is not { } socket || !GripSystem.TrySocket(a.ClinchWith, socket, out target)) return false;
        float t = a.StateLength > 0f ? Math.Clamp(a.StateTime / a.StateLength, 0f, 1f) : 1f;
        weight = a.State == CombatActionState.Windup ? t * 0.6f : 0.6f + 0.4f * t;
        left = CombatRules.LeftLimb(CombatRules.PhysicalLimb(rig, atk.Limb));
        return true;
    }
}
