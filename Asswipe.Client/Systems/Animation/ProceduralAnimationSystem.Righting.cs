using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Stage 3 pure-procedural whole-body Righting &amp; Crawl Transition evaluator:
/// drives <see cref="ParametricRightingModel"/> for Stand/Crouch &lt;-&gt; Prone/Supine crawl, ground shoulder/elbow/knee
/// roll-overs, and ragdoll/knockdown get-ups—with world-space (and editor treadmill-synced) ground-contact locks on
/// elbows, hands, knees, and feet so every press-up, quadruped draw, half-kneel, and stand-up visibly transfers force.
/// </summary>
public sealed partial class ProceduralAnimationSystem
{
    private sealed class RightingAnimState
    {
        public PostureTransition ActiveTransition;
        public ParametricRightingSample LastSample;
        public bool HasPrevRootPos;
        public Vector3D<double> PrevRootPos;
        public float AppliedFloorShift;

        // World-space locked ground anchors (hands, elbows, knees, feet)
        public bool LockHandL, LockHandR, LockFootL, LockFootR;
        public Vector3D<double> AnchorHandLW, AnchorHandRW, AnchorFootLW, AnchorFootRW;
        public Vector3 AnchorHandLChar, AnchorHandRChar, AnchorFootLChar, AnchorFootRChar;
        public bool LockElbowL, LockElbowR, LockKneeL, LockKneeR;
        public Vector3D<double> AnchorElbowLW, AnchorElbowRW, AnchorKneeLW, AnchorKneeRW;
        public Vector3 AnchorElbowLChar, AnchorElbowRChar, AnchorKneeLChar, AnchorKneeRChar;

        public void ClearLocks()
        {
            LockHandL = LockHandR = LockFootL = LockFootR = false;
            LockElbowL = LockElbowR = LockKneeL = LockKneeR = false;
        }
    }

    private readonly RigMap<RightingAnimState> _rightingStates = new();

    private static bool HasActiveRighting(Entity rig, out PostureTransition transition, out float phase, out float mirror, out bool endCrouch, out float blendWeight)
    {
        transition = PostureTransition.None;
        phase = 0f;
        mirror = 1f;
        endCrouch = false;
        blendWeight = 0f;

        if (rig.Has<CombatMovementComponent>())
        {
            ref readonly var mv = ref rig.Get<CombatMovementComponent>();
            if (mv.PostureTransition != PostureTransition.None)
            {
                transition = mv.PostureTransition;
                phase = Math.Clamp(mv.PosturePhase, 0f, 1f);
                mirror = mv.PostureMirror < 0f ? -1f : 1f;
                endCrouch = mv.PostureEndInCrouch;
                blendWeight = 1f;
                return true;
            }
        }

        // Ragdoll self-righting target (replaces legacy deleted GetUp_FaceUp / GetUp_FaceDown baked poses!)
        if (rig.Has<HitReactionComponent>())
        {
            ref readonly var r = ref rig.Get<HitReactionComponent>();
            if (r.KnockedDown && r.Righting > 0.001f)
            {
                transition = r.RightingKind == GetUpKind.FaceUp ? PostureTransition.SupineToStand : PostureTransition.ProneToStand;
                phase = Math.Clamp(r.Righting * 0.42f, 0f, 0.42f); // press onto elbows/hands & knees while still in ragdoll
                mirror = 1f;
                endCrouch = true;
                blendWeight = Math.Clamp(r.Righting, 0f, 1f);
                return true;
            }
        }

        return false;
    }

    private void ApplyRighting(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!HasActiveRighting(rig, out var transition, out float phase, out float mirror, out bool endCrouch, out float weight))
        {
            if (_rightingStates.TryGetValue(rig, out var old))
            {
                old.ActiveTransition = PostureTransition.None;
                old.LastSample = default;
                old.ClearLocks();
                old.HasPrevRootPos = false;
            }
            return;
        }

