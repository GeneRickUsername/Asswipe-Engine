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
/// The procedural block's limbs (CombatActionSystem.Defense). At IkOverrides the blocking hand or foot is claimed and
/// moved so that its forearm or shin, not the fist or the foot, lies across the blow's line at the meeting point: the hand
/// goes a little above and in front of it (the forearm upright across a high blow), the foot below it (the shin raised
/// and pushed forward against a low one). There are no evasion poses: dodging was removed.
/// </summary>
public sealed class DefenseAnimationSystem : EntitySystem
{
    [Dependency] private CombatActionSystem _combatSystem = default!;
    [Dependency] private BladeGeometrySystem _blades = default!;

    /// <summary>Last block pose applied to the player (tests, debug): what and its weight.</summary>
    public (AutoDefense Defense, float Weight) LastDefensePose { get; private set; }
    /// <summary>Last blocking limb target (tests, debug): the effector bone and its world target.</summary>
    public (string Bone, Vector3D<double> Target) LastBlockTarget { get; private set; }

    public void PoseDefense(Entity rig, in PoseEvaluationEvent ev, bool record)
    {
        if (!rig.Has<CombatActionComponent>() || !rig.Has<DefensePoseConfigComponent>()) return;
        ref readonly var cfg = ref rig.Get<DefensePoseConfigComponent>();
        ref readonly var a = ref rig.Get<CombatActionComponent>();
        if (record) LastDefensePose = (a.Defense, a.DefendWeight);
        // The block pose picked from the combat graph (when it has an authored pose) comes in with the block; the IK then
        // puts its limb on the blow.
        if (a.Defense == AutoDefense.None || a.BlockPoseId is not { Length: > 0 } id || a.DefendWeight <= 1e-3f) return;
        float w = Math.Clamp(a.DefendWeight, 0f, 1f);
        if (!ev.Blend(id, w * w * (3f - 2f * w) * cfg.PoseBlendScale, RigPoseMath.IsFullBody)) return;
        if (record) LastBlockPoseBlend = (id, w);
    }

    /// <summary>Last block pose blended in for the player (tests, debug): the pose and its weight.</summary>
    public (string Pose, float Weight) LastBlockPoseBlend { get; private set; }

    /// <summary>The block's hand or foot goes where its forearm or shin meets the blow (claimed, so the solver takes it there).</summary>
    public void ClaimLimbs(Entity rig, List<FabrikChainSpec> chains, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<CombatActionComponent>() || !rig.Has<TransformComponent>() || !rig.Has<DefensePoseConfigComponent>()) return;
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
        var t = rig.Get<TransformComponent>();
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, t.Rotation));
        Vector3 ahead = -a.DefendDirection;
        ahead -= up * Vector3.Dot(ahead, up);
        ahead = ahead.LengthSquared() > 1e-6f ? Vector3.Normalize(ahead) : Vector3.Transform(Vector3.UnitZ, t.Rotation);
        Vector3 meet = a.DefendPoint;
        Vector3 target = arm
            ? meet + up * cfg.ForearmHandRise + ahead * cfg.ForearmHandForward
            : meet - up * cfg.ShinFootDrop + ahead * cfg.ShinFootForward;
        // A weapon in the hand parries with its blade, not the hand: the hand goes back along the blade so the middle of it
        // lies across the blow's line at the meeting point (the blade's direction is the posed forearm's, as the contact
        // test takes it).
        float bladeLength = arm ? _combatSystem.GuardBladeLength(rig) : 0f;
        bool bladeAim = false;
        Vector3 bladeBack = Vector3.Zero;
        if (bladeLength > cfg.MinBladeLength && _blades.TryBladeSegment(rig, out var bladeGrip, out var bladeTip, out _, out _))
        {
            // Where the weapon was drawn last frame: its middle goes on the blow, whatever the hand's turn.
            bladeBack = (bladeTip - bladeGrip) * cfg.BladeMidpoint;
            bladeAim = true;
        }
        else if (bladeLength > cfg.MinBladeLength)
        {
            var allBones = SkeletonHierarchy.BoneMap(rig);
            string forearm = left ? cfg.ForearmLeftBone : cfg.ForearmRightBone;
            if (allBones.TryGetValue(limb, out var handBone) && allBones.TryGetValue(forearm, out var foreBone))
            {
                var h = RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, handBone, ev.WorkingBones));
                var f = RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, foreBone, ev.WorkingBones));
                Vector3 along = (h - f).ToFloat();
                if (along.LengthSquared() > 1e-6f && float.IsFinite(along.X + along.Y + along.Z))
                {
                    bladeBack = Vector3.Normalize(along) * (bladeLength * cfg.BladeMidpoint);
                    bladeAim = true;
                }
            }
        }
        // The blade crosses the blow along the direction the guard worked out, not whichever way the forearm happens to point.
        if (arm && a.DefendBlade.LengthSquared() > 0.5f && bladeLength > cfg.MinBladeLength) { bladeBack = a.DefendBlade * (bladeLength * cfg.BladeMidpoint); bladeAim = true; }
        if (bladeAim) target = meet - bladeBack;
        if (!arm)
        {
            float h = Vector3.Dot(target - t.Position.ToFloat(), up);
            if (h < cfg.ShinFootMinHeight) target += up * (cfg.ShinFootMinHeight - h);
        }
        var bones = SkeletonHierarchy.BoneMap(rig);
        for (int i = 0; i < chains.Count; i++)
        {
            if (chains[i].EndEffectorBone != limb || !bones.TryGetValue(limb, out var bone)) continue;
            Vector3 posed = RigPoseMath.CharPosition(rig, bone, ev.WorkingBones);
            if (!float.IsFinite(posed.X + posed.Y + posed.Z) || !float.IsFinite(target.X + target.Y + target.Z)) return;
            Vector3D<double> from = RigPoseMath.ToWorld(rig, posed);
            Vector3D<double> to = new(target.X, target.Y, target.Z);
            var spec = chains[i];
            spec.TargetPosition = from + (to - from) * w;
            spec.HasTargetRotation = false;
            // Turn the hand so the blade lies along the crossing direction (as drawn, from the weapon's own placement).
            if (arm && a.DefendBlade.LengthSquared() > 0.5f && _blades.TryBladeSegment(rig, out var drawnGrip, out var drawnTip, out _, out _))
            {
                Vector3 now = drawnTip - drawnGrip;
                if (now.LengthSquared() > 1e-6f)
                {
                    now = Vector3.Normalize(now);
                    Vector3 axis = Vector3.Cross(now, a.DefendBlade);
                    float sin = axis.Length(), cos = Math.Clamp(Vector3.Dot(now, a.DefendBlade), -1f, 1f);
                    if (sin > 1e-4f)
                    {
                        Quaternion handNow = Asswipe.Shared.Physics.BoneColliderMath.ExtractRotation(SkeletonHierarchy.ComputeWorldMatrix(bone));
                        Quaternion want = Quaternion.Normalize(Quaternion.Concatenate(handNow, Quaternion.CreateFromAxisAngle(axis / sin, MathF.Atan2(sin, cos))));
                        spec.TargetRotation = Quaternion.Slerp(handNow, want, w);
                        spec.HasTargetRotation = true;
                    }
                }
            }
            spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
            LastBlockTarget = (limb, spec.TargetPosition);
            return;
        }
    }
}
