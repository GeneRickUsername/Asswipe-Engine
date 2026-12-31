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
/// Unified zero-keyframe procedural melee, swordsmanship, unarmed striking, draw/stow, and clinch grappling layer
/// driven by <see cref="CombatStyleComponent"/> and <see cref="ParametricCombatModel"/>.
/// </summary>
public sealed partial class ProceduralAnimationSystem
{
    private readonly RigMap<(bool Active, bool OwnsLegs, bool OwnsArms)> _combatOwnership = new();

    /// <summary>True when procedural combat currently owns this rig's stance/strike/clinch pose.</summary>
    public bool IsCombatPoseActive(Entity rig) =>
        _combatOwnership.TryGetValue(rig, out var own) && own.Active;

    private bool CombatOwnsLegs(Entity rig) =>
        _combatOwnership.TryGetValue(rig, out var own) && own.Active && own.OwnsLegs;

    private bool CombatOwnsArms(Entity rig) =>
        _combatOwnership.TryGetValue(rig, out var own) && own.Active && own.OwnsArms;

    private void ApplyCombat(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<CombatStyleComponent>())
        {
            _combatOwnership.Remove(rig);
            return;
        }

        ref var style = ref rig.Get<CombatStyleComponent>();
        var bones = ev.Bones;
        var working = ev.WorkingBones;
        var rootBone = _grounding.RootBone(rig);
        if (rootBone == Entity.Null || !bones.TryGetValue("hips", out var hips))
        {
            _combatOwnership.Remove(rig);
            return;
        }

        float dt = Math.Clamp(ev.DeltaTime, 0.001f, 0.05f);
        bool hasAction = rig.Has<CombatActionComponent>();
        CombatActionComponent action = hasAction ? rig.Get<CombatActionComponent>() : default;
        bool hasMove = rig.Has<CombatMovementComponent>();
        CombatMovementComponent move = hasMove ? rig.Get<CombatMovementComponent>() : default;

        // Check held weapon (firearms stay owned by FirearmStanceSystem / FirearmViewSystem!)
        CombatWeaponPrototype? weapon = null;
        bool isFirearm = rig.Has<FirearmComponent>() && rig.Get<FirearmComponent>().Drawn;
        if (!style.PreviewOverride && rig.Has<NaturalWeaponsComponent>())
        {
            var wv = new WeaponView(rig);
            string? id = wv.Current >= 0 ? wv.IdAt(wv.Current) : null;
            if (!string.IsNullOrEmpty(id))
            {
                weapon = Proto.TryIndex<CombatWeaponPrototype>(id);
                if (weapon?.Kind == WeaponKind.Firearm || (weapon?.IsRanged ?? false))
                    isFirearm = true;
            }
        }
        if (isFirearm && !style.PreviewOverride)
        {
            style.StanceWeight = MathF.Max(0f, style.StanceWeight - dt * 10f);
            _combatOwnership.Remove(rig);
            return;
        }

        bool armed = style.PreviewOverride
            ? style.PreviewArmed
            : (weapon != null && weapon.Kind != WeaponKind.Unarmed && !weapon.IsRanged);

        bool inClinch = !style.PreviewOverride && action.ClinchWith != Entity.Null;

        // Advance timed direct clinch move overlay (O-Goshi, De-Ashi-Barai, ClinchKnee, ClinchShove, WeaponStripDisarm)
        if (!style.PreviewOverride && style.ClinchMove != CombatTechniqueKind.None)
        {
            style.ClinchMoveTime += dt;
            if (style.ClinchMoveDuration <= 0.01f || style.ClinchMoveTime >= style.ClinchMoveDuration)
            {
                style.ClinchMove = CombatTechniqueKind.None;
                style.ClinchMoveTime = 0f;
                style.ClinchMoveDuration = 0f;
            }
        }

        // Resolve active guard, technique, and 0..1 phase
        CombatGuardKind guard = style.ActiveGuard;
        CombatTechniqueKind technique = CombatTechniqueKind.None;
        float phase = 0f;
        bool wantCombat = false;

