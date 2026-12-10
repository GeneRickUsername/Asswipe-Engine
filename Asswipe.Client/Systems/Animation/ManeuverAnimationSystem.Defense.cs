using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Events.Animation;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// The automatic defence's poses (CombatActionSystem.Defense): the slip and the lean move the upper body off the blow's
/// line at the Overlay stage, right after the guard (so the guard key does not undo them); the intercept and the check
/// claim a hand or a foot at IkOverrides and move it into the blow's path.
/// </summary>
public sealed partial class ManeuverAnimationSystem
{
    /// <summary>Slip: how far the upper body rolls off the line (degrees, spine + chest), and the lean back's pitch.</summary>
    public float SlipDegrees = 24f;
    public float LeanBackDegrees = 26f;
    /// <summary>Check: how high (m) the foot comes up and how far forward.</summary>
    public float CheckLift = 0.42f;
    public float CheckForward = 0.14f;

    /// <summary>Last auto-defence pose applied to the player (tests, debug): what and its weight.</summary>
    public (AutoDefense Defense, float Weight) LastDefensePose { get; private set; }

    private static readonly (string Bone, float Share)[] DefenseSpine = { ("spine", 0.4f), ("chest", 0.6f) };

    private void PoseDefense(Entity rig, in PoseEvaluationEvent ev, bool record)
    {
        if (!rig.Has<CombatActionComponent>()) return;
        ref readonly var a = ref rig.Get<CombatActionComponent>();
        if (record) LastDefensePose = (a.Defense, a.DefendWeight);
        if (a.Defense is not (AutoDefense.Slip or AutoDefense.LeanBack) || a.DefendWeight <= 1e-3f) return;
        const float deg = MathF.PI / 180f;
        var bones = Bones(rig);
        float w = Math.Clamp(a.DefendWeight, 0f, 1.1f);
        foreach (var (name, share) in DefenseSpine)
        {
            if (!bones.TryGetValue(name, out var bone)) continue;
            // Character space: +X is the character's left, +Z forward. A roll about +Z leans toward -X (right), so a slip to
            // the left (side +1) is a negative roll; a negative turn about +X tips the chest back.
            Quaternion rot = a.Defense == AutoDefense.Slip
                ? Quaternion.Concatenate(
                    Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -a.DefendSide * SlipDegrees * deg * share * w),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitX, 6f * deg * share * w)) // and dips a little
                : Quaternion.CreateFromAxisAngle(Vector3.UnitX, -LeanBackDegrees * deg * share * w);
            RigPoseMath.RotateBoneInCharSpace(rig, bone, ev.WorkingBones, rot);
        }
        // The head keeps looking at the opponent: take back some of the lean at the neck.
        if (bones.TryGetValue("neck", out var neck))
        {
            Quaternion back = a.Defense == AutoDefense.Slip
                ? Quaternion.CreateFromAxisAngle(Vector3.UnitZ, a.DefendSide * SlipDegrees * 0.4f * deg * w)
                : Quaternion.CreateFromAxisAngle(Vector3.UnitX, LeanBackDegrees * 0.5f * deg * w);
            RigPoseMath.RotateBoneInCharSpace(rig, neck, ev.WorkingBones, back);
        }
    }

    /// <summary>The intercept's hand or the check's foot goes into the blow's path (claimed, so the solver takes it there).</summary>
    private void ClaimDefenseLimbs(Entity rig, List<FabrikChainSpec> chains, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<CombatActionComponent>()) return;
        ref readonly var a = ref rig.Get<CombatActionComponent>();
        if (a.Defense is not (AutoDefense.Intercept or AutoDefense.Check) || a.DefendWeight <= 1e-3f) return;
        float w = Math.Clamp(a.DefendWeight, 0f, 1f);
        string limb = a.Defense == AutoDefense.Intercept
            ? (a.DefendSide > 0f ? "hand.L" : "hand.R")
            : (a.DefendSide > 0f ? "foot.L" : "foot.R");
        var bones = Bones(rig);
        for (int i = 0; i < chains.Count; i++)
        {
            if (chains[i].EndEffectorBone != limb || !bones.TryGetValue(limb, out var bone)) continue;
            Vector3 posed = RigPoseMath.CharPosition(rig, bone, ev.WorkingBones);
            if (!float.IsFinite(posed.X + posed.Y + posed.Z)) return;
            Vector3D<double> from = RigPoseMath.ToWorld(rig, posed);
            Vector3D<double> to = a.Defense == AutoDefense.Intercept
                ? new Vector3D<double>(a.DefendPoint.X, a.DefendPoint.Y, a.DefendPoint.Z)
                : RigPoseMath.ToWorld(rig, posed + new Vector3(0f, CheckLift, CheckForward));
            var spec = chains[i];
            spec.TargetPosition = from + (to - from) * w;
            spec.HasTargetRotation = false;
            spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
            return;
        }
    }
}
