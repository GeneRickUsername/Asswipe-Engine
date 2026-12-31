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
/// Pure-procedural, zero-keyframe Air Moves &amp; Air/Ground Recovery evaluator:
/// <list type="bullet">
/// <item><b>Directional Aerial Flips</b> (<see cref="Maneuver.AirFlip"/>): Front, Back, Left-Side, and Right-Side flips
/// driven by conservation of angular momentum (Set -&gt; Tight Ball Tuck -&gt; Spot-Ground Open-Out).</item>
/// <item><b>High-Speed Freefall Arch &amp; Pre-Impact Spot</b>: smooth skydiving belly-arch when falling fast at altitude,
/// transitioning cleanly into feet-first pre-impact landing brace as the ground approaches.</item>
/// <item><b>Zero-G / Microgravity Floating</b> (<see cref="MovementMode.Float"/>): NASA-STD-3001 Neutral Body Posture
/// with angular tumble counter-balance and drift-velocity reach.</item>
/// <item><b>Shared Active-Ragdoll Recovery Helper</b> (<see cref="ApplyAirSample"/>): drives zero-keyframe flail,
/// skull/face shielding, directional Ukemi breakfall catch, and pain writhing for <c>FallSystem</c> and <c>FallPoseSystem</c>.</item>
/// </list>
/// </summary>
public sealed partial class ProceduralAnimationSystem
{
    private readonly RigMap<float> _zeroGBlend = new();

    /// <summary>Optional preview ground distance override for Procedural Motion Editor freefall / pre-impact brace previews.</summary>
    public readonly RigMap<float> PreviewAirGroundDist = new();

    /// <summary>Optional preview fall-recovery input for Procedural Motion Editor &amp; visual verification captures.</summary>
    public readonly RigMap<ParametricFallRecoveryInput> PreviewFallRecovery = new();

    /// <summary>Immediately resets Zero-G blend state (e.g. when Procedural Editor switches preview modes).</summary>
    public void ResetAirPreviewBlend(Entity rig) => _zeroGBlend.Remove(rig);

    private bool IsAirMoveActive(Entity rig)
    {
        if (PreviewFallRecovery.ContainsKey(rig)) return true;
        if (!rig.Has<CombatMovementComponent>()) return false;
        ref readonly var mv = ref rig.Get<CombatMovementComponent>();
        if (mv.Maneuver == Maneuver.AirFlip) return true;
        if (mv.Mode == MovementMode.Float) return true;
        if (_zeroGBlend.TryGetValue(rig, out float zg) && zg > 0.05f) return true;
        if (!mv.Grounded && mv.Mode == MovementMode.Airborne && mv.Maneuver == Maneuver.None
            && mv.PostureTransition == PostureTransition.None && mv.LocoAction == LocomotionAction.None)
        {
            Vector3 up = rig.Has<TransformComponent>()
                ? Vector3.Normalize(Vector3.Transform(Vector3.UnitY, WorldRotation(rig)))
                : Vector3.UnitY;
            float fallSpd = -Vector3.Dot(mv.Velocity, up);
            if (fallSpd > 6.5f) return true;
        }
        return false;
    }

