using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Events.Animation;
using Silk.NET.Maths;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Animation;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// The procedural block's limbs (DefenseSystem). At IkOverrides the blocking hand or foot is claimed and
/// moved so that its forearm or shin, not the fist or the foot, lies across the blow's line at the meeting point: the hand
/// goes a little above and in front of it (the forearm upright across a high blow), the foot below it (the shin raised
/// and pushed forward against a low one). There are no evasion poses: dodging was removed.
/// </summary>
public sealed class DefenseAnimationSystem : EntitySystem
{

    [Dependency] private BladeGeometrySystem _blades = default!;

    /// <summary>Last block pose applied to the player (tests, debug): what and its weight.</summary>
    public (AutoDefense Defense, float Weight) LastDefensePose { get; private set; }
    /// <summary>Last blocking limb target (tests, debug): the effector bone and its world target.</summary>
    public (string Bone, Vector3D<double> Target) LastBlockTarget { get; private set; }

    private static bool IsAimingFirearm(Entity rig) =>
        rig.Has<Asswipe.Shared.Components.Weapons.FirearmComponent>() &&
        rig.Get<Asswipe.Shared.Components.Weapons.FirearmComponent>().Drawn &&
        rig.Has<Asswipe.Shared.Components.Player.AimComponent>() &&
        rig.Get<Asswipe.Shared.Components.Player.AimComponent>().Aiming;

    public void PoseDefense(Entity rig, in PoseEvaluationEvent ev, bool record)
    {
        if (!rig.Has<CombatActionComponent>() || !rig.Has<DefensePoseConfigComponent>()) return;
        if (IsAimingFirearm(rig)) return;
        ref readonly var cfg = ref rig.Get<DefensePoseConfigComponent>();
        ref readonly var a = ref rig.Get<CombatActionComponent>();
        if (record) LastDefensePose = (a.Defense, a.DefendWeight);
        // The block pose picked from the combat graph (when it has an authored pose) comes in with the block; the IK then
        // puts its limb on the blow.
        if (a.Defense == AutoDefense.None || a.BlockPoseId is not { Length: > 0 } id || a.DefendWeight <= 1e-3f) return;
        float w = Math.Clamp(a.DefendWeight, 0f, 1f);
        var layer = ev with { MirrorPoses = NaturalWeaponsComponent.LeadsLeft(rig) };
        if (!layer.Blend(id, w * w * (3f - 2f * w) * cfg.PoseBlendScale, RigPoseMath.IsFullBody)) return;
        if (record) LastBlockPoseBlend = (id, w);
    }

    /// <summary>Last block pose blended in for the player (tests, debug): the pose and its weight.</summary>
    public (string Pose, float Weight) LastBlockPoseBlend { get; private set; }

