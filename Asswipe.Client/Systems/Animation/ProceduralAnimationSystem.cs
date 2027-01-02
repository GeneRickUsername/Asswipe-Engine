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
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Systems.Ocean;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Unified pure-procedural character animation system (zero authored locomotion/crouch/crawl keyframes).
///
/// <para><b>Stage 1</b> implements continuous parametric curves for:
/// <list type="bullet">
/// <item><b>Walk, Jog, Run</b>: ground-synced surveyor wheel, inverted-pendulum to SLIP pelvis bounce, lateral weight transfer,
/// pelvic yaw &amp; hip drop, thoracic counter-rotation, speed-scaled forward lean, contralateral arm swing with speed-scaled
/// elbow flexion, minimum-jerk feet, and dynamic ankle dorsiflexion/plantarflexion.</item>
/// <item><b>Crouch &amp; Crouch-Move</b>: dynamic pelvis lowering, forward torso pitch, outward-splayed knees, widened stealth
/// stride with flattened bounce, and tucked arms — with full ground-surface IK conformance.</item>
/// <item><b>Front Crawl &amp; Back Crawl</b>: prone leopard/low crawl (explicit elbows &amp; frog-drawn knees + spinal S-wave)
/// and supine back crawl (rear elbows/forearms &amp; elevated bent-knee heel drive), plus amputated-leg crawl fallback.</item>
/// </list></para>
/// </summary>
public sealed partial class ProceduralAnimationSystem : EntitySystem
{
    private readonly QueryDescription _locoQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, SkeletonComponent, ProceduralLocomotionComponent>();

    [Dependency] private RigGroundingSystem _grounding = default!;
    [Dependency] private GuardAnimationSystem _guards = default!;
    [Dependency] private DefenseAnimationSystem _defense = default!;
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private Asswipe.Client.Systems.Combat.WeaponDynamicsSystem _weaponDynamics = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 10;

    private readonly List<Entity> _rigs = new();
    private readonly List<Entity> _invalidRigs = new();
    public readonly record struct RigBodyMetrics(
        float HipX, float HipY, float FootY, float FootZ,
        float LegLength, float TorsoLength, float ArmLength,
        float ShoulderHalfWidth, float HeadFromShoulder);

    private readonly RigMap<float> _sideStepWeight = new();
    private readonly RigMap<(Entity Rig, string Bone), float> _poseLocks = new(k => k.Rig);
    private readonly RigMap<(Quaternion Was, Vector3 Rate)> _turning = new();
    private readonly RigMap<RigBodyMetrics> _rigMetrics = new();
    private float _elapsedTime;

    /// <summary>Seconds a limb takes to hand over between procedural pose lock and world IK.</summary>
    public float PoseLockTime = 0.16f;

    /// <summary>Procedural limp tuning for injured legs.</summary>
    public float LimpStrideCut { get; set; } = 0.55f;
    public float LimpStepAngle { get; set; } = 28f;
    public float LimpWiden { get; set; } = 0.07f;
    public float LimpStanceCut { get; set; } = 0.15f;
    public float LimpFrom { get; set; } = 0.7f;
    public float LimpFull { get; set; } = 0.15f;

    public override void Update(float deltaTime)
    {
        if (!float.IsNormal(deltaTime) || deltaTime <= 0f) return;
        float dt = MathF.Min(deltaTime, 0.1f);
        _elapsedTime += dt;

        foreach (var rig in _invalidRigs)
        {
            if (SkeletonHierarchy.IsAlive(rig) && rig.Has<ProceduralLocomotionComponent>())
                RemoveComponent<ProceduralLocomotionComponent>(rig);
        }
        _invalidRigs.Clear();

        _rigs.Clear();
        Core.World.Query(in _locoQueryDesc, (Entity rig) => _rigs.Add(rig));

        foreach (var rootEntity in _rigs)
        {
            if (!SkeletonHierarchy.IsAlive(rootEntity)) continue;
            if (!rootEntity.Has<FabrikChainSourceComponent>())
                AddComponent(rootEntity, new FabrikChainSourceComponent { Chains = new List<FabrikChainSpec>() });

            float walkSpeed = 2.2f, runSpeed = 7.8f, speedRespHz = 5.0f, leanTurn = 0f;
            bool crawling = false;
            if (rootEntity.Has<CombatMovementComponent>())
            {
                ref readonly var mv = ref rootEntity.Get<CombatMovementComponent>();
                walkSpeed = mv.WalkSpeed;
                runSpeed = mv.RunSpeed;
                leanTurn = Math.Clamp(mv.LeanTurnIntensity, 0f, 1f);
                crawling = mv.CrawlWeight > 0.35f || mv.Mode == MovementMode.Crawl;
            }
            if (rootEntity.Has<ProceduralMotionConfigComponent>())
            {
                float cfgHz = rootEntity.Get<ProceduralMotionConfigComponent>().GaitSpeedResponseHz;
                if (cfgHz > 0.5f) speedRespHz = cfgHz;
            }
            if (rootEntity.Has<LostLegsComponent>() && rootEntity.Get<LostLegsComponent>().Crawl > 0.35f)
                crawling = true;

            AdvanceCycle(ref rootEntity.Get<ProceduralLocomotionComponent>(), dt, walkSpeed, runSpeed, crawling, speedRespHz, leanTurn);
            StepSwimState(rootEntity, dt);
        }
    }

    /// <summary>Advances speed smoothing spring, stride fade spring, continuous stride scale, and ground-synced surveyor phase.</summary>
    public static void AdvanceCycle(ref ProceduralLocomotionComponent loco, float dt, float walkSpeed = 2.2f, float runSpeed = 7.8f, bool crawling = false, float speedResponseHz = 5.0f, float leanTurnIntensity = 0f)
    {
        float speed = float.IsFinite(loco.MoveSpeed) ? MathF.Max(0f, loco.MoveSpeed) : 0f;
        bool isMoving = speed > 0.01f;

        float respFreq = MathF.Max(MathF.Max(3.5f, speedResponseHz), loco.TierBlend.Frequency);
        SpringDamper.Step(ref loco.SmoothedSpeed, ref loco.SpeedVelocity, speed, respFreq, MathF.Max(0.75f, loco.TierBlend.DampingRatio), dt);
        if (loco.SmoothedSpeed < 0f) loco.SmoothedSpeed = 0f;

        float idle = MathF.Max(loco.IdleSpeed, 1e-3f);
        float amountTarget = isMoving ? 1f : 0f;
        SpringDamper.Step(ref loco.StrideAmount, ref loco.StrideAmountVelocity, amountTarget, MathF.Max(respFreq * 1.1f, 4.5f), 1f, dt);
        loco.StrideAmount = Math.Clamp(loco.StrideAmount, 0f, 1f);
        if (!isMoving && loco.SmoothedSpeed < idle && loco.StrideAmount < 0.001f) loco.StrideAmount = 0f;

        float sneak = Math.Clamp(float.IsFinite(loco.Sneak) ? loco.Sneak : 0f, 0f, 1f);
        // MGSV centrifugal lean-turning shortens stride length so ground-synced steps become visibly quicker and tighter!
        float leanStepFactor = 1f - 0.24f * Math.Clamp(leanTurnIntensity, 0f, 1f);
        loco.StrideScale = ParametricGaitModel.ComputeStrideScale(loco.SmoothedSpeed, walkSpeed, runSpeed, sneak) * leanStepFactor;

        float stride = ReferenceStride(loco.Limbs) * loco.StrideScale * SideStrideFactor(in loco);
        float advance;
        if (loco.SyncPhaseToGroundTravel && (stride > 1e-3f || loco.CycleLengthOverride > 1e-3f || crawling))
        {
            float travel = loco.TravelFed ? MathF.Max(0f, loco.PendingTravel) : speed * dt;
            // Crawl cycle covers ~0.72 m per full contralateral elbow+knee cycle;
            // Bipedal stance sweeps `stride` over [0, duty), so exact zero-slip ground travel per full cycle is `stride / duty`
            // (equals 2*stride at Walk duty=0.50, and ~3.125*stride at Sprint duty=0.32 with double-float flight!).
            float duty = ParametricGaitModel.ComputeStanceDutyForSpeed(loco.SmoothedSpeed, walkSpeed, runSpeed, sneak);
            float cycleLength = crawling ? 0.72f : (loco.CycleLengthOverride > 1e-3f ? loco.CycleLengthOverride : stride / MathF.Max(0.25f, duty));
            advance = travel / MathF.Max(0.15f, cycleLength);
            if (loco.Reverse) advance = -advance;
        }
        else
        {
            float rate = isMoving ? loco.CycleSpeed * MathF.Max(0.25f, speed) : 0f;
            advance = dt * rate * (loco.Reverse ? -1f : 1f);
        }
        loco.PendingTravel = 0f;
        loco.CurrentPhase = ParametricGaitModel.Wrap01(loco.CurrentPhase + advance);

        // Remember whichever leg is leading while actively moving so Stand, Crouch, Prone, and Supine idles
        // settle naturally onto that exact lead leg (left OR right!) without snapping back to a hardcoded side.
        if (loco.IdleLeadSign == 0f) loco.IdleLeadSign = 1f;
        if (isMoving && speed > 0.08f && loco.StrideAmount > 0.10f)
        {
            float cosLead = MathF.Cos(loco.CurrentPhase * MathF.Tau);
            if (MathF.Abs(cosLead) > 0.15f)
                loco.IdleLeadSign = crawling ? (cosLead >= 0f ? -1f : 1f) : (cosLead >= 0f ? 1f : -1f);
        }
    }

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        var rig = ev.RootEntity;
        if (!rig.Has<ProceduralLocomotionComponent>()) return;

