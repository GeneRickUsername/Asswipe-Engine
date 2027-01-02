using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Generic zero-keyframe procedural weapon handling, aiming (ADS / Low Ready / High Ready / Hipfire),
/// carrying (Relaxed / Patrol Sling / Back Sling / Shoulder Sling), and 2-point sling donning (Loop-Throw / Swim-Through)
/// layer driven by <see cref="WeaponHandlingComponent"/> and <see cref="ParametricWeaponHandlingModel"/>.
/// </summary>
public sealed partial class ProceduralAnimationSystem
{
    private readonly RigMap<(bool Active, bool OwnsLegs, bool OwnsArms)> _weaponHandlingOwnership = new();

    public bool IsWeaponHandlingActive(Entity rig) =>
        _weaponHandlingOwnership.TryGetValue(rig, out var own) && own.Active;

    private bool WeaponHandlingOwnsLegs(Entity rig) =>
        _weaponHandlingOwnership.TryGetValue(rig, out var own) && own.Active && own.OwnsLegs;

    private bool WeaponHandlingOwnsArms(Entity rig) =>
        _weaponHandlingOwnership.TryGetValue(rig, out var own) && own.Active && own.OwnsArms;

    private void ApplyWeaponHandling(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<WeaponHandlingComponent>())
        {
            _weaponHandlingOwnership.Remove(rig);
            return;
        }

        ref var wh = ref rig.Get<WeaponHandlingComponent>();
        if (!wh.PreviewOverride && wh.ActiveAction == WeaponHandlingAction.None && wh.CarryPosture == WeaponCarryPosture.None)
        {
            wh.HasSolvedWeaponPose = false;
            _weaponHandlingOwnership.Remove(rig);
            return;
        }

        var bones = ev.Bones;
        var working = ev.WorkingBones;
        var rootBone = _grounding.RootBone(rig);
        if (rootBone == Entity.Null || !bones.TryGetValue("hips", out var hips))
        {
            wh.HasSolvedWeaponPose = false;
            _weaponHandlingOwnership.Remove(rig);
            return;
        }

        // Resolve active weapon definition & actual mounted RifleSling attachment (never assumed on by default!)
        string? weaponId = wh.PreviewOverride ? wh.PreviewWeaponId : null;
        Entity activeItem = Entity.Null;
        if (rig.Has<NaturalWeaponsComponent>())
        {
            var wv = new WeaponView(rig);
            if (wv.Current >= 0)
            {
                if (string.IsNullOrEmpty(weaponId)) weaponId = wv.IdAt(wv.Current);
                activeItem = wv.ItemAt(wv.Current) ?? Entity.Null;
            }
            if (activeItem == Entity.Null) activeItem = wv.Held;
        }
        var def = !string.IsNullOrEmpty(weaponId) ? Proto.TryIndex<WeaponDefinitionPrototype>(weaponId) : null;
        var geom = WeaponHandlingGeometry.Resolve(def);
        bool mountedSling = SkeletonHierarchy.IsAlive(activeItem)
            && WeaponPlacementSystem.TryGetAttachment(activeItem, WeaponAttachmentKind.Sling, out _);
        bool hasSling = wh.PreviewOverride ? (wh.HasSling || mountedSling) : mountedSling;
        if (!wh.PreviewOverride) wh.HasSling = hasSling;

        // Live aim pitch & posture selection when not in explicit editor preview
        float aimPitch = 0f;
        WeaponCarryPosture posture = wh.CarryPosture;
        if (!wh.PreviewOverride && rig.Has<AimComponent>())
        {
            ref readonly var aim = ref rig.Get<AimComponent>();
            aimPitch = aim.Initialized ? aim.Pitch : 0f;
            if (wh.ActiveAction == WeaponHandlingAction.None && rig.Has<FirearmComponent>() && rig.Get<FirearmComponent>().Drawn)
            {
                posture = aim.Zoom > 0.35f || aim.Aiming ? WeaponCarryPosture.Ads : WeaponCarryPosture.LowReady;
                wh.CarryPosture = posture;
            }
        }

        var m = GetRigBodyMetrics(rig, bones, ev.RestPose);
        MeasureLiveLimbLengths(rig, bones, working, m.ArmLength, m.LegLength, out float armLen, out float legLen);
        var restMap = ev.RestPose as Dictionary<string, BonePoseSample> ?? (ev.RestPose != null ? new Dictionary<string, BonePoseSample>(ev.RestPose, StringComparer.Ordinal) : working);
        float shY = bones.TryGetValue("upper_arm.R", out var uaR) ? RigPoseMath.CharPosition(rig, uaR, restMap).Y : m.HipY + 0.54f;
        float eyeY = bones.TryGetValue("head", out var hdB) ? RigPoseMath.CharPosition(rig, hdB, restMap).Y + 0.04f : shY + 0.22f;
        bool mirror = !wh.PreviewOverride && NaturalWeaponsComponent.WieldsLeft(rig);