        var bones = ev.Bones;
        var working = ev.WorkingBones;
        var rootBone = _grounding.RootBone(rig);
        if (rootBone == Entity.Null || !bones.TryGetValue("hips", out var hips) || !bones.TryGetValue("chest", out var chest))
            return;

        if (!_rightingStates.TryGetValue(rig, out var st))
            _rightingStates[rig] = st = new RightingAnimState();
        if (st.ActiveTransition != transition)
        {
            st.ActiveTransition = transition;
            st.ClearLocks();
        }

        var m = GetRigBodyMetrics(rig, bones, ev.RestPose);
        ProceduralMotionConfigComponent? cfg = rig.Has<ProceduralMotionConfigComponent>()
            ? rig.Get<ProceduralMotionConfigComponent>() : null;

        bool backGetUp = rig.Has<CombatMovementComponent>() && rig.Get<CombatMovementComponent>().PostureBackGetUp;
        float backTurnSign = rig.Has<CombatMovementComponent>() ? rig.Get<CombatMovementComponent>().PostureBackTurnSign : 1f;
        var sample = ParametricRightingModel.Evaluate(new ParametricRightingInput
        {
            Transition = transition,
            Phase = phase,
            Mirror = mirror,
            EndInCrouch = endCrouch,
            BackGetUp = backGetUp,
            BackTurnSign = backTurnSign,
            Config = cfg,
            RestFootY = m.FootY,
            RestHipX = m.HipX,
            RestHipY = m.HipY,
            LegLength = m.LegLength,
            TorsoLength = m.TorsoLength,
            ArmLength = m.ArmLength,
            ShoulderHalfWidth = m.ShoulderHalfWidth,
        });
        st.LastSample = sample;
        if (!sample.Active) return;

        float dt = MathF.Max(0.001f, ev.DeltaTime);

        // 1. Orient pelvis & trunk around hips and place pelvis height/shift cleanly.
        //    Apply longitudinal body roll FIRST (before trunk pitch), accounting for roll flipping pre-existing lean!
        Vector3 hipAt = RigPoseMath.CharPosition(rig, hips, working);
        Vector3 along = RigPoseMath.CharPosition(rig, chest, working) - hipAt;
        float curPitch = MathF.Atan2(along.Z, along.Y);
        float longRollApplied = sample.TrunkLongitudinalRollRad * weight;
        float curPitchAfterRoll = curPitch * MathF.Cos(longRollApplied);
        float deltaPitch = (sample.TrunkPitchRad - curPitchAfterRoll) * weight;

        Quaternion longRollQ = MathF.Abs(longRollApplied) > 1e-4f
            ? Quaternion.CreateFromAxisAngle(Vector3.UnitY, longRollApplied)
            : Quaternion.Identity;
        Quaternion pitchYawRollQ = ComposeCharEuler(deltaPitch, sample.TrunkYawRad * weight, sample.TrunkRollRad * weight);
        Quaternion rootRotDelta = Quaternion.Normalize(Quaternion.Concatenate(longRollQ, pitchYawRollQ));
        Vector3 hipShift = (sample.HipPosChar - hipAt) * weight;
        RigPoseMath.TransformRoot(rig, rootBone, working, rootRotDelta, hipAt, hipShift);

        // 2. Articulated whole-body spine, chest, and neck orientation.
        if (bones.TryGetValue("spine", out var spine))
            RigPoseMath.RotateBoneInCharSpace(rig, spine, working,
                ComposeCharEuler(sample.SpinePitchRad * weight, sample.SpineYawRad * weight, sample.SpineRollRad * weight));
        RigPoseMath.RotateBoneInCharSpace(rig, chest, working,
            ComposeCharEuler(sample.ChestPitchRad * weight, sample.ChestYawRad * weight, sample.ChestRollRad * weight));
        if (bones.TryGetValue("neck", out var neck))
            RigPoseMath.RotateBoneInCharSpace(rig, neck, working,
                ComposeCharEuler(sample.NeckPitchRad * weight, sample.NeckYawRad * weight, sample.NeckRollRad * weight));

