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
/// Stage 4 pure-procedural Jump evaluator:
/// locks takeoff feet in world/treadmill space during Bobbert CMJ / Running Long-Jump triple extension,
/// drives smooth vUp-coupled airborne ascent/apex/descent, and locks both feet on touchdown for eccentric shock absorption!
/// </summary>
public sealed partial class ProceduralAnimationSystem
{
    private sealed class JumpAnimState
    {
        public JumpPhase ActivePhase;
        public bool HasPrevRootPos;
        public Vector3D<double> PrevRootPos;
        public float AppliedFloorShift;

        public bool LockFootL, LockFootR;
        public Vector3D<double> FootLW, FootRW;
        public Vector3 FootLChar, FootRChar;
        public Vector3 KneePoleLChar, KneePoleRChar;
        public Vector3 HandLChar, HandRChar;
        public Vector3 ElbowPoleLChar, ElbowPoleRChar;

        public void Clear()
        {
            ActivePhase = JumpPhase.None;
            HasPrevRootPos = false;
            LockFootL = LockFootR = false;
        }
    }

    private readonly RigMap<JumpAnimState> _jumpStates = new();

    private static bool IsJumpPoseActive(in CombatMovementComponent mv) =>
        mv.JumpPhase != JumpPhase.None
        && mv.TicTacTimer <= 0f
        && mv.HailMaryTimer <= 0f
        && mv.Maneuver == Maneuver.None
        && mv.PostureTransition == PostureTransition.None
        && mv.LocoAction == LocomotionAction.None
        && mv.Handstand == HandstandPhase.None
        && mv.Mode is not (MovementMode.Vault or MovementMode.PoleSwing or MovementMode.WallRun or MovementMode.Climb or MovementMode.LedgeHang or MovementMode.LedgeClimb or MovementMode.Scramble or MovementMode.Swim or MovementMode.Crawl);

    private void ApplyJump(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<CombatMovementComponent>()) return;
        ref readonly var mv = ref rig.Get<CombatMovementComponent>();
        if (!IsJumpPoseActive(in mv))
        {
            if (_jumpStates.TryGetValue(rig, out var old)) old.Clear();
            return;
        }

        var bones = ev.Bones;
        var working = ev.WorkingBones;
        var rootBone = _grounding.RootBone(rig);
        if (rootBone == Entity.Null || !bones.TryGetValue("hips", out var hips) || !bones.TryGetValue("chest", out var chest))
            return;

        if (!_jumpStates.TryGetValue(rig, out var st))
            _jumpStates[rig] = st = new JumpAnimState();
        if (st.ActivePhase != mv.JumpPhase)
        {
            if (mv.JumpPhase is JumpPhase.Takeoff or JumpPhase.Landing)
                st.LockFootL = st.LockFootR = false;
            st.ActivePhase = mv.JumpPhase;
        }

        var m = GetRigBodyMetrics(rig, bones, ev.RestPose);
        float dt = MathF.Max(0.001f, ev.DeltaTime);
        Vector3 upAxis = rig.Has<TransformComponent>() ? Vector3.Normalize(Vector3.Transform(Vector3.UnitY, WorldRotation(rig))) : Vector3.UnitY;
        float vUp = Vector3.Dot(mv.Velocity, upAxis);
        float hSpd = (mv.Velocity - upAxis * vUp).Length();

        ProceduralMotionConfigComponent? cfg = rig.Has<ProceduralMotionConfigComponent>()
            ? rig.Get<ProceduralMotionConfigComponent>() : null;

        var sample = ParametricJumpModel.Evaluate(new ParametricJumpInput
        {
            Phase = mv.JumpPhase,
            PhaseTime = mv.JumpPhaseTime,
            TakeoffDuration = mv.JumpTakeoffDuration > 0.02f ? mv.JumpTakeoffDuration : 0.11f,
            VerticalVelocity = vUp,
            HorizontalSpeed = hSpd,
            TakeoffSpeed = mv.JumpTakeoffSpeed,
            ImpactSpeed = mv.JumpImpactSpeed,
            Mirror = mv.JumpMirror < 0f ? -1f : 1f,
            Config = cfg,
            RestFootY = m.FootY,
            RestHipX = m.HipX,
            RestHipY = m.HipY,
            LegLength = m.LegLength,
            ShoulderHalfWidth = m.ShoulderHalfWidth,
        });
        if (!sample.Active || sample.BlendWeight <= 1e-4f) return;

        float w = Math.Clamp(sample.BlendWeight, 0f, 1f);

