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
/// Stage 5A pure-procedural Parkour evaluator:
/// drives contextual Vaults (<see cref="ParametricVaultModel"/>: Safety, Speed, Kong, Lazy, Dash) with world/treadmill-pinned
/// obstacle hands, plus Horizontal Wall-Run (with trailing wall-side hand), Vertical Wall Scramble, and Tic-Tac Wall Kick-Off
/// (<see cref="ParametricWallParkourModel"/>)!
/// </summary>
public sealed partial class ProceduralAnimationSystem
{
    private sealed class ParkourAnimState
    {
        public bool Active;
        public bool IsVault;
        public Vector3D<double> FootLW, FootRW;
        public Vector3D<double> HandLW, HandRW;
        public Vector3 FootLChar, FootRChar;
        public Vector3 KneePoleLChar, KneePoleRChar;
        public Vector3 HandLChar, HandRChar;
        public Vector3 ElbowPoleLChar, ElbowPoleRChar;
        public bool FootLockedL, FootLockedR;
        public bool HandLockedL, HandLockedR;

        public void Clear()
        {
            Active = false;
            IsVault = false;
            FootLockedL = FootLockedR = HandLockedL = HandLockedR = false;
        }
    }

    private readonly RigMap<ParkourAnimState> _parkourStates = new();

    private static bool IsParkourVaultActive(in CombatMovementComponent mv) =>
        mv.Mode == MovementMode.Vault && mv.VaultKind != VaultKind.None;

    private static bool IsParkourWallActive(in CombatMovementComponent mv) =>
        mv.TicTacTimer > 0f || mv.Mode == MovementMode.WallRun || (mv.HailMaryTimer > 0f && !mv.Grounded && mv.Mode == MovementMode.Airborne);

    private static bool IsParkourPoleActive(in CombatMovementComponent mv) =>
        mv.Mode == MovementMode.PoleSwing && mv.PoleKind != PoleActionKind.None;

    private static bool IsParkourTrussOrFlailActive(Entity rig, in CombatMovementComponent mv, out TrussAnimMode mode)
    {
        mode = TrussAnimMode.None;
        if (mv.Mode != MovementMode.Scramble || !rig.Has<ScrambleStateComponent>()) return false;
        ref readonly var sc = ref rig.Get<ScrambleStateComponent>();
        if (sc.SlipState is ClimbSlipState.SingleLimbSlip or ClimbSlipState.FlailToCatch)
        {
            mode = TrussAnimMode.SlipFlailToCatch;
            return true;
        }
        if (sc.Posture == TrussPosture.TrussInteriorCrawl)
        {
            mode = TrussAnimMode.TrussInteriorCrawl;
            return true;
        }
        if (sc.Posture == TrussPosture.UnderBeamSloth)
        {
            mode = TrussAnimMode.UnderBeamSloth;
            return true;
        }
        Vector2 horizForce = new(sc.ExternalForceChar.X, sc.ExternalForceChar.Z);
        if (sc.LoadRatio > 0.65f || horizForce.Length() > 0.42f)
        {
            mode = TrussAnimMode.ExternalForceCling;
            return true;
        }
        return false;
    }

    private static bool IsParkourClamberOrClimbActive(in CombatMovementComponent mv) =>
        mv.Mode is MovementMode.LedgeHang or MovementMode.LedgeClimb or MovementMode.Climb or MovementMode.Scramble;

    private static bool IsStage5AParkourActive(in CombatMovementComponent mv) =>
        IsParkourVaultActive(in mv) || IsParkourPoleActive(in mv) || IsParkourWallActive(in mv);

    private bool IsAnyParkourActive(Entity rig, in CombatMovementComponent mv) =>
        IsStage5AParkourActive(in mv) || IsParkourClamberOrClimbActive(in mv) || IsParkourTrussOrFlailActive(rig, in mv, out _);

    private void ApplyParkour(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<CombatMovementComponent>()) return;
        ref readonly var mv = ref rig.Get<CombatMovementComponent>();
        if (!IsAnyParkourActive(rig, in mv))
        {
            if (_parkourStates.TryGetValue(rig, out var old)) old.Clear();
            return;
        }