        // 3. World-space (and editor treadmill-synced) ground-contact locking for elbows, hands, knees, and feet!
        Matrix4X4<double> rootWorld = SkeletonHierarchy.ComputeWorldMatrix(rig);
        Vector3D<double> rootPos = SkeletonHierarchy.IsFinite(rootWorld) ? rootWorld.GetTranslation() : Vector3D<double>.Zero;
        Quaternion rootRot = WorldRotation(rig);
        Quaternion invRootRot = Quaternion.Inverse(rootRot);
        Vector3 worldUp = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rootRot));
        Vector3D<double> ToWorld(Vector3 c) => rootPos + Vector3.Transform(c, rootRot).ToDouble();
        Vector3 ToChar(Vector3D<double> wp) => Vector3.Transform((wp - rootPos).ToFloat(), invRootRot);

        Vector3 vel = rig.Has<CombatMovementComponent>() ? rig.Get<CombatMovementComponent>().Velocity : Vector3.Zero;
        Vector3D<double> actualDelta = st.HasPrevRootPos ? (rootPos - st.PrevRootPos) : Vector3D<double>.Zero;
        st.PrevRootPos = rootPos;
        st.HasPrevRootPos = true;
        bool onTreadmill = actualDelta.LengthSquared < 1e-8 && vel.LengthSquared() > 1e-4f;
        Vector3D<double> drift = onTreadmill ? -(vel * dt).ToDouble() : Vector3D<double>.Zero;

        // Lock helper: pins contact to ground in world space while grounded, gently capping horizontal stretch at limb reach.
        Vector3 ResolveGrounded(
            Vector3 desiredChar, Vector3 socketChar, float floorClearance, float maxReach, bool grounded,
            ref bool isLocked, ref Vector3D<double> anchorW, ref Vector3 anchorChar)
        {
            if (!grounded)
            {
                isLocked = false;
                anchorChar = desiredChar;
                anchorW = ToWorld(desiredChar);
                return desiredChar;
            }
            if (!isLocked)
            {
                anchorW = SnapToFloor(ToWorld(desiredChar), worldUp, floorClearance, out _);
                isLocked = true;
            }
            else if (onTreadmill)
            {
                anchorW += drift;
            }
            // Gently follow large intentional step repositions (> 0.28 m) while staying locked on stationary holds
            Vector3 lockedC = ToChar(anchorW);
            float driftFromDesired = new Vector2(lockedC.X - desiredChar.X, lockedC.Z - desiredChar.Z).Length();
            if (driftFromDesired > 0.28f)
            {
                lockedC = Vector3.Lerp(lockedC, desiredChar, 1f - MathF.Exp(-14f * dt));
                anchorW = SnapToFloor(ToWorld(lockedC), worldUp, floorClearance, out _);
                lockedC = ToChar(anchorW);
            }
            anchorChar = ClampFloorReach(lockedC, socketChar, floorClearance, maxReach);
            anchorW = ToWorld(anchorChar);
            return anchorChar;
        }

        Vector3 shL = bones.TryGetValue("upper_arm.L", out var uaL) ? RigPoseMath.CharPosition(rig, uaL, working) : sample.HipPosChar;
        Vector3 shR = bones.TryGetValue("upper_arm.R", out var uaR) ? RigPoseMath.CharPosition(rig, uaR, working) : sample.HipPosChar;
        Vector3 hpL = bones.TryGetValue("thigh.L", out var thL) ? RigPoseMath.CharPosition(rig, thL, working) : sample.HipPosChar;
        Vector3 hpR = bones.TryGetValue("thigh.R", out var thR) ? RigPoseMath.CharPosition(rig, thR, working) : sample.HipPosChar;

        Vector3 elbowL = ResolveGrounded(sample.LeftArm.MidPosChar, shL, 0.068f, m.ArmLength * 0.62f, sample.LeftArm.MidGrounded, ref st.LockElbowL, ref st.AnchorElbowLW, ref st.AnchorElbowLChar);
        Vector3 handL = ResolveGrounded(sample.LeftArm.EndPosChar, shL, 0.055f, m.ArmLength * 1.03f, sample.LeftArm.EndGrounded, ref st.LockHandL, ref st.AnchorHandLW, ref st.AnchorHandLChar);
        Vector3 elbowR = ResolveGrounded(sample.RightArm.MidPosChar, shR, 0.068f, m.ArmLength * 0.62f, sample.RightArm.MidGrounded, ref st.LockElbowR, ref st.AnchorElbowRW, ref st.AnchorElbowRChar);
        Vector3 handR = ResolveGrounded(sample.RightArm.EndPosChar, shR, 0.055f, m.ArmLength * 1.03f, sample.RightArm.EndGrounded, ref st.LockHandR, ref st.AnchorHandRW, ref st.AnchorHandRChar);

        Vector3 kneeL = ResolveGrounded(sample.LeftLeg.MidPosChar, hpL, 0.076f, m.LegLength * 0.60f, sample.LeftLeg.MidGrounded, ref st.LockKneeL, ref st.AnchorKneeLW, ref st.AnchorKneeLChar);
        Vector3 footL = ResolveGrounded(sample.LeftLeg.EndPosChar, hpL, m.FootY, m.LegLength * 1.03f, sample.LeftLeg.EndGrounded, ref st.LockFootL, ref st.AnchorFootLW, ref st.AnchorFootLChar);
        Vector3 kneeR = ResolveGrounded(sample.RightLeg.MidPosChar, hpR, 0.076f, m.LegLength * 0.60f, sample.RightLeg.MidGrounded, ref st.LockKneeR, ref st.AnchorKneeRW, ref st.AnchorKneeRChar);
        Vector3 footR = ResolveGrounded(sample.RightLeg.EndPosChar, hpR, m.FootY, m.LegLength * 1.03f, sample.RightLeg.EndGrounded, ref st.LockFootR, ref st.AnchorFootRW, ref st.AnchorFootRChar);

        // 4. Solve whole-body arms & legs (explicit elbow+hand / knee+foot when mid-joint bears weight; 2-bone end IK when extending!).
        ApplyRightingLimb(rig, bones, working, "upper_arm.L", "forearm.L", "hand.L", elbowL, handL, sample.LeftArm.PoleDirChar, sample.LeftArm.ExplicitMidAndEnd, weight);
        ApplyRightingLimb(rig, bones, working, "upper_arm.R", "forearm.R", "hand.R", elbowR, handR, sample.RightArm.PoleDirChar, sample.RightArm.ExplicitMidAndEnd, weight);
        ApplyRightingLimb(rig, bones, working, "thigh.L", "shin.L", "foot.L", kneeL, footL, sample.LeftLeg.PoleDirChar, sample.LeftLeg.ExplicitMidAndEnd, weight);
        ApplyRightingLimb(rig, bones, working, "thigh.R", "shin.R", "foot.R", kneeR, footR, sample.RightLeg.PoleDirChar, sample.RightLeg.ExplicitMidAndEnd, weight);

        // 5. Hard anti-clipping clearance: never allow chest, head, knees, or elbows to dip below the floor plane!
        st.AppliedFloorShift = 0f;
        float lowest = _grounding.LowestBodyPoint(rig, working);
        if (float.IsFinite(lowest) && lowest < 0.012f)
        {
            float lift = (0.012f - lowest) * weight;
            RigPoseMath.TransformRoot(rig, rootBone, working, Quaternion.Identity, Vector3.Zero, Vector3.UnitY * lift);
            st.AppliedFloorShift = lift;
        }

        // 6. Publish live CoM & whole-body contact telemetry for Procedural Editor & `overlay anim`!
        var snap = DebugSnapshots.TryGetValue(rig, out var cur) ? cur : default;
        snap.ComChar = _grounding.CenterOfMass(rig, working);
        snap.Rolling = false;
        snap.Handstanding = false;
        snap.HandsPlanted = sample.LeftArm.EndGrounded || sample.RightArm.EndGrounded;
        snap.HandGroundLocked = st.LockHandL || st.LockHandR || st.LockElbowL || st.LockElbowR;
        snap.FootPushOffLocked = st.LockFootL || st.LockFootR || st.LockKneeL || st.LockKneeR;
        snap.LeftHandTargetWorld = st.AnchorHandLW;
        snap.RightHandTargetWorld = st.AnchorHandRW;
        snap.LeftFootPinned = sample.LeftLeg.EndGrounded || sample.LeftLeg.MidGrounded;
        snap.RightFootPinned = sample.RightLeg.EndGrounded || sample.RightLeg.MidGrounded;
        snap.LeftFootTargetWorld = sample.LeftLeg.MidGrounded && !sample.LeftLeg.EndGrounded ? st.AnchorKneeLW : st.AnchorFootLW;
        snap.RightFootTargetWorld = sample.RightLeg.MidGrounded && !sample.RightLeg.EndGrounded ? st.AnchorKneeRW : st.AnchorFootRW;
        snap.LeftKneePoleWorld = st.AnchorKneeLW;
        snap.RightKneePoleWorld = st.AnchorKneeRW;
        DebugSnapshots[rig] = snap;
    }

    private static void ApplyRightingLimb(
        Entity rig, Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working,
        string upperName, string midName, string endName,
        Vector3 targetMid, Vector3 targetEnd, Vector3 poleDir, bool explicitMidAndEnd, float weight)
    {
        if (!bones.TryGetValue(upperName, out var upper) || !bones.TryGetValue(midName, out var mid) || !bones.TryGetValue(endName, out var end))
            return;

        if (explicitMidAndEnd)
            RigPoseMath.AlignTwoBoneInCharSpace(rig, upper, mid, end, working, targetMid, targetEnd, poleDir, weight);
        else
            RigPoseMath.SolveTwoBoneInCharSpace(rig, upper, mid, end, working, targetEnd, poleDir, weight);
    }

    private bool PlaceRightingIkTargets(Entity rig, ref FabrikChainSourceComponent source, Vector3D<double> rootPos, Quaternion rootRot)
    {
        if (!rig.Has<CombatMovementComponent>() || rig.Get<CombatMovementComponent>().PostureTransition == PostureTransition.None)
            return false;
        if (!_rightingStates.TryGetValue(rig, out var st) || !st.LastSample.Active)
            return false;

        var sample = st.LastSample;
        Vector3 shift = new(0f, st.AppliedFloorShift, 0f);
        Vector3D<double> ToWorld(Vector3 c) => rootPos + Vector3.Transform(c, rootRot).ToDouble();

        SetChainTarget(ref source, "head", ToWorld(sample.HeadTargetChar + shift), hasPole: false, default, hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "hand.L", st.AnchorHandLW, hasPole: true, ToWorld(st.AnchorElbowLChar + sample.LeftArm.PoleDirChar * 0.35f + shift), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "hand.R", st.AnchorHandRW, hasPole: true, ToWorld(st.AnchorElbowRChar + sample.RightArm.PoleDirChar * 0.35f + shift), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "foot.L", st.AnchorFootLW, hasPole: true, ToWorld(st.AnchorKneeLChar + sample.LeftLeg.PoleDirChar * 0.35f + shift), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "foot.R", st.AnchorFootRW, hasPole: true, ToWorld(st.AnchorKneeRChar + sample.RightLeg.PoleDirChar * 0.35f + shift), hasRot: false, Quaternion.Identity, claimed: false);
        return true;
    }
}
