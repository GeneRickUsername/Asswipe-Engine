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
        if (!ev.Lookup.TryGet(id, out var pose)) return;
        float w = Math.Clamp(a.DefendWeight, 0f, 1f);
        RigPoseMath.BlendMasked(ev.WorkingBones, pose, w * w * (3f - 2f * w), RigPoseMath.IsFullBody);
        if (record) LastBlockPoseBlend = (id, w);
    }

    /// <summary>Last block pose blended in for the player (tests, debug): the pose and its weight.</summary>
    public (string Pose, float Weight) LastBlockPoseBlend { get; private set; }

    /// <summary>The block's hand or foot goes where its forearm or shin meets the blow (claimed, so the solver takes it there).</summary>
    private void ClaimDefenseLimbs(Entity rig, List<FabrikChainSpec> chains, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<CombatActionComponent>() || !rig.Has<Asswipe.Shared.Components.TransformComponent>()) return;
        ref readonly var a = ref rig.Get<CombatActionComponent>();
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
            spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
            LastBlockTarget = (limb, spec.TargetPosition);
            return;
        }
    }
}