    /// <summary>The block's hand or foot goes where its forearm or shin meets the blow (claimed, so the solver takes it there).</summary>
    public void ClaimLimbs(Entity rig, List<FabrikChainSpec> chains, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<CombatActionComponent>() || !rig.Has<TransformComponent>() || !rig.Has<DefensePoseConfigComponent>()) return;
        if (IsAimingFirearm(rig)) return;
        ref readonly var cfg = ref rig.Get<DefensePoseConfigComponent>();
        ref readonly var a = ref rig.Get<CombatActionComponent>();
        // The attacker in a bind turns its weapon hand so the blade runs from its grip through the bind point.
        if (a.Defense is not (AutoDefense.Intercept or AutoDefense.Check) || a.DefendWeight <= 1e-3f) return;
        // A fighter in the middle of its own move keeps the move's animation: the guard never claims a limb from it.
        if (a.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery) return;
        float w = Math.Clamp(a.DefendWeight, 0f, 1f);
        bool arm = a.Defense == AutoDefense.Intercept;
        bool left = a.DefendSide > 0f;
        string limb = arm ? (left ? cfg.HandLeftBone : cfg.HandRightBone) : (left ? cfg.FootLeftBone : cfg.FootRightBone);
        Vector3 blade = default;
        if (arm && _blades.TryGripBlade(rig, out var weaponHand, out var gripBlade) && gripBlade.Length() > cfg.MinBladeLength)
        {
            limb = weaponHand;
            blade = gripBlade;
        }
        var t = rig.Get<TransformComponent>();
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, t.Rotation));
        Vector3 ahead = -a.DefendDirection;
        ahead -= up * Vector3.Dot(ahead, up);
        ahead = ahead.LengthSquared() > 1e-6f ? Vector3.Normalize(ahead) : Vector3.Transform(Vector3.UnitZ, t.Rotation);
        Vector3 meet = (a.DefendPoint - t.Position).ToFloat(); // measured from the body, like the target
        Vector3 target = arm
            ? meet + up * cfg.ForearmHandRise + ahead * cfg.ForearmHandForward
            : meet - up * cfg.ShinFootDrop + ahead * cfg.ShinFootForward;

        if (!arm)
        {
            float h = Vector3.Dot(target, up);
            if (h < cfg.ShinFootMinHeight) target += up * (cfg.ShinFootMinHeight - h);
        }
        var bones = SkeletonHierarchy.BoneMap(rig);
        for (int i = 0; i < chains.Count; i++)
        {
            if (chains[i].EndEffectorBone != limb || !bones.TryGetValue(limb, out var bone)) continue;
            Vector3 posed = RigPoseMath.CharPosition(rig, bone, ev.WorkingBones);
            if (!float.IsFinite(posed.X + posed.Y + posed.Z) || !float.IsFinite(target.X + target.Y + target.Z)) return;
            Vector3D<double> from = RigPoseMath.ToWorld(rig, posed);
            Vector3D<double> to = t.Position + target.ToDouble();
            var spec = chains[i];
            if (blade != Vector3.Zero)
            {
                var hand = Asswipe.Systems.IK.FABRIKSolverSystem.ComputeWorldRotation(bone);
                var socket = spec.HasEffectorSocket && spec.EffectorSocketRotation.LengthSquared() > 1e-8f
                    ? Quaternion.Normalize(spec.EffectorSocketRotation) : Quaternion.Identity;
                var localBlade = Vector3.Transform(blade, socket);
                var current = Vector3.Transform(localBlade, hand);
                var desired = a.DefendBlade.LengthSquared() > 0.5f ? a.DefendBlade : current;
                var turn = Asswipe.Shared.Extensions.FabrikSolver.FromToRotation(current, desired);
                var goal = Quaternion.Normalize(Quaternion.Concatenate(hand, turn));
                var offset = spec.HasEffectorSocket ? spec.EffectorSocketPosition : Vector3.Zero;
                target = meet - Vector3.Transform(offset + localBlade * cfg.BladeMidpoint, goal);
                // Keep intercept wrist outside the chest/ribcage cylinder so close parries push forward instead of clipping into the torso!
                Vector3 horiz = target - up * Vector3.Dot(target, up);
                float minTorsoClear = 0.27f;
                float horizLen = horiz.Length();
                if (horizLen < minTorsoClear)
                {
                    Vector3 outDir = horizLen > 1e-4f ? Vector3.Normalize(horiz + ahead * 0.45f) : ahead;
                    target += outDir * (minTorsoClear - horizLen);
                }
                to = t.Position + target.ToDouble();
                spec.TargetRotation = Quaternion.Slerp(hand, goal, w);
                spec.HasTargetRotation = true;
            }
            else spec.HasTargetRotation = false;
            spec.TargetPosition = from + (to - from) * w;

            spec.AvoidBody = true;
            spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
            LastBlockTarget = (limb, spec.TargetPosition);

            // Keep off-hand coupled to the pommel / mid-blade on 2H and Half-Sword weapon parries so the grip never detaches!
            if (blade != Vector3.Zero && rig.Has<CombatStyleComponent>())
            {
                var grip = rig.Get<CombatStyleComponent>().GripStyle;
                if (grip is Asswipe.Shared.Combat.WeaponGripStyle.TwoHanded or Asswipe.Shared.Combat.WeaponGripStyle.HalfSword)
                {
                    string offHand = limb == cfg.HandRightBone ? cfg.HandLeftBone : cfg.HandRightBone;
                    float along = grip == Asswipe.Shared.Combat.WeaponGripStyle.HalfSword ? 0.24f : -0.11f;
                    var primRot = spec.HasTargetRotation ? spec.TargetRotation : Asswipe.Systems.IK.FABRIKSolverSystem.ComputeWorldRotation(bone);
                    var primSock = spec.HasEffectorSocket && spec.EffectorSocketRotation.LengthSquared() > 1e-8f
                        ? Quaternion.Normalize(spec.EffectorSocketRotation) : Quaternion.Identity;
                    var bladeDirW = Vector3.Normalize(Vector3.Transform(Vector3.Transform(blade, primSock), primRot));
                    var gripPosW = spec.TargetPosition + Vector3.Transform(spec.HasEffectorSocket ? spec.EffectorSocketPosition : Vector3.Zero, primRot).ToDouble();
                    var offGoalW = gripPosW + (bladeDirW * along).ToDouble();
                    for (int oi = 0; oi < chains.Count; oi++)
                    {
                        if (chains[oi].EndEffectorBone != offHand || !bones.TryGetValue(offHand, out var offBone)) continue;
                        Vector3 offPosed = RigPoseMath.CharPosition(rig, offBone, ev.WorkingBones);
                        if (!float.IsFinite(offPosed.X + offPosed.Y + offPosed.Z)) break;
                        Vector3D<double> offFrom = RigPoseMath.ToWorld(rig, offPosed);
                        var offSpec = chains[oi];
                        offSpec.TargetPosition = offFrom + (offGoalW - offFrom) * w;
                        offSpec.HasTargetRotation = false;
                        offSpec.AvoidBody = true;
                        offSpec.TargetIsSocket = false;
                        offSpec.Claimed = true;
                        chains[oi] = offSpec;
                        break;
                    }
                }
            }
            return;
        }
    }
}
