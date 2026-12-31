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
/// MGSV-style procedural Braking Slide, 180° Plant-and-Cut Pivot, Sprint-to-Crouch Slide, and Dolphin Dive to Prone evaluator:
/// locks the pivot foot in world/treadmill space during 180° reversal push-off, locks takeoff feet during dolphin dive
/// push-off, and grounds elbows/forearms cleanly into prone crawl!
/// </summary>
public sealed partial class ProceduralAnimationSystem
{
    private sealed class MgsvAnimState
    {
        public LocomotionAction ActiveAction;
        public bool HasPrevRootPos;
        public Vector3D<double> PrevRootPos;
        public float AppliedFloorShift;

        public bool LockFootL, LockFootR;
        public Vector3D<double> FootLW, FootRW;
        public Vector3 FootLChar, FootRChar;
        public Vector3 KneePoleLChar, KneePoleRChar;
        public Vector3 HandLChar, HandRChar;
        public Vector3 ElbowPoleLChar, ElbowPoleRChar;
        public bool HandsGrounded, FeetGrounded;
        public Vector3 SmoothedAccelChar;

        public void Clear()
        {
            ActiveAction = LocomotionAction.None;
            HasPrevRootPos = false;
            LockFootL = LockFootR = false;
            HandsGrounded = FeetGrounded = false;
            SmoothedAccelChar = Vector3.Zero;
        }
    }

    private readonly RigMap<MgsvAnimState> _mgsvStates = new();

    private void ApplyMgsvAction(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<CombatMovementComponent>()) return;
        ref readonly var mv = ref rig.Get<CombatMovementComponent>();
        if (mv.LocoAction == LocomotionAction.None || mv.Maneuver != Maneuver.None || mv.PostureTransition != PostureTransition.None)
        {
            if (_mgsvStates.TryGetValue(rig, out var old)) old.Clear();
            return;
        }

        var bones = ev.Bones;
        var working = ev.WorkingBones;
        var rootBone = _grounding.RootBone(rig);
        if (rootBone == Entity.Null || !bones.TryGetValue("hips", out var hips) || !bones.TryGetValue("chest", out var chest))
            return;

        if (!_mgsvStates.TryGetValue(rig, out var st))
            _mgsvStates[rig] = st = new MgsvAnimState();
        if (st.ActiveAction != mv.LocoAction)
        {
            st.Clear();
            st.ActiveAction = mv.LocoAction;
        }

        var m = GetRigBodyMetrics(rig, bones, ev.RestPose);
        float dt = MathF.Max(0.001f, ev.DeltaTime);