        if (style.PreviewOverride)
        {
            wantCombat = true;
            guard = style.ActiveGuard;
            technique = style.ActiveTechnique;
            phase = Math.Clamp(style.TechniquePhase, 0f, 1f);
            style.StanceWeight = 1f;
        }
        else
        {
            // Determine aim pitch relative to rig forward for live high/mid/low guard line selection
            float aimPitch = 0f;
            if (rig.Has<AimComponent>() && rig.Get<AimComponent>().Initialized && rig.Has<TransformComponent>())
            {
                Vector3 aimLocal = Vector3.Transform(rig.Get<AimComponent>().Direction, Quaternion.Inverse(WorldRotation(rig)));
                aimPitch = MathF.Atan2(aimLocal.Y, MathF.Max(0.15f, MathF.Sqrt(aimLocal.X * aimLocal.X + aimLocal.Z * aimLocal.Z)));
            }

            if (style.ClinchMove != CombatTechniqueKind.None)
            {
                wantCombat = true;
                technique = style.ClinchMove;
                phase = Math.Clamp(style.ClinchMoveTime / MathF.Max(0.05f, style.ClinchMoveDuration), 0f, 1f);
            }
            else if (action.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery)
            {
                wantCombat = true;
                technique = style.ActiveTechnique;
                if (technique == CombatTechniqueKind.None)
                {
                    technique = CombatStyleCatalog.ResolveTechnique(
                        style.SwordStyle, style.UnarmedStyle, style.GripStyle,
                        armed, action.Intent.Direction, action.HeavyAttack, inClinch, action.ComboIndex).Kind;
                    style.ActiveTechnique = technique;
                }
                float t = action.StateLength > 1e-4f ? Math.Clamp(action.StateTime / action.StateLength, 0f, 1f) : 1f;
                phase = action.State switch
                {
                    CombatActionState.Windup => t * 0.34f,
                    CombatActionState.Active => 0.34f + t * 0.34f,
                    _ => 0.68f + t * 0.32f,
                };
                style.TechniquePhase = phase;
            }
            else if (action.State == CombatActionState.Swapping && action.StateLength > 1e-4f)
            {
                bool drawing = action.SwapToItem != Entity.Null;
                bool stowing = action.SwapFromItem != Entity.Null && !drawing;
                if (drawing || stowing)
                {
                    wantCombat = true;
                    phase = Math.Clamp(action.StateTime / action.StateLength, 0f, 1f);
                    technique = stowing
                        ? CombatTechniqueKind.StowWeapon
                        : (style.DrawStyle == WeaponDrawStyle.IaidoNukitsuke ? CombatTechniqueKind.Nukitsuke : CombatTechniqueKind.DrawWeapon);
                    style.ActiveTechnique = technique;
                    style.TechniquePhase = phase;
                    armed = true;
                }
            }
            else
            {
                style.ActiveTechnique = CombatTechniqueKind.None;
                style.TechniquePhase = 0f;
                if (inClinch)
                {
                    wantCombat = true;
                    technique = style.UnarmedStyle == UnarmedSchool.JudoRingen
                        ? CombatTechniqueKind.UnderhookClinch
                        : CombatTechniqueKind.CollarTieClinch;
                    phase = 0.5f;
                }
                else if (armed || action.Blocking || (hasMove && move.SquaredUp))
                {
                    wantCombat = true;
                    guard = CombatStyleCatalog.GuardForLine(
                        style.SwordStyle, style.UnarmedStyle, style.GripStyle,
                        armed, aimPitch, aggressive: !action.Blocking);
                    style.ActiveGuard = guard;
                }
            }

            // Smooth combat stance entry/exit
            float targetW = wantCombat ? 1f : 0f;
            float rate = targetW > style.StanceWeight ? 15f : 9f;
            style.StanceWeight += (targetW - style.StanceWeight) * (1f - MathF.Exp(-rate * dt));
            if (style.StanceWeight < 0.01f && !wantCombat) style.StanceWeight = 0f;
        }

        float w = Math.Clamp(style.StanceWeight, 0f, 1f);
        if (w <= 0.01f)
        {
            _combatOwnership.Remove(rig);
            return;
        }

