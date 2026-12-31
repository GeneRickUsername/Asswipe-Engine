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
/// Stage 2 pure-procedural Parkour Dive-Leap -> Hand-Catch -> Shoulder/Feet Roll -> Gymnast Hand-Push Exit evaluator:
/// <list type="bullet">
/// <item>During <see cref="RollStyle.WalkDrive"/>, normal locomotion continues walking the feet smoothly until speed
/// launches the forward <see cref="RollStyle.DiveLeap"/>!</item>
/// <item>During <see cref="RollStyle.HandCatch"/> and the blocking phase of <see cref="RollStyle.HandPushLeap"/>,
/// FABRIK physically pins the hands onto the floor while elbows cushion / fire the gymnast vault block!</item>
/// <item>During <see cref="RollStyle.Tucked"/>, smoothly blends 360° roll headings (parkour diagonal / horizontal arm-wrap /
/// backward roll) with hard &gt;= 3.2 cm head clearance.</item>
/// </list>
/// </summary>
public sealed partial class ProceduralAnimationSystem
{
    private sealed class RollAnimState
    {
        public float Blend;
        public float DiveW, CatchW, TuckW, PushLeapW, StandW;
        public float FloorDrop;
        public float ExitCarryDrop;
        public float ExitCarryTime;
        public bool Initialized;

        // Continuously smoothed heading (2D unit vector -> zero +-pi wrap snaps!) & spine/neck angles
        public Vector2 SmoothedHeadingDir;
        public float SmoothedSpinePitch, SmoothedChestPitch, SmoothedSpineRoll;
        public float SmoothedNeckPitch, SmoothedNeckYaw, SmoothedNeckRoll;
        public float SmoothedDiagYaw, SmoothedDiagRoll;

        // Continuously smoothed pelvis-local limbs (zero chord-lag during fast spin!)
        public bool EffectorsInit;
        public Vector3 SmoothedHip;
        public Vector3 SmoothedLocalHandL, SmoothedLocalHandR;
        public Vector3 SmoothedLocalArmPoleL, SmoothedLocalArmPoleR;
        public Vector3 SmoothedLocalFootL, SmoothedLocalFootR;
        public Vector3 SmoothedLocalKneePoleL, SmoothedLocalKneePoleR;

        // Character-space planted contacts (HandCatch & HandPushLeap block)
        public Vector3 SmoothedHeadChar;
        public float SmoothedHeadWorldPitch;
        public Vector3 SmoothedFloorHandL, SmoothedFloorHandR;
        public Vector3 SmoothedFloorElbowPoleL, SmoothedFloorElbowPoleR;
        public Vector3 SmoothedFloorFootL, SmoothedFloorFootR;
        public Vector3 SmoothedFloorKneePoleL, SmoothedFloorKneePoleR;

        // World-space ground-contact anchors (locked to world floor during DiveLeap leg push-off, HandCatch, & HandPushLeap block;
        // auto-scrolled in lockstep with the treadmill when root is pinned on an editor stage!).
        public bool FootAnchorLocked;
        public Vector3D<double> FootAnchorLWorld, FootAnchorRWorld;
        public Vector3 FootAnchorLChar, FootAnchorRChar;
        public bool HandAnchorLocked;
        public Vector3D<double> HandAnchorLWorld, HandAnchorRWorld;
        public Vector3 HandAnchorLChar, HandAnchorRChar;
        public bool HasPrevRootPos;
        public Vector3D<double> PrevRootPos;

        public float AppliedFloorShift;
        public ParametricRollSample LastSample;
    }

    private readonly RigMap<RollAnimState> _rollStates = new();

    private float RollTakeoverWeight(Entity rig, float dt)
    {
        bool activeRollPose = false;
        if (rig.Has<CombatMovementComponent>())
        {
            ref readonly var mv = ref rig.Get<CombatMovementComponent>();
            // During WalkDrive, keep normal walking locomotion active so feet keep walking until the DiveLeap launches!
            // Maneuver.AirFlip is owned by ProceduralAnimationSystem.Air.cs (Yeadon/King aerial flip kinematics).
            activeRollPose = mv.Maneuver == Maneuver.Roll && mv.RollStyle != RollStyle.WalkDrive;
        }

        if (!_rollStates.TryGetValue(rig, out var st))
        {
            if (!activeRollPose) return 0f;
            _rollStates[rig] = st = new RollAnimState();
        }

        float target = activeRollPose ? 1f : 0f;
        float rate = activeRollPose ? 24f : 14f;
        st.Blend += (target - st.Blend) * (1f - MathF.Exp(-rate * MathF.Max(0f, dt)));
        if (activeRollPose && st.Blend > 0.99f) st.Blend = 1f;
        if (!activeRollPose && st.Blend < 0.002f)
        {
            st.Blend = 0f;
            st.Initialized = false;
            st.EffectorsInit = false;
            return 0f;
        }
        return st.Blend;
    }

