using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Events.Animation;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// The procedural block's limbs (CombatActionSystem.Defense). At IkOverrides the blocking hand or foot is claimed and
/// moved so that its forearm or shin, not the fist or the foot, lies across the blow's line at the meeting point: the hand
/// goes a little above and in front of it (the forearm upright across a high blow), the foot below it (the shin raised
/// and pushed forward against a low one). There are no evasion poses: dodging was removed.
/// </summary>
public sealed partial class ManeuverAnimationSystem
{
    [Dependency] private Asswipe.Client.Systems.Combat.CombatActionSystem _combatSystem = default!;

    /// <summary>How far (m) the hand sits above the meeting point (so the forearm's middle is on the blow), and in front.</summary>
    public float ForearmHandRise = 0.13f;
    public float ForearmHandForward = 0.04f;
    /// <summary>How far (m) the foot sits below the meeting point (so the shin's middle is on the blow), and in front.</summary>
    public float ShinFootDrop = 0.2f;
    public float ShinFootForward = 0.06f;
    /// <summary>Lowest the blocking foot goes (m above the root).</summary>
    public float ShinFootMinHeight = 0.12f;

    /// <summary>Last block pose applied to the player (tests, debug): what and its weight.</summary>
    public (AutoDefense Defense, float Weight) LastDefensePose { get; private set; }
    /// <summary>Last blocking limb target (tests, debug): the effector bone and its world target.</summary>
    public (string Bone, Vector3D<double> Target) LastBlockTarget { get; private set; }

    private void PoseDefense(Entity rig, in PoseEvaluationEvent ev, bool record)
    {
        if (!rig.Has<CombatActionComponent>()) return;
        ref readonly var a = ref rig.Get<CombatActionComponent>();
        if (record) LastDefensePose = (a.Defense, a.DefendWeight);
        // The block pose picked from the combat graph (when it has an authored pose) comes in with the block; the IK then
        // puts its limb on the blow.
        if (a.Defense == AutoDefense.None || a.BlockPoseId is not { Length: > 0 } id || a.DefendWeight <= 1e-3f) return;
        float w = Math.Clamp(a.DefendWeight, 0f, 1f);
        if (!ev.Blend(id, w * w * (3f - 2f * w), RigPoseMath.IsFullBody)) return;
        if (record) LastBlockPoseBlend = (id, w);
    }

    /// <summary>Last block pose blended in for the player (tests, debug): the pose and its weight.</summary>
    public (string Pose, float Weight) LastBlockPoseBlend { get; private set; }

