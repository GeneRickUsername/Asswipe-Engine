using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Pure effector-driven Somersault-to-Handstand &amp; Active Balance controller (H key / `handstand`).
/// Uses exact skeleton-measured bone lengths (<see cref="RigBodyMetrics"/>) so straight vertical arms support the body
/// cleanly off the floor and the head hangs ~40+ cm above the ground, with all 5 chains solved live by FABRIKSolverSystem!
/// </summary>
public sealed partial class ProceduralAnimationSystem
{
    private sealed class HandstandState
    {
        public bool Anchored;
        public Vector3D<double> LeftHandWorld;
        public Vector3D<double> RightHandWorld;
        public Vector3D<double> LeftFootWorld;
        public Vector3D<double> RightFootWorld;
    }

    private readonly RigMap<HandstandState> _handstands = new();

    private static bool IsHandstanding(Entity rig, out CombatMovementComponent move)
    {
        if (rig.Has<CombatMovementComponent>())
        {
            move = rig.Get<CombatMovementComponent>();
            return move.Handstand != HandstandPhase.None;
        }
        move = default;
        return false;
    }

    private ParametricHandstandSample EvaluateHandstandForRig(
        Entity rig, in CombatMovementComponent move, Dictionary<string, Entity> bones, IReadOnlyDictionary<string, BonePoseSample>? rest)
    {
        var m = GetRigBodyMetrics(rig, bones, rest);
        return ParametricHandstandModel.Evaluate(new ParametricHandstandInput
        {
            Phase = move.Handstand,
            PhaseTime = move.HandstandTime,
            BalanceTilt = move.HandstandTilt,
            BalanceTiltVel = move.HandstandTiltVel,
            RestFootY = m.FootY,
            RestHipX = m.HipX,
            RestHipY = m.HipY,
            LegLength = m.LegLength,
            TorsoLength = m.TorsoLength,
            ArmLength = m.ArmLength,
            ShoulderHalfWidth = m.ShoulderHalfWidth,
            HeadFromShoulder = m.HeadFromShoulder,
        });
    }

    private void ApplyHandstandPelvis(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!IsHandstanding(rig, out var move))
        {
            _handstands.Remove(rig);
            return;
        }

        var bones = ev.Bones;
        var working = ev.WorkingBones;
        var rootBone = _grounding.RootBone(rig);
        if (rootBone == Entity.Null || !bones.TryGetValue("hips", out var hips)) return;

        var hsSample = EvaluateHandstandForRig(rig, in move, bones, ev.RestPose);

        // Position & rotate pelvis cleanly from rest pose using real measured arm + torso height!
        Vector3 curHip = RigPoseMath.CharPosition(rig, hips, working);
        Quaternion hipRot = ComposeCharEuler(hsSample.HipPitchRad, 0f, hsSample.HipRollRad);
        RigPoseMath.TransformRoot(rig, rootBone, working, hipRot, curHip, hsSample.HipPos - curHip);