        var bones = ev.Bones;
        var working = ev.WorkingBones;
        var rootBone = _grounding.RootBone(rig);
        if (rootBone == Entity.Null || !bones.TryGetValue("hips", out var hips) || !bones.TryGetValue("chest", out var chest))
            return;

        if (!_parkourStates.TryGetValue(rig, out var st))
            _parkourStates[rig] = st = new ParkourAnimState();

        var m = GetRigBodyMetrics(rig, bones, ev.RestPose);
        Matrix4X4<double> rootWorld = SkeletonHierarchy.ComputeWorldMatrix(rig);
        Vector3D<double> rootPos = SkeletonHierarchy.IsFinite(rootWorld) ? rootWorld.GetTranslation() : Vector3D<double>.Zero;
        Quaternion rootRot = WorldRotation(rig);
        Quaternion invRootRot = Quaternion.Inverse(rootRot);
        Vector3D<double> ToWorld(Vector3 c) => rootPos + Vector3.Transform(c, rootRot).ToDouble();
        Vector3 ToChar(Vector3D<double> wp) => Vector3.Transform((wp - rootPos).ToFloat(), invRootRot);

        if (IsParkourTrussOrFlailActive(rig, in mv, out var trussMode))
        {
            ref readonly var sc = ref rig.Get<ScrambleStateComponent>();
            float trPhase = trussMode == TrussAnimMode.SlipFlailToCatch
                ? Math.Clamp(sc.SlipStateTimer / 0.50f, 0f, 1f)
                : ((mv.ClimbTravel.X + mv.ClimbTravel.Y) / 0.95f) % 1f;
            Vector3 flailTargetChar = sc.FlailReachTargetWorld.LengthSquared > 1e-4 ? ToChar(sc.FlailReachTargetWorld) : Vector3.Zero;

            var ts = ParametricTrussAndFlailModel.Evaluate(new ParametricTrussFlailInput
            {
                Mode = trussMode,
                Phase = trPhase,
                ExternalForceG = sc.ExternalForceChar,
                LoadRatio = sc.LoadRatio,
                Time = _elapsedTime,
                FlailTargetChar = flailTargetChar,
                RestFootY = m.FootY,
                RestHipX = m.HipX,
                RestHipY = m.HipY,
                ShoulderHalfWidth = m.ShoulderHalfWidth,
            });
            if (!ts.Active) return;

            float tw = Math.Clamp(ts.BlendWeight, 0f, 1f);
            Vector3 tHipAt = RigPoseMath.CharPosition(rig, hips, working);
            Vector3 tAlong = RigPoseMath.CharPosition(rig, chest, working) - tHipAt;
            float tCurPitch = MathF.Atan2(tAlong.Z, tAlong.Y);
            Quaternion tRotDelta = ComposeCharEuler((ts.TrunkPitchRad - tCurPitch) * tw, ts.TrunkYawRad * tw, ts.TrunkRollRad * tw);
            RigPoseMath.TransformRoot(rig, rootBone, working, tRotDelta, tHipAt, (ts.HipPosChar - tHipAt) * tw);

            if (bones.TryGetValue("spine", out var tspine))
                RigPoseMath.RotateBoneInCharSpace(rig, tspine, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, ts.SpinePitchRad * tw));
            RigPoseMath.RotateBoneInCharSpace(rig, chest, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, ts.ChestPitchRad * tw));
            if (bones.TryGetValue("neck", out var tneck))
                RigPoseMath.RotateBoneInCharSpace(rig, tneck, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, ts.NeckPitchRad * tw));

            st.Active = true;
            st.IsVault = false;
            st.FootLChar = ts.LeftFootChar;
            st.FootRChar = ts.RightFootChar;
            st.KneePoleLChar = ts.LeftKneePoleChar;
            st.KneePoleRChar = ts.RightKneePoleChar;
            st.HandLChar = ts.LeftHandChar;
            st.HandRChar = ts.RightHandChar;
            st.ElbowPoleLChar = ts.LeftElbowPoleChar;
            st.ElbowPoleRChar = ts.RightElbowPoleChar;
            st.FootLW = ToWorld(st.FootLChar);
            st.FootRW = ToWorld(st.FootRChar);
            st.HandLW = ToWorld(st.HandLChar);
            st.HandRW = ToWorld(st.HandRChar);
            st.FootLockedL = ts.LeftFootLocked;
            st.FootLockedR = ts.RightFootLocked;
            st.HandLockedL = ts.LeftHandLocked;
            st.HandLockedR = ts.RightHandLocked;

            if (ts.UseExplicitElbowsAndKnees)
            {
                // Reuse unified explicit 2-segment alignment so elbows & knees land directly on truss chords!
                ApplyRightingLimb(rig, bones, working, "thigh.L", "shin.L", "foot.L", ts.LeftKneeChar, ts.LeftFootChar, ts.LeftKneePoleChar, explicitMidAndEnd: true, tw);
                ApplyRightingLimb(rig, bones, working, "thigh.R", "shin.R", "foot.R", ts.RightKneeChar, ts.RightFootChar, ts.RightKneePoleChar, explicitMidAndEnd: true, tw);
                ApplyRightingLimb(rig, bones, working, "upper_arm.L", "forearm.L", "hand.L", ts.LeftElbowChar, ts.LeftHandChar, ts.LeftElbowPoleChar, explicitMidAndEnd: true, tw);
                ApplyRightingLimb(rig, bones, working, "upper_arm.R", "forearm.R", "hand.R", ts.RightElbowChar, ts.RightHandChar, ts.RightElbowPoleChar, explicitMidAndEnd: true, tw);
            }
            else
            {
                SolveParkourLimbs(rig, bones, working, st, 0f, 0f, tw);
            }
            WriteParkourDebugSnapshot(rig, working, st);
            return;
        }

        if (IsParkourClamberOrClimbActive(in mv))
        {
            var clamberMode = mv.Mode switch
            {
                MovementMode.LedgeHang => ClamberAnimMode.LedgeHang,
                MovementMode.LedgeClimb => ClamberAnimMode.LedgeClimb,
                _ => ClamberAnimMode.ExteriorClimb,
            };

            bool hasLive = false, hasHL = false, hasHR = false, hasFL = false, hasFR = false;
            Vector3 liveHL = default, liveHR = default, liveFL = default, liveFR = default;
            if (mv.Mode == MovementMode.Scramble && rig.Has<ScrambleStateComponent>())
            {
                ref readonly var sc = ref rig.Get<ScrambleStateComponent>();
                hasLive = true;
                Vector3 InterpHold(in ScrambleHold h)
                {
                    if (!h.Valid) return default;
                    float sp = Math.Clamp(h.StepProgress, 0f, 1f);
                    float ss = sp * sp * (3f - 2f * sp);
                    Vector3D<double> wpt = h.PrevWorldPoint + (h.WorldPoint - h.PrevWorldPoint) * ss;
                    // Outward arc off the wall while a limb is stepping so hands/feet never scrape through geometry!
                    wpt += (h.Normal * (MathF.Sin(sp * MathF.PI) * 0.14f)).ToDouble();
                    return ToChar(wpt);
                }
                hasHL = sc.HandL.Valid; liveHL = InterpHold(in sc.HandL);
                hasHR = sc.HandR.Valid; liveHR = InterpHold(in sc.HandR);
                hasFL = sc.FootL.Valid; liveFL = InterpHold(in sc.FootL);
                hasFR = sc.FootR.Valid; liveFR = InterpHold(in sc.FootR);
            }

            float prog = clamberMode switch
            {
                ClamberAnimMode.LedgeClimb => mv.ClimbProgress,
                ClamberAnimMode.LedgeHang => mv.LedgeTravel,
                _ => ((mv.ClimbTravel.X + mv.ClimbTravel.Y) / 0.85f) % 1f,
            };

            var cs = ParametricClamberAndClimbModel.Evaluate(new ParametricClamberInput
            {
                Mode = clamberMode,
                Progress = prog,
                LedgeHeight = mv.LedgeHeight > 0.5f ? mv.LedgeHeight : mv.HangHeight,
                WallDistance = mv.LedgeDistance > 0.15f ? mv.LedgeDistance : mv.ClimbDistance,
                HasLiveLipLocal = clamberMode == ClamberAnimMode.LedgeClimb && mv.LedgeHeight > 0.35f,
                LiveLipLocalY = mv.LedgeHeight - mv.ClimbRise,
                LiveLipLocalZ = mv.LedgeDistance - mv.ClimbForward,
                Tilt = mv.Tilt,
                ShimmySpeed = mv.ShimmyVelocity,
                HasLiveHolds = hasLive,
                HasHandL = hasHL, HasHandR = hasHR, HasFootL = hasFL, HasFootR = hasFR,
                LiveHandLChar = liveHL, LiveHandRChar = liveHR, LiveFootLChar = liveFL, LiveFootRChar = liveFR,
                RestFootY = m.FootY,
                RestHipX = m.HipX,
                RestHipY = m.HipY,
                ShoulderHalfWidth = m.ShoulderHalfWidth,
            });
            if (!cs.Active) return;

            float cw = Math.Clamp(cs.BlendWeight, 0f, 1f);
            Vector3 cHipAt = RigPoseMath.CharPosition(rig, hips, working);
            Vector3 cAlong = RigPoseMath.CharPosition(rig, chest, working) - cHipAt;
            float cCurPitch = MathF.Atan2(cAlong.Z, cAlong.Y);
            Quaternion cRotDelta = ComposeCharEuler((cs.TrunkPitchRad - cCurPitch) * cw, cs.TrunkYawRad * cw, cs.TrunkRollRad * cw);
            RigPoseMath.TransformRoot(rig, rootBone, working, cRotDelta, cHipAt, (cs.HipPosChar - cHipAt) * cw);

            if (bones.TryGetValue("spine", out var cspine))
                RigPoseMath.RotateBoneInCharSpace(rig, cspine, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, cs.SpinePitchRad * cw));
            RigPoseMath.RotateBoneInCharSpace(rig, chest, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, cs.ChestPitchRad * cw));
            // Split head/neck level gaze & counter-roll so head stays steady tracking the roof lip during asymmetric mantle!
            float cHeadRoll = -cs.TrunkRollRad * 0.75f * cw;
            if (bones.TryGetValue("neck", out var cneck))
                RigPoseMath.RotateBoneInCharSpace(rig, cneck, working, ComposeCharEuler(cs.NeckPitchRad * 0.45f * cw, -cs.TrunkYawRad * 0.45f * cw, cHeadRoll * 0.45f));
            if (bones.TryGetValue("head", out var chead))
                RigPoseMath.RotateBoneInCharSpace(rig, chead, working, ComposeCharEuler(cs.NeckPitchRad * 0.55f * cw, -cs.TrunkYawRad * 0.30f * cw, cHeadRoll * 0.55f));

            st.Active = true;
            st.IsVault = false;
            st.FootLChar = cs.LeftFootChar;
            st.FootRChar = cs.RightFootChar;
            st.KneePoleLChar = cs.LeftKneePoleChar;
            st.KneePoleRChar = cs.RightKneePoleChar;
            st.HandLChar = cs.LeftHandChar;
            st.HandRChar = cs.RightHandChar;
            st.ElbowPoleLChar = cs.LeftElbowPoleChar;
            st.ElbowPoleRChar = cs.RightElbowPoleChar;
            st.FootLW = ToWorld(st.FootLChar);
            st.FootRW = ToWorld(st.FootRChar);
            st.HandLW = ToWorld(st.HandLChar);
            st.HandRW = ToWorld(st.HandRChar);
            st.FootLockedL = cs.LeftFootLocked;
            st.FootLockedR = cs.RightFootLocked;
            st.HandLockedL = cs.LeftHandLocked;
            st.HandLockedR = cs.RightHandLocked;

            SolveParkourLimbs(rig, bones, working, st, 0f, 0f, cw);
            if (clamberMode == ClamberAnimMode.LedgeClimb)
            {
                if (bones.TryGetValue("foot.L", out var mfl))
                    AlignFootToCharGroundPitch(rig, mfl, working, ev.RestPose, cs.LeftFootLocked ? 0f : 18f * (MathF.PI / 180f), cw);
                if (bones.TryGetValue("foot.R", out var mfr))
                    AlignFootToCharGroundPitch(rig, mfr, working, ev.RestPose, cs.RightFootLocked ? 0f : 32f * (MathF.PI / 180f), cw);
            }
            ApplyProceduralHandCurl(rig, bones, working, 0.55f);
            WriteParkourDebugSnapshot(rig, working, st);
            return;
        }

        if (IsParkourPoleActive(in mv))
        {
            var ps = ParametricPoleSwingModel.Evaluate(new ParametricPoleSwingInput
            {
                Kind = mv.PoleKind,
                SwingAngleRad = mv.PoleAngle,
                AngularVelRad = mv.PoleAngularVel,
                PoleSide = mv.PoleSide == 0f ? 1f : mv.PoleSide,
                ClimbTravel = mv.PoleClimbTravel,
                KipPhase = mv.PoleKipPhase,
                RestFootY = m.FootY,
                RestHipX = m.HipX,
                RestHipY = m.HipY,
                ShoulderHalfWidth = m.ShoulderHalfWidth,
            });
            if (!ps.Active) return;

            float pw = Math.Clamp(ps.BlendWeight, 0f, 1f);
            Vector3 pHipAt = RigPoseMath.CharPosition(rig, hips, working);
            Vector3 pAlong = RigPoseMath.CharPosition(rig, chest, working) - pHipAt;
            float pCurPitch = MathF.Atan2(pAlong.Z, pAlong.Y);
            Quaternion pRotDelta = ComposeCharEuler((ps.TrunkPitchRad - pCurPitch) * pw, ps.TrunkYawRad * pw, ps.TrunkRollRad * pw);
            RigPoseMath.TransformRoot(rig, rootBone, working, pRotDelta, pHipAt, (ps.HipPosChar - pHipAt) * pw);

            if (bones.TryGetValue("spine", out var pspine))
                RigPoseMath.RotateBoneInCharSpace(rig, pspine, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, ps.SpinePitchRad * pw));
            RigPoseMath.RotateBoneInCharSpace(rig, chest, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, ps.ChestPitchRad * pw));
            if (bones.TryGetValue("neck", out var pneck))
                RigPoseMath.RotateBoneInCharSpace(rig, pneck, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, ps.NeckPitchRad * pw));

            st.Active = true;
            st.IsVault = false;
            st.FootLChar = ps.LeftFootChar;
            st.FootRChar = ps.RightFootChar;
            st.KneePoleLChar = ps.LeftKneePoleChar;
            st.KneePoleRChar = ps.RightKneePoleChar;
            st.HandLChar = ps.LeftHandChar;
            st.HandRChar = ps.RightHandChar;
            st.ElbowPoleLChar = ps.LeftElbowPoleChar;
            st.ElbowPoleRChar = ps.RightElbowPoleChar;
            st.FootLW = ToWorld(st.FootLChar);
            st.FootRW = ToWorld(st.FootRChar);
            st.HandLW = ToWorld(st.HandLChar);
            st.HandRW = ToWorld(st.HandRChar);
            st.FootLockedL = ps.LeftFootLocked;
            st.FootLockedR = ps.RightFootLocked;
            st.HandLockedL = ps.LeftHandLocked;
            st.HandLockedR = ps.RightHandLocked;

            SolveParkourLimbs(rig, bones, working, st, 0f, 0f, pw);
            WriteParkourDebugSnapshot(rig, working, st);
            return;
        }

        if (IsParkourVaultActive(in mv))
        {
            var vs = ParametricVaultModel.Evaluate(new ParametricVaultInput
            {
                Kind = mv.VaultKind,
                Phase = mv.VaultPhase,
                ObstacleHeight = mv.VaultObstacleHeight,
                ObstacleDepth = mv.VaultObstacleDepth,
                EntrySpeed = mv.VaultEntrySpeed,
                Mirror = mv.VaultMirror,
                RestFootY = m.FootY,
                RestHipX = m.HipX,
                RestHipY = m.HipY,
                ShoulderHalfWidth = m.ShoulderHalfWidth,
            });
            if (!vs.Active) return;

            float w = Math.Clamp(vs.BlendWeight, 0f, 1f);
            Vector3 hipAt = RigPoseMath.CharPosition(rig, hips, working);
            Vector3 along = RigPoseMath.CharPosition(rig, chest, working) - hipAt;
            float curPitch = MathF.Atan2(along.Z, along.Y);
            Quaternion rotDelta = ComposeCharEuler((vs.TrunkPitchRad - curPitch) * w, vs.TrunkYawRad * w, vs.TrunkRollRad * w);
            RigPoseMath.TransformRoot(rig, rootBone, working, rotDelta, hipAt, (vs.HipPosChar - hipAt) * w);

            if (bones.TryGetValue("spine", out var spine))
                RigPoseMath.RotateBoneInCharSpace(rig, spine, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, vs.SpinePitchRad * w));
            RigPoseMath.RotateBoneInCharSpace(rig, chest, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, vs.ChestPitchRad * w));
            if (bones.TryGetValue("neck", out var neck))
                RigPoseMath.RotateBoneInCharSpace(rig, neck, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, vs.NeckPitchRad * w));

            // If we have a real world obstacle hand anchor (live gameplay), blend locked hands right onto the real obstacle surface height & Z!
            Vector3 handL = vs.LeftHandChar;
            Vector3 handR = vs.RightHandChar;
            if (mv.VaultAnchorWorld.LengthSquared > 1e-4)
            {
                Vector3 anchorChar = ToChar(mv.VaultAnchorWorld);
                if (vs.LeftHandLocked && MathF.Abs(anchorChar.Z) < 1.15f && MathF.Abs(anchorChar.Y - vs.LeftHandChar.Y) < 0.45f)
                    handL = new Vector3(handL.X, anchorChar.Y + 0.025f, float.Lerp(handL.Z, anchorChar.Z, 0.72f));
                if (vs.RightHandLocked && MathF.Abs(anchorChar.Z) < 1.15f && MathF.Abs(anchorChar.Y - vs.RightHandChar.Y) < 0.45f)
                    handR = new Vector3(handR.X, anchorChar.Y + 0.025f, float.Lerp(handR.Z, anchorChar.Z, 0.72f));
            }

            st.Active = true;
            st.IsVault = true;
            st.FootLChar = vs.LeftFootChar;
            st.FootRChar = vs.RightFootChar;
            st.KneePoleLChar = vs.LeftKneePoleChar;
            st.KneePoleRChar = vs.RightKneePoleChar;
            st.HandLChar = handL;
            st.HandRChar = handR;
            st.ElbowPoleLChar = vs.LeftElbowPoleChar;
            st.ElbowPoleRChar = vs.RightElbowPoleChar;
            st.FootLW = ToWorld(st.FootLChar);
            st.FootRW = ToWorld(st.FootRChar);
            st.HandLW = ToWorld(st.HandLChar);
            st.HandRW = ToWorld(st.HandRChar);
            st.FootLockedL = vs.LeftFootOnObstacle;
            st.FootLockedR = vs.RightFootOnObstacle;
            st.HandLockedL = vs.LeftHandLocked;
            st.HandLockedR = vs.RightHandLocked;

            SolveParkourLimbs(rig, bones, working, st, 0f, 0f, w);
            WriteParkourDebugSnapshot(rig, working, st);
            return;
        }

        // Wall-Parkour (Horizontal Wall-Run w/ trailing hand, Vertical Wall Scramble, or Tic-Tac Kick-Off!)
        ProceduralMotionConfigComponent? cfg = rig.Has<ProceduralMotionConfigComponent>()
            ? rig.Get<ProceduralMotionConfigComponent>() : null;

        WallParkourKind wallKind;
        float wallPhase;
        if (mv.HailMaryTimer > 0f && !mv.Grounded && mv.Mode == MovementMode.Airborne)
        {
            // Hail Mary Wall-Fling Reach: both arms stretched desperately HIGH overhead probing for a ledge along the wall face!
            wallKind = WallParkourKind.VerticalScramble;
            wallPhase = 0.25f;
        }
        else if (mv.TicTacTimer > 0f)
        {
            wallKind = WallParkourKind.TicTacKick;
            float dur = MathF.Max(0.06f, mv.TicTacDuration);
            wallPhase = Math.Clamp(1f - mv.TicTacTimer / dur, 0f, 1f);
        }
        else if (mv.WallIsFront)
        {
            wallKind = WallParkourKind.VerticalScramble;
            wallPhase = (mv.WallRunTravel / 1.15f) % 1f;
        }
        else
        {
            wallKind = WallParkourKind.HorizontalRun;
            wallPhase = (mv.WallRunTravel / 1.65f) % 1f;
        }

        var ws = ParametricWallParkourModel.Evaluate(new ParametricWallParkourInput
        {
            Kind = wallKind,
            Phase = wallPhase,
            WallSide = mv.WallSide == 0f ? 1f : mv.WallSide,
            WallDistance = mv.WallRunDistance > 0.15f ? mv.WallRunDistance : 0.56f,
            WallSpeed = mv.Velocity.Length(),
            WallHold = mv.WallHold > 0f ? mv.WallHold : 1f,
            Config = cfg,
            RestFootY = m.FootY,
            RestHipX = m.HipX,
            RestHipY = m.HipY,
            ShoulderHalfWidth = m.ShoulderHalfWidth,
        });
        if (!ws.Active) return;

        float ww = Math.Clamp(ws.BlendWeight, 0f, 1f);
        Vector3 wHipAt = RigPoseMath.CharPosition(rig, hips, working);
        Vector3 wAlong = RigPoseMath.CharPosition(rig, chest, working) - wHipAt;
        float wCurPitch = MathF.Atan2(wAlong.Z, wAlong.Y);
        Quaternion wRotDelta = ComposeCharEuler((ws.TrunkPitchRad - wCurPitch) * ww, ws.TrunkYawRad * ww, ws.TrunkRollRad * ww);
        RigPoseMath.TransformRoot(rig, rootBone, working, wRotDelta, wHipAt, (ws.HipPosChar - wHipAt) * ww);

        if (bones.TryGetValue("spine", out var wspine))
            RigPoseMath.RotateBoneInCharSpace(rig, wspine, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, ws.SpinePitchRad * ww));
        RigPoseMath.RotateBoneInCharSpace(rig, chest, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, ws.ChestPitchRad * ww));
        if (bones.TryGetValue("neck", out var wneck))
            RigPoseMath.RotateBoneInCharSpace(rig, wneck, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, ws.NeckPitchRad * ww));

        st.Active = true;
        st.IsVault = false;
        st.FootLChar = ws.LeftFootChar;
        st.FootRChar = ws.RightFootChar;
        st.KneePoleLChar = ws.LeftKneePoleChar;
        st.KneePoleRChar = ws.RightKneePoleChar;
        st.HandLChar = ws.LeftHandChar;
        st.HandRChar = ws.RightHandChar;
        st.ElbowPoleLChar = ws.LeftElbowPoleChar;
        st.ElbowPoleRChar = ws.RightElbowPoleChar;
        st.FootLW = ToWorld(st.FootLChar);
        st.FootRW = ToWorld(st.FootRChar);
        st.HandLW = ToWorld(st.HandLChar);
        st.HandRW = ToWorld(st.HandRChar);
        st.FootLockedL = ws.LeftFootOnWall;
        st.FootLockedR = ws.RightFootOnWall;
        st.HandLockedL = ws.LeftHandOnWall;
        st.HandLockedR = ws.RightHandOnWall;

        SolveParkourLimbs(rig, bones, working, st, ws.LeftAnklePitchRad, ws.RightAnklePitchRad, ww);
        WriteParkourDebugSnapshot(rig, working, st);
    }

    private static void SolveParkourLimbs(
        Entity rig,
        Dictionary<string, Entity> bones,
        Dictionary<string, BonePoseSample> working,
        ParkourAnimState st,
        float leftAnklePitchRad,
        float rightAnklePitchRad,
        float w)
    {
        if (bones.TryGetValue("thigh.L", out var lt) && bones.TryGetValue("shin.L", out var ls) && bones.TryGetValue("foot.L", out var lf))
        {
            RigPoseMath.SolveTwoBoneInCharSpace(rig, lt, ls, lf, working, st.FootLChar, st.KneePoleLChar, w);
            if (MathF.Abs(leftAnklePitchRad) > 1e-3f)
                RigPoseMath.RotateBoneInCharSpace(rig, lf, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, leftAnklePitchRad * w));
        }
        if (bones.TryGetValue("thigh.R", out var rt) && bones.TryGetValue("shin.R", out var rs) && bones.TryGetValue("foot.R", out var rf))
        {
            RigPoseMath.SolveTwoBoneInCharSpace(rig, rt, rs, rf, working, st.FootRChar, st.KneePoleRChar, w);
            if (MathF.Abs(rightAnklePitchRad) > 1e-3f)
                RigPoseMath.RotateBoneInCharSpace(rig, rf, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, rightAnklePitchRad * w));
        }
        if (bones.TryGetValue("upper_arm.L", out var lua) && bones.TryGetValue("forearm.L", out var lfa) && bones.TryGetValue("hand.L", out var lha))
            RigPoseMath.SolveTwoBoneInCharSpace(rig, lua, lfa, lha, working, st.HandLChar, st.ElbowPoleLChar, w);
        if (bones.TryGetValue("upper_arm.R", out var rua) && bones.TryGetValue("forearm.R", out var rfa) && bones.TryGetValue("hand.R", out var rha))
            RigPoseMath.SolveTwoBoneInCharSpace(rig, rua, rfa, rha, working, st.HandRChar, st.ElbowPoleRChar, w);
    }

    private void WriteParkourDebugSnapshot(Entity rig, Dictionary<string, BonePoseSample> working, ParkourAnimState st)
    {
        var snap = DebugSnapshots.TryGetValue(rig, out var cur) ? cur : default;
        snap.ComChar = _grounding.CenterOfMass(rig, working);
        snap.Rolling = false;
        snap.Handstanding = false;
        snap.HandsPlanted = st.HandLockedL || st.HandLockedR;
        snap.HandGroundLocked = st.HandLockedL || st.HandLockedR;
        snap.FootPushOffLocked = st.FootLockedL || st.FootLockedR;
        snap.LeftFootPinned = st.FootLockedL;
        snap.RightFootPinned = st.FootLockedR;
        snap.LeftFootTargetWorld = st.FootLW;
        snap.RightFootTargetWorld = st.FootRW;
        snap.LeftHandTargetWorld = st.HandLW;
        snap.RightHandTargetWorld = st.HandRW;
        DebugSnapshots[rig] = snap;
    }

    private bool PlaceParkourIkTargets(Entity rig, ref FabrikChainSourceComponent source, Vector3D<double> rootPos, Quaternion rootRot)
    {
        if (!rig.Has<CombatMovementComponent>() || !IsAnyParkourActive(rig, in rig.Get<CombatMovementComponent>()))
            return false;
        if (!_parkourStates.TryGetValue(rig, out var st) || !st.Active)
            return false;

        Vector3D<double> ToWorld(Vector3 c) => rootPos + Vector3.Transform(c, rootRot).ToDouble();
        // Lock unclaimed head & limbs to our exact two-bone parkour pose during LedgeClimb so FABRIK never fights
        // the mantle torso lean, head gaze, or supporting push-off arms (while preserving any Claimed weapon/grab!).
        bool isLedgeClimb = rig.Get<CombatMovementComponent>().Mode == MovementMode.LedgeClimb;
        if (isLedgeClimb && source.Chains != null)
        {
            for (int i = 0; i < source.Chains.Count; i++)
            {
                var sp = source.Chains[i];
                if (!sp.Claimed && sp.EndEffectorBone is "head" or "hand.L" or "hand.R" or "foot.L" or "foot.R")
                {
                    sp.PoseLock = 1f;
                    source.Chains[i] = sp;
                }
            }
            return true;
        }
        SetChainTarget(ref source, "foot.L", st.FootLW, hasPole: true, ToWorld(st.FootLChar + new Vector3(0f, 0.25f, 0f) + st.KneePoleLChar * 0.55f), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "foot.R", st.FootRW, hasPole: true, ToWorld(st.FootRChar + new Vector3(0f, 0.25f, 0f) + st.KneePoleRChar * 0.55f), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "hand.L", st.HandLW, hasPole: true, ToWorld(st.HandLChar + st.ElbowPoleLChar * 0.45f), hasRot: false, Quaternion.Identity, claimed: false);
        SetChainTarget(ref source, "hand.R", st.HandRW, hasPole: true, ToWorld(st.HandRChar + st.ElbowPoleRChar * 0.45f), hasRot: false, Quaternion.Identity, claimed: false);
        return true;
    }
}