        Matrix4X4<double> rootWorld = SkeletonHierarchy.ComputeWorldMatrix(rig);
        Vector3D<double> rootPos = SkeletonHierarchy.IsFinite(rootWorld) ? rootWorld.GetTranslation() : Vector3D<double>.Zero;
        Quaternion rootRot = WorldRotation(rig);
        Quaternion invRootRot = Quaternion.Inverse(rootRot);
        Vector3 worldUp = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rootRot));
        Vector3D<double> ToWorld(Vector3 c) => rootPos + Vector3.Transform(c, rootRot).ToDouble();
        Vector3 ToChar(Vector3D<double> wp) => Vector3.Transform((wp - rootPos).ToFloat(), invRootRot);

        Vector3D<double> actualDelta = st.HasPrevRootPos ? (rootPos - st.PrevRootPos) : Vector3D<double>.Zero;
        st.PrevRootPos = rootPos;
        st.HasPrevRootPos = true;
        bool onTreadmill = actualDelta.LengthSquared < 1e-8 && mv.Velocity.LengthSquared() > 1e-4f;
        Vector3D<double> drift = onTreadmill ? -(mv.Velocity * dt).ToDouble() : Vector3D<double>.Zero;

        if (mv.LocoAction == LocomotionAction.DolphinDive)
        {
            ApplyDolphinDive(rig, in mv, st, bones, working, rootBone, hips, chest, m, worldUp, ToWorld, ToChar, onTreadmill, drift);
            return;
        }

        // Smooth live character-space acceleration so the foot-to-CoM pivot axis tilts cleanly into the real GRF vector!
        Vector3 rawAccelChar = mv.HasGroundPush ? Vector3.Transform(mv.GroundPush, invRootRot) : Vector3.Zero;
        st.SmoothedAccelChar = Vector3.Lerp(st.SmoothedAccelChar, rawAccelChar, 1f - MathF.Exp(-16f * dt));

        // BrakeStop, Pivot180, CrouchSlide, FootPivot
        var sample = ParametricBrakePivotModel.Evaluate(new ParametricBrakePivotInput
        {
            Action = mv.LocoAction,
            Phase = mv.LocoActionPhase,
            EntrySpeed = mv.LocoActionSpeed > 0.1f ? mv.LocoActionSpeed : mv.Velocity.Length(),
            Mirror = mv.LocoActionMirror < 0f ? -1f : 1f,
            TurnAngleRad = mv.LocoPivotAngleRad,
            Crouch = mv.Crouch,
            AccelChar = st.SmoothedAccelChar,
            Gravity = Asswipe.Shared.Systems.Movement.CombatMovementSystem.GravityOf(in mv),
            RestFootY = m.FootY,
            RestHipX = m.HipX,
            RestHipY = m.HipY,
            ShoulderHalfWidth = m.ShoulderHalfWidth,
        });
        if (!sample.Active) return;

        // 1. Capture the CURRENT grounded foot in world space & pivot the CoM (hips) directly along the acceleration tilt
        //    axis passing from the current planted foot through the Center of Mass!
        bool lockL = sample.PivotFootLocked && mv.LocoActionMirror >= 0f;
        bool lockR = sample.PivotFootLocked && mv.LocoActionMirror < 0f;
        Vector3 pivotBodyShift = Vector3.Zero;
        Quaternion accelTiltRot = Quaternion.Identity;
        if (lockL || lockR)
        {
            string pivotFootName = lockL ? "foot.L" : "foot.R";
            Vector3 desiredPivotFoot = lockL ? sample.LeftFootChar : sample.RightFootChar;
            ref bool isLocked = ref (lockL ? ref st.LockFootL : ref st.LockFootR);
            ref Vector3D<double> anchorW = ref (lockL ? ref st.FootLW : ref st.FootRW);
            if (!isLocked)
            {
                // Capture the ACTUAL current foot position from the live skeleton so there is zero foot snap!
                Vector3 currentFootChar = bones.TryGetValue(pivotFootName, out var pfBone) && SkeletonHierarchy.IsAlive(pfBone)
                    ? RigPoseMath.CharPosition(rig, pfBone, working)
                    : desiredPivotFoot;
                currentFootChar.Y = m.FootY;
                // Blend lightly toward desired plant reach if foot was far behind/airborne
                Vector3 plantChar = Vector3.Lerp(currentFootChar, desiredPivotFoot, 0.25f);
                anchorW = SnapToFloor(ToWorld(plantChar), worldUp, m.FootY, out _);
                isLocked = true;
            }
            else if (onTreadmill)
            {
                anchorW += drift;
            }

            float orbitW = Math.Clamp(sample.PivotBodyOrbitWeight, 0f, 1f);
            if (orbitW > 1e-3f)
            {
                // Pivot axis = unit acceleration tilt vector from current planted foot straight through the Center of Mass!
                Quaternion fullTilt = FabrikSolver.FromToRotation(Vector3.UnitY, sample.PivotTiltAxisChar);
                accelTiltRot = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, fullTilt, orbitW));

                // Place CoM (pelvis) on the tilted pendulum line anchored at the current planted foot: P_foot + qTilt * (0, comH, 0)!
                Vector3 anchoredChar = ToChar(anchorW);
                float comHeightFromFoot = MathF.Max(0.40f, sample.HipPosChar.Y - m.FootY);
                Vector3 tiltedComChar = anchoredChar + Vector3.Transform(new Vector3(0f, comHeightFromFoot, 0f), fullTilt);
                Vector3 rawShift = new(tiltedComChar.X - sample.HipPosChar.X, 0f, tiltedComChar.Z - sample.HipPosChar.Z);
                float maxShift = 0.28f;
                float rawLen = rawShift.Length();
                if (rawLen > maxShift) rawShift *= maxShift / rawLen;
                pivotBodyShift = rawShift * orbitW;
            }
        }

        // 2. Orient trunk around the tilted foot->CoM acceleration axis (spin around local body up, then tilt onto u_tilt!)
        Vector3 hipAt = RigPoseMath.CharPosition(rig, hips, working);
        Vector3 along = RigPoseMath.CharPosition(rig, chest, working) - hipAt;
        float curPitch = MathF.Atan2(along.Z, along.Y);
        float blendOutTilt = 1f - Math.Clamp(sample.PivotBodyOrbitWeight, 0f, 1f);
        Quaternion localSpin = ComposeCharEuler(
            (sample.TrunkPitchRad * blendOutTilt) - curPitch,
            sample.TrunkYawRad,
            sample.TrunkRollRad * blendOutTilt);
        Quaternion rotDelta = Quaternion.Normalize(Quaternion.Concatenate(localSpin, accelTiltRot));
        RigPoseMath.TransformRoot(rig, rootBone, working, rotDelta, hipAt, (sample.HipPosChar + pivotBodyShift) - hipAt);

        if (bones.TryGetValue("spine", out var spine))
            RigPoseMath.RotateBoneInCharSpace(rig, spine, working, ComposeCharEuler(sample.SpinePitchRad, sample.SpineYawRad, 0f));
        RigPoseMath.RotateBoneInCharSpace(rig, chest, working, ComposeCharEuler(sample.ChestPitchRad, sample.ChestYawRad, 0f));
        // Split cervical extension + counter-roll across neck & head so eyes lock fiercely level toward the cut direction!
        float counterHeadRoll = -sample.TrunkRollRad * 0.80f;
        if (bones.TryGetValue("neck", out var neck))
            RigPoseMath.RotateBoneInCharSpace(rig, neck, working, ComposeCharEuler(sample.NeckPitchRad * 0.45f, sample.NeckYawRad * 0.65f, counterHeadRoll * 0.45f));
        if (bones.TryGetValue("head", out var head))
            RigPoseMath.RotateBoneInCharSpace(rig, head, working, ComposeCharEuler(sample.NeckPitchRad * 0.55f, sample.NeckYawRad * 0.35f, counterHeadRoll * 0.55f));

        // 3. Finalize foot anchors (locked pivot foot stays nailed to anchorW; swing foot moves smoothly with orbited body!)
        Vector3 ResolveFoot(Vector3 desired, Vector3 hipSocket, bool shouldLock, ref bool isLocked, ref Vector3D<double> anchorW)
        {
            if (!shouldLock)
            {
                isLocked = false;
                Vector3 shifted = desired + pivotBodyShift;
                anchorW = SnapToFloor(ToWorld(shifted), worldUp, m.FootY, out _);
                return shifted;
            }
            if (!isLocked)
            {
                anchorW = SnapToFloor(ToWorld(desired), worldUp, m.FootY, out _);
                isLocked = true;
            }
            Vector3 clamped = ClampFloorReach(ToChar(anchorW), hipSocket, m.FootY, m.LegLength * 1.03f);
            anchorW = ToWorld(clamped);
            return clamped;
        }

        Vector3 hpL = bones.TryGetValue("thigh.L", out var thL) ? RigPoseMath.CharPosition(rig, thL, working) : (sample.HipPosChar + pivotBodyShift);
        Vector3 hpR = bones.TryGetValue("thigh.R", out var thR) ? RigPoseMath.CharPosition(rig, thR, working) : (sample.HipPosChar + pivotBodyShift);
        st.FootLChar = ResolveFoot(sample.LeftFootChar, hpL, lockL, ref st.LockFootL, ref st.FootLW);
        st.FootRChar = ResolveFoot(sample.RightFootChar, hpR, lockR, ref st.LockFootR, ref st.FootRW);
        st.KneePoleLChar = sample.LeftKneePoleChar;
        st.KneePoleRChar = sample.RightKneePoleChar;
        st.HandLChar = sample.LeftHandChar + pivotBodyShift;
        st.HandRChar = sample.RightHandChar + pivotBodyShift;
        st.ElbowPoleLChar = sample.LeftElbowPoleChar;
        st.ElbowPoleRChar = sample.RightElbowPoleChar;
        st.FeetGrounded = sample.LeftFootGrounded || sample.RightFootGrounded;
        st.HandsGrounded = false;

        if (bones.TryGetValue("thigh.L", out var lt) && bones.TryGetValue("shin.L", out var ls) && bones.TryGetValue("foot.L", out var lf))
        {
            RigPoseMath.SolveTwoBoneInCharSpace(rig, lt, ls, lf, working, st.FootLChar, st.KneePoleLChar, 1f);
            AlignFootToCharGroundPitch(rig, lf, working, ev.RestPose, sample.LeftAnklePitchRad);
        }
        if (bones.TryGetValue("thigh.R", out var rt) && bones.TryGetValue("shin.R", out var rs) && bones.TryGetValue("foot.R", out var rf))
        {
            RigPoseMath.SolveTwoBoneInCharSpace(rig, rt, rs, rf, working, st.FootRChar, st.KneePoleRChar, 1f);
            AlignFootToCharGroundPitch(rig, rf, working, ev.RestPose, sample.RightAnklePitchRad);
        }
        if (bones.TryGetValue("upper_arm.L", out var lua) && bones.TryGetValue("forearm.L", out var lfa) && bones.TryGetValue("hand.L", out var lha))
            RigPoseMath.SolveTwoBoneInCharSpace(rig, lua, lfa, lha, working, st.HandLChar, st.ElbowPoleLChar, 1f);
        if (bones.TryGetValue("upper_arm.R", out var rua) && bones.TryGetValue("forearm.R", out var rfa) && bones.TryGetValue("hand.R", out var rha))
            RigPoseMath.SolveTwoBoneInCharSpace(rig, rua, rfa, rha, working, st.HandRChar, st.ElbowPoleRChar, 1f);
        ApplyProceduralHandCurl(rig, bones, working, 0.82f);

        st.AppliedFloorShift = 0f;
        float lowest = _grounding.LowestBodyPoint(rig, working);
        if (float.IsFinite(lowest) && lowest < 0.010f)
        {
            float lift = 0.010f - lowest;
            RigPoseMath.TransformRoot(rig, rootBone, working, Quaternion.Identity, Vector3.Zero, Vector3.UnitY * lift);
            st.AppliedFloorShift = lift;
        }

        var snap = DebugSnapshots.TryGetValue(rig, out var cur) ? cur : default;
        snap.ComChar = _grounding.CenterOfMass(rig, working);
        snap.Rolling = false;
        snap.Handstanding = false;
        snap.HandsPlanted = false;
        snap.HandGroundLocked = false;
        snap.FootPushOffLocked = st.LockFootL || st.LockFootR;
        snap.LeftFootPinned = sample.LeftFootGrounded;
        snap.RightFootPinned = sample.RightFootGrounded;
        snap.LeftFootTargetWorld = st.FootLW;
        snap.RightFootTargetWorld = st.FootRW;
        snap.LeftHandTargetWorld = ToWorld(st.HandLChar);
        snap.RightHandTargetWorld = ToWorld(st.HandRChar);
        DebugSnapshots[rig] = snap;
    }

    private void ApplyDolphinDive(
        Entity rig, in CombatMovementComponent mv, MgsvAnimState st,
        Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working,
        Entity rootBone, Entity hips, Entity chest, RigBodyMetrics m,
        Vector3 worldUp, Func<Vector3, Vector3D<double>> toWorld, Func<Vector3D<double>, Vector3> toChar,
        bool onTreadmill, Vector3D<double> drift)
    {
        var sample = ParametricDiveModel.Evaluate(new ParametricDiveInput
        {
            Phase = mv.LocoActionPhase,
            Speed = mv.LocoActionSpeed > 0.1f ? mv.LocoActionSpeed : mv.Velocity.Length(),
            FromCrouch = mv.Crouch > 0.45f,
            RestFootY = m.FootY,
            RestHipX = m.HipX,
            RestHipY = m.HipY,
            ShoulderHalfWidth = m.ShoulderHalfWidth,
        });
        if (!sample.Active) return;

        Vector3 hipAt = RigPoseMath.CharPosition(rig, hips, working);
        Vector3 along = RigPoseMath.CharPosition(rig, chest, working) - hipAt;
        float curPitch = MathF.Atan2(along.Z, along.Y);
        RigPoseMath.TransformRoot(rig, rootBone, working, ComposeCharEuler(sample.TrunkPitchRad - curPitch, 0f, sample.TrunkRollRad), hipAt, sample.HipPosChar - hipAt);

        if (bones.TryGetValue("spine", out var spine))
            RigPoseMath.RotateBoneInCharSpace(rig, spine, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, sample.SpinePitchRad));
        RigPoseMath.RotateBoneInCharSpace(rig, chest, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, sample.ChestPitchRad));
        if (bones.TryGetValue("neck", out var neck))
            RigPoseMath.RotateBoneInCharSpace(rig, neck, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, sample.NeckPitchRad));

        // Lock takeoff feet to floor during dive push-off (0..0.18) so legs visibly drive forward!
        Vector3 hpL = bones.TryGetValue("thigh.L", out var thL) ? RigPoseMath.CharPosition(rig, thL, working) : sample.HipPosChar;
        Vector3 hpR = bones.TryGetValue("thigh.R", out var thR) ? RigPoseMath.CharPosition(rig, thR, working) : sample.HipPosChar;
        if (sample.FootPushOffLock)
        {
            if (!st.LockFootL)
            {
                st.FootLW = SnapToFloor(toWorld(sample.LeftFootChar), worldUp, m.FootY, out _);
                st.FootRW = SnapToFloor(toWorld(sample.RightFootChar), worldUp, m.FootY, out _);
                st.LockFootL = st.LockFootR = true;
            }
            else if (onTreadmill)
            {
                st.FootLW += drift;
                st.FootRW += drift;
            }
            st.FootLChar = ClampFloorReach(toChar(st.FootLW), hpL, m.FootY, m.LegLength * 1.03f);
            st.FootRChar = ClampFloorReach(toChar(st.FootRW), hpR, m.FootY, m.LegLength * 1.03f);
            st.FootLW = toWorld(st.FootLChar);
            st.FootRW = toWorld(st.FootRChar);
        }
        else
        {
            st.LockFootL = st.LockFootR = false;
            st.FootLChar = sample.LeftFootChar;
            st.FootRChar = sample.RightFootChar;
            st.FootLW = toWorld(st.FootLChar);
            st.FootRW = toWorld(st.FootRChar);
        }

        st.HandLChar = sample.LeftHandChar;
        st.HandRChar = sample.RightHandChar;
        st.ElbowPoleLChar = sample.LeftArmPoleChar;
        st.ElbowPoleRChar = sample.RightArmPoleChar;
        st.KneePoleLChar = sample.LeftLegPoleChar;
        st.KneePoleRChar = sample.RightLegPoleChar;
        st.FeetGrounded = sample.FootPushOffLock || sample.ForearmsGrounded;
        st.HandsGrounded = sample.ForearmsGrounded;

        // Explicit elbow+forearm alignment: during Superman flight (Airborne), reach arms straight AHEAD from live
        // posed shoulder positions so arms fly horizontally past the head on any rig scale; on impact/slide cushion onto floor!
        Vector3 diveElL = sample.LeftElbowChar, diveHaL = sample.LeftHandChar;
        Vector3 diveElR = sample.RightElbowChar, diveHaR = sample.RightHandChar;
        if (sample.Airborne && bones.TryGetValue("upper_arm.L", out var shLB) && bones.TryGetValue("upper_arm.R", out var shRB))
        {
            float flyBlend = MathF.Sin(Math.Clamp((mv.LocoActionPhase - 0.18f) / 0.32f, 0f, 1f) * MathF.PI);
            Vector3 sL = RigPoseMath.CharPosition(rig, shLB, working);
            Vector3 sR = RigPoseMath.CharPosition(rig, shRB, working);
            diveElL = Vector3.Lerp(diveElL, sL + new Vector3( 0.04f, -0.02f, 0.28f), flyBlend);
            diveHaL = Vector3.Lerp(diveHaL, sL + new Vector3( 0.02f, -0.05f, 0.56f), flyBlend);
            diveElR = Vector3.Lerp(diveElR, sR + new Vector3(-0.04f, -0.02f, 0.28f), flyBlend);
            diveHaR = Vector3.Lerp(diveHaR, sR + new Vector3(-0.02f, -0.05f, 0.56f), flyBlend);
        }
        if (bones.TryGetValue("upper_arm.L", out var lua) && bones.TryGetValue("forearm.L", out var lfa) && bones.TryGetValue("hand.L", out var lha))
            RigPoseMath.AlignTwoBoneInCharSpace(rig, lua, lfa, lha, working, diveElL, diveHaL, sample.LeftArmPoleChar, 1f);
        if (bones.TryGetValue("upper_arm.R", out var rua) && bones.TryGetValue("forearm.R", out var rfa) && bones.TryGetValue("hand.R", out var rha))
            RigPoseMath.AlignTwoBoneInCharSpace(rig, rua, rfa, rha, working, diveElR, diveHaR, sample.RightArmPoleChar, 1f);

        if (bones.TryGetValue("thigh.L", out var lt) && bones.TryGetValue("shin.L", out var ls) && bones.TryGetValue("foot.L", out var lf))
        {
            if (sample.FootPushOffLock) RigPoseMath.SolveTwoBoneInCharSpace(rig, lt, ls, lf, working, st.FootLChar, sample.LeftLegPoleChar, 1f);
            else RigPoseMath.AlignTwoBoneInCharSpace(rig, lt, ls, lf, working, sample.LeftKneeChar, sample.LeftFootChar, sample.LeftLegPoleChar, 1f);
        }
        if (bones.TryGetValue("thigh.R", out var rt) && bones.TryGetValue("shin.R", out var rs) && bones.TryGetValue("foot.R", out var rf))
        {
            if (sample.FootPushOffLock) RigPoseMath.SolveTwoBoneInCharSpace(rig, rt, rs, rf, working, st.FootRChar, sample.RightLegPoleChar, 1f);
            else RigPoseMath.AlignTwoBoneInCharSpace(rig, rt, rs, rf, working, sample.RightKneeChar, sample.RightFootChar, sample.RightLegPoleChar, 1f);
        }

        st.AppliedFloorShift = 0f;
        float lowest = _grounding.LowestBodyPoint(rig, working);
        if (float.IsFinite(lowest) && lowest < 0.012f)
        {
            float lift = 0.012f - lowest;
            RigPoseMath.TransformRoot(rig, rootBone, working, Quaternion.Identity, Vector3.Zero, Vector3.UnitY * lift);
            st.AppliedFloorShift = lift;
        }

        var snap = DebugSnapshots.TryGetValue(rig, out var cur) ? cur : default;
        snap.ComChar = _grounding.CenterOfMass(rig, working);
        snap.Rolling = false;
        snap.Handstanding = false;
        snap.HandsPlanted = sample.ForearmsGrounded;
        snap.HandGroundLocked = sample.ForearmsGrounded;
        snap.FootPushOffLocked = sample.FootPushOffLock;
        snap.LeftFootPinned = sample.FootPushOffLock;
        snap.RightFootPinned = sample.FootPushOffLock;
        snap.LeftFootTargetWorld = st.FootLW;
        snap.RightFootTargetWorld = st.FootRW;
        snap.LeftHandTargetWorld = toWorld(sample.LeftElbowChar);
        snap.RightHandTargetWorld = toWorld(sample.RightElbowChar);
        DebugSnapshots[rig] = snap;
    }

    private bool PlaceMgsvIkTargets(Entity rig, ref FabrikChainSourceComponent source, Vector3D<double> rootPos, Quaternion rootRot)
    {
        if (!rig.Has<CombatMovementComponent>() || rig.Get<CombatMovementComponent>().LocoAction == LocomotionAction.None)
            return false;
        if (!_mgsvStates.TryGetValue(rig, out var st) || st.ActiveAction == LocomotionAction.None)
            return false;

        Vector3 shift = new(0f, st.AppliedFloorShift, 0f);
        Vector3D<double> ToWorld(Vector3 c) => rootPos + Vector3.Transform(c, rootRot).ToDouble();

        SetChainTarget(ref source, "foot.L", st.FootLW, hasPole: true, ToWorld(st.FootLChar + st.KneePoleLChar * 0.45f + shift), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "foot.R", st.FootRW, hasPole: true, ToWorld(st.FootRChar + st.KneePoleRChar * 0.45f + shift), hasRot: false, Quaternion.Identity, claimed: false);
        // Lock unclaimed head & arms cleanly to our procedural MGSV pose so stale FABRIK head/arm targets never twist them!
        if (source.Chains != null)
        {
            for (int i = 0; i < source.Chains.Count; i++)
            {
                var sp = source.Chains[i];
                if (!sp.Claimed && sp.EndEffectorBone is "head" or "hand.L" or "hand.R")
                {
                    sp.PoseLock = 1f;
                    source.Chains[i] = sp;
                }
            }
        }
        return true;
    }
}