        // Measure rig dimensions for proportional stance & reach scaling
        var m = GetRigBodyMetrics(rig, bones, ev.RestPose);
        MeasureLiveLimbLengths(rig, bones, working, m.ArmLength, m.LegLength, out float armLen, out float legLen);

        // Compute exact support hand offset from live weapon sockets if available
        float supportOffsetZ = style.GripStyle == WeaponGripStyle.HalfSword ? 0.24f : -0.107f;
        if (weapon != null && Proto.TryIndex<WeaponDefinitionPrototype>(weapon.ID) is { } wdef)
        {
            var gripSock = wdef.FindSocket(WeaponSocketKind.Grip);
            Vector3 gripPos = gripSock?.Position ?? Vector3.Zero;
            if (style.GripStyle == WeaponGripStyle.HalfSword)
            {
                var choke = wdef.Sockets.FirstOrDefault(s => s.Kind == WeaponSocketKind.SupportHand && s.Position.Z > gripPos.Z + 0.02f);
                if (choke != null) supportOffsetZ = MathF.Max(0.18f, choke.Position.Z - gripPos.Z + 0.14f);
            }
            else if (style.GripStyle == WeaponGripStyle.TwoHanded)
            {
                var pommel = wdef.Sockets.FirstOrDefault(s => s.Kind == WeaponSocketKind.SupportHand && s.Position.Z < gripPos.Z - 0.02f);
                if (pommel != null) supportOffsetZ = pommel.Position.Z - gripPos.Z;
            }
        }

        bool mirror = !style.PreviewOverride && NaturalWeaponsComponent.LeadsLeft(rig);

        // Compute unfamiliar-style cost (Nameless always 0; specialized schools incur visible form sloppiness until mastered!)
        StyleFamiliarityCost famCost;
        if (style.PreviewOverride)
        {
            famCost = style.PreviewFamiliarity >= 0f
                ? (armed
                    ? CombatStyleCatalog.ComputeFamiliarityCost(style.PreviewFamiliarity, CombatStyleCatalog.DerivationOf(style.SwordStyle))
                    : CombatStyleCatalog.ComputeFamiliarityCost(style.PreviewFamiliarity, CombatStyleCatalog.DerivationOf(style.UnarmedStyle)))
                : StyleFamiliarityCost.Mastered;
        }
        else
        {
            famCost = style.CurrentCost(armed);
        }
        style.ActiveCost = famCost;

        var sample = ParametricCombatModel.Evaluate(new ParametricCombatInput
        {
            SwordStyle = style.SwordStyle,
            UnarmedStyle = style.UnarmedStyle,
            GripStyle = style.GripStyle,
            DrawStyle = style.DrawStyle,
            Guard = guard,
            Technique = technique,
            Phase = phase,
            Armed = armed,
            InClinch = inClinch,
            Mirror = mirror,
            SupportSocketOffsetZ = supportOffsetZ,
            FormSloppiness = famCost.FormSloppiness,
            HipY = m.HipY,
            HipX = m.HipX,
            FootY = m.FootY,
            ShoulderHalfWidth = m.ShoulderHalfWidth,
            ArmLength = armLen,
            LegLength = legLen,
        });

        if (!sample.Active)
        {
            _combatOwnership.Remove(rig);
            return;
        }

        // Blend legs cleanly with locomotion: full-body stances/kicks/throws/spins/previews own legs 100%,
        // while walking/running in guard or swinging lets gait legs keep stepping smoothly underneath!
        float strideAmount = (!style.PreviewOverride && rig.Has<ProceduralLocomotionComponent>())
            ? Math.Clamp(rig.Get<ProceduralLocomotionComponent>().StrideAmount, 0f, 1f)
            : 0f;
        bool fullBodyMove = style.PreviewOverride || inClinch || technique is
            CombatTechniqueKind.RoundhouseKick or CombatTechniqueKind.TeepPushKick
            or CombatTechniqueKind.LowCalfKick or CombatTechniqueKind.SpinningBackKick
            or CombatTechniqueKind.ClinchKnee or CombatTechniqueKind.FlyingKnee
            or CombatTechniqueKind.HipThrowOGoshi or CombatTechniqueKind.ShoulderThrowSeoiNage
            or CombatTechniqueKind.OsotoGari or CombatTechniqueKind.FootSweepDeAshi
            or CombatTechniqueKind.DoubleLegTakedown or CombatTechniqueKind.Nukitsuke
            or CombatTechniqueKind.SpinningBackfist or CombatTechniqueKind.SpinningElbow;
        float legW = sample.DriveLegs
            ? (fullBodyMove ? w : w * (1f - 0.85f * strideAmount))
            : 0f;