        var sample = ParametricWeaponHandlingModel.Evaluate(new ParametricWeaponHandlingInput
        {
            Posture = posture,
            Action = wh.ActiveAction,
            ActionPhase = wh.ActionPhase,
            AimPitchRad = aimPitch,
            Geometry = geom,
            HasSling = hasSling,
            Mirror = mirror,
            HipY = m.HipY,
            HipX = m.HipX,
            FootY = m.FootY,
            ShoulderY = shY,
            EyeY = eyeY,
            ShoulderHalfWidth = m.ShoulderHalfWidth,
            ArmLength = armLen,
            LegLength = legLen,
        });

        if (!sample.Active)
        {
            wh.HasSolvedWeaponPose = false;
            _weaponHandlingOwnership.Remove(rig);
            return;
        }

        // Publish exact solved weapon & sling state for WeaponPlacementSystem & WeaponSlingSystem!
        wh.HasSolvedWeaponPose = true;
        wh.SolvedWeaponPosChar = sample.WeaponPosChar;
        wh.SolvedWeaponRotChar = sample.WeaponRotChar;
        wh.SlingTopology = sample.SlingTopology;
        wh.SlingLoopOpen = sample.SlingLoopOpen;
        wh.SlingSlack = sample.SlingSlack;
        wh.WeaponInHands = sample.RightHandOnWeapon || sample.LeftHandOnWeapon;

        // Blend legs cleanly with locomotion: full-body previews & stationary ADS own legs 100%,
        // while moving lets gait legs step smoothly underneath the upper-body aim/carry!
        float strideAmount = (!wh.PreviewOverride && rig.Has<ProceduralLocomotionComponent>())
            ? Math.Clamp(rig.Get<ProceduralLocomotionComponent>().StrideAmount, 0f, 1f)
            : 0f;
        float legW = sample.DriveLegs ? (wh.PreviewOverride ? 1f : (1f - 0.88f * strideAmount)) : 0f;