        // Capture live foot positions BEFORE shifting pelvis so Takeoff locks onto the exact real foot spots!
        Vector3 preFootL = bones.TryGetValue("foot.L", out var preFtL) ? RigPoseMath.CharPosition(rig, preFtL, working) : sample.LeftFootChar;
        Vector3 preFootR = bones.TryGetValue("foot.R", out var preFtR) ? RigPoseMath.CharPosition(rig, preFtR, working) : sample.RightFootChar;

        // 1. Orient trunk & shift pelvis
        Vector3 hipAt = RigPoseMath.CharPosition(rig, hips, working);
        Vector3 along = RigPoseMath.CharPosition(rig, chest, working) - hipAt;
        float curPitch = MathF.Atan2(along.Z, along.Y);
        Quaternion rotDelta = ComposeCharEuler((sample.TrunkPitchRad - curPitch) * w, sample.TrunkYawRad * w, sample.TrunkRollRad * w);
        RigPoseMath.TransformRoot(rig, rootBone, working, rotDelta, hipAt, (sample.HipPosChar - hipAt) * w);

        if (bones.TryGetValue("spine", out var spine))
            RigPoseMath.RotateBoneInCharSpace(rig, spine, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, sample.SpinePitchRad * w));
        RigPoseMath.RotateBoneInCharSpace(rig, chest, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, sample.ChestPitchRad * w));
        if (bones.TryGetValue("neck", out var neck))
            RigPoseMath.RotateBoneInCharSpace(rig, neck, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, sample.NeckPitchRad * w));

        // 2. World-space / treadmill-synced ground-contact locking for Takeoff triple-extension & Landing shock absorption!
        Matrix4X4<double> rootWorld = SkeletonHierarchy.ComputeWorldMatrix(rig);
        Vector3D<double> rootPos = SkeletonHierarchy.IsFinite(rootWorld) ? rootWorld.GetTranslation() : Vector3D<double>.Zero;
        Quaternion rootRot = WorldRotation(rig);
        Quaternion invRootRot = Quaternion.Inverse(rootRot);
        Vector3D<double> ToWorld(Vector3 c) => rootPos + Vector3.Transform(c, rootRot).ToDouble();
        Vector3 ToChar(Vector3D<double> wp) => Vector3.Transform((wp - rootPos).ToFloat(), invRootRot);

        Vector3D<double> actualDelta = st.HasPrevRootPos ? (rootPos - st.PrevRootPos) : Vector3D<double>.Zero;
        st.PrevRootPos = rootPos;
        st.HasPrevRootPos = true;
        Vector3 horizVel = mv.Velocity - upAxis * vUp;
        bool onTreadmill = actualDelta.LengthSquared < 1e-8 && horizVel.LengthSquared() > 1e-4f;
        Vector3D<double> drift = onTreadmill ? -(horizVel * dt).ToDouble() : Vector3D<double>.Zero;

        JumpPhase jumpPhase = mv.JumpPhase;
        Vector3 ResolveFoot(Vector3 desired, Vector3 prePos, Vector3 hipSocket, bool shouldLock, ref bool isLocked, ref Vector3D<double> anchorW)
        {
            if (!shouldLock)
            {
                isLocked = false;
                anchorW = ToWorld(desired);
                return desired;
            }
            if (!isLocked)
            {
                Vector3 cap = float.IsFinite(prePos.X) && MathF.Abs(prePos.Z) < 0.70f && jumpPhase == JumpPhase.Takeoff
                    ? new Vector3(prePos.X, m.FootY, prePos.Z) : desired;
                anchorW = SnapToFloor(ToWorld(cap), upAxis, m.FootY, out _);
                isLocked = true;
            }
            else if (onTreadmill)
            {
                anchorW += drift;
            }
            Vector3 clamped = ClampFloorReach(ToChar(anchorW), hipSocket, m.FootY, m.LegLength * 1.03f);
            anchorW = ToWorld(clamped);
            return clamped;
        }

        Vector3 hpL = bones.TryGetValue("thigh.L", out var thL) ? RigPoseMath.CharPosition(rig, thL, working) : sample.HipPosChar;
        Vector3 hpR = bones.TryGetValue("thigh.R", out var thR) ? RigPoseMath.CharPosition(rig, thR, working) : sample.HipPosChar;
        st.FootLChar = ResolveFoot(sample.LeftFootChar, preFootL, hpL, sample.LeftFootLocked, ref st.LockFootL, ref st.FootLW);
        st.FootRChar = ResolveFoot(sample.RightFootChar, preFootR, hpR, sample.RightFootLocked, ref st.LockFootR, ref st.FootRW);
        st.KneePoleLChar = sample.LeftKneePoleChar;
        st.KneePoleRChar = sample.RightKneePoleChar;
        st.HandLChar = sample.LeftHandChar;
        st.HandRChar = sample.RightHandChar;
        st.ElbowPoleLChar = sample.LeftElbowPoleChar;
        st.ElbowPoleRChar = sample.RightElbowPoleChar;

        // 3. Solve legs (with plantarflexion toe-off / dorsiflexion landing ankles) & arms!
        if (bones.TryGetValue("thigh.L", out var lt) && bones.TryGetValue("shin.L", out var ls) && bones.TryGetValue("foot.L", out var lf))
        {
            RigPoseMath.SolveTwoBoneInCharSpace(rig, lt, ls, lf, working, st.FootLChar, st.KneePoleLChar, w);
            RigPoseMath.RotateBoneInCharSpace(rig, lf, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, sample.LeftAnklePitchRad * w));
        }
        if (bones.TryGetValue("thigh.R", out var rt) && bones.TryGetValue("shin.R", out var rs) && bones.TryGetValue("foot.R", out var rf))
        {
            RigPoseMath.SolveTwoBoneInCharSpace(rig, rt, rs, rf, working, st.FootRChar, st.KneePoleRChar, w);
            RigPoseMath.RotateBoneInCharSpace(rig, rf, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, sample.RightAnklePitchRad * w));
        }
        if (bones.TryGetValue("upper_arm.L", out var lua) && bones.TryGetValue("forearm.L", out var lfa) && bones.TryGetValue("hand.L", out var lha))
            RigPoseMath.SolveTwoBoneInCharSpace(rig, lua, lfa, lha, working, st.HandLChar, st.ElbowPoleLChar, w);
        if (bones.TryGetValue("upper_arm.R", out var rua) && bones.TryGetValue("forearm.R", out var rfa) && bones.TryGetValue("hand.R", out var rha))
            RigPoseMath.SolveTwoBoneInCharSpace(rig, rua, rfa, rha, working, st.HandRChar, st.ElbowPoleRChar, w);

        // Anti-clipping on grounded Takeoff / Landing only (NEVER pull airborne jumps down!)
        st.AppliedFloorShift = 0f;
        if (!sample.Airborne)
        {
            float lowest = _grounding.LowestBodyPoint(rig, working);
            if (float.IsFinite(lowest) && lowest < 0.008f)
            {
                float lift = (0.008f - lowest) * w;
                RigPoseMath.TransformRoot(rig, rootBone, working, Quaternion.Identity, Vector3.Zero, Vector3.UnitY * lift);
                st.AppliedFloorShift = lift;
            }
        }

        // 4. Live CoM & ground-reaction telemetry for Procedural Editor overlay!
        var snap = DebugSnapshots.TryGetValue(rig, out var cur) ? cur : default;
        snap.ComChar = _grounding.CenterOfMass(rig, working);
        snap.Rolling = false;
        snap.Handstanding = false;
        snap.HandsPlanted = false;
        snap.HandGroundLocked = false;
        snap.FootPushOffLocked = st.LockFootL || st.LockFootR;
        snap.LeftFootPinned = st.LockFootL;
        snap.RightFootPinned = st.LockFootR;
        snap.LeftFootTargetWorld = st.FootLW;
        snap.RightFootTargetWorld = st.FootRW;
        snap.LeftHandTargetWorld = ToWorld(st.HandLChar);
        snap.RightHandTargetWorld = ToWorld(st.HandRChar);
        DebugSnapshots[rig] = snap;
    }

    private bool PlaceJumpIkTargets(Entity rig, ref FabrikChainSourceComponent source, Vector3D<double> rootPos, Quaternion rootRot)
    {
        if (!rig.Has<CombatMovementComponent>() || !IsJumpPoseActive(in rig.Get<CombatMovementComponent>()))
            return false;
        if (!_jumpStates.TryGetValue(rig, out var st) || st.ActivePhase == JumpPhase.None)
            return false;

        Vector3 shift = new(0f, st.AppliedFloorShift, 0f);
        Vector3D<double> ToWorld(Vector3 c) => rootPos + Vector3.Transform(c, rootRot).ToDouble();

        SetChainTarget(ref source, "foot.L", st.FootLW, hasPole: true, ToWorld(st.FootLChar + st.KneePoleLChar * 0.45f + shift), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "foot.R", st.FootRW, hasPole: true, ToWorld(st.FootRChar + st.KneePoleRChar * 0.45f + shift), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "hand.L", ToWorld(st.HandLChar + shift), hasPole: true, ToWorld(st.HandLChar + st.ElbowPoleLChar * 0.45f + shift), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "hand.R", ToWorld(st.HandRChar + shift), hasPole: true, ToWorld(st.HandRChar + st.ElbowPoleRChar * 0.45f + shift), hasRot: false, Quaternion.Identity, claimed: false);
        return true;
    }
}