        ApplyCombatSample(rig, rootBone, hips, bones, working, ev.RestPose, in sample, w, legW, mirror, style.PreviewOverride);
        _combatOwnership[rig] = (true, legW > 0.45f, w > 0.05f);
    }

    private static void ApplyCombatSample(
        Entity rig, Entity rootBone, Entity hips,
        Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working,
        IReadOnlyDictionary<string, BonePoseSample>? rest,
        in ParametricCombatSample sample, float upperW, float legW, bool mirror, bool resetFromRest)
    {
        // When in full-body combat (e.g. stationary stance, kick, throw, or preview), blend pelvis offset/rotation cleanly.
        float pelvisW = MathF.Max(legW, upperW * 0.45f);
        if (pelvisW > 1e-4f)
        {
            // During full-body takeover from standing idle, start spine/hips cleanly without fighting residual gait sway
            if (resetFromRest && rest != null)
            {
                foreach (var kv in rest)
                    if (working.ContainsKey(kv.Key)) working[kv.Key] = kv.Value;
            }
            Vector3 hipPos = RigPoseMath.CharPosition(rig, hips, working);
            Quaternion pelvisRot = ComposeCharEuler(sample.PelvisPitchRad * pelvisW, sample.PelvisYawRad * pelvisW, sample.PelvisRollRad * pelvisW);
            RigPoseMath.TransformRoot(rig, rootBone, working, pelvisRot, hipPos, sample.PelvisOffset * pelvisW);
        }

        // 2. Kinetic-chain torso, neck & opponent-locked head
        if (bones.TryGetValue("spine", out var spine))
            RigPoseMath.RotateBoneInCharSpace(rig, spine, working, ComposeCharEuler(sample.SpinePitchRad * upperW, sample.SpineYawRad * upperW, sample.SpineRollRad * upperW));
        if (bones.TryGetValue("chest", out var chest))
            RigPoseMath.RotateBoneInCharSpace(rig, chest, working, ComposeCharEuler(sample.ChestPitchRad * upperW, sample.ChestYawRad * upperW, sample.ChestRollRad * upperW));
        if (bones.TryGetValue("neck", out var neck))
            RigPoseMath.RotateBoneInCharSpace(rig, neck, working, ComposeCharEuler(sample.NeckPitchRad * upperW, sample.NeckYawRad * upperW, 0f));
        if (bones.TryGetValue("head", out var head))
            RigPoseMath.RotateBoneInCharSpace(rig, head, working, ComposeCharEuler(sample.HeadPitchRad * upperW, sample.HeadYawRad * upperW, 0f));

        // 3. Stance, passing-step, pivot, and kicking legs (2-bone IK + ground-referenced flat/pivoted ankles)
        //    Align grounded foot yaw smoothly with high-yaw turns/throws (O-Goshi, Seoi-Nage, Spins) so ankles never twist 150 deg!
        float groundedFootYaw = MathF.Abs(sample.PelvisYawRad) > 0.55f ? sample.PelvisYawRad : sample.PelvisYawRad * 0.45f;
        if (legW > 0.02f)
        {
            if (bones.TryGetValue("thigh.L", out var lth) && bones.TryGetValue("shin.L", out var lsh) && bones.TryGetValue("foot.L", out var lft))
            {
                RigPoseMath.SolveTwoBoneInCharSpace(rig, lth, lsh, lft, working, sample.LeftLeg.EndTarget, sample.LeftLeg.PoleDir, legW);
                if (sample.LeftFootGrounded)
                    AlignFootToCharGroundPitch(rig, lft, working, rest, sample.LeftLeg.AnklePitchRad, legW, groundedFootYaw);
                else
                    ApplyLocalAnklePitch(working, "foot.L", sample.LeftLeg.AnklePitchRad * legW);
            }
            if (bones.TryGetValue("thigh.R", out var rth) && bones.TryGetValue("shin.R", out var rsh) && bones.TryGetValue("foot.R", out var rft))
            {
                RigPoseMath.SolveTwoBoneInCharSpace(rig, rth, rsh, rft, working, sample.RightLeg.EndTarget, sample.RightLeg.PoleDir, legW);
                if (sample.RightFootGrounded)
                    AlignFootToCharGroundPitch(rig, rft, working, rest, sample.RightLeg.AnklePitchRad, legW, groundedFootYaw);
                else
                    ApplyLocalAnklePitch(working, "foot.R", sample.RightLeg.AnklePitchRad * legW);
            }
        }

        // 4. Primary arm (2-bone IK) + exact weapon hand orientation from BladeDir & EdgeNormal!
        string primUpper = mirror ? "upper_arm.L" : "upper_arm.R";
        string primFore = mirror ? "forearm.L" : "forearm.R";
        string primHandName = mirror ? "hand.L" : "hand.R";
        string suppUpper = mirror ? "upper_arm.R" : "upper_arm.L";
        string suppFore = mirror ? "forearm.R" : "forearm.L";
        string suppHandName = mirror ? "hand.R" : "hand.L";

        var primLimb = mirror ? sample.LeftArm : sample.RightArm;
        var suppLimb = mirror ? sample.RightArm : sample.LeftArm;

        Vector3 primaryGripSocketChar = primLimb.EndTarget;
        Quaternion desiredWeaponRot = Quaternion.Identity;

        if (bones.TryGetValue(primUpper, out var pua) && bones.TryGetValue(primFore, out var pfa) && bones.TryGetValue(primHandName, out var pha))
        {
            RigPoseMath.SolveTwoBoneInCharSpace(rig, pua, pfa, pha, working, primLimb.EndTarget, primLimb.PoleDir, upperW);

            if (sample.HasBladeOrientation && sample.BladeDir.LengthSquared() > 1e-4f)
            {
                Vector3 bDir = Vector3.Normalize(sample.BladeDir);
                Vector3 eNorm = sample.EdgeNormal.LengthSquared() > 1e-4f ? Vector3.Normalize(sample.EdgeNormal) : Vector3.UnitY;
                desiredWeaponRot = HolsterSystem.LookRotation(bDir, eNorm);
                TryGetEffectorSocket(rig, primHandName, out Vector3 sockPos, out Quaternion sockRot);
                Quaternion desiredHandCharRot = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(sockRot), desiredWeaponRot));
                SetBoneCharRotation(rig, pha, working, desiredHandCharRot, upperW);

                // Measure live grip socket position in character space after wrist orientation so support hand locks accurately!
                Vector3 handBonePos = RigPoseMath.CharPosition(rig, pha, working);
                primaryGripSocketChar = handBonePos + Vector3.Transform(sockPos, desiredHandCharRot);
            }
        }

        // 5. Support arm (either locked physically onto pommel/choke socket on the sword, or independent guard/saya-biki/boxing arm!)
        if (bones.TryGetValue(suppUpper, out var sua) && bones.TryGetValue(suppFore, out var sfa) && bones.TryGetValue(suppHandName, out var sha))
        {
            Vector3 suppTarget = suppLimb.EndTarget;
            if (sample.LockSupportToWeapon && sample.HasBladeOrientation && sample.BladeDir.LengthSquared() > 1e-4f)
            {
                Vector3 bDir = Vector3.Normalize(sample.BladeDir);
                TryGetEffectorSocket(rig, suppHandName, out Vector3 suppSockPos, out Quaternion suppSockRot);
                Quaternion suppHandCharRot = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(suppSockRot), desiredWeaponRot));
                Vector3 desiredSuppSocket = primaryGripSocketChar + bDir * sample.SupportOffsetAlongBlade;
                suppTarget = desiredSuppSocket - Vector3.Transform(suppSockPos, suppHandCharRot);
                RigPoseMath.SolveTwoBoneInCharSpace(rig, sua, sfa, sha, working, suppTarget, suppLimb.PoleDir, upperW);
                SetBoneCharRotation(rig, sha, working, suppHandCharRot, upperW);
            }
            else
            {
                RigPoseMath.SolveTwoBoneInCharSpace(rig, sua, sfa, sha, working, suppTarget, suppLimb.PoleDir, upperW);
            }
        }

        // 6. Procedural grip/fist finger closure
        if (sample.LeftHandCurl > 0.01f) CurlOneHand(working, ".L", 1f, sample.LeftHandCurl * upperW);
        if (sample.RightHandCurl > 0.01f) CurlOneHand(working, ".R", -1f, sample.RightHandCurl * upperW);
    }

    private static void TryGetEffectorSocket(Entity rig, string handBone, out Vector3 pos, out Quaternion rot)
    {
        pos = Vector3.Zero;
        rot = Quaternion.Identity;
        if (rig.Has<FabrikChainSourceComponent>() && rig.Get<FabrikChainSourceComponent>().Chains is { } chains)
        {
            for (int i = 0; i < chains.Count; i++)
            {
                if (string.Equals(chains[i].EndEffectorBone, handBone, StringComparison.Ordinal) && chains[i].HasEffectorSocket)
                {
                    pos = chains[i].EffectorSocketPosition;
                    rot = chains[i].EffectorSocketRotation.LengthSquared() > 1e-8f
                        ? Quaternion.Normalize(chains[i].EffectorSocketRotation)
                        : Quaternion.Identity;
                    return;
                }
            }
        }
        if (HolsterSystem.EditorSockets.TryGetValue((rig, handBone), out var staged) && staged.HasEffectorSocket)
        {
            pos = staged.EffectorSocketPosition;
            rot = staged.EffectorSocketRotation.LengthSquared() > 1e-8f
                ? Quaternion.Normalize(staged.EffectorSocketRotation)
                : Quaternion.Identity;
        }
    }

    private static void SetBoneCharRotation(
        Entity rig, Entity bone, Dictionary<string, BonePoseSample> working, Quaternion targetCharRot, float weight)
    {
        if (weight <= 1e-4f || !SkeletonHierarchy.IsAlive(bone) || !bone.Has<Asswipe.Shared.Components.Bones.BoneComponent>())
            return;
        string name = bone.Get<Asswipe.Shared.Components.Bones.BoneComponent>().BoneName;
        if (!working.TryGetValue(name, out var curSample)) return;
        if (!SkeletonHierarchy.TryGetParent(bone, out Entity parent)) return;

        Matrix4x4 parentChar = parent == rig ? Matrix4x4.Identity : RigPoseMath.CharMatrix(rig, parent, working);
        if (!Matrix4x4.Decompose(parentChar, out _, out Quaternion parentRot, out _)) return;
        parentRot = Quaternion.Normalize(parentRot);

        Quaternion desiredLocal = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(targetCharRot), Quaternion.Inverse(parentRot)));
        if (!float.IsFinite(desiredLocal.X) || !float.IsFinite(desiredLocal.W)) return;
        curSample.Rotation = weight >= 0.999f
            ? desiredLocal
            : Quaternion.Normalize(Quaternion.Slerp(Quaternion.Normalize(curSample.Rotation), desiredLocal, weight));
        working[name] = curSample;
    }

    /// <summary>
    /// Applies anatomical ankle plantarflexion (+rad) / dorsiflexion (-rad) in the foot bone's OWN local hinge frame
    /// so airborne kicks (Roundhouse, Spinning Back Kick, Teep) point toes along the shin's true orientation rather than global +X!
    /// </summary>
    private static void ApplyLocalAnklePitch(Dictionary<string, BonePoseSample> working, string footBoneName, float pitchRad)
    {
        if (MathF.Abs(pitchRad) < 1e-4f || !working.TryGetValue(footBoneName, out var sample)) return;
        Quaternion localPitch = Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitchRad);
        sample.Rotation = Quaternion.Normalize(Quaternion.Concatenate(localPitch, Quaternion.Normalize(sample.Rotation)));
        working[footBoneName] = sample;
    }
}