        ApplyWeaponHandlingSample(rig, rootBone, hips, bones, working, ev.RestPose, in sample, def, 1f, legW, mirror, wh.PreviewOverride);
        _weaponHandlingOwnership[rig] = (true, legW > 0.45f, true);
    }

    private static void ApplyWeaponHandlingSample(
        Entity rig, Entity rootBone, Entity hips,
        Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working,
        IReadOnlyDictionary<string, BonePoseSample>? rest,
        in ParametricWeaponHandlingSample sample, WeaponDefinitionPrototype? def,
        float upperW, float legW, bool mirror, bool resetFromRest)
    {
        float pelvisW = MathF.Max(legW, upperW * 0.45f);
        if (pelvisW > 1e-4f)
        {
            if (resetFromRest && rest != null)
            {
                foreach (var kv in rest)
                    if (working.ContainsKey(kv.Key)) working[kv.Key] = kv.Value;
            }
            Vector3 hipPos = RigPoseMath.CharPosition(rig, hips, working);
            Quaternion pelvisRot = ComposeCharEuler(sample.PelvisPitchRad * pelvisW, sample.PelvisYawRad * pelvisW, sample.PelvisRollRad * pelvisW);
            RigPoseMath.TransformRoot(rig, rootBone, working, pelvisRot, hipPos, sample.PelvisOffset * pelvisW);
        }

        // 1. Kinetic-chain torso, neck & cheek-weld head
        if (bones.TryGetValue("spine", out var spine))
            RigPoseMath.RotateBoneInCharSpace(rig, spine, working, ComposeCharEuler(sample.SpinePitchRad * upperW, sample.SpineYawRad * upperW, sample.SpineRollRad * upperW));
        if (bones.TryGetValue("chest", out var chest))
            RigPoseMath.RotateBoneInCharSpace(rig, chest, working, ComposeCharEuler(sample.ChestPitchRad * upperW, sample.ChestYawRad * upperW, sample.ChestRollRad * upperW));
        if (bones.TryGetValue("neck", out var neck))
            RigPoseMath.RotateBoneInCharSpace(rig, neck, working, ComposeCharEuler(sample.NeckPitchRad * upperW, sample.NeckYawRad * upperW, sample.NeckRollRad * upperW));
        if (bones.TryGetValue("head", out var head))
            RigPoseMath.RotateBoneInCharSpace(rig, head, working, ComposeCharEuler(sample.HeadPitchRad * upperW, sample.HeadYawRad * upperW, sample.HeadRollRad * upperW));

        // 2. Grounded athletic shooting / carry stance legs (zero floating feet!)
        if (legW > 0.02f)
        {
            float footYaw = sample.PelvisYawRad * 0.45f;
            if (bones.TryGetValue("thigh.L", out var lth) && bones.TryGetValue("shin.L", out var lsh) && bones.TryGetValue("foot.L", out var lft))
            {
                RigPoseMath.SolveTwoBoneInCharSpace(rig, lth, lsh, lft, working, sample.LeftLeg.EndTarget, sample.LeftLeg.PoleDir, legW);
                AlignFootToCharGroundPitch(rig, lft, working, rest, 0f, legW, footYaw);
            }
            if (bones.TryGetValue("thigh.R", out var rth) && bones.TryGetValue("shin.R", out var rsh) && bones.TryGetValue("foot.R", out var rft))
            {
                RigPoseMath.SolveTwoBoneInCharSpace(rig, rth, rsh, rft, working, sample.RightLeg.EndTarget, sample.RightLeg.PoleDir, legW);
                AlignFootToCharGroundPitch(rig, rft, working, rest, 0f, legW, footYaw);
            }
        }

        // 3. Arms + anatomical socket-aligned wrist grips (pistol grip + handguard!)
        string rUpper = mirror ? "upper_arm.L" : "upper_arm.R";
        string rFore = mirror ? "forearm.L" : "forearm.R";
        string rHand = mirror ? "hand.L" : "hand.R";
        string lUpper = mirror ? "upper_arm.R" : "upper_arm.L";
        string lFore = mirror ? "forearm.R" : "forearm.L";
        string lHand = mirror ? "hand.R" : "hand.L";

        var rLimb = mirror ? sample.LeftArm : sample.RightArm;
        var lLimb = mirror ? sample.RightArm : sample.LeftArm;

        if (bones.TryGetValue(rUpper, out var rua) && bones.TryGetValue(rFore, out var rfa) && bones.TryGetValue(rHand, out var rha))
        {
            Vector3 target = rLimb.EndTarget;
            Quaternion handRot = Quaternion.Identity;
            bool setRot = false;
            if (sample.RightHandOnWeapon)
            {
                var gripSock = def?.FindSocket(WeaponSocketKind.Grip);
                Quaternion gRot = gripSock != null && gripSock.Rotation.LengthSquared() > 1e-6f
                    ? Quaternion.Normalize(gripSock.Rotation) : Quaternion.Identity;
                if (mirror) gRot = WeaponPlacementSystem.FlipX(gRot);
                TryGetNamedHandSocket(rig, rHand, gripSock?.Hand, out Vector3 sockPos, out Quaternion sockRot);
                Quaternion palmCharRot = Quaternion.Normalize(Quaternion.Concatenate(gRot, sample.WeaponRotChar));
                handRot = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(sockRot), palmCharRot));
                target -= Vector3.Transform(sockPos, handRot);
                setRot = true;
            }
            RigPoseMath.SolveTwoBoneInCharSpace(rig, rua, rfa, rha, working, target, rLimb.PoleDir, upperW);
            if (setRot) SetBoneCharRotation(rig, rha, working, handRot, upperW);
        }

        if (bones.TryGetValue(lUpper, out var lua) && bones.TryGetValue(lFore, out var lfa) && bones.TryGetValue(lHand, out var lha))
        {
            Vector3 target = lLimb.EndTarget;
            Quaternion handRot = Quaternion.Identity;
            bool setRot = false;
            if (sample.LeftHandOnWeapon)
            {
                var suppSock = def?.FindSocket(WeaponSocketKind.SupportHand);
                Quaternion sRot = suppSock != null && suppSock.Rotation.LengthSquared() > 1e-6f
                    ? Quaternion.Normalize(suppSock.Rotation) : Quaternion.Identity;
                if (mirror) sRot = WeaponPlacementSystem.FlipX(sRot);
                TryGetNamedHandSocket(rig, lHand, suppSock?.Hand, out Vector3 sockPos, out Quaternion sockRot);
                Quaternion palmCharRot = Quaternion.Normalize(Quaternion.Concatenate(sRot, sample.WeaponRotChar));
                handRot = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(sockRot), palmCharRot));
                target -= Vector3.Transform(sockPos, handRot);
                setRot = true;
            }
            RigPoseMath.SolveTwoBoneInCharSpace(rig, lua, lfa, lha, working, target, lLimb.PoleDir, upperW);
            if (setRot) SetBoneCharRotation(rig, lha, working, handRot, upperW);
        }

        // 4. Procedural finger curl (firm pistol-grip / handguard wrap when holding, relaxed open when hands-free!)
        if (sample.LeftHandCurl > 0.01f) CurlOneHand(working, ".L", 1f, sample.LeftHandCurl * upperW);
        if (sample.RightHandCurl > 0.01f) CurlOneHand(working, ".R", -1f, sample.RightHandCurl * upperW);
    }

    /// <summary>
    /// Resolves the named hand socket (<see cref="Asswipe.Shared.Components.Hands.HandSocketsComponent"/>, e.g. "Palm" or "Fingers")
    /// matching <see cref="HandSockets.TryWorld"/> so weapon grips authored against <c>hand: "Palm"</c> align anatomically
    /// without inheriting the generic sword effector's 90-degree rotation!
    /// </summary>
    private static void TryGetNamedHandSocket(Entity rig, string handBone, string? socketName, out Vector3 pos, out Quaternion rot)
    {
        if (!string.IsNullOrEmpty(socketName) &&
            rig.Has<Asswipe.Shared.Components.Hands.HandSocketsComponent>() &&
            rig.Get<Asswipe.Shared.Components.Hands.HandSocketsComponent>().Find(handBone, socketName) is { } sock)
        {
            pos = sock.Position;
            rot = sock.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(sock.Rotation) : Quaternion.Identity;
            return;
        }
        TryGetEffectorSocket(rig, handBone, out pos, out rot);
    }
}
