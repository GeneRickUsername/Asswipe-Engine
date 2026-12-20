using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;
using Vector3 = System.Numerics.Vector3;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Physics;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Attack animation overrides. While <see cref="CombatActionSystem"/> runs a melee attack (windup, active, recovery), the
/// attack's <see cref="AttackDefinition.Upper"/> and <see cref="AttackDefinition.Lower"/> overrides are layered over
/// locomotion at the OverlayPose stage of <see cref="PoseEvaluationEvent"/>:
///
/// <list type="bullet">
/// <item><b>Upper body</b> (spine, chest, neck, head, arms) and <b>lower body</b> (legs) are masked separately, so a
/// punch thrown on the move keeps the walk's legs, a kick keeps its guard arms, and an attack with both halves takes the
/// whole body.</item>
/// <item><b>Timing</b> follows the action state: the windup pose eases in over the windup, the strike pose snaps in over
/// the active window, the strike overshoots for follow-through at the start of the recovery, and everything eases back
/// to locomotion by the recovery's end. Chained combo links blend straight from one strike into the next windup.</item>
/// <item><b>IK</b>: at the IkOverrides stage, the striking limb's FABRIK target (and the other limbs the override poses) is
/// moved onto the posed effector, so the solver extends the arm or leg to the strike instead of pulling it back to the
/// walk cycle's target.</item>
/// </list>
///
/// Poses are cached <see cref="Asswipe.Shared.Prototypes.Animation.PosePrototype"/> assets fetched through the event's
/// pose cache. The same posed limb drives the hit: see <see cref="CombatActionSystem"/>'s limb sweep.
/// </summary>
public sealed partial class AttackAnimationSystem : EntitySystem
{
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private StrikePoseSystem _strikePoses = default!;
    [Dependency] private BladeContactSystem _bladeContact = default!;
    [Dependency] private StrikeContactSystem _contacts = default!;
    [Dependency] private AnimationEvaluationSystem _evaluation = default!;
    [Dependency] private PoseCache _poses = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>Share of the recovery over which the follow-through overshoot rises and falls.</summary>
    public float OvershootSpan = 0.4f;

    /// <summary>Last kick shuffle-hop lift applied (m; tests, debug).</summary>

    /// <summary>Last evaluated weights (tests, debug): windup, strike, and which halves were overridden.</summary>
    public (float Windup, float Strike, bool Upper, bool Lower) Last;

