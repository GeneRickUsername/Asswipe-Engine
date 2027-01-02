using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Purely procedural Front Crawl (elbows &amp; frog-drawn knees + spinal S-wave) and Back Crawl (supine rear elbows/forearms
/// &amp; elevated bent-knee heel drive), with world-space (and editor treadmill-synced) stance ground locks and terrain
/// surface height conformance under hips, elbows, knees, and heels.
/// </summary>
public sealed partial class ProceduralAnimationSystem
{
    private sealed class CrawlContactState
    {
        public bool HasPrevRootPos;
        public Vector3D<double> PrevRootPos;
        public bool LockElbowL, LockElbowR, LockKneeL, LockKneeR, LockFootL, LockFootR;
        public Vector3D<double> ElbowLW, ElbowRW, KneeLW, KneeRW, FootLW, FootRW;

        public void Clear()
        {
            HasPrevRootPos = false;
            LockElbowL = LockElbowR = LockKneeL = LockKneeR = LockFootL = LockFootR = false;
        }
    }

    private readonly RigMap<CrawlContactState> _crawlContacts = new();

    private static float EffectiveCrawlWeight(Entity rig, in CombatMovementComponent move)
    {
        float w = Math.Clamp(move.CrawlWeight, 0f, 1f);
        if (rig.Has<LostLegsComponent>())
            w = MathF.Max(w, Math.Clamp(rig.Get<LostLegsComponent>().Crawl, 0f, 1f));
        return w;
    }

    private void ApplyCrawl(Entity rig, in ProceduralLocomotionComponent loco, in PoseEvaluationEvent ev)
    {
        bool hasMove = rig.Has<CombatMovementComponent>();
        CombatMovementComponent move = hasMove ? rig.Get<CombatMovementComponent>() : default;
        // Whole-body PostureTransition (StandToProne / ProneToStand / SupineToStand / ProneSupineFlip) owns transitions cleanly!
        if (hasMove && move.PostureTransition != PostureTransition.None)
        {
            if (_crawlContacts.TryGetValue(rig, out var cst)) cst.Clear();
            return;
        }

        float rawWeight = hasMove
            ? EffectiveCrawlWeight(rig, in move)
            : (rig.Has<LostLegsComponent>() ? Math.Clamp(rig.Get<LostLegsComponent>().Crawl, 0f, 1f) : 0f);
        if (rawWeight <= 1e-4f)
        {
            if (_crawlContacts.TryGetValue(rig, out var cst)) cst.Clear();
            return;
        }

        float weight = rawWeight * rawWeight * (3f - 2f * rawWeight);
        var bones = ev.Bones;
        var working = ev.WorkingBones;
        var rootBone = _grounding.RootBone(rig);
        if (rootBone == Entity.Null || !bones.TryGetValue("hips", out var hips) || !bones.TryGetValue("chest", out var chest))
            return;

        if (!_crawlContacts.TryGetValue(rig, out var contact))
            _crawlContacts[rig] = contact = new CrawlContactState();
        if (hasMove && (move.CrawlBarrelRolling || move.CrawlAiming)) contact.Clear();

        bool hasLost = rig.Has<LostLegsComponent>();
        bool hasLeftLeg = !hasLost || rig.Get<LostLegsComponent>().Crawl < 0.5f;
        bool hasRightLeg = hasLeftLeg;
        float supine = hasMove ? Math.Clamp(move.CrawlSupineBlend, 0f, 1f) : 0f;

        // First query trunk/pelvis scalars with neutral anchor estimates, then apply trunk orientation to working pose
        // so we can read exact post-recline shoulder & hip anchor coordinates on this skeleton.
        float barrelPhase = hasMove && move.CrawlBarrelRolling
            ? Math.Clamp(move.CrawlBarrelRollTime / MathF.Max(0.18f, move.CrawlBarrelRollDuration), 0f, 1f) : 0f;
        // Distinguish Walk Crawl (SlowWalk / low speed <= 0.78 m/s -> ultra-low silent belly-hugging creep)
        // from active Fast Crawl (>= 0.96 m/s -> lifted 0.27 m MGSV tabletop ladder crawl)!
        float slowCrawl = 0f;
        if (hasMove && move.SlowWalkActive) slowCrawl = 1f;
        else if (loco.StrideAmount > 0.1f)
            slowCrawl = 1f - Math.Clamp((loco.SmoothedSpeed - 0.72f) / 0.24f, 0f, 1f);

        var crawlInput = new ParametricCrawlInput
        {
            Phase = loco.CurrentPhase,
            StrideAmount = Math.Clamp(loco.StrideAmount, 0f, 1f),
            SupineBlend = supine,
            Aiming = hasMove && move.CrawlAiming,
            AimYawRad = hasMove ? move.CrawlAimYawRad : 0f,
            BarrelRolling = hasMove && move.CrawlBarrelRolling,
            BarrelRollPhase = barrelPhase,
            BarrelRollDir = hasMove ? move.CrawlBarrelRollDir : 1f,
            BarrelStartSupine = hasMove ? move.CrawlBarrelStartSupine : 0f,
            BarrelEndSupine = hasMove ? move.CrawlBarrelEndSupine : 0f,
            HasLeftLeg = hasLeftLeg,
            HasRightLeg = hasRightLeg,
            SettleBlend = hasMove ? Math.Clamp(move.ProneSettleBlend, 0f, 1f) : 0f,
            HeadDownBlend = hasMove ? Math.Clamp(move.ProneHeadDownBlend, 0f, 1f) : 0f,
            SlowCrawlBlend = slowCrawl,
            IdleLeadSign = loco.IdleLeadSign < 0f ? -1f : 1f,
        };

        var trunkSample = ParametricCrawlModel.Evaluate(
            in crawlInput,
            new Vector3(0.18f, 0.25f, 0.25f), new Vector3(-0.18f, 0.25f, 0.25f),
            new Vector3(0.12f, 0.17f, -0.15f), new Vector3(-0.12f, 0.17f, -0.15f));

        // 1. Orient trunk prone (+85 deg) or supine (SpineRoll=180 deg + pitch +86 deg -> HEAD STAYS AT +Z, FEET STAY AT -Z!).
        //    Account for SpineRoll flipping pre-existing idle forward lean (curPitch * cos(SpineRoll)) so supine lies FLAT on the ground!
        Vector3 hipAt = RigPoseMath.CharPosition(rig, hips, working);
        Vector3 along = RigPoseMath.CharPosition(rig, chest, working) - hipAt;
        float curPitch = MathF.Atan2(along.Z, along.Y);
        float rollAngleApplied = trunkSample.SpineRollRad * weight;
        float curPitchAfterRoll = curPitch * MathF.Cos(rollAngleApplied);
        float deltaPitch = (trunkSample.TrunkPitchRad - curPitchAfterRoll) * weight;

        // Apply longitudinal spine roll FIRST (around standing +Y), then pitch flat onto ground (+X), so head & feet NEVER swap!
        Quaternion spineRollQ = MathF.Abs(rollAngleApplied) > 1e-4f
            ? Quaternion.CreateFromAxisAngle(Vector3.UnitY, rollAngleApplied)
            : Quaternion.Identity;
        Quaternion pitchYawRollQ = ComposeCharEuler(deltaPitch, trunkSample.TrunkYawRad * weight, trunkSample.TrunkRollRad * weight);
        Quaternion rootRotDelta = Quaternion.Normalize(Quaternion.Concatenate(spineRollQ, pitchYawRollQ));
        Vector3 hipShift = new(trunkSample.HipLateralX * weight, (trunkSample.HipHeight - hipAt.Y) * weight, 0f);
        RigPoseMath.TransformRoot(rig, rootBone, working, rootRotDelta, hipAt, hipShift);

        // 2. Serpentine lateral spine S-wave (front crawl) / abdominal prop crunch (back crawl) + horizon-tracking neck.
        if (bones.TryGetValue("spine", out var spine))
            RigPoseMath.RotateBoneInCharSpace(rig, spine, working,
                ComposeCharEuler(trunkSample.SpinePitchRad * weight, trunkSample.SpineYawRad * weight, trunkSample.SpineLateralRad * weight));
        RigPoseMath.RotateBoneInCharSpace(rig, chest, working,
            ComposeCharEuler(trunkSample.ChestPitchRad * weight, 0f, trunkSample.ChestLateralRad * weight));
        if (bones.TryGetValue("neck", out var neck))
            RigPoseMath.RotateBoneInCharSpace(rig, neck, working,
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, trunkSample.NeckPitchRad * weight));
        // Gentle atlanto-occipital head lift during active low crawl (higher in fast ladder crawl, lower in silent walk crawl!),
        // and natural forward chin-tuck when supine so eyes look forward over knees instead of straight at the sky!
        if (bones.TryGetValue("head", out var crawlHead) && !crawlInput.BarrelRolling)
        {
            if (supine < 0.5f)
            {
                float baseHeadLift = float.Lerp(-22f, -11f, slowCrawl);
                float headLookUp = baseHeadLift * (MathF.PI / 180f) * (1f - Math.Clamp(crawlInput.HeadDownBlend, 0f, 1f)) * (1f - supine * 2f) * weight;
                if (MathF.Abs(headLookUp) > 1e-4f)
                    RigPoseMath.RotateBoneInCharSpace(rig, crawlHead, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, headLookUp));
            }
            else
            {
                float supineChinTuck = -14f * (MathF.PI / 180f) * ((supine - 0.5f) * 2f) * weight;
                if (MathF.Abs(supineChinTuck) > 1e-4f)
                    RigPoseMath.RotateBoneInCharSpace(rig, crawlHead, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, supineChinTuck));
            }
        }

        // 3. Re-read exact live shoulder and hip anchor positions after trunk rotation, then evaluate exact limb targets!
        Vector3 lShoulder = bones.TryGetValue("upper_arm.L", out var uaL) ? RigPoseMath.CharPosition(rig, uaL, working) : new Vector3(0.18f, 0.25f, 0.22f);
        Vector3 rShoulder = bones.TryGetValue("upper_arm.R", out var uaR) ? RigPoseMath.CharPosition(rig, uaR, working) : new Vector3(-0.18f, 0.25f, 0.22f);
        Vector3 lHip = bones.TryGetValue("thigh.L", out var thL) ? RigPoseMath.CharPosition(rig, thL, working) : new Vector3(0.11f, 0.17f, -0.15f);
        Vector3 rHip = bones.TryGetValue("thigh.R", out var thR) ? RigPoseMath.CharPosition(rig, thR, working) : new Vector3(-0.11f, 0.17f, -0.15f);

        var fullSample = ParametricCrawlModel.Evaluate(in crawlInput, lShoulder, rShoulder, lHip, rHip);

        // World-space & treadmill-synced stance contact pinning (elbows, knees, and heels grip the ground with zero sliding!).
        bool hasWorld = rig.Has<TransformComponent>();
        bool canQueryGround = Core.WorldQuery != null && hasWorld;
        Vector3D<double> rootWorldPos = Vector3D<double>.Zero;
        Quaternion rootWorldRot = Quaternion.Identity;
        if (hasWorld)
        {
            var worldM = SkeletonHierarchy.ComputeWorldMatrix(rig);
            if (SkeletonHierarchy.IsFinite(worldM))
            {
                rootWorldPos = worldM.GetTranslation();
                rootWorldRot = WorldRotation(rig);
            }
            else { hasWorld = false; canQueryGround = false; }
        }
        Quaternion invRootRot = Quaternion.Inverse(rootWorldRot);
        Vector3D<double> ToWorld(Vector3 c) => rootWorldPos + Vector3.Transform(c, rootWorldRot).ToDouble();
        Vector3 ToChar(Vector3D<double> wp) => Vector3.Transform((wp - rootWorldPos).ToFloat(), invRootRot);

        float dt = MathF.Max(0.001f, ev.DeltaTime);
        Vector3D<double> actualDelta = contact.HasPrevRootPos ? (rootWorldPos - contact.PrevRootPos) : Vector3D<double>.Zero;
        contact.PrevRootPos = rootWorldPos;
        contact.HasPrevRootPos = true;
        bool onTreadmill = hasWorld && actualDelta.LengthSquared < 1e-8 && move.Velocity.LengthSquared() > 1e-4f;
        Vector3D<double> drift = onTreadmill ? -(move.Velocity * dt).ToDouble() : Vector3D<double>.Zero;

        Vector3 ConformY(Vector3 charPt, bool groundedContact)
        {
            if (!canQueryGround || !groundedContact) return charPt;
            float groundY = SampleGroundHeightAtCharPoint(rootWorldPos, rootWorldRot, charPt);
            return new Vector3(charPt.X, charPt.Y + groundY, charPt.Z);
        }

        float strideAmt = loco.StrideAmount;
        Vector3 PinStance(Vector3 desiredChar, Vector3 socketChar, float maxReach, bool grounded, ref bool locked, ref Vector3D<double> anchorW)
        {
            Vector3 conformed = ConformY(desiredChar, grounded);
            if (!hasWorld || !grounded || strideAmt < 0.08f)
            {
                locked = false;
                anchorW = ToWorld(conformed);
                return conformed;
            }
            if (!locked)
            {
                anchorW = ToWorld(conformed);
                locked = true;
            }
            else if (onTreadmill)
            {
                anchorW += drift;
            }
            Vector3 pinned = ToChar(anchorW);
            pinned.Y = conformed.Y;
            // Blend gently if horizontal stretch exceeds reach or large direction change occurs
            if (new Vector2(pinned.X - conformed.X, pinned.Z - conformed.Z).Length() > 0.24f)
            {
                pinned = Vector3.Lerp(pinned, conformed, 1f - MathF.Exp(-14f * dt));
                anchorW = ToWorld(pinned);
            }
            pinned = ClampFloorReach(pinned, socketChar, conformed.Y, maxReach);
            anchorW = ToWorld(pinned);
            return pinned;
        }

        var metrics = GetRigBodyMetrics(rig, bones, ev.RestPose);
        Vector3 lElbow = PinStance(fullSample.LeftArm.MidJoint, lShoulder, metrics.ArmLength * 0.62f, fullSample.LeftArm.MidGrounded, ref contact.LockElbowL, ref contact.ElbowLW);
        Vector3 lHand = ConformY(fullSample.LeftArm.EndEffector + (lElbow - fullSample.LeftArm.MidJoint), fullSample.LeftArm.EndGrounded);
        Vector3 rElbow = PinStance(fullSample.RightArm.MidJoint, rShoulder, metrics.ArmLength * 0.62f, fullSample.RightArm.MidGrounded, ref contact.LockElbowR, ref contact.ElbowRW);
        Vector3 rHand = ConformY(fullSample.RightArm.EndEffector + (rElbow - fullSample.RightArm.MidJoint), fullSample.RightArm.EndGrounded);

        Vector3 lKnee = PinStance(fullSample.LeftLeg.MidJoint, lHip, metrics.LegLength * 0.58f, fullSample.LeftLeg.MidGrounded, ref contact.LockKneeL, ref contact.KneeLW);
        Vector3 lFoot = fullSample.UseEndIkForLegs
            ? PinStance(fullSample.LeftLeg.EndEffector, lHip, metrics.LegLength * 1.02f, fullSample.LeftLeg.EndGrounded, ref contact.LockFootL, ref contact.FootLW)
            : ConformY(fullSample.LeftLeg.EndEffector + (lKnee - fullSample.LeftLeg.MidJoint), fullSample.LeftLeg.EndGrounded);
        Vector3 rKnee = PinStance(fullSample.RightLeg.MidJoint, rHip, metrics.LegLength * 0.58f, fullSample.RightLeg.MidGrounded, ref contact.LockKneeR, ref contact.KneeRW);
        Vector3 rFoot = fullSample.UseEndIkForLegs
            ? PinStance(fullSample.RightLeg.EndEffector, rHip, metrics.LegLength * 1.02f, fullSample.RightLeg.EndGrounded, ref contact.LockFootR, ref contact.FootRW)
            : ConformY(fullSample.RightLeg.EndEffector + (rKnee - fullSample.RightLeg.MidJoint), fullSample.RightLeg.EndGrounded);

        // 4. Arms: explicit grounded elbow + forearm/hand placement (Front Crawl pull & Back Crawl rear prop!).
        PlaceCrawlArm(rig, bones, working, "upper_arm.L", "forearm.L", "hand.L", lElbow, lHand, fullSample.LeftArm.PoleHint, weight);
        PlaceCrawlArm(rig, bones, working, "upper_arm.R", "forearm.R", "hand.R", rElbow, rHand, fullSample.RightArm.PoleHint, weight);
        ApplyProceduralHandCurl(rig, bones, working, 0.25f * weight);

        // 5. Legs: Fast Crawl pushes off vertical upright toes (+72°); Walk Crawl keeps feet flatter/lower (+44°) hugging the deck!
        float crawlAnkleDeg = float.Lerp(72f, 44f, slowCrawl);
        if (fullSample.DriveLeftLeg)
        {
            PlaceCrawlLeg(rig, bones, working, "thigh.L", "shin.L", "foot.L", lKnee, lFoot, fullSample.LeftLeg.PoleHint, fullSample.UseEndIkForLegs, weight);
            if (!fullSample.UseEndIkForLegs && supine < 0.35f && bones.TryGetValue("foot.L", out var fl))
            {
                AlignFootToCharGroundPitch(rig, fl, working, ev.RestPose, crawlAnkleDeg * (MathF.PI / 180f), weight * (1f - supine));
                if (bones.TryGetValue("toe.L", out var tl))
                    AlignFootToCharGroundPitch(rig, tl, working, ev.RestPose, 0f, weight * (1f - supine));
            }
        }
        if (fullSample.DriveRightLeg)
        {
            PlaceCrawlLeg(rig, bones, working, "thigh.R", "shin.R", "foot.R", rKnee, rFoot, fullSample.RightLeg.PoleHint, fullSample.UseEndIkForLegs, weight);
            if (!fullSample.UseEndIkForLegs && supine < 0.35f && bones.TryGetValue("foot.R", out var fr))
            {
                AlignFootToCharGroundPitch(rig, fr, working, ev.RestPose, crawlAnkleDeg * (MathF.PI / 180f), weight * (1f - supine));
                if (bones.TryGetValue("toe.R", out var tr))
                    AlignFootToCharGroundPitch(rig, tr, working, ev.RestPose, 0f, weight * (1f - supine));
            }
        }

        // 6. Anti-clipping clearance based on core torso/head height (not thick RollContacts tumbling spheres which
        //    used to jack the crawling body +15 cm up off the floor into mid-air!).
        float minCore = float.PositiveInfinity;
        if (bones.TryGetValue("hips", out var hB)) minCore = MathF.Min(minCore, RigPoseMath.CharPosition(rig, hB, working).Y - 0.11f);
        if (bones.TryGetValue("chest", out var cB)) minCore = MathF.Min(minCore, RigPoseMath.CharPosition(rig, cB, working).Y - 0.11f);
        if (bones.TryGetValue("head", out var hdB)) minCore = MathF.Min(minCore, RigPoseMath.CharPosition(rig, hdB, working).Y - 0.09f);
        if (float.IsFinite(minCore) && minCore < 0.015f)
        {
            float lift = (0.015f - minCore) * weight;
            RigPoseMath.TransformRoot(rig, rootBone, working, Quaternion.Identity, Vector3.Zero, Vector3.UnitY * lift);
        }

        // 7. Live CoM & grounded elbow/knee/heel contact telemetry for the Procedural Editor overlay!
        var snap = DebugSnapshots.TryGetValue(rig, out var cur) ? cur : default;
        snap.ComChar = _grounding.CenterOfMass(rig, working);
        snap.Rolling = false;
        snap.Handstanding = false;
        snap.HandsPlanted = fullSample.LeftArm.MidGrounded || fullSample.RightArm.MidGrounded;
        snap.HandGroundLocked = contact.LockElbowL || contact.LockElbowR;
        snap.FootPushOffLocked = contact.LockKneeL || contact.LockKneeR || contact.LockFootL || contact.LockFootR;
        snap.LeftHandTargetWorld = ToWorld(lElbow);
        snap.RightHandTargetWorld = ToWorld(rElbow);
        snap.LeftFootPinned = fullSample.LeftLeg.MidGrounded || fullSample.LeftLeg.EndGrounded;
        snap.RightFootPinned = fullSample.RightLeg.MidGrounded || fullSample.RightLeg.EndGrounded;
        snap.LeftFootTargetWorld = fullSample.UseEndIkForLegs ? ToWorld(lFoot) : ToWorld(lKnee);
        snap.RightFootTargetWorld = fullSample.UseEndIkForLegs ? ToWorld(rFoot) : ToWorld(rKnee);
        DebugSnapshots[rig] = snap;
    }

    private static void PlaceCrawlArm(
        Entity rig, Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working,
        string upperName, string lowerName, string endName,
        Vector3 targetElbow, Vector3 targetHand, Vector3 poleHint, float weight)
    {
        if (!bones.TryGetValue(upperName, out var upper) || !bones.TryGetValue(lowerName, out var lower) || !bones.TryGetValue(endName, out var end))
            return;
        RigPoseMath.AlignTwoBoneInCharSpace(rig, upper, lower, end, working, targetElbow, targetHand, poleHint, weight);
    }

    private static void PlaceCrawlLeg(
        Entity rig, Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working,
        string thighName, string shinName, string footName,
        Vector3 targetKnee, Vector3 targetFoot, Vector3 poleHint, bool useEndIk, float weight)
    {
        if (!bones.TryGetValue(thighName, out var thigh) || !bones.TryGetValue(shinName, out var shin) || !bones.TryGetValue(footName, out var foot))
            return;

        if (useEndIk)
            RigPoseMath.SolveTwoBoneInCharSpace(rig, thigh, shin, foot, working, targetFoot, poleHint, weight);
        else
            RigPoseMath.AlignTwoBoneInCharSpace(rig, thigh, shin, foot, working, targetKnee, targetFoot, poleHint, weight);
    }

    private float SampleGroundHeightAtCharPoint(Vector3D<double> rootPos, Quaternion rootRot, Vector3 charPt)
    {
        if (Core.WorldQuery == null) return 0f;
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rootRot));
        Vector3 offset = Vector3.Transform(new Vector3(charPt.X, 0f, charPt.Z), rootRot);
        const float probeAbove = 0.45f;
        const float maxDist = 0.85f;
        if (Core.WorldQuery.RaycastWorld(rootPos + (offset + up * probeAbove).ToDouble(), -up, maxDist, out var hit)
            && hit.Distance > 1e-3f && Vector3.Dot(hit.Normal, up) > 0.55f)
        {
            return Math.Clamp(probeAbove - hit.Distance, -0.25f, 0.28f);
        }
        return 0f;
    }
}