        // Warm-start limbs toward targets so FABRIK converges smoothly in 1 frame with zero 180-deg elbow/knee flip.
        if (bones.TryGetValue("upper_arm.L", out var uaL) && bones.TryGetValue("forearm.L", out var faL) && bones.TryGetValue("hand.L", out var haL))
            RigPoseMath.SolveTwoBoneInCharSpace(rig, uaL, faL, haL, working, hsSample.LeftHandTarget, hsSample.LeftElbowPole - hsSample.LeftHandTarget, 0.9f);
        if (bones.TryGetValue("upper_arm.R", out var uaR) && bones.TryGetValue("forearm.R", out var faR) && bones.TryGetValue("hand.R", out var haR))
            RigPoseMath.SolveTwoBoneInCharSpace(rig, uaR, faR, haR, working, hsSample.RightHandTarget, hsSample.RightElbowPole - hsSample.RightHandTarget, 0.9f);
        if (bones.TryGetValue("thigh.L", out var thL) && bones.TryGetValue("shin.L", out var shL) && bones.TryGetValue("foot.L", out var ftL))
            RigPoseMath.SolveTwoBoneInCharSpace(rig, thL, shL, ftL, working, hsSample.LeftFootTarget, hsSample.LeftKneePole - hsSample.LeftFootTarget, 0.9f);
        if (bones.TryGetValue("thigh.R", out var thR) && bones.TryGetValue("shin.R", out var shR) && bones.TryGetValue("foot.R", out var ftR))
            RigPoseMath.SolveTwoBoneInCharSpace(rig, thR, shR, ftR, working, hsSample.RightFootTarget, hsSample.RightKneePole - hsSample.RightFootTarget, 0.9f);
    }

    private bool PlaceHandstandIkTargets(Entity rig, ref FabrikChainSourceComponent source, Dictionary<string, Entity> bones,
        IReadOnlyDictionary<string, BonePoseSample>? rest, Vector3D<double> rootPos, Quaternion rootRot)
    {
        if (!IsHandstanding(rig, out var move)) return false;

        var m = GetRigBodyMetrics(rig, bones, rest);
        var hsSample = EvaluateHandstandForRig(rig, in move, bones, rest);

        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rootRot));
        Vector3D<double> ToWorld(Vector3 c) => rootPos + Vector3.Transform(c, rootRot).ToDouble();

        if (!_handstands.TryGetValue(rig, out var st))
            _handstands[rig] = st = new HandstandState();

        // Capture world-space floor hand & foot anchors cleanly on ArchPlant entry (directly aligned to rootPos & rootRot!).
        if (!st.Anchored || (move.Handstand == HandstandPhase.ArchPlant && move.HandstandTime < 0.05f))
        {
            float shW = m.ShoulderHalfWidth + 0.015f;
            st.LeftHandWorld = SnapToFloor(ToWorld(new Vector3(shW, ParametricHandstandModel.PalmFloorY, ParametricHandstandModel.HandMidZ)), up, ParametricHandstandModel.PalmFloorY, out _);
            st.RightHandWorld = SnapToFloor(ToWorld(new Vector3(-shW, ParametricHandstandModel.PalmFloorY, ParametricHandstandModel.HandMidZ)), up, ParametricHandstandModel.PalmFloorY, out _);
            st.LeftFootWorld = SnapToFloor(ToWorld(new Vector3(m.HipX, m.FootY, -0.02f)), up, m.FootY, out _);
            st.RightFootWorld = SnapToFloor(ToWorld(new Vector3(-m.HipX, m.FootY, -0.02f)), up, m.FootY, out _);
            st.Anchored = true;
        }

        Vector3D<double> leftHandW = hsSample.HandsPlanted ? st.LeftHandWorld : ToWorld(hsSample.LeftHandTarget);
        Vector3D<double> rightHandW = hsSample.HandsPlanted ? st.RightHandWorld : ToWorld(hsSample.RightHandTarget);
        Vector3D<double> leftFootW = hsSample.FeetPlanted ? st.LeftFootWorld : ToWorld(hsSample.LeftFootTarget);
        Vector3D<double> rightFootW = hsSample.FeetPlanted ? st.RightFootWorld : ToWorld(hsSample.RightFootTarget);
        Vector3D<double> headW = ToWorld(hsSample.HeadTarget);

        SetChainTarget(ref source, "head", headW, hasPole: false, default, hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "hand.L", leftHandW, hasPole: true, ToWorld(hsSample.LeftElbowPole), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "hand.R", rightHandW, hasPole: true, ToWorld(hsSample.RightElbowPole), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "foot.L", leftFootW, hasPole: true, ToWorld(hsSample.LeftKneePole), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "foot.R", rightFootW, hasPole: true, ToWorld(hsSample.RightKneePole), hasRot: false, Quaternion.Identity, claimed: false);

        var snap = DebugSnapshots.TryGetValue(rig, out var cur) ? cur : default;
        snap.ComChar = hsSample.HipPos;
        snap.Rolling = false;
        snap.Handstanding = true;
        snap.HandsPlanted = hsSample.HandsPlanted;
        snap.LeftHandTargetWorld = leftHandW;
        snap.RightHandTargetWorld = rightHandW;
        snap.LeftFootPinned = hsSample.FeetPlanted;
        snap.RightFootPinned = hsSample.FeetPlanted;
        snap.LeftFootTargetWorld = leftFootW;
        snap.RightFootTargetWorld = rightFootW;
        snap.LeftKneePoleWorld = ToWorld(hsSample.LeftKneePole);
        snap.RightKneePoleWorld = ToWorld(hsSample.RightKneePole);
        DebugSnapshots[rig] = snap;

        return true;
    }

    private Vector3D<double> SnapToFloor(Vector3D<double> worldPt, Vector3 up, float clearance, out Vector3 normal)
    {
        normal = up;
        if (Core.WorldQuery == null) return worldPt;
        const float probeAbove = 0.65f;
        if (Core.WorldQuery.RaycastWorld(worldPt + (up * probeAbove).ToDouble(), -up, probeAbove + 1.2f, out var hit)
            && hit.Distance > 1e-3f && Vector3.Dot(hit.Normal, up) > 0.55f)
        {
            normal = Vector3.Normalize(hit.Normal);
            return worldPt + (up * (probeAbove - hit.Distance + clearance)).ToDouble();
        }
        return worldPt;
    }

    private static void SetChainTarget(
        ref FabrikChainSourceComponent source, string boneName,
        Vector3D<double> targetWorld, bool hasPole, Vector3D<double> poleWorld,
        bool hasRot, Quaternion targetRot, bool claimed)
    {
        for (int i = 0; i < source.Chains.Count; i++)
        {
            if (!string.Equals(source.Chains[i].EndEffectorBone, boneName, StringComparison.Ordinal)) continue;
            var spec = source.Chains[i];
            if (spec.Claimed && !claimed) return;
            spec.TargetPosition = targetWorld;
            spec.HasPole = hasPole;
            if (hasPole) spec.PolePosition = poleWorld;
            spec.HasTargetRotation = hasRot;
            if (hasRot) spec.TargetRotation = targetRot;
            spec.TargetIsSocket = false;
            source.Chains[i] = spec;
            return;
        }
    }
}