    private Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);  // the shared per-rig map (SkeletonHierarchy.BoneMap): read only

    /// <summary>
    /// Crossfade (s) when one attack takes over from another (a combo step, a cancel) or an attack is cut short: the pose
    /// the arms were in is held over the new layer and fades out over this time, so they never jump between keys.
    /// </summary>
    public float TransitionTime = 0.18f;

    private readonly RigMap<(CombatActionState State, int Combo, bool Heavy, int Chain)> _seen = new();
    private readonly RigMap<(CompiledPose Pose, float Weight)> _fade = new();

    /// <summary>Last frame's crossfade weight for a rig (tests, debug).</summary>
    public float CarryWeight(Entity rig) => _fade.TryGetValue(rig, out var c) ? c.Weight : 0f;

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.OverlayPose) { Evaluate(ref ev); return; }
        Entity rig = ev.RootEntity;
        if (rig.Has<CombatActionComponent>()) WatchTransitions(rig, rig.Get<CombatActionComponent>());
        bool moving = _fade.ContainsKey(rig) || (rig.Has<CombatActionComponent>() && Attacking(rig.Get<CombatActionComponent>().State));
        Entity head = moving ? HeadBone(rig) : Entity.Null;
        Quaternion before = head != Entity.Null ? CharRotation(rig, head, ev.WorkingBones) : Quaternion.Identity;
        Evaluate(ref ev);
        BlendCarry(rig, ev);
        RecordHeadOffset(rig, head, before, ev.WorkingBones);
    }

    // =========================================================================================================
    // Head offset
    // =========================================================================================================

    private readonly RigMap<Quaternion> _headOffset = new();

    /// <summary>
    /// How the running move (and its crossfade) turned the head this frame, in character space: the head's character-space
    /// rotation after the attack layers times the inverse of the one before them (identity when no move is playing). The
    /// head look (ProceduralLocomotionSystem) keeps this on top of the look direction, so a move's chest and head can point
    /// somewhere else (a hook's dipped head, an overhead's lean) instead of being turned straight back at the target.
    /// </summary>
    public Quaternion HeadOffset(Entity rig) => _headOffset.TryGetValue(rig, out var q) ? q : Quaternion.Identity;

    /// <summary>Angle (degrees) of <see cref="HeadOffset"/> (tests, debug).</summary>
    public float HeadOffsetDegrees(Entity rig)
    {
        var q = HeadOffset(rig);
        return 2f * MathF.Acos(Math.Clamp(MathF.Abs(q.W), 0f, 1f)) * 180f / MathF.PI;
    }

    private Entity HeadBone(Entity rig)
    {
        _bones = SkeletonHierarchy.BoneMap(rig);
        return _bones.TryGetValue("head", out var head) && SkeletonHierarchy.IsAlive(head) ? head : Entity.Null;
    }

    private static Quaternion CharRotation(Entity rig, Entity bone, Dictionary<string, BonePoseSample> working) =>
        Matrix4x4.Decompose(RigPoseMath.CharMatrix(rig, bone, working), out _, out Quaternion r, out _) && float.IsFinite(r.W)
            ? Quaternion.Normalize(r) : Quaternion.Identity;

    private void RecordHeadOffset(Entity rig, Entity head, Quaternion before, Dictionary<string, BonePoseSample> working)
    {
        if (head == Entity.Null) { _headOffset.Remove(rig); return; }
        Quaternion after = CharRotation(rig, head, working);
        Quaternion offset = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(before), after));
        if (!float.IsFinite(offset.W) || MathF.Abs(offset.W) > 0.99999f) { _headOffset.Remove(rig); return; }
        _headOffset[rig] = offset;
    }

    private static bool Attacking(CombatActionState s) => s is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery;

    /// <summary>A new attack starting (from rest, mid recovery, or chained), or one cut off before its recovery: hold the
    /// pose the body was in (last frame's final pose) and fade it out over <see cref="TransitionTime"/>.</summary>
    private void WatchTransitions(Entity rig, in CombatActionComponent a)
    {
        (CombatActionState State, int Combo, bool Heavy, int Chain) now = (a.State, a.ComboIndex, a.HeavyAttack, a.ChainCount);
        if (!_seen.TryGetValue(rig, out var was)) { _seen[rig] = now; return; }
        if (was == now) return;
        _seen[rig] = now;
        bool started = Attacking(now.State) && (!Attacking(was.State) || now.State == CombatActionState.Windup && was.State != CombatActionState.Windup
            || now.Combo != was.Combo || now.Heavy != was.Heavy || now.Chain != was.Chain);
        bool cut = Attacking(was.State) && was.State != CombatActionState.Recovery && !Attacking(now.State);
        if (!started && !cut) return;
        if (TransitionTime <= 0f) return;
        _fade[rig] = (_evaluation.CaptureCurrentSnapshot(rig, "attack-carry", TransitionTime), 1f);
    }

    private void BlendCarry(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!_fade.TryGetValue(rig, out var c)) return;
        float w = c.Weight;
        ev.Blend(c.Pose, w * w * (3f - 2f * w), RigPoseMath.IsUpperBodyAndHips);
        w -= MathF.Max(0f, ev.DeltaTime) / TransitionTime;
        if (w <= 0f) _fade.Remove(rig); else _fade[rig] = (c.Pose, w);
    }

    private void Evaluate(ref PoseEvaluationEvent ev)
    {
        // A weapon held in the left hand plays its right-handed animations mirrored.
        ev.MirrorPoses = HandsComponent.LeadsLeft(ev.RootEntity);
        try { EvaluateCore(ref ev); }
        finally { ev.MirrorPoses = false; }
    }

    private void EvaluateCore(ref PoseEvaluationEvent ev)
    {
        Entity rig = ev.RootEntity;
        if (!rig.Has<CombatActionComponent>()) return;
        ref readonly var action = ref rig.Get<CombatActionComponent>();
        if (action.State is not (CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery))
        {
            // The move is over: the legs' knees go back to the solver's own bend.
            if (ev.Stage == PoseEvaluationStage.IkOverrides && _poledRigs.Remove(rig)) ClearLegPoles(rig);
            return;
        }

        var weapon = _weaponry.CurrentWeapon(rig);
        var attack = CombatActionSystem.CurrentAttack(weapon, action);
        if (attack == null) return;
        if (weapon != null && weapon.IsPoseGraph)
        {
            if (ev.Stage == PoseEvaluationStage.OverlayPose) ApplyGraph(rig, ev, weapon, action);
            else if (ev.Stage == PoseEvaluationStage.IkOverrides) PlaceTargets(rig, attack, ev);
            return;
        }
        if (attack.Upper == null && attack.Lower == null && !attack.HasChain) return;

        if (attack.HasChain)
        {
            if (ev.Stage == PoseEvaluationStage.OverlayPose) ApplyChain(rig, ev, attack, action);
            else if (ev.Stage == PoseEvaluationStage.IkOverrides) PlaceTargets(rig, attack, ev);
            return;
        }

        switch (ev.Stage)
        {
            case PoseEvaluationStage.OverlayPose:
                Weights(action, out float windup, out float strike, out float follow);
                Apply(ev, attack.Upper, windup, strike, follow, attack.Lower == null ? (Func<string, bool>)RigPoseMath.IsUpperBodyAndHips : RigPoseMath.IsUpperBody);
                Apply(ev, attack.Lower, windup, strike, follow, RigPoseMath.IsLegsLayer);
                Last = (windup, strike * (1f + follow * (attack.Upper?.Overshoot ?? attack.Lower?.Overshoot ?? 0f)), attack.Upper != null, attack.Lower != null);
                break;

            case PoseEvaluationStage.IkOverrides:
                PlaceTargets(rig, attack, ev);
                break;
        }
    }

    /// <summary>
    /// Phase weights for the current action state: <paramref name="windup"/> for the windup pose, <paramref name="strike"/>
    /// for the strike pose blended over it, and <paramref name="follow"/> (0..1) for how much of the overshoot to add.
    /// </summary>
    public static void Weights(in CombatActionComponent a, out float windup, out float strike, out float follow)
    {
        float t = a.StateLength > 1e-4f ? Math.Clamp(a.StateTime / a.StateLength, 0f, 1f) : 1f;
        windup = strike = follow = 0f;
        switch (a.State)
        {
            case CombatActionState.Windup:
                windup = Smooth(t);
                break;
            case CombatActionState.Active:
                // The strike lands over the first 75% of the active window and holds (eased, so the fist accelerates
                // out of the windup instead of jumping to the extended key).
                windup = 1f;
                strike = Smooth(Math.Clamp(t / 0.75f, 0f, 1f));
                break;
            case CombatActionState.Recovery:
                // Follow-through, then out to locomotion: the strike holds (and overshoots along windup -> strike) over the
                // first FollowHold of the recovery before it eases back. The windup fades with the strike: it sits under it,
                // so it only shows on bones the strike pose leaves alone.
                float fade = RecoveryFade(t);
                windup = strike = fade;
                follow = MathF.Sin(MathF.PI * Math.Clamp(t / (FollowHold + 0.2f), 0f, 1f));
                break;
        }
    }

    /// <summary>
    /// How much a melee move owns the upper body (0..1), for layers that would otherwise sit over it (the guard): it rises
    /// with the windup (at once for a linked move, which carries on from the last one), is whole through the strike and a
    /// bind, and falls away over the recovery as the move eases back to the stance.
    /// </summary>
    public static float UpperCover(in CombatActionComponent a)
    {
        float t = a.StateLength > 1e-4f ? Math.Clamp(a.StateTime / a.StateLength, 0f, 1f) : 1f;
        return a.State switch
        {
            CombatActionState.Windup => a.ChainCount > 1 ? 1f : Smooth(t),
            CombatActionState.Active => 1f,
            CombatActionState.Recovery => RecoveryFade(t),
            _ => 0f,
        };
    }

    private void Apply(in PoseEvaluationEvent ev, AttackPoseOverride? half, float windup, float strike, float follow, Func<string, bool> mask)
    {
        if (half == null || half.Weight <= 0f) return;
        if (windup > 0f && half.Windup.IsValid)
            ev.Blend(half.Windup, windup * half.Weight, mask);
        if (strike > 0f && half.Strike.IsValid)
            ev.Blend(half.Strike, strike * (1f + half.Overshoot * follow) * half.Weight, mask);
    }

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    /// <summary>Share of the recovery the strike holds for (the follow-through) before it eases back to the stance.</summary>
    public const float FollowHold = 0.3f;

    private static float RecoveryFade(float t) => 1f - Smooth(Math.Clamp((t - FollowHold) / (1f - FollowHold), 0f, 1f));

    /// <summary>Effector bone of a limb.</summary>
    /// <summary>The limb an attack strikes with on this body: a left-handed weapon swings from the left arm.</summary>
    public static AttackLimb LimbOf(Entity rig, AttackDefinition attack) =>
        attack.Limb switch
        {
            AttackLimb.HandR when HandsComponent.LeadsLeft(rig) => AttackLimb.HandL,
            AttackLimb.ElbowR when HandsComponent.LeadsLeft(rig) => AttackLimb.ElbowL,
            _ => attack.Limb,
        };

    public static string EffectorBone(AttackLimb limb) => limb switch
    {
        AttackLimb.HandL => "hand.L",
        AttackLimb.FootR => "foot.R",
        AttackLimb.FootL => "foot.L",
        // A knee strikes with the knee (the shin's head), an elbow with the elbow (the forearm's head).
        AttackLimb.KneeR => "shin.R",
        AttackLimb.KneeL => "shin.L",
        AttackLimb.ElbowR => "forearm.R",
        AttackLimb.ElbowL => "forearm.L",
        _ => "hand.R",
    };

    /// <summary>The bone the limb swings from (shoulder joint or hip joint).</summary>
    public static string RootBone(AttackLimb limb) => limb switch
    {
        AttackLimb.HandL or AttackLimb.ElbowL => "upper_arm.L",
        AttackLimb.FootR or AttackLimb.KneeR => "thigh.R",
        AttackLimb.FootL or AttackLimb.KneeL => "thigh.L",
        _ => "upper_arm.R",
    };

    private readonly Dictionary<string, BonePoseSample> _strikeWorking = new(StringComparer.Ordinal);

    /// <summary>
    /// Where the attack's limb is at a point of the strike, in world space: the joint it swings from (shoulder or hip) and
    /// its effector (hand or foot), with the windup pose at full weight and the strike pose at <paramref name="strike"/>
    /// over the rig's rest pose. Worked from the pose assets rather than last frame's bones, so the hit follows the strike
    /// exactly whatever the frame rate. False if the rig has no rest pose or no such limb.
    /// </summary>
    public bool TryStrikeLimb(Entity rig, AttackDefinition attack, in CombatActionComponent action, out Vector3D<double> root, out Vector3D<double> tip)
    {
        if (!attack.HasChain)
        {
            Weights(action, out _, out float strike, out _);
            if (!TryStrikeLimb(rig, attack, strike, out root, out tip)) return false;
            // Strike targeting: the limb bends onto the vital spot as the blow goes out.
            tip += CombatActionSystem.AimShift(rig, action, strike).ToDouble();
            return true;
        }
        root = tip = default;
        var rest = _evaluation.GetRestPose(rig);
        if (rest == null || rest.Count == 0) return false;
        _bones = SkeletonHierarchy.BoneMap(rig);
        if (!_bones.TryGetValue(RootBone(LimbOf(rig, attack)), out Entity rootBone) || !_bones.TryGetValue(EffectorBone(LimbOf(rig, attack)), out Entity tipBone))
            return false;
        PoseMath.CopyInto(_strikeWorking, rest);
        float time = AttackChain.ChainTime(attack, action.State, action.StateTime);
        AttackChain.Sample(attack, time, out int from, out int to, out float w);
        BlendChain(_strikeWorking, new PoseLookup(_poses, _evaluation.GetBakedPoses(rig), HandsComponent.LeadsLeft(rig)), attack, from, to, w, default);
        root = RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, rootBone, _strikeWorking));
        tip = RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, tipBone, _strikeWorking));
        LowerOntoDown(rig, attack, root, ref tip);
        return IsFinite(root) && IsFinite(tip);
    }

    public bool TryStrikeLimb(Entity rig, AttackDefinition attack, float strike, out Vector3D<double> root, out Vector3D<double> tip)
    {
        if (!TryStrikeBones(rig, attack, strike, RootBone(LimbOf(rig, attack)), EffectorBone(LimbOf(rig, attack)), out root, out tip)) return false;
        LowerOntoDown(rig, attack, root, ref tip);
        return IsFinite(root) && IsFinite(tip);
    }

    /// <summary>The joint a striking bone swings from: a fist from the elbow, a foot from the knee, an elbow from the
    /// shoulder, a knee from the hip, the head from the neck.</summary>
    public static string StrikeRootBone(string bone) => bone switch
    {
        "hand.L" => "forearm.L",
        "hand.R" => "forearm.R",
        "foot.L" => "shin.L",
        "foot.R" => "shin.R",
        "forearm.L" => "upper_arm.L",
        "forearm.R" => "upper_arm.R",
        "shin.L" => "thigh.L",
        "shin.R" => "thigh.R",
        "head" => "neck",
        _ => "chest",
    };

    /// <summary>
    /// A strike pose's limb at this point of the strike (world): the joint it swings from and the striking bone, posed as
    /// <see cref="TryStrikeLimb(Entity, AttackDefinition, float, out Vector3D{double}, out Vector3D{double})"/> poses it,
    /// with a fist or foot carried onto the vital spot plus its offset by the aim (in step with the strike).
    /// </summary>
    public bool TryStrikeBone(Entity rig, AttackDefinition attack, in CombatActionComponent action, PoseStrikeEffector limb, out Vector3D<double> root, out Vector3D<double> tip)
    {
        Weights(action, out _, out float strike, out _);
        if (!TryStrikeBones(rig, attack, strike, StrikeRootBone(limb.Bone), limb.Bone, out root, out tip)) return false;
        // A kick at a body on the floor comes down onto it (as the posed leg does): the foot's sweep is lowered the same
        // way, worked from the hip, and the shin behind it goes down with it.
        if (limb.Bone == EffectorBone(LimbOf(rig, attack)) && LimbOf(rig, attack) is AttackLimb.FootL or AttackLimb.FootR
            && TryStrikeBones(rig, attack, strike, RootBone(LimbOf(rig, attack)), limb.Bone, out var hip, out var foot))
        {
            var lowered = foot;
            if (LowerOntoDown(rig, attack, hip, ref lowered)) { var drop = lowered - foot; tip += drop; root += drop; }
        }
        if (action.PoseAim && StrikePoseSystem.Steerable(rig, limb.Bone))
        {
            float k = Math.Clamp(action.AimWeight * Math.Clamp(strike, 0f, 1f), 0f, 1f);
            tip += (CombatActionSystem.PoseAimHand(rig, action, limb) - tip) * k;
        }
        return IsFinite(root) && IsFinite(tip);
    }

    private bool TryStrikeBones(Entity rig, AttackDefinition attack, float strike, string rootName, string tipName, out Vector3D<double> root, out Vector3D<double> tip)
    {
        root = tip = default;
        var rest = _evaluation.GetRestPose(rig);
        if (rest == null || rest.Count == 0) return false;
        _bones = SkeletonHierarchy.BoneMap(rig);
        if (!_bones.TryGetValue(rootName, out Entity rootBone) || !_bones.TryGetValue(tipName, out Entity tipBone))
            return false;

        PoseMath.CopyInto(_strikeWorking, rest);
        if (attack.Pose.IsValid || attack.HasLegs)
        {
            // Pose graph: from the pose it comes from (the windup, or wherever it was), out to the strike's pose.
            var w = _weaponry.CurrentWeapon(rig);
            AttackDefinition? from = null;
            if (w != null && w.IsPoseGraph && rig.Has<CombatActionComponent>())
            {
                ref readonly var act = ref rig.Get<CombatActionComponent>();
                int fi = act.State == CombatActionState.Windup ? act.PoseTo : act.PoseFrom;
                if (fi >= 0 && fi < w.PoseGraph.Count && !ReferenceEquals(w.PoseGraph[fi], attack)) from = w.PoseGraph[fi];
                from ??= CombatActionSystem.GuardNodeOf(w, act);
            }
            if (from != null) BlendNode(_strikeWorking, new PoseLookup(_poses, _evaluation.GetBakedPoses(rig), HandsComponent.LeadsLeft(rig)), from, 1f);
            BlendNode(_strikeWorking, new PoseLookup(_poses, _evaluation.GetBakedPoses(rig), HandsComponent.LeadsLeft(rig)), attack, strike);
        }
        else
            foreach (var (half, mask) in new[] { (attack.Upper, attack.Lower == null ? (Func<string, bool>)RigPoseMath.IsUpperBodyAndHips : RigPoseMath.IsUpperBody), (attack.Lower, RigPoseMath.IsLegsLayer) })
            {
                if (half == null) continue;
                var lookup = new PoseLookup(_poses, _evaluation.GetBakedPoses(rig), HandsComponent.LeadsLeft(rig));
                if (half.Windup.IsValid && lookup.TryGet(half.Windup, out var w)) RigPoseMath.BlendMasked(_strikeWorking, w, half.Weight, mask);
                if (half.Strike.IsValid && lookup.TryGet(half.Strike, out var s)) RigPoseMath.BlendMasked(_strikeWorking, s, strike * half.Weight, mask);
            }
        root = RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, rootBone, _strikeWorking));
        tip = RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, tipBone, _strikeWorking));
        return IsFinite(root) && IsFinite(tip);
    }

    /// <summary>Height (m) above the downed body's pelvis the kick aims at.</summary>
    public float DownAimLift = 0.08f;

    /// <summary>
    /// A kick at a body lying on the floor (the move's <see cref="CombatActionComponent.StrikeTarget"/> is down): the foot's
    /// posed path is brought down onto it. Its height above the floor is scaled so that hip height lands at the body, and
    /// the leg keeps the extension the pose gives it, pointing down toward the lowered spot. Returns false (tip unchanged)
    /// for any other strike.
    /// </summary>
    public bool LowerOntoDown(Entity rig, AttackDefinition attack, Vector3D<double> root, ref Vector3D<double> tip)
    {
        if (attack.Limb is not (AttackLimb.FootL or AttackLimb.FootR) || !rig.Has<CombatActionComponent>() || !rig.Has<TransformComponent>()) return false;
        var target = rig.Get<CombatActionComponent>().StrikeTarget;
        if (target == Entity.Null || !SkeletonHierarchy.IsAlive(target) || !CombatActionSystem.IsDown(target)) return false;
        var body = target.Get<RagdollComponent>();
        if (!body.HasRootBody) return false;
        var t = rig.Get<TransformComponent>();
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, t.Rotation));
        Vector3 rootRel = (root - t.Position).ToFloat(), tipRel = (tip - t.Position).ToFloat();
        float hipH = Vector3.Dot(rootRel, up), tipH = Vector3.Dot(tipRel, up);
        if (hipH < 0.2f) return false;
        float aimH = Math.Clamp(Vector3.Dot((body.RootBodyPosition - t.Position).ToFloat(), up) + DownAimLift, 0.05f, hipH * 0.8f);
        float newH = tipH * (aimH / hipH);
        if (newH >= tipH) return false;
        Vector3 lowered = tipRel - up * (tipH - newH);
        Vector3 leg = lowered - rootRel;
        float len = (tipRel - rootRel).Length();
        if (leg.LengthSquared() < 1e-6f || len < 1e-3f) return false;
        Vector3 newTip = rootRel + Vector3.Normalize(leg) * len;
        tip = t.Position + newTip.ToDouble();
        LastDownKickTip = tip;
        return true;
    }

    /// <summary>Last lowered kick tip (tests, debug).</summary>
    public Vector3D<double> LastDownKickTip;

    private static bool IsFinite(in Vector3D<double> v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    /// <summary>How far (m) the last landed strike's limb target was pulled back to the contact (tests, debug).</summary>
    public float LastContactClamp;

    private readonly HashSet<Entity> _poledRigs = new();

    /// <summary>The pole vector the move's pose authors for a foot's chain (its knee bends toward it), in the world; mirrored with the pose.</summary>
    private bool LegPole(Entity rig, AttackDefinition node, string foot, out Vector3D<double> pole)
    {
        pole = default;
        if (!node.Pose.IsValid || node.Pose.Id is not { Length: > 0 } id) return false;
        if (HandsComponent.LeadsLeft(rig)) id = PoseCache.MirroredId(id);
        _poses.TryGet(id, out _); // loads (and registers a mirror)
        var proto = Proto.TryIndex<PosePrototype>(id);
        var effector = proto?.Effectors.FirstOrDefault(x => x != null && x.Bone == foot && x.Pole.HasValue);
        if (effector == null) return false;
        pole = RigPoseMath.ToWorld(rig, effector.Pole!.Value);
        return IsFinite(pole);
    }

    private void ClearLegPoles(Entity rig)
    {
        if (!rig.Has<FabrikChainSourceComponent>() || rig.Get<FabrikChainSourceComponent>().Chains is not { } chains) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (chains[i].EndEffectorBone is not ("foot.L" or "foot.R") || !chains[i].HasPole) continue;
            var spec = chains[i];
            spec.HasPole = false;
            chains[i] = spec;
        }
    }

    /// <summary>Moves the FABRIK targets of the limbs the override poses onto the posed effectors.</summary>
    private void PlaceTargets(Entity rig, AttackDefinition attack, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<FabrikChainSourceComponent>()) return;
        var chains = rig.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;

        _bones = SkeletonHierarchy.BoneMap(rig);
        string striker = EffectorBone(LimbOf(rig, attack));
        // A strike pose aims every fist or foot it stores (a clap: both hands) at the vital spot plus its offset.
        var poseStrike = !attack.HasChain && rig.Has<CombatActionComponent>() && rig.Get<CombatActionComponent>().PoseAim ? _strikePoses.PoseStrikeOf(attack) : null;
        for (int i = 0; i < chains.Count; i++)
        {
            string name = chains[i].EndEffectorBone;
            bool arm = name is "hand.L" or "hand.R", leg = name is "foot.L" or "foot.R";
            bool upper = attack.Upper != null || attack.Pose.IsValid, lower = attack.Lower != null || attack.HasLegs;
            if (attack.HasChain)
                foreach (var step in attack.Steps)
                {
                    upper |= step.Body != AttackBody.Lower;
                    lower |= step.Body != AttackBody.Upper || step.Legs.IsValid;
                }
            var aimed = poseStrike?.Effectors.FirstOrDefault(x => x.Bone == name);
            // A foot is only claimed when it strikes (a kick) or is aimed: the other foot stays on the gait's target, planted on the
            // ground (TurnStepAnimationSystem), instead of being pinned to the body by the pose, which slid it over the floor.
            bool posed = name == striker || (arm && upper) || (leg && lower && attack.HasChain) || aimed != null;
            // The legs take their knees' direction from the pose (its effector's pole), whether or not the foot itself is posed.
            if (leg && LegPole(rig, attack, name, out var legPole))
            {
                var poled = chains[i];
                poled.HasPole = true; poled.PolePosition = legPole;
                chains[i] = poled;
                _poledRigs.Add(rig);
            }
            if (!posed || !_bones.TryGetValue(name, out Entity bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            Vector3 local = RigPoseMath.CharPosition(rig, bone, ev.WorkingBones);
            if (!float.IsFinite(local.X) || !float.IsFinite(local.Y) || !float.IsFinite(local.Z)) continue;
            var spec = chains[i];
            spec.TargetPosition = RigPoseMath.ToWorld(rig, local); spec.Claimed = true;
            // Strike targeting: the striking fist or foot is solved toward the vital spot it is after, in step with the strike.
            if (aimed != null)
            {
                ref readonly var actP = ref rig.Get<CombatActionComponent>();
                Weights(actP, out _, out float strikeP, out _);
                float k = Math.Clamp(actP.AimWeight * Math.Clamp(strikeP, 0f, 1f), 0f, 1f);
                spec.TargetPosition += (CombatActionSystem.PoseAimHand(rig, actP, aimed) - spec.TargetPosition) * k;
            }
            else if (name == striker && !attack.HasChain && rig.Has<CombatActionComponent>())
            {
                ref readonly var act0 = ref rig.Get<CombatActionComponent>();
                Weights(act0, out _, out float strikeW, out _);
                spec.TargetPosition += CombatActionSystem.AimShift(rig, act0, strikeW).ToDouble();
            }
            // Kicking down at a body on the floor: the foot comes down onto it.
            if (name == striker && _bones.TryGetValue(RootBone(LimbOf(rig, attack)), out var hipBone))
            {
                var hip = RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, hipBone, ev.WorkingBones));
                var lowered = spec.TargetPosition;
                if (LowerOntoDown(rig, attack, hip, ref lowered)) spec.TargetPosition = lowered;
            }
            // Landed: the fist (or foot) stops on the body it hit, driving a little into it (the follow-through), instead of
            // reaching through it when the bodies are close. The arm bends to suit.
            if (name == striker && _contacts.TryContact(rig, out var contact, out var along))
            {
                var stop = contact + new Vector3D<double>(along.X, along.Y, along.Z) * _contacts.FollowThroughDepth(rig);
                double past = Vector3D.Dot(spec.TargetPosition - stop, new Vector3D<double>(along.X, along.Y, along.Z));
                // The hold lets go with the move's own fade over the recovery, so the limb doesn't jump back to the stance
                // when the move ends (up close the stance itself overlaps the opponent).
                if (rig.Has<CombatActionComponent>())
                {
                    ref readonly var act = ref rig.Get<CombatActionComponent>();
                    if (act.State == CombatActionState.Recovery)
                        past *= RecoveryFade(act.StateLength > 1e-4f ? Math.Clamp(act.StateTime / act.StateLength, 0f, 1f) : 1f);
                }
                if (past > 0) spec.TargetPosition -= new Vector3D<double>(along.X, along.Y, along.Z) * past;
                LastContactClamp = (float)Math.Max(0, past);
            }
            // Knocked off its line by a parry: the weapon (or fist) is where the pose puts it plus its second-order offset.
            if (name == striker)
            {
                var knocked = _bladeContact.WeaponOffsetOf(rig, LimbOf(rig, attack));
                if (knocked != Vector3.Zero) spec.TargetPosition += new Vector3D<double>(knocked.X, knocked.Y, knocked.Z);
            }
            chains[i] = spec;
        }
    }

    // =========================================================================================================
    // Pose graph
    // =========================================================================================================

    /// <summary>Last pose graph blend (tests, debug): from, to and the weight of the pose being moved to.</summary>
    public (string From, string To, float Weight) LastGraph = (string.Empty, string.Empty, 0f);

    /// <summary>Blends a pose graph node over the working pose: its pose on the upper body, its leg pose on the legs.</summary>
    private static void BlendNode(Dictionary<string, BonePoseSample> working, PoseLookup poses, AttackDefinition node, float weight)
    {
        if (weight <= 0f) return;
        if (node.Pose.IsValid && poses.TryGet(node.Pose, out var top)) RigPoseMath.BlendMasked(working, top, weight, node.HasLegs ? (Func<string, bool>)RigPoseMath.IsUpperBody : RigPoseMath.IsUpperBodyAndHips);
        if (node.HasLegs && poses.TryGet(node.LegsPose, out var legs)) RigPoseMath.BlendMasked(working, legs, weight, RigPoseMath.IsLegsLayer);
    }

    /// <summary>
    /// Pose graph: the body moves from one pose to the next. Into a windup or a strike, the pose it is coming from blends
    /// into the one it is going to (a strike eases out over the first 75% of its window, so the fist accelerates). Once a
    /// strike is out it holds for the node's hold and, with nothing pressed, eases back: into a recovery pose, or out to the
    /// guard stance underneath.
    /// </summary>
    private void ApplyGraph(Entity rig, in PoseEvaluationEvent ev, CombatWeaponPrototype w, in CombatActionComponent a)
    {
        w.ResolveGraph();
        var guard = CombatActionSystem.GuardNodeOf(w, a);
        AttackDefinition? Node(int i) => i >= 0 && i < w.PoseGraph.Count ? w.PoseGraph[i] : null;
        var from = Node(a.PoseFrom) ?? guard;
        var to = Node(a.PoseTo) ?? CombatActionSystem.CurrentAttack(w, a);
        if (to == null) return;
        float t = a.StateLength > 1e-4f ? Math.Clamp(a.StateTime / a.StateLength, 0f, 1f) : 1f;
        switch (a.State)
        {
            case CombatActionState.Windup:
                if (from != null) BlendNode(ev.WorkingBones, ev.Lookup, from, 1f);
                BlendNode(ev.WorkingBones, ev.Lookup, to, Smooth(t));
                LastGraph = (from?.Name ?? string.Empty, to.Name, Smooth(t));
                break;
            case CombatActionState.Active:
                if (from != null) BlendNode(ev.WorkingBones, ev.Lookup, from, 1f);
                BlendNode(ev.WorkingBones, ev.Lookup, to, Smooth(Math.Clamp(t / 0.75f, 0f, 1f)));
                LastGraph = (from?.Name ?? string.Empty, to.Name, Smooth(Math.Clamp(t / 0.75f, 0f, 1f)));
                break;
            case CombatActionState.Recovery:
            {
                float len = MathF.Max(1e-3f, a.StateLength);
                float hold = MathF.Min(to.Hold, len * 0.9f);
                float back = Smooth(Math.Clamp((a.StateTime - hold) / MathF.Max(1e-3f, len - hold), 0f, 1f));
                var ret = w.ReturnNode(to, guard);
                if (ret != null && ret.Stage != PoseStage.Guard)
                {
                    // Into a recovery pose.
                    BlendNode(ev.WorkingBones, ev.Lookup, to, 1f);
                    BlendNode(ev.WorkingBones, ev.Lookup, ret, back);
                }
                else
                {
                    // Back to the guard: the strike eases out over the guard stance underneath it.
                    if (from != null && from.Stage != PoseStage.Guard) BlendNode(ev.WorkingBones, ev.Lookup, from, 1f - back);
                    BlendNode(ev.WorkingBones, ev.Lookup, to, 1f - back);
                }
                LastGraph = (to.Name, ret?.Name ?? string.Empty, back);
                break;
            }
        }
        Last = (a.State == CombatActionState.Windup ? Smooth(t) : 1f, a.State == CombatActionState.Active ? Smooth(Math.Clamp(t / 0.75f, 0f, 1f)) : 0f, to.Pose.IsValid, to.HasLegs);
    }

    // =========================================================================================================
    // Pose chains
    // =========================================================================================================

    /// <summary>Last evaluated chain point (tests, debug): the step blended from (-1 = locomotion), to (-1 = back to
    /// locomotion), the eased weight, and the authored chain time.</summary>
    public (int From, int To, float Weight, float Time) LastChain = (-1, -1, 0f, 0f);

    /// <summary>The pose a rig's previous chain was leaving when a new attack took over, faded out under the new chain's first step.</summary>
    private readonly record struct Carry(AttackPoseStep Step, float Weight);

    private readonly RigMap<(AttackDefinition Attack, int From, int To, float Weight)> _lastChain = new();
    private readonly RigMap<Carry> _carry = new();

    private static Func<string, bool> MaskOf(AttackBody body) => body switch
    {
        AttackBody.Upper => RigPoseMath.IsUpperBodyAndHips,
        AttackBody.Lower => RigPoseMath.IsLegsLayer,
        _ => FullBody,
    };

    private static readonly Func<string, bool> FullBody = RigPoseMath.IsFullBody;

    /// <summary>
    /// Plays the attack's pose chain over the working pose. Each step blends in from the step before it (the first from
    /// locomotion) over its own duration and ease; after the last step the chain eases back to locomotion over
    /// <see cref="AttackDefinition.Return"/>. A combo link that starts while the previous chain is still showing fades the
    /// previous pose out under the new first step instead of snapping to locomotion.
    /// </summary>
    private void ApplyChain(Entity rig, in PoseEvaluationEvent ev, AttackDefinition attack, in CombatActionComponent action)
    {
        float time = AttackChain.ChainTime(attack, action.State, action.StateTime);
        AttackChain.Sample(attack, time, out int from, out int to, out float w);

        if (_lastChain.TryGetValue(rig, out var last) && !ReferenceEquals(last.Attack, attack))
        {
            // A new attack took over: carry what the old chain was showing.
            var steps = last.Attack.Steps;
            if (last.To >= 0 && last.To < steps.Count) _carry[rig] = new Carry(steps[last.To], last.Weight);
            else if (last.To < 0 && last.From >= 0 && last.From < steps.Count) _carry[rig] = new Carry(steps[last.From], 1f - last.Weight);
            else _carry.Remove(rig);
        }
        if (from >= 0) _carry.Remove(rig);
        Carry carry = _carry.TryGetValue(rig, out var c) ? c : default;

        BlendChain(ev.WorkingBones, ev.Lookup, attack, from, to, w, carry);
        _lastChain[rig] = (attack, from, to, w);
        LastChain = (from, to, w, time);
        Last = (0f, to >= 0 && attack.Steps[to].Strike ? w : 0f, true, true);
    }

    private static void BlendChain(Dictionary<string, BonePoseSample> working, PoseLookup poses, AttackDefinition attack, int from, int to, float w, Carry carry)
    {
        var steps = attack.Steps;
        if (to >= 0)
        {
            if (from >= 0) BlendStep(working, poses, steps[from], 1f);
            else if (carry.Step != null) BlendStep(working, poses, carry.Step, carry.Weight * (1f - w));
            BlendStep(working, poses, steps[to], w);
        }
        else if (from >= 0)
        {
            BlendStep(working, poses, steps[from], 1f - w);
        }
    }

    private static void BlendStep(Dictionary<string, BonePoseSample> working, PoseLookup poses, AttackPoseStep step, float weight)
    {
        if (weight <= 0f) return;
        if (step.Legs.IsValid)
        {
            if (step.Pose.IsValid && poses.TryGet(step.Pose, out var top)) RigPoseMath.BlendMasked(working, top, weight * step.Weight, RigPoseMath.IsUpperBody);
            if (poses.TryGet(step.Legs, out var legs)) RigPoseMath.BlendMasked(working, legs, weight * step.Weight, RigPoseMath.IsLegsLayer);
            return;
        }
        if (step.Pose.IsValid && poses.TryGet(step.Pose, out var pose)) RigPoseMath.BlendMasked(working, pose, weight * step.Weight, MaskOf(step.Body));
    }
}