    /// <summary>The block's hand or foot goes where its forearm or shin meets the blow (claimed, so the solver takes it there).</summary>
    private void ClaimDefenseLimbs(Entity rig, List<FabrikChainSpec> chains, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<CombatActionComponent>() || !rig.Has<Asswipe.Shared.Components.TransformComponent>()) return;
        ref readonly var a = ref rig.Get<CombatActionComponent>();
        // The attacker in a bind turns its weapon hand so the blade runs from its grip through the bind point.
        if (a.BindTime > 0f && a.BindDefender != Entity.Null) { ClaimBindHand(rig, chains, a, ev); return; }
        if (a.Defense is not (AutoDefense.Intercept or AutoDefense.Check) || a.DefendWeight <= 1e-3f) return;
        float w = Math.Clamp(a.DefendWeight, 0f, 1f);
        bool arm = a.Defense == AutoDefense.Intercept;
        string limb = arm ? (a.DefendSide > 0f ? "hand.L" : "hand.R") : (a.DefendSide > 0f ? "foot.L" : "foot.R");
        var t = rig.Get<Asswipe.Shared.Components.TransformComponent>();
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, t.Rotation));
        Vector3 ahead = -a.DefendDirection;
        ahead -= up * Vector3.Dot(ahead, up);
        ahead = ahead.LengthSquared() > 1e-6f ? Vector3.Normalize(ahead) : Vector3.Transform(Vector3.UnitZ, t.Rotation);
        Vector3 meet = a.DefendPoint;
        Vector3 target = arm
            ? meet + up * ForearmHandRise + ahead * ForearmHandForward
            : meet - up * ShinFootDrop + ahead * ShinFootForward;
        // A weapon in the hand parries with its blade, not the hand: the hand goes back along the blade so the middle of it
        // lies across the blow's line at the meeting point (the blade's direction is the posed forearm's, as the contact
        // test takes it).
        float bladeLength = arm ? _combatSystem.GuardBladeLength(rig) : 0f;
        bool bladeAim = false;
        Vector3 bladeBack = Vector3.Zero;
        if (bladeLength > 0.05f && _combatSystem.TryBladeSegment(rig, out var bladeGrip, out var bladeTip, out _, out _))
        {
            // Where the weapon was drawn last frame: its middle goes on the blow, whatever the hand's turn.
            bladeBack = (bladeTip - bladeGrip) * 0.5f;
            bladeAim = true;
        }
        else if (bladeLength > 0.05f)
        {
            var allBones = Bones(rig);
            string forearm = a.DefendSide > 0f ? "forearm.L" : "forearm.R";
            if (allBones.TryGetValue(limb, out var handBone) && allBones.TryGetValue(forearm, out var foreBone))
            {
                var h = RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, handBone, ev.WorkingBones));
                var f = RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, foreBone, ev.WorkingBones));
                Vector3 along = (h - f).ToFloat();
                if (along.LengthSquared() > 1e-6f && float.IsFinite(along.X + along.Y + along.Z))
                {
                    bladeBack = Vector3.Normalize(along) * (bladeLength * 0.5f);
                    bladeAim = true;
                }
            }
        }
        // The blade crosses the blow along the direction the guard worked out, not whichever way the forearm happens to point.
        if (arm && a.DefendBlade.LengthSquared() > 0.5f && bladeLength > 0.05f) { bladeBack = a.DefendBlade * (bladeLength * 0.5f); bladeAim = true; }
        if (bladeAim) target = meet - bladeBack;
        if (!arm)
        {
            float h = Vector3.Dot(target - t.Position.ToFloat(), up);
            if (h < ShinFootMinHeight) target += up * (ShinFootMinHeight - h);
        }
        var bones = Bones(rig);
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
            if (arm && a.DefendBlade.LengthSquared() > 0.5f && _combatSystem.TryBladeSegment(rig, out var drawnGrip, out var drawnTip, out _, out _))
            {
                Vector3 now = drawnTip - drawnGrip;
                if (now.LengthSquared() > 1e-6f)
                {
                    now = Vector3.Normalize(now);
                    Vector3 axis = Vector3.Cross(now, a.DefendBlade);
                    float sin = axis.Length(), cos = Math.Clamp(Vector3.Dot(now, a.DefendBlade), -1f, 1f);
                    if (sin > 1e-4f)
                    {
                        Quaternion handNow = Asswipe.Shared.Physics.BoneColliderMath.ExtractRotation(Asswipe.Shared.Engine.SkeletonHierarchy.ComputeWorldMatrix(bone));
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

    /// <summary>
    /// A bind's attacker keeps its hand where it is and turns it, so its blade points from the grip at the bind point (the
    /// contest moves that point left or right, and the blade follows). Eased in over the first moments of the bind.
    /// </summary>
    private void ClaimBindHand(Entity rig, List<FabrikChainSpec> chains, in CombatActionComponent a, in PoseEvaluationEvent ev)
    {
        string limb = a.BindAtkLeft ? "hand.L" : "hand.R";
        if (!_combatSystem.TryBladeSegment(rig, out var grip, out var tip, out _, out _)) return;
        Vector3 bind = new((float)a.BindPoint.X, (float)a.BindPoint.Y, (float)a.BindPoint.Z);
        Vector3 want = bind - grip;
        Vector3 now = tip - grip;
        if (want.LengthSquared() < 1e-6f || now.LengthSquared() < 1e-6f) return;
        want = Vector3.Normalize(want); now = Vector3.Normalize(now);
        float w = Math.Clamp(a.BindTime * 6f, 0f, 1f);
        var bones = Bones(rig);
        if (!bones.TryGetValue(limb, out var bone)) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (chains[i].EndEffectorBone != limb) continue;
            Vector3 axis = Vector3.Cross(now, want);
            float sin = axis.Length(), cos = Math.Clamp(Vector3.Dot(now, want), -1f, 1f);
            if (sin <= 1e-4f) return;
            var spec = chains[i];
            Quaternion handNow = Asswipe.Shared.Physics.BoneColliderMath.ExtractRotation(Asswipe.Shared.Engine.SkeletonHierarchy.ComputeWorldMatrix(bone));
            Quaternion target = Quaternion.Normalize(Quaternion.Concatenate(handNow, Quaternion.CreateFromAxisAngle(axis / sin, MathF.Atan2(sin, cos))));
            spec.TargetRotation = Quaternion.Slerp(handNow, target, w);
            spec.HasTargetRotation = true;
            spec.TargetPosition = RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, bone, ev.WorkingBones));
            spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
            return;
        }
    }
}