    private void ApplyAirMoves(Entity rig, in PoseEvaluationEvent ev)
    {
        var bones = ev.Bones;
        var working = ev.WorkingBones;
        var rootBone = _grounding.RootBone(rig);
        if (rootBone == Entity.Null || !bones.TryGetValue("hips", out _)) return;

        var m = GetRigBodyMetrics(rig, bones, ev.RestPose);
        MeasureLiveLimbLengths(rig, bones, working, m.ArmLength, m.LegLength, out float armLen, out float legLen);

        // 0. Editor / capture preview override for zero-keyframe Fall Recovery (Flail, Head Shield, Ukemi Brace, Pain Writhe)
        if (PreviewFallRecovery.TryGetValue(rig, out var prevRec))
        {
            prevRec.HipY = m.HipY;
            prevRec.HipX = m.HipX;
            prevRec.ShoulderHalfWidth = m.ShoulderHalfWidth;
            prevRec.ArmLength = armLen;
            prevRec.LegLength = legLen;
            var recSample = ParametricAirModel.EvaluateFallRecovery(in prevRec);
            if (recSample.Active)
                ApplyAirSample(rig, rootBone, bones, working, in recSample, recSample.BlendWeight, applyRootRotation: false);
            return;
        }

        if (!rig.Has<CombatMovementComponent>()) return;
        ref readonly var mv = ref rig.Get<CombatMovementComponent>();

        // 1. Directional Aerial Flip (Front Flip, Back Flip, Left/Right Side Flip)
        if (mv.Maneuver == Maneuver.AirFlip)
        {
            var flipSample = ParametricAirModel.EvaluateAirFlip(new ParametricAirFlipInput
            {
                Phase = mv.RollPhase,
                HeadingRad = mv.RollHeading,
                FromRoll = mv.FlipFromRoll ? 1f : 0f,
                HipY = m.HipY,
                HipX = m.HipX,
                ShoulderHalfWidth = m.ShoulderHalfWidth,
                ArmLength = armLen,
                LegLength = legLen,
            });
            ApplyAirSample(rig, rootBone, bones, working, in flipSample, 1f, applyRootRotation: true);
            return;
        }

        // 2. Zero-G / Microgravity Neutral Body Posture (MovementMode.Float)
        float dt = Math.Clamp(ev.DeltaTime, 0.001f, 0.05f);
        float prevZg = _zeroGBlend.TryGetValue(rig, out float zgVal) ? zgVal : 0f;
        float targetZg = mv.Mode == MovementMode.Float ? 1f : 0f;
        float curZg = targetZg > 0.5f
            ? (PreviewAirGroundDist.ContainsKey(rig) ? 0f : prevZg + (1f - prevZg) * (1f - MathF.Exp(-14f * dt)))
            : (prevZg + (0f - prevZg) * (1f - MathF.Exp(-14f * dt)));
        if (curZg < 0.02f) { curZg = 0f; _zeroGBlend.Remove(rig); }
        else _zeroGBlend[rig] = curZg;

        if (curZg > 0.02f && mv.Mode == MovementMode.Float)
        {
            Quaternion rootRot = rig.Has<TransformComponent>() ? WorldRotation(rig) : Quaternion.Identity;
            Quaternion invRot = Quaternion.Inverse(rootRot);
            Vector3 localVel = Vector3.Transform(mv.Velocity, invRot);
            Vector3 localSpin = rig.Has<FloatingComponent>()
                ? Vector3.Transform(rig.Get<FloatingComponent>().Spin, invRot)
                : Vector3.Zero;

            var zgSample = ParametricAirModel.EvaluateZeroG(new ParametricZeroGInput
            {
                Time = _elapsedTime + (rig.Id % 61) * 0.43f,
                LocalVelocity = localVel,
                LocalSpin = localSpin,
                HipY = m.HipY,
                HipX = m.HipX,
                ShoulderHalfWidth = m.ShoulderHalfWidth,
                ArmLength = armLen,
                LegLength = legLen,
            });
            float w = curZg * curZg * (3f - 2f * curZg);
            ApplyAirSample(rig, rootBone, bones, working, in zgSample, w, applyRootRotation: true);
            return;
        }

        // 3. High-Speed Freefall Stable Arch & Ground-Proximity Pre-Impact Brace (on top of Jump descent when falling fast!)
        if (!mv.Grounded && mv.Mode == MovementMode.Airborne && mv.Maneuver == Maneuver.None
            && mv.PostureTransition == PostureTransition.None && mv.LocoAction == LocomotionAction.None
            && mv.Handstand == HandstandPhase.None && mv.TicTacTimer <= 0f && mv.HailMaryTimer <= 0f)
        {
            Quaternion rootRot = rig.Has<TransformComponent>() ? WorldRotation(rig) : Quaternion.Identity;
            Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rootRot));
            float fallSpd = -Vector3.Dot(mv.Velocity, up);
            if (fallSpd > 6.5f)
            {
                float groundDist = float.PositiveInfinity;
                if (PreviewAirGroundDist.TryGetValue(rig, out float overrideDist))
                {
                    groundDist = overrideDist;
                }
                else if (Core.WorldQuery != null && rig.Has<TransformComponent>())
                {
                    var pos = rig.Get<TransformComponent>().Position;
                    if (Core.WorldQuery.RaycastWorld(pos + (up * 0.6f).ToDouble(), -up, 8.0f, out var hit))
                        groundDist = MathF.Max(0f, hit.Distance - 0.6f);
                }

                var ffSample = ParametricAirModel.EvaluateFreefall(new ParametricFreefallInput
                {
                    FallSpeed = fallSpd,
                    GroundDistance = groundDist,
                    Time = _elapsedTime + (rig.Id % 73) * 0.29f,
                    HipY = m.HipY,
                    HipX = m.HipX,
                    ShoulderHalfWidth = m.ShoulderHalfWidth,
                    ArmLength = armLen,
                    LegLength = legLen,
                });
                if (ffSample.Active && ffSample.BlendWeight > 1e-4f)
                    ApplyAirSample(rig, rootBone, bones, working, in ffSample, ffSample.BlendWeight, applyRootRotation: true);
            }
        }
    }

    private static void MeasureLiveLimbLengths(
        Entity rig, Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working,
        float fallbackArm, float fallbackLeg, out float armLen, out float legLen)
    {
        armLen = fallbackArm;
        legLen = fallbackLeg;
        if (bones.TryGetValue("upper_arm.L", out var a0) && bones.TryGetValue("forearm.L", out var a1) && bones.TryGetValue("hand.L", out var a2))
        {
            float al = (RigPoseMath.CharPosition(rig, a1, working) - RigPoseMath.CharPosition(rig, a0, working)).Length()
                     + (RigPoseMath.CharPosition(rig, a2, working) - RigPoseMath.CharPosition(rig, a1, working)).Length();
            if (float.IsFinite(al) && al > 0.25f) armLen = al;
        }
        if (bones.TryGetValue("thigh.L", out var l0) && bones.TryGetValue("shin.L", out var l1) && bones.TryGetValue("foot.L", out var l2))
        {
            float ll = (RigPoseMath.CharPosition(rig, l1, working) - RigPoseMath.CharPosition(rig, l0, working)).Length()
                     + (RigPoseMath.CharPosition(rig, l2, working) - RigPoseMath.CharPosition(rig, l1, working)).Length();
            if (float.IsFinite(ll) && ll > 0.35f) legLen = ll;
        }
    }

    /// <summary>
    /// Applies a <see cref="ParametricAirSample"/> onto <paramref name="working"/> using exact 2-bone IK, geometric ankle
    /// plantarflexion/dorsiflexion, and procedural finger curl. Shared by <see cref="ProceduralAnimationSystem"/>,
    /// <c>FallSystem</c>, and <c>FallPoseSystem</c> so every airborne &amp; fall-recovery move is 100% zero-keyframe.
    /// </summary>
    public static void ApplyAirSample(
        Entity rig, Entity rootBone, Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working,
        in ParametricAirSample sample, float weight, bool applyRootRotation = true)
    {
        float w = Math.Clamp(weight, 0f, 1f);
        if (!sample.Active || w <= 1e-4f || !bones.TryGetValue("hips", out var hips)) return;

        // 1. Apply pelvis rotation & shift around hip CoM pivot (slurped by weight for smooth entry/exit!)
        Vector3 hipBefore = RigPoseMath.CharPosition(rig, hips, working);
        Quaternion rotDelta = applyRootRotation
            ? Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, sample.RootRotation, w))
            : Quaternion.Identity;
        if (applyRootRotation && rootBone != Entity.Null)
        {
            RigPoseMath.TransformRoot(rig, rootBone, working, rotDelta, hipBefore, sample.PelvisOffset * w);
        }

        Vector3 hipNow = RigPoseMath.CharPosition(rig, hips, working);
        Quaternion bodyRot = applyRootRotation ? rotDelta : Quaternion.Identity;

        // Helper: rotate a local Euler delta into the spun body frame so spine/head curl anatomically even at 180° inverted!
        void RotateBodyBone(string boneName, float pitch, float yaw, float roll)
        {
            if (MathF.Abs(pitch) < 1e-4f && MathF.Abs(yaw) < 1e-4f && MathF.Abs(roll) < 1e-4f) return;
            if (!bones.TryGetValue(boneName, out var b)) return;
            Quaternion localQ = ComposeCharEuler(pitch * w, yaw * w, roll * w);
            Quaternion charQ = applyRootRotation
                ? Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Concatenate(Quaternion.Inverse(bodyRot), localQ), bodyRot))
                : localQ;
            RigPoseMath.RotateBoneInCharSpace(rig, b, working, charQ);
        }

        RotateBodyBone("spine", sample.SpinePitchRad, sample.SpineYawRad, sample.SpineRollRad);
        RotateBodyBone("chest", sample.ChestPitchRad, sample.ChestYawRad, sample.ChestRollRad);
        RotateBodyBone("neck", sample.NeckPitchRad, sample.NeckYawRad, sample.NeckRollRad);
        RotateBodyBone("head", sample.HeadPitchRad, sample.HeadYawRad, sample.HeadRollRad);

        // 2. Transform pelvis-local targets & poles into character space using the exact live rotated hip frame
        bool limbsInBody = sample.LimbsInBodyFrame;
        Vector3 ToCharPos(Vector3 p) => limbsInBody ? hipNow + Vector3.Transform(p, bodyRot) : p;
        Vector3 ToCharDir(Vector3 d) => limbsInBody ? Vector3.Normalize(Vector3.Transform(d, bodyRot)) : Vector3.Normalize(d);

        if (sample.DriveArms)
        {
            if (bones.TryGetValue("upper_arm.L", out var lua) && bones.TryGetValue("forearm.L", out var lfa) && bones.TryGetValue("hand.L", out var lha))
                RigPoseMath.SolveTwoBoneInCharSpace(rig, lua, lfa, lha, working, ToCharPos(sample.LeftArm.EndTarget), ToCharDir(sample.LeftArm.PoleDir), w);
            if (bones.TryGetValue("upper_arm.R", out var rua) && bones.TryGetValue("forearm.R", out var rfa) && bones.TryGetValue("hand.R", out var rha))
                RigPoseMath.SolveTwoBoneInCharSpace(rig, rua, rfa, rha, working, ToCharPos(sample.RightArm.EndTarget), ToCharDir(sample.RightArm.PoleDir), w);
            if (sample.HandCurl > 0.01f)
                ApplyProceduralHandCurl(rig, bones, working, sample.HandCurl * w);
        }

        if (sample.DriveLegs)
        {
            SolveAirLeg(rig, bones, working, "thigh.L", "shin.L", "foot.L", "toe.L",
                ToCharPos(sample.LeftLeg.EndTarget), ToCharDir(sample.LeftLeg.PoleDir), sample.LeftLeg.EndPitchRad, w);
            SolveAirLeg(rig, bones, working, "thigh.R", "shin.R", "foot.R", "toe.R",
                ToCharPos(sample.RightLeg.EndTarget), ToCharDir(sample.RightLeg.PoleDir), sample.RightLeg.EndPitchRad, w);
        }
    }

    private static void SolveAirLeg(
        Entity rig, Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working,
        string thighName, string shinName, string footName, string toeName,
        Vector3 targetFoot, Vector3 poleDir, float anklePitchRad, float weight)
    {
        if (!bones.TryGetValue(thighName, out var thigh) || !bones.TryGetValue(shinName, out var shin) || !bones.TryGetValue(footName, out var foot))
            return;
        RigPoseMath.SolveTwoBoneInCharSpace(rig, thigh, shin, foot, working, targetFoot, poleDir, weight);

        if (MathF.Abs(anklePitchRad) < 1e-3f || !bones.TryGetValue(toeName, out var toe)) return;
        Vector3 shinDir = RigPoseMath.CharPosition(rig, foot, working) - RigPoseMath.CharPosition(rig, shin, working);
        Vector3 toeDir = RigPoseMath.CharPosition(rig, toe, working) - RigPoseMath.CharPosition(rig, foot, working);
        if (shinDir.LengthSquared() < 1e-6f || toeDir.LengthSquared() < 1e-6f) return;
        Vector3 hingeAxis = Vector3.Cross(Vector3.Normalize(toeDir), Vector3.Normalize(shinDir));
        if (hingeAxis.LengthSquared() > 1e-5f)
            RigPoseMath.RotateBoneInCharSpace(rig, foot, working, Quaternion.CreateFromAxisAngle(Vector3.Normalize(hingeAxis), anklePitchRad * weight));
    }

    private bool PlaceAirIkTargets(Entity rig, ref FabrikChainSourceComponent source, Vector3D<double> rootPos, Quaternion rootRot)
    {
        if (!IsAirMoveActive(rig)) return false;
        // Let ApplyIkLocksAndClaims hold PoseLock=1 on unclaimed limbs so FABRIK never fights 360° aerial flips,
        // skydiving belly-arches, or zero-G Neutral Body Posture!
        return true;
    }
}