    private void ApplyRoll(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<CombatMovementComponent>()) return;
        ref readonly var move = ref rig.Get<CombatMovementComponent>();
        var rootBone = _grounding.RootBone(rig);
        if (rootBone == Entity.Null) return;

        bool rolling = move.Maneuver == Maneuver.Roll && move.RollStyle != RollStyle.WalkDrive;
        if (!rolling)
        {
            if (_rollStates.TryGetValue(rig, out var st))
            {
                if (MathF.Abs(st.FloorDrop) > 0.002f)
                {
                    st.ExitCarryDrop = Math.Clamp(st.FloorDrop, -0.10f, 0.10f);
                    st.ExitCarryTime = 0.10f;
                    st.FloorDrop = 0f;
                }
                if (st.ExitCarryTime > 1e-4f)
                {
                    st.ExitCarryTime = MathF.Max(0f, st.ExitCarryTime - MathF.Max(0f, ev.DeltaTime));
                    float u = Math.Clamp(st.ExitCarryTime / 0.10f, 0f, 1f);
                    float frac = u * u * (3f - 2f * u);
                    RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.Identity, Vector3.Zero, new Vector3(0f, -st.ExitCarryDrop * frac, 0f));
                }
                st.Initialized = false;
                st.EffectorsInit = false;
                st.FootAnchorLocked = false;
                st.HandAnchorLocked = false;
                st.HasPrevRootPos = false;
            }
            return;
        }

        if (!_rollStates.TryGetValue(rig, out var state))
            _rollStates[rig] = state = new RollAnimState();

        var bones = ev.Bones;
        var working = ev.WorkingBones;
        var m = GetRigBodyMetrics(rig, bones, ev.RestPose);
        var rollStyle = move.Maneuver == Maneuver.AirFlip ? RollStyle.Tucked : (move.RollStyle == RollStyle.None ? RollStyle.Tucked : move.RollStyle);
        float dt = MathF.Max(0.001f, ev.DeltaTime);

        Vector2 rawDir = new(MathF.Sin(move.RollHeading), MathF.Cos(move.RollHeading));
        if (!state.Initialized)
        {
            state.SmoothedHeadingDir = rawDir;
        }
        else
        {
            float hk = 1f - MathF.Exp(-10f * dt);
            Vector2 blendedDir = Vector2.Lerp(state.SmoothedHeadingDir, rawDir, hk);
            state.SmoothedHeadingDir = blendedDir.LengthSquared() > 1e-4f ? Vector2.Normalize(blendedDir) : rawDir;
        }
        float smoothedHeadingRad = MathF.Atan2(state.SmoothedHeadingDir.X, state.SmoothedHeadingDir.Y);

        ProceduralMotionConfigComponent? motionCfg = rig.Has<ProceduralMotionConfigComponent>()
            ? rig.Get<ProceduralMotionConfigComponent>() : null;

        var rawInput = new ParametricRollInput
        {
            RollAngleDeg = move.RollAngle,
            SubPhase = move.RollSubPhase,
            RollHeadingRad = smoothedHeadingRad,
            Style = rollStyle,
            Continues = move.RollContinues,
            ContinuedFrom = move.RollContinued,
            RollRadius = move.RollRadius,
            Speed = move.Velocity.Length(),
            MaxSpeed = MathF.Max(move.RunSpeed * 1.15f, 6.5f),
            Config = motionCfg,
            RestFootY = m.FootY,
            RestHipX = m.HipX,
            RestHipY = m.HipY,
            LegLength = m.LegLength,
            TorsoLength = m.TorsoLength,
            ArmLength = m.ArmLength,
            ShoulderHalfWidth = m.ShoulderHalfWidth,
        };

        var (tDive, tCatch, tTuck, tPush, tStand) = ParametricRollModel.TargetWeights(in rawInput);
        float k = 1f - MathF.Exp(-14f * dt);
        if (!state.Initialized)
        {
            state.DiveW = tDive; state.CatchW = tCatch; state.TuckW = tTuck; state.PushLeapW = tPush; state.StandW = tStand;
            state.Initialized = true;
        }
        else
        {
            state.DiveW += (tDive - state.DiveW) * k;
            state.CatchW += (tCatch - state.CatchW) * k;
            state.TuckW += (tTuck - state.TuckW) * k;
            state.PushLeapW += (tPush - state.PushLeapW) * k;
            state.StandW += (tStand - state.StandW) * k;
        }

        rawInput.UseSmoothedWeights = true;
        rawInput.SmoothDiveW = state.DiveW;
        rawInput.SmoothCatchW = state.CatchW;
        rawInput.SmoothTuckW = state.TuckW;
        rawInput.SmoothPushLeapW = state.PushLeapW;
        rawInput.SmoothStandW = state.StandW;

        var sample = ParametricRollModel.Evaluate(in rawInput);
        state.LastSample = sample;

        float ek = 1f - MathF.Exp(-16f * dt);
        if (!state.EffectorsInit)
        {
            state.SmoothedHip = sample.HipPosChar;
            state.SmoothedSpinePitch = sample.SpinePitchRad;
            state.SmoothedChestPitch = sample.ChestPitchRad;
            state.SmoothedSpineRoll = sample.SpineRollRad;
            state.SmoothedNeckPitch = sample.NeckPitchRad;
            state.SmoothedNeckYaw = sample.NeckYawRad;
            state.SmoothedNeckRoll = sample.NeckRollRad;
            state.SmoothedDiagYaw = sample.DiagonalLeadYawRad;
            state.SmoothedDiagRoll = sample.DiagonalLeadRollRad;

            state.SmoothedLocalHandL = sample.LeftArm.EndTarget;
            state.SmoothedLocalHandR = sample.RightArm.EndTarget;
            state.SmoothedLocalArmPoleL = sample.LeftArm.PoleDir;
            state.SmoothedLocalArmPoleR = sample.RightArm.PoleDir;
            state.SmoothedLocalFootL = sample.LeftLeg.EndTarget;
            state.SmoothedLocalFootR = sample.RightLeg.EndTarget;
            state.SmoothedLocalKneePoleL = sample.LeftLeg.PoleDir;
            state.SmoothedLocalKneePoleR = sample.RightLeg.PoleDir;

            state.SmoothedHeadChar = sample.HeadTargetChar;
            state.SmoothedHeadWorldPitch = sample.HeadWorldPitchRad;
            state.SmoothedFloorHandL = sample.LeftHandTargetChar;
            state.SmoothedFloorHandR = sample.RightHandTargetChar;
            state.SmoothedFloorElbowPoleL = sample.LeftElbowPoleChar;
            state.SmoothedFloorElbowPoleR = sample.RightElbowPoleChar;
            state.SmoothedFloorFootL = sample.LeftFootTargetChar;
            state.SmoothedFloorFootR = sample.RightFootTargetChar;
            state.SmoothedFloorKneePoleL = sample.LeftKneePoleChar;
            state.SmoothedFloorKneePoleR = sample.RightKneePoleChar;
            state.EffectorsInit = true;
        }
        else
        {
            state.SmoothedHip = Vector3.Lerp(state.SmoothedHip, sample.HipPosChar, ek);
            state.SmoothedSpinePitch += (sample.SpinePitchRad - state.SmoothedSpinePitch) * ek;
            state.SmoothedChestPitch += (sample.ChestPitchRad - state.SmoothedChestPitch) * ek;
            state.SmoothedSpineRoll += (sample.SpineRollRad - state.SmoothedSpineRoll) * ek;
            state.SmoothedNeckPitch += (sample.NeckPitchRad - state.SmoothedNeckPitch) * ek;
            state.SmoothedNeckYaw += (sample.NeckYawRad - state.SmoothedNeckYaw) * ek;
            state.SmoothedNeckRoll += (sample.NeckRollRad - state.SmoothedNeckRoll) * ek;
            state.SmoothedDiagYaw += (sample.DiagonalLeadYawRad - state.SmoothedDiagYaw) * ek;
            state.SmoothedDiagRoll += (sample.DiagonalLeadRollRad - state.SmoothedDiagRoll) * ek;

            state.SmoothedLocalHandL = Vector3.Lerp(state.SmoothedLocalHandL, sample.LeftArm.EndTarget, ek);
            state.SmoothedLocalHandR = Vector3.Lerp(state.SmoothedLocalHandR, sample.RightArm.EndTarget, ek);
            state.SmoothedLocalArmPoleL = Vector3.Normalize(Vector3.Lerp(state.SmoothedLocalArmPoleL, sample.LeftArm.PoleDir, ek));
            state.SmoothedLocalArmPoleR = Vector3.Normalize(Vector3.Lerp(state.SmoothedLocalArmPoleR, sample.RightArm.PoleDir, ek));
            state.SmoothedLocalFootL = Vector3.Lerp(state.SmoothedLocalFootL, sample.LeftLeg.EndTarget, ek);
            state.SmoothedLocalFootR = Vector3.Lerp(state.SmoothedLocalFootR, sample.RightLeg.EndTarget, ek);
            state.SmoothedLocalKneePoleL = Vector3.Normalize(Vector3.Lerp(state.SmoothedLocalKneePoleL, sample.LeftLeg.PoleDir, ek));
            state.SmoothedLocalKneePoleR = Vector3.Normalize(Vector3.Lerp(state.SmoothedLocalKneePoleR, sample.RightLeg.PoleDir, ek));

            float fk = 1f - MathF.Exp(-26f * dt);
            state.SmoothedHeadChar = Vector3.Lerp(state.SmoothedHeadChar, sample.HeadTargetChar, fk);
            state.SmoothedHeadWorldPitch += (sample.HeadWorldPitchRad - state.SmoothedHeadWorldPitch) * fk;
            state.SmoothedFloorHandL = Vector3.Lerp(state.SmoothedFloorHandL, sample.LeftHandTargetChar, fk);
            state.SmoothedFloorHandR = Vector3.Lerp(state.SmoothedFloorHandR, sample.RightHandTargetChar, fk);
            state.SmoothedFloorElbowPoleL = Vector3.Lerp(state.SmoothedFloorElbowPoleL, sample.LeftElbowPoleChar, fk);
            state.SmoothedFloorElbowPoleR = Vector3.Lerp(state.SmoothedFloorElbowPoleR, sample.RightElbowPoleChar, fk);
            state.SmoothedFloorFootL = Vector3.Lerp(state.SmoothedFloorFootL, sample.LeftFootTargetChar, fk);
            state.SmoothedFloorFootR = Vector3.Lerp(state.SmoothedFloorFootR, sample.RightFootTargetChar, fk);
            state.SmoothedFloorKneePoleL = Vector3.Lerp(state.SmoothedFloorKneePoleL, sample.LeftKneePoleChar, fk);
            state.SmoothedFloorKneePoleR = Vector3.Lerp(state.SmoothedFloorKneePoleR, sample.RightKneePoleChar, fk);
        }

        float w = Math.Clamp(sample.BlendWeight, 0f, 1f);
        if (w <= 1e-4f) return;

        // 1. Pre-spin spine, chest, and head-safe neck shaping.
        if (bones.TryGetValue("spine", out var spine))
            RigPoseMath.RotateBoneInCharSpace(rig, spine, working, ComposeCharEuler(state.SmoothedSpinePitch * w, 0f, state.SmoothedSpineRoll * w));
        if (bones.TryGetValue("chest", out var chest))
            RigPoseMath.RotateBoneInCharSpace(rig, chest, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, state.SmoothedChestPitch * w));
        if (bones.TryGetValue("neck", out var neck))
            RigPoseMath.RotateBoneInCharSpace(rig, neck, working, ComposeCharEuler(state.SmoothedNeckPitch * w, state.SmoothedNeckYaw * w, state.SmoothedNeckRoll * w));

        // 2. Pre-spin pelvis-local arms & legs (zero chord lag during spin!).
        if (bones.TryGetValue("upper_arm.L", out var uaL) && bones.TryGetValue("forearm.L", out var faL) && bones.TryGetValue("hand.L", out var haL))
        {
            Vector3 shL = RigPoseMath.CharPosition(rig, uaL, working);
            RigPoseMath.SolveTwoBoneInCharSpace(rig, uaL, faL, haL, working, shL + state.SmoothedLocalHandL, state.SmoothedLocalArmPoleL, w);
        }
        if (bones.TryGetValue("upper_arm.R", out var uaR) && bones.TryGetValue("forearm.R", out var faR) && bones.TryGetValue("hand.R", out var haR))
        {
            Vector3 shR = RigPoseMath.CharPosition(rig, uaR, working);
            RigPoseMath.SolveTwoBoneInCharSpace(rig, uaR, faR, haR, working, shR + state.SmoothedLocalHandR, state.SmoothedLocalArmPoleR, w);
        }
        if (bones.TryGetValue("thigh.L", out var thL) && bones.TryGetValue("shin.L", out var shnL) && bones.TryGetValue("foot.L", out var ftL))
        {
            Vector3 hpL = RigPoseMath.CharPosition(rig, thL, working);
            RigPoseMath.SolveTwoBoneInCharSpace(rig, thL, shnL, ftL, working, hpL + state.SmoothedLocalFootL, state.SmoothedLocalKneePoleL, w);
        }
        if (bones.TryGetValue("thigh.R", out var thR) && bones.TryGetValue("shin.R", out var shnR) && bones.TryGetValue("foot.R", out var ftR))
        {
            Vector3 hpR = RigPoseMath.CharPosition(rig, thR, working);
            RigPoseMath.SolveTwoBoneInCharSpace(rig, thR, shnR, ftR, working, hpR + state.SmoothedLocalFootR, state.SmoothedLocalKneePoleR, w);
        }

        // 3. Position & orient pelvis along the dive-leap / hand-catch / shoulder-roll / gymnast-flight trajectory!
        Vector3 curHip = bones.TryGetValue("hips", out var hipsEntity) ? RigPoseMath.CharPosition(rig, hipsEntity, working) : _grounding.CenterOfMass(rig, working);
        Quaternion diagLead = ComposeCharEuler(0f, state.SmoothedDiagYaw * w, state.SmoothedDiagRoll * w);
        Quaternion spin = Quaternion.CreateFromAxisAngle(sample.SpinAxis, sample.SpinAngleRad);
        Quaternion totalRot = Quaternion.Normalize(Quaternion.Concatenate(diagLead, spin));

        // Capture current walking foot positions BEFORE pelvis shift if DiveLeap push-off just engaged!
        Vector3 preShiftFootL = bones.TryGetValue("foot.L", out var preFtL) ? RigPoseMath.CharPosition(rig, preFtL, working) : sample.LeftFootTargetChar;
        Vector3 preShiftFootR = bones.TryGetValue("foot.R", out var preFtR) ? RigPoseMath.CharPosition(rig, preFtR, working) : sample.RightFootTargetChar;

        RigPoseMath.TransformRoot(rig, rootBone, working, totalRot, curHip, (state.SmoothedHip - curHip) * w);

        // 4. World-space ground-contact locking (feet during DiveLeap push-off; hands during HandCatch & HandPushLeap block).
        //    Locks limbs onto real world floor (and scrolls in lockstep with the editor's virtual treadmill) so extending
        //    legs/arms visibly push against the ground to transfer force!
        Matrix4X4<double> rootWorld = SkeletonHierarchy.ComputeWorldMatrix(rig);
        Vector3D<double> rootPos = SkeletonHierarchy.IsFinite(rootWorld) ? rootWorld.GetTranslation() : Vector3D<double>.Zero;
        Quaternion rootRot = WorldRotation(rig);
        Quaternion invRootRot = Quaternion.Inverse(rootRot);
        Vector3 worldUp = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rootRot));
        Vector3D<double> ToWorld(Vector3 c) => rootPos + Vector3.Transform(c, rootRot).ToDouble();
        Vector3 ToChar(Vector3D<double> wp) => Vector3.Transform((wp - rootPos).ToFloat(), invRootRot);

        Vector3D<double> actualRootDelta = state.HasPrevRootPos ? (rootPos - state.PrevRootPos) : Vector3D<double>.Zero;
        state.PrevRootPos = rootPos;
        state.HasPrevRootPos = true;
        bool onTreadmill = actualRootDelta.LengthSquared < 1e-8 && move.Velocity.LengthSquared() > 1e-4f;
        Vector3D<double> treadmillDrift = onTreadmill ? -(move.Velocity * dt).ToDouble() : Vector3D<double>.Zero;

        // 4a. Foot Push-Off Lock (DiveLeap takeoff leg-drive: lock feet on floor while pelvis drives up/forward & legs straighten!)
        if (sample.FootPushOffLock)
        {
            if (!state.FootAnchorLocked)
            {
                Vector3 capL = float.IsFinite(preShiftFootL.X) && MathF.Abs(preShiftFootL.Z) < 0.75f
                    ? new Vector3(preShiftFootL.X, m.FootY, preShiftFootL.Z) : sample.LeftFootTargetChar;
                Vector3 capR = float.IsFinite(preShiftFootR.X) && MathF.Abs(preShiftFootR.Z) < 0.75f
                    ? new Vector3(preShiftFootR.X, m.FootY, preShiftFootR.Z) : sample.RightFootTargetChar;
                state.FootAnchorLWorld = SnapToFloor(ToWorld(capL), worldUp, m.FootY, out _);
                state.FootAnchorRWorld = SnapToFloor(ToWorld(capR), worldUp, m.FootY, out _);
                state.FootAnchorLocked = true;
            }
            else if (onTreadmill)
            {
                state.FootAnchorLWorld += treadmillDrift;
                state.FootAnchorRWorld += treadmillDrift;
            }

            state.FootAnchorLChar = ClampFloorReach(ToChar(state.FootAnchorLWorld), state.SmoothedHip + Vector3.UnitX * m.HipX, m.FootY, m.LegLength * 1.03f);
            state.FootAnchorRChar = ClampFloorReach(ToChar(state.FootAnchorRWorld), state.SmoothedHip - Vector3.UnitX * m.HipX, m.FootY, m.LegLength * 1.03f);
            state.FootAnchorLWorld = ToWorld(state.FootAnchorLChar);
            state.FootAnchorRWorld = ToWorld(state.FootAnchorRChar);
            state.SmoothedFloorFootL = state.FootAnchorLChar;
            state.SmoothedFloorFootR = state.FootAnchorRChar;

            if (w > 0.01f)
            {
                Vector3 kneePoleFwd = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, spin) + Vector3.UnitY * 0.25f);
                if (bones.TryGetValue("thigh.L", out var pThL) && bones.TryGetValue("shin.L", out var pShL) && bones.TryGetValue("foot.L", out var pFtL))
                    RigPoseMath.SolveTwoBoneInCharSpace(rig, pThL, pShL, pFtL, working, state.FootAnchorLChar, kneePoleFwd + Vector3.UnitX * 0.08f, w * 0.95f);
                if (bones.TryGetValue("thigh.R", out var pThR) && bones.TryGetValue("shin.R", out var pShR) && bones.TryGetValue("foot.R", out var pFtR))
                    RigPoseMath.SolveTwoBoneInCharSpace(rig, pThR, pShR, pFtR, working, state.FootAnchorRChar, kneePoleFwd - Vector3.UnitX * 0.08f, w * 0.95f);
            }
        }
        else
        {
            state.FootAnchorLocked = false;
        }

        // 4b. Hand Ground Lock (HandCatch eccentric cushion & HandPushLeap gymnast blocking extension!)
        if (sample.HandGroundLock)
        {
            if (!state.HandAnchorLocked)
            {
                state.HandAnchorLWorld = SnapToFloor(ToWorld(sample.LeftHandTargetChar), worldUp, 0.055f, out _);
                state.HandAnchorRWorld = SnapToFloor(ToWorld(sample.RightHandTargetChar), worldUp, 0.055f, out _);
                state.HandAnchorLocked = true;
            }
            else if (onTreadmill)
            {
                state.HandAnchorLWorld += treadmillDrift;
                state.HandAnchorRWorld += treadmillDrift;
            }

            Vector3 shLPos = bones.TryGetValue("upper_arm.L", out var shLEnt) ? RigPoseMath.CharPosition(rig, shLEnt, working) : state.SmoothedHip;
            Vector3 shRPos = bones.TryGetValue("upper_arm.R", out var shREnt) ? RigPoseMath.CharPosition(rig, shREnt, working) : state.SmoothedHip;
            state.HandAnchorLChar = ClampFloorReach(ToChar(state.HandAnchorLWorld), shLPos, 0.055f, m.ArmLength * 1.04f);
            state.HandAnchorRChar = ClampFloorReach(ToChar(state.HandAnchorRWorld), shRPos, 0.055f, m.ArmLength * 1.04f);
            state.HandAnchorLWorld = ToWorld(state.HandAnchorLChar);
            state.HandAnchorRWorld = ToWorld(state.HandAnchorRChar);
            state.SmoothedFloorHandL = state.HandAnchorLChar;
            state.SmoothedFloorHandR = state.HandAnchorRChar;

            if (w > 0.01f)
            {
                Vector3 elbowPoleBack = Vector3.Transform(-Vector3.UnitZ, spin);
                if (bones.TryGetValue("upper_arm.L", out var pUaL) && bones.TryGetValue("forearm.L", out var pFaL) && bones.TryGetValue("hand.L", out var pHaL))
                    RigPoseMath.SolveTwoBoneInCharSpace(rig, pUaL, pFaL, pHaL, working, state.HandAnchorLChar, elbowPoleBack + Vector3.UnitX * 0.35f, w * 0.95f);
                if (bones.TryGetValue("upper_arm.R", out var pUaR) && bones.TryGetValue("forearm.R", out var pFaR) && bones.TryGetValue("hand.R", out var pHaR))
                    RigPoseMath.SolveTwoBoneInCharSpace(rig, pUaR, pFaR, pHaR, working, state.HandAnchorRChar, elbowPoleBack - Vector3.UnitX * 0.35f, w * 0.95f);
            }
        }
        else
        {
            state.HandAnchorLocked = false;
            if (sample.HandsPlanted && w > 0.01f)
            {
                Vector3 elbowPoleBack = Vector3.Transform(-Vector3.UnitZ, spin);
                if (bones.TryGetValue("upper_arm.L", out var pUaL) && bones.TryGetValue("forearm.L", out var pFaL) && bones.TryGetValue("hand.L", out var pHaL))
                    RigPoseMath.SolveTwoBoneInCharSpace(rig, pUaL, pFaL, pHaL, working, state.SmoothedFloorHandL, elbowPoleBack + Vector3.UnitX * 0.35f, w * 0.85f);
                if (bones.TryGetValue("upper_arm.R", out var pUaR) && bones.TryGetValue("forearm.R", out var pFaR) && bones.TryGetValue("hand.R", out var pHaR))
                    RigPoseMath.SolveTwoBoneInCharSpace(rig, pUaR, pFaR, pHaR, working, state.SmoothedFloorHandR, elbowPoleBack - Vector3.UnitX * 0.35f, w * 0.85f);
            }
        }

        // 5. Ground-contact & head-protection clearance (NEVER drop airborne DiveLeap or Gymnast HandPushLeap back to floor!).
        state.AppliedFloorShift = 0f;
        float headClearance = MeasureHeadClearance(rig, bones, working);
        if (move.Grounded && move.Maneuver == Maneuver.Roll)
        {
            float lowestBody = _grounding.LowestBodyPoint(rig, working);
            float headLift = MathF.Max(0f, 0.032f - headClearance);
            const float FloorClearance = 0.008f;
            float wantShift = float.IsFinite(lowestBody) ? FloorClearance - lowestBody : 0f;
            if (headLift > wantShift) wantShift = headLift;

            float appliedShift;
            if (wantShift >= 0f)
            {
                appliedShift = wantShift;
                state.FloorDrop = -appliedShift;
            }
            else if (sample.Airborne || sample.HandsPlanted || sample.FeetPlanted)
            {
                appliedShift = 0f;
                state.FloorDrop = 0f;
            }
            else
            {
                float dropTarget = -wantShift;
                float prevDrop = MathF.Max(0f, state.FloorDrop);
                float smoothedDrop = prevDrop + (dropTarget - prevDrop) * (1f - MathF.Exp(-dt * 20f));
                smoothedDrop = MathF.Min(smoothedDrop, dropTarget);
                state.FloorDrop = smoothedDrop;
                appliedShift = -smoothedDrop;
            }

            if (MathF.Abs(appliedShift) > 1e-4f)
            {
                RigPoseMath.TransformRoot(rig, rootBone, working, Quaternion.Identity, Vector3.Zero, new Vector3(0f, appliedShift, 0f));
                state.AppliedFloorShift = appliedShift;
                headClearance += appliedShift;
            }
        }
        else
        {
            state.FloorDrop = 0f;
        }

        Vector3 finalCom = _grounding.CenterOfMass(rig, working);
        RecordRollTelemetry(rig, rollStyle, move.RollAngle, move.RollSubPhase, smoothedHeadingRad, sample.SpinAxis, finalCom, headClearance, sample.DiveWeight + sample.CatchWeight, sample.TuckWeight, sample.PushLeapWeight);
    }

    private bool PlaceRollIkTargets(Entity rig, ref FabrikChainSourceComponent source, Dictionary<string, Entity> bones,
        IReadOnlyDictionary<string, BonePoseSample>? rest, Vector3D<double> rootPos, Quaternion rootRot)
    {
        if (!rig.Has<CombatMovementComponent>()) return false;
        ref readonly var move = ref rig.Get<CombatMovementComponent>();
        // During WalkDrive, let normal ground locomotion & ApplySurface pin the walking feet!
        if (move.Maneuver != Maneuver.AirFlip && !(move.Maneuver == Maneuver.Roll && move.RollStyle != RollStyle.WalkDrive))
            return false;
        if (!_rollStates.TryGetValue(rig, out var st) || !st.EffectorsInit) return false;

        var sample = st.LastSample;
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rootRot));
        Vector3 shiftChar = new(0f, st.AppliedFloorShift, 0f);
        Vector3D<double> ToWorld(Vector3 c) => rootPos + Vector3.Transform(c, rootRot).ToDouble();

        Vector3D<double> headW = ToWorld(st.SmoothedHeadChar + shiftChar);
        Vector3D<double> handLW = st.HandAnchorLocked ? st.HandAnchorLWorld
            : (sample.HandsPlanted ? SnapToFloor(ToWorld(st.SmoothedFloorHandL), up, 0.055f, out _) : ToWorld(st.SmoothedFloorHandL + shiftChar));
        Vector3D<double> handRW = st.HandAnchorLocked ? st.HandAnchorRWorld
            : (sample.HandsPlanted ? SnapToFloor(ToWorld(st.SmoothedFloorHandR), up, 0.055f, out _) : ToWorld(st.SmoothedFloorHandR + shiftChar));
        Vector3D<double> footLW = st.FootAnchorLocked ? st.FootAnchorLWorld
            : (sample.FeetPlanted ? SnapToFloor(ToWorld(st.SmoothedFloorFootL), up, 0.11f, out _) : ToWorld(st.SmoothedFloorFootL + shiftChar));
        Vector3D<double> footRW = st.FootAnchorLocked ? st.FootAnchorRWorld
            : (sample.FeetPlanted ? SnapToFloor(ToWorld(st.SmoothedFloorFootR), up, 0.11f, out _) : ToWorld(st.SmoothedFloorFootR + shiftChar));

        SetChainTarget(ref source, "head", headW, hasPole: false, default, hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "hand.L", handLW, hasPole: true, ToWorld(st.SmoothedFloorElbowPoleL + shiftChar), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "hand.R", handRW, hasPole: true, ToWorld(st.SmoothedFloorElbowPoleR + shiftChar), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "foot.L", footLW, hasPole: true, ToWorld(st.SmoothedFloorKneePoleL + shiftChar), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "foot.R", footRW, hasPole: true, ToWorld(st.SmoothedFloorKneePoleR + shiftChar), hasRot: false, Quaternion.Identity, claimed: false);

        var snap = DebugSnapshots.TryGetValue(rig, out var cur) ? cur : default;
        snap.Handstanding = sample.HandsPlanted;
        snap.HandsPlanted = sample.HandsPlanted;
        snap.FootPushOffLocked = st.FootAnchorLocked;
        snap.HandGroundLocked = st.HandAnchorLocked;
        snap.LaunchElevationDeg = sample.LaunchElevationRad * (180f / MathF.PI);
        snap.LeftHandTargetWorld = handLW;
        snap.RightHandTargetWorld = handRW;
        snap.LeftFootPinned = sample.FeetPlanted;
        snap.RightFootPinned = sample.FeetPlanted;
        snap.LeftFootTargetWorld = footLW;
        snap.RightFootTargetWorld = footRW;
        snap.LeftKneePoleWorld = ToWorld(st.SmoothedFloorKneePoleL + shiftChar);
        snap.RightKneePoleWorld = ToWorld(st.SmoothedFloorKneePoleR + shiftChar);
        DebugSnapshots[rig] = snap;
        return true;
    }

    /// <summary>Keeps a floor-locked contact anchor on the floor plane while gently capping horizontal stretch at full limb reach.</summary>
    private static Vector3 ClampFloorReach(Vector3 anchorChar, Vector3 socketChar, float floorY, float maxReach)
    {
        anchorChar.Y = floorY;
        Vector3 delta = anchorChar - socketChar;
        float dist = delta.Length();
        if (dist <= maxReach || dist < 1e-4f) return anchorChar;
        float dy = floorY - socketChar.Y;
        float maxHorizSq = maxReach * maxReach - dy * dy;
        if (maxHorizSq <= 1e-4f) return new Vector3(socketChar.X, floorY, socketChar.Z);
        Vector2 horiz = new(delta.X, delta.Z);
        float hLen = horiz.Length();
        if (hLen < 1e-4f) return new Vector3(socketChar.X, floorY, socketChar.Z);
        float scale = MathF.Sqrt(maxHorizSq) / hLen;
        return new Vector3(socketChar.X + horiz.X * scale, floorY, socketChar.Z + horiz.Y * scale);
    }

    private static float MeasureHeadClearance(Entity rig, Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working)
    {
        if (!bones.TryGetValue("head", out var head) || !SkeletonHierarchy.IsAlive(head)) return 1f;
        Matrix4x4 m = RigPoseMath.CharMatrix(rig, head, working);
        float lowestSkull = m.Translation.Y - 0.105f;
        Vector3 upAxis = new(m.M21, m.M22, m.M23);
        float len = upAxis.Length();
        if (len > 1e-4f)
        {
            Vector3 crown = m.Translation + upAxis * (0.14f / len);
            lowestSkull = MathF.Min(lowestSkull, crown.Y - 0.115f);
        }
        return lowestSkull;
    }
}