        switch (ev.Stage)
        {
            case PoseEvaluationStage.Locomotion:
                EvaluateGroundLocomotion(rig, ref rig.Get<ProceduralLocomotionComponent>(), in ev);
                break;

            case PoseEvaluationStage.OverlayPose:
                ApplyCombatAndTiltOverlays(rig, in ev);
                break;

            case PoseEvaluationStage.Priority:
                ApplyHop(rig, in rig.Get<ProceduralLocomotionComponent>(), ev.WorkingBones);
                ApplyCrawl(rig, in rig.Get<ProceduralLocomotionComponent>(), in ev);
                ApplySwim(rig, in ev);
                ApplyRighting(rig, in ev);
                ApplyMgsvAction(rig, in ev);
                ApplyParkour(rig, in ev);
                ApplyJump(rig, in ev);
                ApplyAirMoves(rig, in ev);
                ApplyRoll(rig, in ev);
                ApplyHandstandPelvis(rig, in ev);
                // Biomechanical head-first steering & acceleration anticipation (Hollands, Patla & Vickers 2002)
                ApplyHeadAnticipation(rig, in ev);
                // Quintic Pose Inertializer runs last in Priority right before Commit: 1-frame cancels with zero pop!
                ApplyPoseInertializer(rig, in ev);
                break;

            case PoseEvaluationStage.IkTargets:
                if (rig.Has<FabrikChainSourceComponent>() && rig.Has<TransformComponent>())
                    PlaceIkTargets(rig, ev.WorkingBones, ev.RestPose, ev.DeltaTime);
                break;

            case PoseEvaluationStage.IkOverrides:
                ApplyIkLocksAndClaims(rig, in ev);
                break;
        }
    }

    // =========================================================================================================
    // Stage 1: Purely Parametric Walk / Jog / Run / Crouch / Crouch-Move
    // =========================================================================================================

    /// <summary>Live per-rig procedural animation &amp; roll debug snapshot for DebugOverlaySystem (`overlay anim`).</summary>
    public struct AnimDebugSnapshot
    {
        public Vector3 ComChar;
        public bool Rolling;
        public RollStyle RollStyle;
        public float RollAngleDeg;
        public float RollAnticipation;
        public float RollHeadingRad;
        public Vector3 RollSpinAxisChar;
        public float HeadClearance;
        public float ArchW, TuckW, VaultW;
        public bool LeftFootPinned, RightFootPinned;
        public Vector3D<double> LeftFootTargetWorld, RightFootTargetWorld;
        public Vector3D<double> LeftKneePoleWorld, RightKneePoleWorld;
        public bool Handstanding;
        public bool HandsPlanted;
        public bool FootPushOffLocked;
        public bool HandGroundLocked;
        public float LaunchElevationDeg;
        public Vector3D<double> LeftHandTargetWorld, RightHandTargetWorld;
    }

    public readonly RigMap<AnimDebugSnapshot> DebugSnapshots = new();

    private void RecordRollTelemetry(Entity rig, RollStyle style, float angleDeg, float antic, float headingRad, Vector3 spinAxis, Vector3 comChar, float headClearance, float archW, float tuckW, float vaultW)
    {
        var snap = DebugSnapshots.TryGetValue(rig, out var cur) ? cur : default;
        snap.ComChar = comChar;
        snap.Rolling = true;
        snap.RollStyle = style;
        snap.RollAngleDeg = angleDeg;
        snap.RollAnticipation = antic;
        snap.RollHeadingRad = headingRad;
        snap.RollSpinAxisChar = spinAxis;
        snap.HeadClearance = headClearance;
        snap.ArchW = archW;
        snap.TuckW = tuckW;
        snap.VaultW = vaultW;
        DebugSnapshots[rig] = snap;
    }

    private void EvaluateGroundLocomotion(Entity rig, ref ProceduralLocomotionComponent loco, in PoseEvaluationEvent ev)
    {
        var bones = ev.Bones;
        var working = ev.WorkingBones;
        var rootBone = _grounding.RootBone(rig);
        if (rootBone == Entity.Null) return;

        // Smoothly hand full body ownership to ApplyRighting / ApplyMgsvAction / ApplyRoll / ApplyAirMoves / ApplyHandstandPelvis!
        if (IsHandstanding(rig, out _) || IsAirMoveActive(rig)) return;
        if (rig.Has<CombatMovementComponent>())
        {
            ref readonly var mvOwn = ref rig.Get<CombatMovementComponent>();
            if (mvOwn.PostureTransition != PostureTransition.None || mvOwn.LocoAction != LocomotionAction.None
                || IsAnyParkourActive(rig, in mvOwn)
                || (IsJumpPoseActive(in mvOwn) && mvOwn.JumpPhase != JumpPhase.Landing)) return;
        }
        float rollTakeover = RollTakeoverWeight(rig, ev.DeltaTime);
        float swimTakeover = CurrentSwimWeight(rig);
        float locoScale = (1f - rollTakeover) * (1f - swimTakeover);
        if (locoScale <= 1e-4f) return;

        float sideStep = StepSideStep(rig, ref loco, ev.DeltaTime);

        float walkSpeed = 2.2f, runSpeed = 7.8f, crouch = Math.Clamp(loco.Sneak, 0f, 1.3f);
        if (rig.Has<CombatMovementComponent>())
        {
            ref readonly var mv = ref rig.Get<CombatMovementComponent>();
            walkSpeed = mv.WalkSpeed;
            runSpeed = mv.RunSpeed;
            crouch = Math.Clamp(mv.Crouch, 0f, 1.3f);
        }

        var gaitInput = new ParametricGaitInput
        {
            Config = rig.Has<ProceduralMotionConfigComponent>() ? rig.Get<ProceduralMotionConfigComponent>() : null,
            Speed = loco.SmoothedSpeed,
            WalkSpeed = walkSpeed,
            RunSpeed = runSpeed,
            Phase = loco.CurrentPhase,
            StrideAmount = loco.StrideAmount * locoScale,
            Crouch = crouch * locoScale,
            Reverse = loco.Reverse,
            SideStep = sideStep,
            GaitWeight = loco.GaitWeight * locoScale,
            Time = _elapsedTime + (rig.Id % 97) * 0.37f,
            IdleLeadSign = loco.IdleLeadSign < 0f ? -1f : 1f,
        };

        var sample = ParametricGaitModel.Evaluate(in gaitInput);
        loco.Bounce = sample.PelvisBounceY;
        loco.BounceAmplitude = MathF.Abs(sample.PelvisBounceY);

        // Scale canonical 1.75m (0.96m hip) pelvis drop/shift proportionally to this rig's true skeleton height (e.g. 2.06m human)!
        var bodyMetrics = GetRigBodyMetrics(rig, bones, ev.RestPose);
        float hipScale = bodyMetrics.HipY / 0.96f;

        // 1. Pelvis translation & orientation (crouch drop, pendulum/SLIP bounce, lateral weight shift, yaw, hip drop).
        Vector3 pelvisOffset = new(
            sample.PelvisLateralX * hipScale,
            (sample.PelvisDropY + sample.PelvisBounceY) * hipScale,
            sample.PelvisForwardZ * hipScale);
        Quaternion pelvisRot = ComposeCharEuler(sample.PelvisPitch, sample.PelvisYaw, sample.PelvisRoll);
        Vector3 hipPos = bones.TryGetValue("hips", out var hipsEntity) ? RigPoseMath.CharPosition(rig, hipsEntity, working) : new Vector3(0f, bodyMetrics.HipY, 0f);
        RigPoseMath.TransformRoot(rig, rootBone, working, pelvisRot, hipPos, pelvisOffset);

        // 2. Spine, chest, neck, and atlanto-occipital head nod (horizon-level eyes even in deep crouch/sprint!).
        if (bones.TryGetValue("spine", out var spine))
            RigPoseMath.RotateBoneInCharSpace(rig, spine, working, ComposeCharEuler(sample.SpinePitch, sample.SpineYaw, sample.SpineRoll));
        if (bones.TryGetValue("chest", out var chest))
            RigPoseMath.RotateBoneInCharSpace(rig, chest, working, ComposeCharEuler(sample.ChestPitch, sample.ChestYaw, 0f));
        if (bones.TryGetValue("neck", out var neck))
            RigPoseMath.RotateBoneInCharSpace(rig, neck, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, sample.NeckPitch));
        if (bones.TryGetValue("head", out var head))
            RigPoseMath.RotateBoneInCharSpace(rig, head, working, Quaternion.CreateFromAxisAngle(Vector3.UnitX, sample.HeadPitch));

        // 3. Clavicles & contralateral parametric arms (works on any T-pose/A-pose bind rig, zero authored keyframes!).
        ApplyParametricArm(rig, bones, working, "shoulder.L", "upper_arm.L", "forearm.L", "hand.L", in sample.LeftArm);
        ApplyParametricArm(rig, bones, working, "shoulder.R", "upper_arm.R", "forearm.R", "hand.R", in sample.RightArm);

        // 3b. Natural procedural finger curl on unclaimed hands (relaxed tactical curl at idle/walk/walk-crouch, athletic fist in jog/sprint/jog-crouch!).
        float runCurl = Math.Clamp(sample.JogWeight * 0.80f + sample.RunWeight * 0.92f + sample.CrouchJogWeight * 0.68f, 0f, 1f);
        float handCurl = float.Lerp(0.40f, 0.88f, runCurl);
        ApplyProceduralHandCurl(rig, bones, working, handCurl);

        // 4. Pre-IK parametric leg pose (straight hip-knee-foot alignment + deep crouch bend) so CoM & pre-IK see accurate legs!
        ApplyPreIkLegs(rig, in loco, in sample, bones, working, ev.RestPose);

        // 5. Ground-referenced ankle pitch (keeps sole flat at 0° regardless of shin bend, rolls cleanly up onto toes
        //    at positive plantarflexion e.g. +64° in rear half-kneel crouch, with toes counter-bent flat on floor!).
        if (bones.TryGetValue("foot.L", out var footL))
        {
            AlignFootToCharGroundPitch(rig, footL, working, ev.RestPose, sample.LeftAnklePitch);
            if (sample.LeftAnklePitch > 0.25f && bones.TryGetValue("toe.L", out var toeL))
                AlignFootToCharGroundPitch(rig, toeL, working, ev.RestPose, 0f);
        }
        if (bones.TryGetValue("foot.R", out var footR))
        {
            AlignFootToCharGroundPitch(rig, footR, working, ev.RestPose, sample.RightAnklePitch);
            if (sample.RightAnklePitch > 0.25f && bones.TryGetValue("toe.R", out var toeR))
                AlignFootToCharGroundPitch(rig, toeR, working, ev.RestPose, 0f);
        }

        ApplyLimpFeet(rig, in ev);

        // Update live locomotion CoM telemetry (cleared Rolling/Handstanding flags when walking/standing).
        var snap = DebugSnapshots.TryGetValue(rig, out var cur) ? cur : default;
        snap.ComChar = _grounding.CenterOfMass(rig, working);
        snap.Rolling = false;
        snap.Handstanding = false;
        snap.HandsPlanted = false;
        snap.RollStyle = RollStyle.None;
        DebugSnapshots[rig] = snap;
    }

    /// <summary>
    /// Aligns a foot or toe bone in character space directly from its bind-pose flat-sole orientation plus
    /// <paramref name="groundPitchRad"/> (+X = toes down / heel up onto toes; -X = toes up / heel strike),
    /// eliminating inherited shin-bend flipping during deep crouches, high-knee sprints, and prone crawls.
    /// </summary>
    internal static void AlignFootToCharGroundPitch(
        Entity rig, Entity bone, Dictionary<string, BonePoseSample> working,
        IReadOnlyDictionary<string, BonePoseSample>? rest, float groundPitchRad, float weight = 1f, float groundYawRad = 0f)
    {
        if (rest == null || rest.Count == 0 || weight <= 1e-4f || !SkeletonHierarchy.IsAlive(bone) || !bone.Has<BoneComponent>())
            return;
        string name = bone.Get<BoneComponent>().BoneName;
        if (!working.TryGetValue(name, out var curSample)) return;
        if (!SkeletonHierarchy.TryGetParent(bone, out Entity parent)) return;

        var restMap = rest as Dictionary<string, BonePoseSample> ?? new Dictionary<string, BonePoseSample>(rest, StringComparer.Ordinal);
        Matrix4x4 restChar = RigPoseMath.CharMatrix(rig, bone, restMap);
        if (!Matrix4x4.Decompose(restChar, out _, out Quaternion restCharRot, out _)) return;
        restCharRot = Quaternion.Normalize(restCharRot);

        Quaternion targetCharRot = MathF.Abs(groundPitchRad) > 1e-4f
            ? Quaternion.Normalize(Quaternion.Concatenate(restCharRot, Quaternion.CreateFromAxisAngle(Vector3.UnitX, groundPitchRad)))
            : restCharRot;
        if (MathF.Abs(groundYawRad) > 1e-4f)
            targetCharRot = Quaternion.Normalize(Quaternion.Concatenate(targetCharRot, Quaternion.CreateFromAxisAngle(Vector3.UnitY, groundYawRad)));

        Matrix4x4 parentChar = parent == rig ? Matrix4x4.Identity : RigPoseMath.CharMatrix(rig, parent, working);
        if (!Matrix4x4.Decompose(parentChar, out _, out Quaternion parentRot, out _)) return;
        parentRot = Quaternion.Normalize(parentRot);

        Quaternion desiredLocal = Quaternion.Normalize(Quaternion.Concatenate(targetCharRot, Quaternion.Inverse(parentRot)));
        if (!float.IsFinite(desiredLocal.X) || !float.IsFinite(desiredLocal.W)) return;
        curSample.Rotation = weight >= 0.999f
            ? desiredLocal
            : Quaternion.Normalize(Quaternion.Slerp(Quaternion.Normalize(curSample.Rotation), desiredLocal, weight));
        working[name] = curSample;
    }

    private static void ApplyParametricArm(
        Entity rig, Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working,
        string clavicleName, string upperName, string lowerName, string endName, in ParametricArmSample arm)
    {
        if (bones.TryGetValue(clavicleName, out var clavicle) && SkeletonHierarchy.IsAlive(clavicle))
        {
            Quaternion clavRot = ComposeCharEuler(arm.ClaviclePitch, arm.ClavicleYaw, 0f);
            RigPoseMath.RotateBoneInCharSpace(rig, clavicle, working, clavRot);
        }

        if (!bones.TryGetValue(upperName, out var upper) || !bones.TryGetValue(lowerName, out var lower) || !bones.TryGetValue(endName, out var end))
            return;

        Vector3 shoulderPos = RigPoseMath.CharPosition(rig, upper, working);
        Vector3 elbowPos = RigPoseMath.CharPosition(rig, lower, working);
        Vector3 handPos = RigPoseMath.CharPosition(rig, end, working);
        float upperLen = (elbowPos - shoulderPos).Length();
        float lowerLen = (handPos - elbowPos).Length();
        if (upperLen < 1e-4f || lowerLen < 1e-4f) return;

        Vector3 targetElbow = shoulderPos + arm.UpperDir * upperLen;
        Vector3 targetHand = targetElbow + arm.ForearmDir * lowerLen;
        RigPoseMath.AlignTwoBoneInCharSpace(rig, upper, lower, end, working, targetElbow, targetHand, arm.ElbowPoleDir, weight: 1f);
    }

    private static readonly (string Suffix, float Weight)[] FingerPhalanges =
    [
        ("f_index.01", 0.95f), ("f_index.02", 1.00f), ("f_index.03", 0.85f),
        ("f_middle.01", 1.00f), ("f_middle.02", 1.05f), ("f_middle.03", 0.90f),
        ("f_ring.01", 1.05f), ("f_ring.02", 1.10f), ("f_ring.03", 0.92f),
        ("f_pinky.01", 1.12f), ("f_pinky.02", 1.15f), ("f_pinky.03", 0.95f),
    ];

    /// <summary>
    /// Applies natural procedural finger curl (0 = open palm .. 1 = closed runner's fist) to unclaimed hands so fingers
    /// never dangle as stiff flat paddles; automatically skipped per hand whenever a weapon/grab claims that hand!
    /// </summary>
    internal static void ApplyProceduralHandCurl(
        Entity rig, Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working, float curl01)
    {
        float c = Math.Clamp(curl01, 0f, 1f);
        if (c <= 1e-3f) return;
        bool leftClaimed = false, rightClaimed = false;
        if (rig.Has<FabrikChainSourceComponent>())
        {
            var chains = rig.Get<FabrikChainSourceComponent>().Chains;
            if (chains != null)
            {
                for (int i = 0; i < chains.Count; i++)
                {
                    if (!chains[i].Claimed) continue;
                    if (chains[i].EndEffectorBone == "hand.L") leftClaimed = true;
                    else if (chains[i].EndEffectorBone == "hand.R") rightClaimed = true;
                }
            }
        }
        if (!leftClaimed) CurlOneHand(working, ".L", 1f, c);
        if (!rightClaimed) CurlOneHand(working, ".R", -1f, c);
    }

    private static void CurlOneHand(Dictionary<string, BonePoseSample> working, string sideSuffix, float sideSign, float curl01)
    {
        const float deg = MathF.PI / 180f;
        float baseRad = 78f * deg * curl01;
        for (int i = 0; i < FingerPhalanges.Length; i++)
        {
            string bName = FingerPhalanges[i].Suffix + sideSuffix;
            if (!working.TryGetValue(bName, out var sample)) continue;
            Quaternion q = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.Min(88f * deg, baseRad * FingerPhalanges[i].Weight));
            sample.Rotation = Quaternion.Normalize(Quaternion.Concatenate(q, Quaternion.Normalize(sample.Rotation)));
            working[bName] = sample;
        }
        // Tuck thumb naturally inward & across index for relaxed/fist closure
        if (working.TryGetValue("thumb.01" + sideSuffix, out var t1))
        {
            Quaternion q1 = Quaternion.Normalize(Quaternion.Concatenate(
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, 26f * deg * curl01),
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -sideSign * 18f * deg * curl01)));
            t1.Rotation = Quaternion.Normalize(Quaternion.Concatenate(q1, Quaternion.Normalize(t1.Rotation)));
            working["thumb.01" + sideSuffix] = t1;
        }
        if (working.TryGetValue("thumb.02" + sideSuffix, out var t2))
        {
            Quaternion q2 = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 42f * deg * curl01);
            t2.Rotation = Quaternion.Normalize(Quaternion.Concatenate(q2, Quaternion.Normalize(t2.Rotation)));
            working["thumb.02" + sideSuffix] = t2;
        }
        if (working.TryGetValue("thumb.03" + sideSuffix, out var t3))
        {
            Quaternion q3 = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 52f * deg * curl01);
            t3.Rotation = Quaternion.Normalize(Quaternion.Concatenate(q3, Quaternion.Normalize(t3.Rotation)));
            working["thumb.03" + sideSuffix] = t3;
        }
    }

    /// <summary>
    /// Measures true skeleton rest dimensions (hip width/height, sole-flush ankle height, leg length, torso length,
    /// arm length, shoulder width, head height) once per rig so handstands, arches, rolls, and walking scale accurately!
    /// </summary>
    private RigBodyMetrics GetRigBodyMetrics(
        Entity rig, Dictionary<string, Entity> bones, IReadOnlyDictionary<string, BonePoseSample>? rest)
    {
        if (_rigMetrics.TryGetValue(rig, out var cached)) return cached;

        float hipX = 0.098f, hipY = 0.96f, footY = 0.11f, footZ = -0.02f;
        float legLen = 0.86f, torsoLen = 0.50f, armLen = 0.58f, shWidth = 0.185f, headOff = 0.22f;

        if (rest != null && rest.Count > 0)
        {
            var restMap = rest as Dictionary<string, BonePoseSample> ?? new Dictionary<string, BonePoseSample>(rest, StringComparer.Ordinal);
            if (bones.TryGetValue("hips", out var hips) && SkeletonHierarchy.IsAlive(hips))
            {
                float hy = RigPoseMath.CharPosition(rig, hips, restMap).Y;
                if (float.IsFinite(hy) && hy > 0.45f && hy < 1.6f) hipY = hy;
            }
            if (bones.TryGetValue("thigh.L", out var thL) && SkeletonHierarchy.IsAlive(thL))
            {
                Vector3 hipPos = RigPoseMath.CharPosition(rig, thL, restMap);
                if (float.IsFinite(hipPos.X) && MathF.Abs(hipPos.X) > 0.03f && MathF.Abs(hipPos.X) < 0.25f)
                    hipX = MathF.Abs(hipPos.X);

                if (bones.TryGetValue("shin.L", out var shL) && bones.TryGetValue("foot.L", out var ftL)
                    && SkeletonHierarchy.IsAlive(shL) && SkeletonHierarchy.IsAlive(ftL))
                {
                    Vector3 kneePos = RigPoseMath.CharPosition(rig, shL, restMap);
                    Vector3 ftPos = RigPoseMath.CharPosition(rig, ftL, restMap);
                    if (float.IsFinite(ftPos.Y) && ftPos.Y >= 0.02f && ftPos.Y <= 0.22f) footY = ftPos.Y;
                    if (float.IsFinite(ftPos.Z) && MathF.Abs(ftPos.Z) < 0.25f) footZ = ftPos.Z;
                    float l = (kneePos - hipPos).Length() + (ftPos - kneePos).Length();
                    if (float.IsFinite(l) && l > 0.35f && l < 1.8f) legLen = l;
                }
            }
            if (bones.TryGetValue("upper_arm.L", out var uaL) && SkeletonHierarchy.IsAlive(uaL))
            {
                Vector3 shPos = RigPoseMath.CharPosition(rig, uaL, restMap);
                if (float.IsFinite(shPos.X) && MathF.Abs(shPos.X) > 0.08f && MathF.Abs(shPos.X) < 0.38f)
                    shWidth = MathF.Abs(shPos.X);
                if (float.IsFinite(shPos.Y) && shPos.Y > hipY + 0.20f)
                    torsoLen = shPos.Y - hipY;
                if (bones.TryGetValue("forearm.L", out var faL) && bones.TryGetValue("hand.L", out var haL)
                    && SkeletonHierarchy.IsAlive(faL) && SkeletonHierarchy.IsAlive(haL))
                {
                    Vector3 elPos = RigPoseMath.CharPosition(rig, faL, restMap);
                    Vector3 haPos = RigPoseMath.CharPosition(rig, haL, restMap);
                    float al = (elPos - shPos).Length() + (haPos - elPos).Length();
                    if (float.IsFinite(al) && al > 0.25f && al < 1.3f) armLen = al;
                }
                if (bones.TryGetValue("head", out var head) && SkeletonHierarchy.IsAlive(head))
                {
                    float headY = RigPoseMath.CharPosition(rig, head, restMap).Y;
                    if (float.IsFinite(headY) && headY > shPos.Y + 0.08f) headOff = headY - shPos.Y;
                }
            }
        }

        cached = new RigBodyMetrics(hipX, hipY, footY, footZ, legLen, torsoLen, armLen, shWidth, headOff);
        if (rest != null && rest.Count > 0)
            _rigMetrics[rig] = cached;
        return cached;
    }

    private void ApplyPreIkLegs(
        Entity rig, in ProceduralLocomotionComponent loco, in ParametricGaitSample sample,
        Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working, IReadOnlyDictionary<string, BonePoseSample>? rest)
    {
        if (loco.Limbs == null) return;
        float strideScale = (loco.StrideScale > 0f ? loco.StrideScale : 1f) * SideStrideFactor(in loco);
        float amount = Math.Clamp(loco.StrideAmount, 0f, 1f);
        float runIntensity = Math.Clamp(sample.JogWeight * 0.48f + sample.RunWeight, 0f, 1f);
        float crouchJog = Math.Clamp(sample.CrouchJogWeight, 0f, 1f);
        var m = GetRigBodyMetrics(rig, bones, rest);
        float hipX = m.HipX, footY = m.FootY, footZ = m.FootZ;

        foreach (var limb in loco.Limbs)
        {
            bool isLeft = limb.Role == GaitLimbRole.LeftFoot;
            bool isRight = limb.Role == GaitLimbRole.RightFoot;
            if (!isLeft && !isRight) continue;

            string thighName = isLeft ? "thigh.L" : "thigh.R";
            string shinName = isLeft ? "shin.L" : "shin.R";
            string footName = limb.EndEffectorBone;
            if (!bones.TryGetValue(thighName, out var thigh) || !bones.TryGetValue(shinName, out var shin) || !bones.TryGetValue(footName, out var foot))
                continue;

            float sideSign = isLeft ? 1f : -1f;
            float phase = ParametricGaitModel.Wrap01(loco.CurrentPhase + limb.PhaseOffset);
            // Align resting foot strictly under the hip joint centerline (X = sideSign * hipX) at true sole-flush ankle height!
            Vector3 restAligned = new(sideSign * hipX, footY, footZ);
            float leadSignPre = loco.IdleLeadSign < 0f ? -1f : 1f;
            Vector3 targetFoot = ParametricGaitModel.EvaluateFootOffset(
                restAligned,
                Vector3.UnitZ,
                Vector3.UnitX,
                Vector3.UnitY,
                sideSign,
                phase,
                limb.StrideLength * strideScale,
                limb.StrideHeight * sample.StrideHeightScale,
                amount,
                sample.StanceWidthAdd,
                runIntensity,
                sample.CrouchWeight,
                crouchJog,
                leadSignPre);

            // Knee pole strictly in the hip-knee-foot sagittal plane;
            // in idle half-kneel crouch & slow Walk Crouch, drop the trailing knee pole LOW so it skims close to deck!
            float stanceDutyPre = ParametricGaitModel.ComputeStanceDuty(runIntensity, sample.CrouchWeight, crouchJog);
            float highKneePre = ParametricGaitModel.EvaluateHighKneeLift(phase, stanceDutyPre, runIntensity, amount, sample.CrouchWeight);
            float rearCrouchIdlePre = (sideSign * leadSignPre) < 0f ? sample.CrouchWeight * (1f - amount) : 0f;
            float walkCrouchLowKnee = sample.CrouchWalkWeight * MathF.Max(0f, -MathF.Cos(phase * MathF.Tau));
            float poleYPre = float.Lerp(0.20f + 0.62f * highKneePre - 0.30f * walkCrouchLowKnee, -0.55f, rearCrouchIdlePre);
            Vector3 poleDir = Vector3.Normalize(new Vector3(sideSign * sample.KneeSplayOut, poleYPre, 1.0f));
            RigPoseMath.SolveTwoBoneInCharSpace(rig, thigh, shin, foot, working, targetFoot, poleDir, weight: 1f);
        }
    }

    private void ApplyCombatAndTiltOverlays(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<CombatMovementComponent>()) return;
        ref readonly var move = ref rig.Get<CombatMovementComponent>();
        if (move.Handstand != HandstandPhase.None || move.Maneuver is Maneuver.Roll or Maneuver.AirFlip
            || move.PostureTransition != PostureTransition.None || move.LocoAction != LocomotionAction.None
            || move.Mode is MovementMode.Swim or MovementMode.Float || CurrentSwimWeight(rig) > 0.25f || IsAirMoveActive(rig)) return;
        bool record = move.PlayerControlled;

        _guards.PoseGuard(rig, in move, ev, record);
        _defense.PoseDefense(rig, ev, record);
        ApplyCombat(rig, in ev);
        ApplyWeaponHandling(rig, in ev);

        // Smooth acceleration lean + MGSV centrifugal cornering bank while moving upright/crouching
        // (fades to 0 at stop so pelvis never rocks off travel line, attenuated while crouched so braking/starting
        // never rips crouch-walk upright, and suppressed during crawl/rolls/slides!).
        float crawlWeight = EffectiveCrawlWeight(rig, in move);
        float rollWeight = _rollStates.TryGetValue(rig, out var rst) ? rst.Blend : 0f;
        float speedFade = Math.Clamp(move.Velocity.Length() / 0.65f, 0f, 1f);
        speedFade = speedFade * speedFade * (3f - 2f * speedFade);
        float crouchDamp = 1f - 0.70f * Math.Clamp(move.Crouch, 0f, 1f);
        float leanWeight = (1f - crawlWeight) * (1f - rollWeight) * speedFade * crouchDamp;
        Vector2 tilt = move.Tilt;
        float bank = move.CornerBankRad * leanWeight;
        if (leanWeight > 1e-3f && (MathF.Abs(tilt.X) > 0.01f || MathF.Abs(tilt.Y) > 0.01f || MathF.Abs(bank) > 0.005f))
        {
            var rootBone = _grounding.RootBone(rig);
            if (rootBone != Entity.Null)
            {
                Quaternion lean = Quaternion.Slerp(Quaternion.Identity, move.AccelerationLean(), leanWeight);
                if (MathF.Abs(bank) > 0.005f)
                    lean = Quaternion.Normalize(Quaternion.Concatenate(lean, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, bank)));
                RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, lean, Vector3.Zero, Vector3.Zero);
            }
        }
    }

    private void PlaceIkTargets(Entity rootEntity, Dictionary<string, BonePoseSample> working, IReadOnlyDictionary<string, BonePoseSample>? rest, float dt)
    {
        ref var loco = ref rootEntity.Get<ProceduralLocomotionComponent>();
        if (loco.Limbs == null || loco.Limbs.Count == 0) return;

        Matrix4X4<double> rootWorld = SkeletonHierarchy.ComputeWorldMatrix(rootEntity);
        if (!SkeletonHierarchy.IsFinite(rootWorld)) return;

        Vector3D<double> rootPos = rootWorld.GetTranslation();
        Quaternion rootRot = WorldRotation(rootEntity);

        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rootRot));
        Vector3 bodyFwd = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, rootRot));
        Vector3 bodyLeft = Vector3.Normalize(Vector3.Transform(Vector3.UnitX, rootRot));
        Vector3 flatMove = Upright.Level(loco.MoveDirection, up);
        Vector3 moveDir = flatMove.LengthSquared() > 1e-6f ? Vector3.Normalize(flatMove) : bodyFwd;
        if (loco.Reverse) moveDir = -moveDir;

        var boneLookup = SkeletonHierarchy.BoneMap(rootEntity);
        ref var chainSource = ref rootEntity.Get<FabrikChainSourceComponent>();
        chainSource.Chains ??= new List<FabrikChainSpec>(loco.Limbs.Count);

        // Effector-driven Handstand, Rolling, Whole-Body Righting, MGSV Brake/Pivot/Dive, & Jump take their FABRIK chains cleanly!
        if (PlaceHandstandIkTargets(rootEntity, ref chainSource, boneLookup, rest, rootPos, rootRot))
            return;
        if (PlaceRollIkTargets(rootEntity, ref chainSource, boneLookup, rest, rootPos, rootRot))
            return;
        if (PlaceRightingIkTargets(rootEntity, ref chainSource, rootPos, rootRot))
            return;
        if (PlaceMgsvIkTargets(rootEntity, ref chainSource, rootPos, rootRot))
            return;
        if (PlaceParkourIkTargets(rootEntity, ref chainSource, rootPos, rootRot))
            return;
        if (PlaceJumpIkTargets(rootEntity, ref chainSource, rootPos, rootRot))
            return;
        if (PlaceAirIkTargets(rootEntity, ref chainSource, rootPos, rootRot))
            return;
        if (PlaceSwimIkTargets(rootEntity, ref chainSource, rootPos, rootRot))
            return;

        float crouch = rigCrouch(rootEntity, in loco);
        float walkSpeed = 2.2f, runSpeed = 7.8f;
        if (rootEntity.Has<CombatMovementComponent>())
        {
            ref readonly var mv = ref rootEntity.Get<CombatMovementComponent>();
            walkSpeed = mv.WalkSpeed;
            runSpeed = mv.RunSpeed;
        }
        float leadSignIk = loco.IdleLeadSign < 0f ? -1f : 1f;
        var sample = ParametricGaitModel.Evaluate(new ParametricGaitInput
        {
            Config = rootEntity.Has<ProceduralMotionConfigComponent>() ? rootEntity.Get<ProceduralMotionConfigComponent>() : null,
            Speed = loco.SmoothedSpeed,
            WalkSpeed = walkSpeed,
            RunSpeed = runSpeed,
            Phase = loco.CurrentPhase,
            StrideAmount = loco.StrideAmount,
            Crouch = crouch,
            Reverse = loco.Reverse,
            SideStep = loco.SideStep,
            GaitWeight = loco.GaitWeight,
            IdleLeadSign = leadSignIk,
        });

        float strideScale = (loco.StrideScale > 0f ? loco.StrideScale : 1f) * SideStrideFactor(in loco);
        float amount = Math.Clamp(loco.StrideAmount, 0f, 1f);
        float runIntensity = Math.Clamp(sample.JogWeight * 0.48f + sample.RunWeight, 0f, 1f);
        float crouchJog = Math.Clamp(sample.CrouchJogWeight, 0f, 1f);
        var bodyM = GetRigBodyMetrics(rootEntity, boneLookup, rest);
        float hipX = bodyM.HipX, footY = bodyM.FootY, footZ = bodyM.FootZ, legLen = bodyM.LegLength;
        _placed.Clear();
        var (hurtL, hurtR) = LimpOf(rootEntity);
        Vector3 turning = TurnRate(rootEntity, rootRot, dt);

        foreach (var limb in loco.Limbs)
        {
            if (string.IsNullOrWhiteSpace(limb.EndEffectorBone)) continue;
            if (!boneLookup.TryGetValue(limb.EndEffectorBone, out Entity effector) || !effector.IsAlive())
            {
                LogError($"Missing bone '{limb.EndEffectorBone}' on entity #{rootEntity.Id}; removing ProceduralLocomotionComponent.");
                _invalidRigs.Add(rootEntity);
                return;
            }

            int chainIndex = FindOrCreateChainIndex(ref chainSource, limb.EndEffectorBone, parentHops: 2);
            float phase = ParametricGaitModel.Wrap01(loco.CurrentPhase + limb.PhaseOffset);
            bool foot = limb.Role is GaitLimbRole.LeftFoot or GaitLimbRole.RightFoot;
            float sideSign = limb.Role == GaitLimbRole.LeftFoot ? 1f : -1f;
            float hurt = limb.Role == GaitLimbRole.LeftFoot ? hurtL : limb.Role == GaitLimbRole.RightFoot ? hurtR : 0f;

            // Straight hip-knee-foot alignment at true rest-pose sole-flush ankle height (no wide 40 cm bow-legged stance!).
            Vector3 restLocal = foot ? new Vector3(sideSign * hipX, footY, footZ) : limb.RestLocalOffset;
            Vector3 baseOffset = Vector3.Transform(restLocal, rootRot) + bodyLeft * limb.LateralOffset;
            Vector3 offset;
            if (hurt > 0.001f)
            {
                float angle = sideSign * hurt * LimpStepAngle * (MathF.PI / 180f);
                Vector3 legDir = Vector3.Normalize(Vector3.Transform(moveDir, Quaternion.CreateFromAxisAngle(up, angle)));
                float stance = 0.5f - LimpStanceCut * hurt;
                float warped = phase < stance ? phase / stance * 0.5f : 0.5f + (phase - stance) / (1f - stance) * 0.5f;
                offset = ParametricGaitModel.EvaluateFootOffset(
                    baseOffset, legDir, bodyLeft, up, sideSign, warped,
                    limb.StrideLength * strideScale * (1f - LimpStrideCut * hurt),
                    limb.StrideHeight * sample.StrideHeightScale,
                    amount, sample.StanceWidthAdd + LimpWiden * hurt, runIntensity, sample.CrouchWeight, crouchJog, leadSignIk);
            }
            else
            {
                offset = ParametricGaitModel.EvaluateFootOffset(
                    baseOffset, moveDir, bodyLeft, up, sideSign, phase,
                    limb.StrideLength * strideScale,
                    limb.StrideHeight * sample.StrideHeightScale,
                    amount, sample.StanceWidthAdd, runIntensity, sample.CrouchWeight, crouchJog, leadSignIk);
            }

            if (turning != Vector3.Zero)
            {
                Vector3 rests = Vector3.Transform(restLocal, rootRot);
                offset += TurnStep(turning, rests, Vector3.Dot(offset - rests, moveDir), loco.MoveSpeed, limb.StrideLength * strideScale);
            }

            bool standsOn = true;
            if (foot && rootEntity.Has<LostLegsComponent>() && rootEntity.Get<LostLegsComponent>() is var lost)
            {
                standsOn = limb.EndEffectorBone == lost.Foot;
                if (standsOn)
                {
                    Vector3 rests = Vector3.Transform(restLocal, rootRot) + bodyLeft * limb.LateralOffset;
                    offset -= bodyLeft * (Vector3.Dot(rests, bodyLeft) * CrawlConfig(rootEntity).HopFootUnder * lost.Hop);
                }
            }

            if (FabrikSolver.IsFinite(offset))
            {
                var spec = chainSource.Chains[chainIndex];
                spec.TargetPosition = rootPos + offset.ToDouble();
                float stanceDuty = ParametricGaitModel.ComputeStanceDuty(runIntensity, sample.CrouchWeight, crouchJog);
                float highKnee = ParametricGaitModel.EvaluateHighKneeLift(phase, stanceDuty, runIntensity, amount, sample.CrouchWeight);
                if (foot && !spec.Claimed)
                {
                    // Align knee pole on the hip-knee-foot plane, lifting HIGH forward during sprint high-knee flight,
                    // dipping low on Walk Crouch trailing transfer, and dropping LOW on trailing knee in idle half-kneel crouch!
                    float crouch01 = Math.Clamp(crouch, 0f, 1f);
                    float rearCrouchIdle = (sideSign * leadSignIk) < 0f ? crouch01 * (1f - amount) : 0f;
                    float walkCrouchDip = sample.CrouchWalkWeight * MathF.Max(0f, -MathF.Cos(phase * MathF.Tau));
                    Vector3 hipWorldOffset = Vector3.Transform(new Vector3(sideSign * hipX, 0f, 0f), rootRot);
                    Vector3 poleDir = Vector3.Normalize(bodyFwd * 0.85f + moveDir * 0.15f + bodyLeft * (sideSign * sample.KneeSplayOut));
                    float poleUp = float.Lerp(0.48f - 0.14f * crouch01 - 0.20f * walkCrouchDip + 0.44f * highKnee, 0.05f, rearCrouchIdle);
                    float poleFwd = float.Lerp(0.65f + 0.28f * highKnee, 0.42f, rearCrouchIdle);
                    Vector3 poleOffset = hipWorldOffset + up * poleUp + poleDir * poleFwd;
                    spec.PolePosition = rootPos + poleOffset.ToDouble();
                    spec.HasPole = true;
                }
                chainSource.Chains[chainIndex] = spec;
                // Dynamic sprint duty factor (< 0.50 at jog/sprint): releases BOTH feet during true aerial flight phases!
                bool inStance = amount < 0.04f || phase < stanceDuty;
                float limbAnkle = limb.Role == GaitLimbRole.LeftFoot ? sample.LeftAnklePitch
                    : (limb.Role == GaitLimbRole.RightFoot ? sample.RightAnklePitch : 0f);
                // Ensure ground-referenced flat-sole + ankle-roll target rotation even when Surface raycasting is off (e.g. editor stage)!
                if (foot && !spec.Claimed && rest != null && PosedWorld(effector, rest, out _, out Quaternion restFootWorldRot))
                {
                    Quaternion footTargetW = MathF.Abs(limbAnkle) > 0.01f
                        ? Quaternion.Normalize(Quaternion.Concatenate(restFootWorldRot, Quaternion.CreateFromAxisAngle(bodyLeft, limbAnkle)))
                        : Quaternion.Normalize(restFootWorldRot);
                    if (inStance)
                    {
                        spec.HasTargetRotation = true;
                        spec.TargetRotation = footTargetW;
                    }
                    else if (PosedWorld(effector, working, out _, out Quaternion swingFootW))
                    {
                        spec.HasTargetRotation = true;
                        spec.TargetRotation = Quaternion.Normalize(Quaternion.Slerp(footTargetW, swingFootW, 0.18f));
                    }
                    chainSource.Chains[chainIndex] = spec;
                }
                if (standsOn) _placed.Add(new PlacedLimb(chainIndex, foot, limb.EndEffectorBone, inStance, legLen, footY, limbAnkle));
            }
        }

        ApplySurface(rootEntity, ref loco, ref chainSource, boneLookup, working, rest, rootPos, rootRot, dt);

        // Effector-driven FABRIK for Head & Arms (stabilized forward-facing head with zero waddle + pole-guided arms!).
        PlaceLocomotionUpperEffectors(rootEntity, ref chainSource, boneLookup, working, rest, in sample, rootPos, rootRot);
    }

    private void PlaceLocomotionUpperEffectors(
        Entity rig, ref FabrikChainSourceComponent source, Dictionary<string, Entity> bones,
        Dictionary<string, BonePoseSample> working, IReadOnlyDictionary<string, BonePoseSample>? rest,
        in ParametricGaitSample sample, Vector3D<double> rootPos, Quaternion rootRot)
    {
        if (rig.Has<CombatMovementComponent>())
        {
            ref readonly var mv = ref rig.Get<CombatMovementComponent>();
            if (mv.CrawlWeight > 0.05f || mv.Maneuver != Maneuver.None) return;
        }

        // 1. Spatially-Leading Head Effector: build from the ACTUAL tilted/posed working head (which already tilts
        //    coherently with acceleration lean, cornering bank, and crouch lean as one unified inverted pendulum —
        //    NEVER pinned to an un-tilted vertical pole above the feet!), damp out only cyclic hip-waddle X,
        //    and add craniocaudal spatial head-first lead (ShiftX/Y/Z) so the head pulls ahead into turns and returns
        //    cleanly onto the tilted body centerline as the hips catch up!
        if (bones.TryGetValue("head", out var headBone) && SkeletonHierarchy.IsAlive(headBone)
            && rest != null && PosedWorld(headBone, rest, out _, out Quaternion restHeadRot))
        {
            var (hYaw, hPitch, hRoll, hShiftX, hShiftY, hShiftZ) = _headAntic.GetValueOrDefault(rig);
            Vector3 posedHeadChar = RigPoseMath.CharPosition(rig, headBone, working);
            // Vestibulocollic stabilization: cancel 80% of cyclic gait hip-sway waddle without fighting real lean/bank!
            posedHeadChar.X -= sample.PelvisLateralX * 0.80f;
            Vector3 headTargetChar = posedHeadChar + new Vector3(hShiftX, hShiftY, hShiftZ);
            Vector3D<double> headTargetW = rootPos + Vector3.Transform(headTargetChar, rootRot).ToDouble();

            // Apply head-first turn/acceleration anticipation + natural MGSV forward gaze pitch (+3° walk, +6° jog, +11° sprint, +10° crouch)
            // so the head follows the athletic thoracic curve instead of rigidly kinking backward to 0°!
            const float deg = MathF.PI / 180f;
            float gaitHeadPitch = (3.0f * sample.WalkWeight + 6.5f * sample.JogWeight + 11.5f * sample.RunWeight + 9.5f * sample.CrouchWeight) * deg;
            Quaternion anticChar = ComposeCharEuler(hPitch + gaitHeadPitch, hYaw, hRoll);
            Quaternion anticWorld = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Concatenate(Quaternion.Inverse(rootRot), anticChar), rootRot));
            Quaternion headTargetRot = Quaternion.Normalize(Quaternion.Concatenate(restHeadRot, anticWorld));
            SetChainTarget(ref source, "head", headTargetW, hasPole: false, default, hasRot: true, headTargetRot, claimed: false);
        }

        // 2. Parametric Hand Effectors + strictly anatomical backward/outward Elbow Poles (solved by FABRIK whenever unclaimed!).
        PlaceArmEffector(rig, ref source, bones, working, "upper_arm.L", "forearm.L", "hand.L", in sample.LeftArm, rootPos, rootRot);
        PlaceArmEffector(rig, ref source, bones, working, "upper_arm.R", "forearm.R", "hand.R", in sample.RightArm, rootPos, rootRot);
    }

    private static void PlaceArmEffector(
        Entity rig, ref FabrikChainSourceComponent source, Dictionary<string, Entity> bones,
        Dictionary<string, BonePoseSample> working,
        string upperName, string lowerName, string handName, in ParametricArmSample arm,
        Vector3D<double> rootPos, Quaternion rootRot)
    {
        if (!bones.TryGetValue(upperName, out var upper) || !bones.TryGetValue(lowerName, out var lower) || !bones.TryGetValue(handName, out var hand))
            return;

        Vector3 shPos = RigPoseMath.CharPosition(rig, upper, working);
        Vector3 elPos = RigPoseMath.CharPosition(rig, lower, working);
        Vector3 haPos = RigPoseMath.CharPosition(rig, hand, working);
        float l1 = (elPos - shPos).Length();
        float l2 = (haPos - elPos).Length();
        if (l1 < 1e-4f || l2 < 1e-4f) return;

        Vector3 targetElbow = shPos + arm.UpperDir * l1;
        Vector3 targetHand = targetElbow + arm.ForearmDir * l2;
        Vector3 poleChar = targetElbow + arm.ElbowPoleDir * 0.45f;

        Vector3D<double> targetWorld = rootPos + Vector3.Transform(targetHand, rootRot).ToDouble();
        Vector3D<double> poleWorld = rootPos + Vector3.Transform(poleChar, rootRot).ToDouble();
        SetChainTarget(ref source, handName, targetWorld, hasPole: true, poleWorld, hasRot: false, Quaternion.Identity, claimed: false);
    }

    private void ApplyIkLocksAndClaims(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<FabrikChainSourceComponent>()) return;
        var chains = rig.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;

        bool hasMove = rig.Has<CombatMovementComponent>();
        CombatMovementComponent move = hasMove ? rig.Get<CombatMovementComponent>() : default;
        bool handstanding = hasMove && move.Handstand != HandstandPhase.None;
        bool righting = hasMove && move.PostureTransition != PostureTransition.None;
        bool mgsvAction = hasMove && move.LocoAction != LocomotionAction.None;
        bool parkour5A = hasMove && IsAnyParkourActive(rig, in move);
        bool jumping = hasMove && IsJumpPoseActive(in move);
        bool rolling = hasMove && move.Maneuver == Maneuver.Roll && move.RollStyle != RollStyle.WalkDrive;
        bool airMove = IsAirMoveActive(rig);
        bool combatLegs = CombatOwnsLegs(rig) || WeaponHandlingOwnsLegs(rig);
        bool combatArms = CombatOwnsArms(rig) || WeaponHandlingOwnsArms(rig);
        float crawlWeight = hasMove ? EffectiveCrawlWeight(rig, in move) : (rig.Has<LostLegsComponent>() ? rig.Get<LostLegsComponent>().Crawl : 0f);
        bool crawling = crawlWeight > 0.05f;
        float swimWeight = CurrentSwimWeight(rig);
        bool swimming = swimWeight > 0.05f;
        bool airborne = hasMove && !move.Grounded;
        bool maneuver = hasMove && move.Maneuver != Maneuver.None && !(move.Maneuver == Maneuver.Roll && move.RollStyle == RollStyle.WalkDrive);
        bool recovering = rig.Has<AnimationFightComponent>() && rig.Get<AnimationFightComponent>().TemporaryRecoveryPose != null;

        float step = ev.DeltaTime / MathF.Max(0.01f, PoseLockTime);

        for (int i = 0; i < chains.Count; i++)
        {
            string name = chains[i].EndEffectorBone;
            if (string.IsNullOrEmpty(name)) continue;

            bool isHand = name.StartsWith("hand", StringComparison.Ordinal);
            bool isFoot = name.StartsWith("foot", StringComparison.Ordinal);
            bool isHead = name == "head";

            float want = 0f;
            // Pure Effector-Driven FABRIK:
            // - Handstand, Ground Locomotion, AND Effector-Driven M-Arch / Semicircle Somersault: UNLOCK ALL 5 CHAINS
            //   (head, hand.L/R, foot.L/R) so FABRIKSolverSystem + HumanBody.yml constraints figure out the entire
            //   arch and somersault directly from the effectors!
            // - Actual Tucked ball roll: smoothly lock limbs (want = 1) so the rolling wheel doesn't fight world targets.
            if (!handstanding)
            {
                if (righting)
                {
                    bool hasRt = _rightingStates.TryGetValue(rig, out var rts) && rts.LastSample.Active;
                    // Unlock hands/feet for FABRIK when grounded as pure end-effectors; keep pose lock when explicit elbow/knee alignment owns them!
                    if (isHead) want = 1f;
                    else if (name == "hand.L") want = hasRt && rts!.LastSample.LeftArm.EndGrounded && !rts.LastSample.LeftArm.ExplicitMidAndEnd ? 0f : 1f;
                    else if (name == "hand.R") want = hasRt && rts!.LastSample.RightArm.EndGrounded && !rts.LastSample.RightArm.ExplicitMidAndEnd ? 0f : 1f;
                    else if (name == "foot.L") want = hasRt && rts!.LastSample.LeftLeg.EndGrounded && !rts.LastSample.LeftLeg.ExplicitMidAndEnd ? 0f : 1f;
                    else if (name == "foot.R") want = hasRt && rts!.LastSample.RightLeg.EndGrounded && !rts.LastSample.RightLeg.ExplicitMidAndEnd ? 0f : 1f;
                }
                else if (mgsvAction)
                {
                    bool hasMg = _mgsvStates.TryGetValue(rig, out var mgs) && mgs.ActiveAction != LocomotionAction.None;
                    if (isHead || isHand) want = 1f;
                    else if (name == "foot.L") want = hasMg && mgs!.LockFootL ? 0f : 1f;
                    else if (name == "foot.R") want = hasMg && mgs!.LockFootR ? 0f : 1f;
                }
                else if (parkour5A)
                {
                    bool hasPk = _parkourStates.TryGetValue(rig, out var pks) && pks.Active;
                    // During LedgeClimb (wall mantle), SolveParkourLimbs already solves exact 2-bone IK for the wide
                    // side-swing left leg hook, high right-leg lip clearance, and ledge-pinned hands — keep PoseLock=1
                    // on mantle legs so FABRIK never fights or snaps the wide knee flare!
                    bool mantling = move.Mode == MovementMode.LedgeClimb;
                    if (isHead) want = 1f;
                    else if (name == "hand.L") want = !mantling && hasPk && pks!.HandLockedL ? 0f : 1f;
                    else if (name == "hand.R") want = !mantling && hasPk && pks!.HandLockedR ? 0f : 1f;
                    else if (name == "foot.L") want = !mantling && hasPk && pks!.FootLockedL ? 0f : 1f;
                    else if (name == "foot.R") want = !mantling && hasPk && pks!.FootLockedR ? 0f : 1f;
                }
                else if (jumping)
                {
                    bool hasJp = _jumpStates.TryGetValue(rig, out var jps) && jps.ActivePhase != JumpPhase.None;
                    if (isHead || isHand) want = 1f;
                    else if (name == "foot.L") want = hasJp && jps!.LockFootL ? 0f : 1f;
                    else if (name == "foot.R") want = hasJp && jps!.LockFootR ? 0f : 1f;
                }
                else if (rolling)
                {
                    bool hasRoll = _rollStates.TryGetValue(rig, out var rst) && rst.EffectorsInit;
                    bool handsPlanted = hasRoll && rst!.LastSample.HandsPlanted;
                    bool feetPlanted = hasRoll && rst!.LastSample.FeetPlanted;
                    // Unlock ONLY limbs currently planted on the floor (HandCatch, HandPushLeap block, landing feet);
                    // keep airborne leap & tucked rolling limbs cleanly in pelvis-local pose so FABRIK never twists them!
                    if (isHead) want = 1f;
                    else if (isHand) want = handsPlanted ? 0f : 1f;
                    else if (isFoot) want = feetPlanted ? 0f : 1f;
                }
                else
                {
                    // Ground locomotion: feet remain UNLOCKED (want = 0) for world-space ground pinning & terrain conformance,
                    // while unclaimed head & arms keep PoseLock = 1 so FABRIK's distributeBend / avoidBody never straightens
                    // our procedural crouch/sprint torso lean or shoves tucked elbows outward!
                    // (Any weapon, grab, block, or aim layer sets Claimed = true which automatically overrides PoseLock to 0.)
                    if (isHead || isHand) want = 1f;
                    if (isFoot && (crawling || swimming || airMove || airborne || maneuver || combatLegs)) want = 1f;
                }
            }

            var key = (rig, name);
            float current = _poseLocks.GetValueOrDefault(key);
            float limbStep = (rolling || righting || mgsvAction || parkour5A || jumping) ? (ev.DeltaTime / 0.045f) : step;
            current = want > current ? MathF.Min(want, current + limbStep) : MathF.Max(want, current - limbStep);
            if (handstanding) current = 0f;
            else if ((recovering || maneuver) && !rolling && !righting && !mgsvAction && !parkour5A && !jumping && (isHand || isFoot || isHead)) current = 1f;
            if (crawling && !righting && !mgsvAction && !parkour5A && !jumping && (isHand || isFoot || isHead)) current = MathF.Max(current, crawlWeight);
            if (swimming && (isHand || isFoot || isHead)) current = MathF.Max(current, swimWeight);
            if (airMove && (isHand || isFoot || isHead)) current = 1f;
            if (combatLegs && (isFoot || isHead)) current = 1f;
            if (combatArms && isHand) current = 1f;
            if (current <= 0f) _poseLocks.Remove(key);
            else _poseLocks[key] = current;

            var spec = chains[i];
            spec.PoseLock = current * current * (3f - 2f * current);
            chains[i] = spec;
        }

        _defense.ClaimLimbs(rig, chains, ev);
    }

    // =========================================================================================================
    // Helpers (SideStep, Limp, Hop, TurnStep, Euler)
    // =========================================================================================================

    private static Quaternion ComposeCharEuler(float pitchX, float yawY, float rollZ)
    {
        Quaternion q = Quaternion.Identity;
        if (MathF.Abs(pitchX) > 1e-5f) q = Quaternion.Concatenate(q, Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitchX));
        if (MathF.Abs(rollZ) > 1e-5f) q = Quaternion.Concatenate(q, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, rollZ));
        if (MathF.Abs(yawY) > 1e-5f) q = Quaternion.Concatenate(q, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawY));
        return Quaternion.Normalize(q);
    }

    private float StepSideStep(Entity rig, ref ProceduralLocomotionComponent loco, float dt)
    {
        float weight = 0f;
        bool combat = FirearmStanceSystem.Shuffle(rig);
        if (loco.StrideAmount > 1e-3f && rig.Has<TransformComponent>() && loco.MoveDirection.LengthSquared() > 1e-6f)
        {
            Vector3 local = Vector3.Transform(loco.MoveDirection, Quaternion.Inverse(rig.Get<TransformComponent>().Rotation));
            float flat = MathF.Sqrt(local.X * local.X + local.Z * local.Z);
            if (flat > 1e-4f)
            {
                float side = MathF.Abs(local.X) / flat;
                float t = Math.Clamp((side - 0.42f) / (0.9f - 0.42f), 0f, 1f);
                weight = t * t * (3f - 2f * t) * Math.Clamp(loco.StrideAmount, 0f, 1f) * Math.Clamp(loco.GaitWeight, 0f, 1f);
            }
            if (combat) weight = MathF.Max(weight, Math.Clamp(loco.StrideAmount, 0f, 1f) * Math.Clamp(loco.GaitWeight, 0f, 1f));
        }

        float prev = _sideStepWeight.TryGetValue(rig, out var p) ? p : 0f;
        float k = 1f - MathF.Exp(-10f * MathF.Max(0f, dt));
        weight = prev + (weight - prev) * k;
        loco.SideStep = weight < 1e-3f ? 0f : weight;
        if (weight < 1e-3f) _sideStepWeight.Remove(rig);
        else _sideStepWeight[rig] = weight;
        return loco.SideStep;
    }

    private static float rigCrouch(Entity rig, in ProceduralLocomotionComponent loco) =>
        rig.Has<CombatMovementComponent>() ? Math.Clamp(rig.Get<CombatMovementComponent>().Crouch, 0f, 1.3f) : Math.Clamp(loco.Sneak, 0f, 1f);

    private static float SideStrideFactor(in ProceduralLocomotionComponent loco) =>
        1f - (1f - Math.Clamp(loco.SideStepStride, 0.2f, 1f)) * Math.Clamp(loco.SideStep, 0f, 1f);

    private static float ReferenceStride(List<ProceduralGaitLimbData>? limbs)
    {
        float stride = 0.40f;
        if (limbs == null || limbs.Count == 0) return stride;
        stride = 0f;
        foreach (var limb in limbs)
            if ((limb.Role is GaitLimbRole.LeftFoot or GaitLimbRole.RightFoot) && float.IsFinite(limb.StrideLength))
                stride = MathF.Max(stride, limb.StrideLength);
        return stride > 1e-3f ? stride : 0.40f;
    }

    private static CrawlPoseConfigComponent CrawlConfig(Entity rig) =>
        rig.Has<CrawlPoseConfigComponent>() ? rig.Get<CrawlPoseConfigComponent>() : new CrawlPoseConfigComponent();

    private void ApplyHop(Entity rig, in ProceduralLocomotionComponent loco, Dictionary<string, BonePoseSample> working)
    {
        if (!rig.Has<LostLegsComponent>() || !rig.Has<SkeletonComponent>() || loco.Limbs == null) return;
        var lost = rig.Get<LostLegsComponent>();
        if (lost.Hop <= 1e-4f) return;
        foreach (var limb in loco.Limbs)
        {
            if (limb.EndEffectorBone != lost.Foot) continue;
            float swing = (ParametricGaitModel.Wrap01(loco.CurrentPhase + limb.PhaseOffset) - 0.5f) * 2f;
            if (swing > 0f)
            {
                float height = CrawlConfig(rig).HopHeight * lost.Hop * Math.Clamp(loco.StrideAmount, 0f, 1f) * MathF.Sin(MathF.PI * swing);
                if (height > 1e-4f) RigPoseMath.TransformRoot(rig, _grounding.RootBone(rig), working, Quaternion.Identity, Vector3.Zero, Vector3.UnitY * height);
            }
            break;
        }
    }

    public (float Left, float Right) LimpOf(Entity rig)
    {
        if (!rig.Has<LimbConditionComponent>()) return (0f, 0f);
        var c = rig.Get<LimbConditionComponent>();
        static float Hurt(float f, float from, float full)
        {
            float t = Math.Clamp((from - f) / MathF.Max(1e-3f, from - full), 0f, 1f);
            return t * t * (3f - 2f * t);
        }
        return (Hurt(c.Function(Limb.LegL), LimpFrom, LimpFull), Hurt(c.Function(Limb.LegR), LimpFrom, LimpFull));
    }

    private void ApplyLimpFeet(Entity rig, in PoseEvaluationEvent ev)
    {
        var (l, r) = LimpOf(rig);
        if (l <= 0.001f && r <= 0.001f) return;
        var bones = ev.Bones;
        const float deg = MathF.PI / 180f;
        if (l > 0.001f && bones.TryGetValue("foot.L", out var fl))
            RigPoseMath.RotateBoneInCharSpace(rig, fl, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitY, l * LimpStepAngle * deg));
        if (r > 0.001f && bones.TryGetValue("foot.R", out var fr))
            RigPoseMath.RotateBoneInCharSpace(rig, fr, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -r * LimpStepAngle * deg));
    }

    private readonly Dictionary<Entity, (float Yaw, float Pitch, float Roll, float ShiftX, float ShiftY, float ShiftZ)> _headAntic = new();

    /// <summary>
    /// Craniocaudal Head-First Steering &amp; Spatial Lead (Patla 1999; Hollands, Patla &amp; Vickers 2002):
    /// the lightweight head translates AND turns FIRST in 3D space (up to ±18 cm laterally into curves/turns and
    /// +14 cm forward into acceleration, ±42° yaw lead) — pulling the spine/chest toward the new travel line via FABRIK
    /// while the heavier CoM-bearing hips catch up underneath and re-center!
    /// </summary>
    private void ApplyHeadAnticipation(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<CombatMovementComponent>() || !rig.Has<TransformComponent>()) return;
        ref readonly var mv = ref rig.Get<CombatMovementComponent>();
        if (mv.Maneuver != Maneuver.None || mv.Handstand != HandstandPhase.None || mv.PostureTransition != PostureTransition.None
            || mv.CrawlBarrelRolling || mv.CrawlAiming || mv.Mode is MovementMode.Swim or MovementMode.Float || CurrentSwimWeight(rig) > 0.1f || IsAirMoveActive(rig) || IsCombatPoseActive(rig) || IsWeaponHandlingActive(rig))
        {
            _headAntic.Remove(rig);
            return;
        }

        var bones = ev.Bones;
        bool hasChest = bones.TryGetValue("chest", out var chest);
        bool hasNeck = bones.TryGetValue("neck", out var neck);
        bool hasHead = bones.TryGetValue("head", out var head);
        if (!hasNeck && !hasHead) return;

        Quaternion rootRot = WorldRotation(rig);
        Quaternion invRot = Quaternion.Inverse(rootRot);
        float dt = Math.Clamp(ev.DeltaTime, 0.001f, 0.05f);

        // 1. Frame-1 head-first turn lead: reads instant WishDirection (before hips turn!), live velocity heading, AND angular yawRate!
        Vector3 turnRate = TurnRate(rig, rootRot, dt);
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rootRot));
        float yawRate = Vector3.Dot(turnRate, up); // + = turning left (+Y), - = turning right (-Y)

        Vector3 wishChar = mv.WishDirection.LengthSquared() > 0.04f
            ? Vector3.Transform(mv.WishDirection, invRot) : Vector3.Zero;
        float wishLeadYaw = 0f;
        if (new Vector2(wishChar.X, wishChar.Z).Length() > 0.05f)
            wishLeadYaw = MathF.Atan2(wishChar.X, wishChar.Z);

        Vector3 velChar = Vector3.Transform(mv.Velocity, invRot);
        float hSpd = new Vector2(velChar.X, velChar.Z).Length();
        float velLeadYaw = hSpd > 0.25f ? MathF.Atan2(velChar.X, MathF.Max(0.15f, velChar.Z)) : 0f;

        float rawYaw = wishLeadYaw * 0.72f + velLeadYaw * 0.35f + yawRate * 0.24f;
        float targetYaw = Math.Clamp(rawYaw, -0.74f, 0.74f); // Up to ±42° head-first lead!

        // 2. 3D Spatial Head Displacement: head physically shifts into the turn & acceleration BEFORE the hips follow!
        Vector3 pushChar = mv.HasGroundPush ? Vector3.Transform(mv.GroundPush, invRot) : Vector3.Zero;
        float accelZ = Math.Clamp(pushChar.Z, -12f, 12f);
        float accelX = Math.Clamp(pushChar.X, -12f, 12f);

        // Lateral displacement (+X left, -X right): driven by wish direction, turn angular velocity, and lateral push!
        float targetShiftX = Math.Clamp(
            MathF.Sin(targetYaw) * (0.11f + 0.07f * Math.Clamp(hSpd / 4.5f, 0f, 1f)) + accelX * 0.010f,
            -0.18f, 0.18f);
        // Forward/back displacement (+Z forward into start/acceleration, -Z back under braking!)
        float startLeadZ = wishChar.Z > 0.2f ? Math.Clamp((wishChar.Z * 3.5f - velChar.Z) * 0.032f, 0f, 0.11f) : 0f;
        float targetShiftZ = Math.Clamp(accelZ * 0.011f + startLeadZ, -0.09f, 0.14f);
        // Slight vertical dip as head leans laterally/forward off the vertical hip plumb line (arc preservation!)
        float horizMag = MathF.Sqrt(targetShiftX * targetShiftX + targetShiftZ * targetShiftZ);
        float targetShiftY = -Math.Clamp(horizMag * 0.16f, 0f, 0.035f);

        float targetPitch = Math.Clamp(accelZ * 0.016f + startLeadZ * 1.1f, -0.14f, 0.20f);
        // Vestibulo-ocular horizon counter-roll against corner bank while head shifts inside the turn
        float targetRoll = Math.Clamp(-mv.CornerBankRad * 0.55f - targetYaw * 0.10f, -0.26f, 0.26f);

        var prev = _headAntic.GetValueOrDefault(rig);
        // Fast head lead (~18 /s) when stepping into a turn/push, smooth settle (~11 /s) as hips pull back onto centerline!
        float rate = (MathF.Abs(targetShiftX) + MathF.Abs(targetShiftZ)) > (MathF.Abs(prev.ShiftX) + MathF.Abs(prev.ShiftZ)) ? 18f : 11f;
        float smooth = 1f - MathF.Exp(-rate * dt);
        float y = prev.Yaw + (targetYaw - prev.Yaw) * smooth;
        float p = prev.Pitch + (targetPitch - prev.Pitch) * smooth;
        float r = prev.Roll + (targetRoll - prev.Roll) * smooth;
        float sx = prev.ShiftX + (targetShiftX - prev.ShiftX) * smooth;
        float sy = prev.ShiftY + (targetShiftY - prev.ShiftY) * smooth;
        float sz = prev.ShiftZ + (targetShiftZ - prev.ShiftZ) * smooth;
        _headAntic[rig] = (y, p, r, sx, sy, sz);

        if (MathF.Abs(y) + MathF.Abs(p) + MathF.Abs(r) + MathF.Abs(sx) + MathF.Abs(sz) < 1e-4f) return;
        // Craniocaudal cascade: chest follows ~28% behind head, neck & head complete the lead!
        if (hasChest && mv.CrawlWeight < 0.1f)
            RigPoseMath.RotateBoneInCharSpace(rig, chest, ev.WorkingBones, ComposeCharEuler(p * 0.24f, y * 0.28f, r * 0.18f));
        if (hasNeck)
            RigPoseMath.RotateBoneInCharSpace(rig, neck, ev.WorkingBones, ComposeCharEuler(p * 0.44f, y * 0.42f, r * 0.42f));
        if (hasHead)
            RigPoseMath.RotateBoneInCharSpace(rig, head, ev.WorkingBones, ComposeCharEuler(p * 0.34f, y * 0.32f, r * 0.40f));
    }

    private Vector3 TurnRate(Entity rig, Quaternion now, float dt)
    {
        if (!rig.Has<CreatureRigComponent>() || dt <= 0f) return Vector3.Zero;
        var (was, rate) = _turning.TryGetValue(rig, out var known) ? known : (now, Vector3.Zero);
        var by = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(was), now));
        if (by.W < 0f) by = -by;
        var fresh = new Vector3(by.X, by.Y, by.Z) * (2f / dt);
        rate = FabrikSolver.IsFinite(fresh) ? Vector3.Lerp(rate, fresh, 1f - MathF.Exp(-15f * dt)) : Vector3.Zero;
        _turning[rig] = (now, rate);
        return rate;
    }

    public static Vector3 TurnStep(Vector3 rate, Vector3 fromMiddle, float along, float speed, float stride)
    {
        var add = Vector3.Cross(rate, fromMiddle) * (along / MathF.Max(speed, 0.1f));
        float most = stride * 0.5f;
        return add.LengthSquared() > most * most ? Vector3.Normalize(add) * most : add;
    }

    private static Quaternion WorldRotation(Entity entity)
    {
        Quaternion q = Quaternion.Identity;
        Entity current = entity;
        for (int depth = 0; depth <= SkeletonHierarchy.MaxDepth && SkeletonHierarchy.IsAlive(current); depth++)
        {
            if (current.Has<TransformComponent>())
            {
                Quaternion local = current.Get<TransformComponent>().Rotation;
                if (local.LengthSquared() > 1e-12f) q = Quaternion.Concatenate(q, Quaternion.Normalize(local));
            }
            if (!SkeletonHierarchy.TryGetParent(current, out Entity parent)) break;
            current = parent;
        }
        return q;
    }

    private static int FindOrCreateChainIndex(ref FabrikChainSourceComponent source, string boneName, int parentHops)
    {
        for (int i = 0; i < source.Chains.Count; i++)
            if (string.Equals(source.Chains[i].EndEffectorBone, boneName, StringComparison.Ordinal))
                return i;

        source.Chains.Add(new FabrikChainSpec
        {
            EndEffectorBone = boneName,
            MaxChainLength = parentHops,
            Iterations = 10,
            Tolerance = 0.001f,
            TargetRotation = Quaternion.Identity,
            HasTargetRotation = false,
            ResolvedEntities = new List<Entity>(parentHops + 1)
        });
        return source.Chains.Count - 1;
    }
}
