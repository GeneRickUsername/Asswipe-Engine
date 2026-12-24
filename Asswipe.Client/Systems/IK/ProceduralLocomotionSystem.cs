using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Client.Systems.Animation;

namespace Asswipe.Client.Systems.IK;

/// <summary>
/// Procedural locomotion in the spirit of <i>Animation Bootcamp: An Indie Approach to Procedural Animation</i>:
/// gameplay movement stays authoritative and responsive, and the animation follows it.
///
/// <para><b>Update (PrePhysics / 10)</b> owns time: a spring makes the animation's speed estimate follow gameplay
/// <see cref="ProceduralLocomotionComponent.MoveSpeed"/>, the two speed tiers around it are picked and eased, and the
/// cycle phase advances by <em>ground distance</em> (one cycle = two steps of the tier-blended stride), so planted feet
/// move exactly with the ground.</para>
///
/// <para><b>PoseEvaluationEvent</b> (raised by AnimationEvaluationSystem, Main / -50) owns the pose:
/// <see cref="PoseEvaluationStage.Locomotion"/> blends the gait pose sequences into the working bones (cached
/// <c>PosePrototype</c>s, non-linear curves), and <see cref="PoseEvaluationStage.IkTargets"/> places each limb's
/// FABRIK target from the final committed pose, then fits the feet to the world (ground, steps, slopes and walls: see
/// <see cref="FootSurfaceSettings"/>). FABRIKSolverSystem (PostPhysics / 0) solves on top of it.
/// No pose data is evaluated anywhere else, so there is one pose pipeline, not two.</para>
/// </summary>
public sealed partial class ProceduralLocomotionSystem : EntitySystem
{
    private readonly QueryDescription _locoQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, SkeletonComponent, ProceduralLocomotionComponent>();

    /// <summary>After MeshLoadSystem has spawned the skeleton this frame.</summary>
    public override int Order => 10;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem() { }

    private readonly List<Entity> _rigs = new();
    private readonly List<Entity> _invalidRigs = new();
    private readonly GaitSequenceSampler _sampler = new();

    public override void Update(float deltaTime)
    {
        if (!float.IsNormal(deltaTime) || deltaTime <= 0f)
            return;

        float dt = MathF.Min(deltaTime, 0.1f);

        // Structural changes (chain source added, invalid gaits removed) only happen here, never inside the event.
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

            AdvanceCycle(ref rootEntity.Get<ProceduralLocomotionComponent>(), dt);
        }
    }

    /// <summary>Speed spring, tier selection and the ground-synced phase ("locomotion wheel"). Public for tests/tools.</summary>
    public static void AdvanceCycle(ref ProceduralLocomotionComponent loco, float dt)
    {
        float speed = float.IsFinite(loco.MoveSpeed) ? MathF.Max(0f, loco.MoveSpeed) : 0f;
        bool isMoving = speed > 0.01f;

        // Animation-side speed estimate: eases between tiers instead of popping when gameplay speed jumps.
        SpringDamper.Step(ref loco.SmoothedSpeed, ref loco.SpeedVelocity, speed, loco.TierBlend.Frequency, loco.TierBlend.DampingRatio, dt);
        if (loco.SmoothedSpeed < 0f) loco.SmoothedSpeed = 0f;

        // Stride amount: 1 while moving, eases to 0 at a stop so the feet settle into the rest stance.
        float idle = MathF.Max(loco.IdleSpeed, 1e-3f);
        float amountTarget = isMoving ? 1f : 0f;
        SpringDamper.Step(ref loco.StrideAmount, ref loco.StrideAmountVelocity, amountTarget, MathF.Max(loco.TierBlend.Frequency, 1f) * 1.5f, 1f, dt);
        loco.StrideAmount = Math.Clamp(loco.StrideAmount, 0f, 1f);
        if (!isMoving && loco.SmoothedSpeed < idle && loco.StrideAmount < 0.001f) loco.StrideAmount = 0f;

        // Tiers
        if (GaitSequenceSampler.ResolveTiers(loco.Gaits, loco.SmoothedSpeed, loco.TierBlend, out int a, out int b, out float w))
        {
            loco.TierA = a;
            loco.TierB = b;
            loco.TierWeight = w;
            float scaleA = SafeScale(loco.Gaits[a].StrideScale);
            float scaleB = SafeScale(loco.Gaits[b].StrideScale);
            loco.StrideScale = scaleA + (scaleB - scaleA) * Math.Clamp(w, 0f, 1f);
        }
        else
        {
            loco.TierA = loco.TierB = -1;
            loco.TierWeight = 0f;
            loco.StrideScale = 1f;
        }

        // Sneak tiers: picked by the same speed estimate, crossfaded over the normal ones by Sneak.
        float sneak = Math.Clamp(float.IsFinite(loco.Sneak) ? loco.Sneak : 0f, 0f, 1f);
        if (GaitSequenceSampler.ResolveTiers(loco.SneakGaits, loco.SmoothedSpeed, loco.TierBlend, out int sa, out int sb, out float sw))
        {
            loco.SneakTierA = sa;
            loco.SneakTierB = sb;
            loco.SneakTierWeight = sw;
            float sScaleA = SafeScale(loco.SneakGaits[sa].StrideScale);
            float sScaleB = SafeScale(loco.SneakGaits[sb].StrideScale);
            float sneakScale = sScaleA + (sScaleB - sScaleA) * Math.Clamp(sw, 0f, 1f);
            loco.StrideScale += (sneakScale - loco.StrideScale) * sneak;
        }
        else
        {
            loco.SneakTierA = loco.SneakTierB = -1;
            loco.SneakTierWeight = 0f;
        }

        // Phase
        float rate;
        float stride = ReferenceStride(loco.Limbs) * loco.StrideScale * SideStrideFactor(loco);
        float advance;
        if (loco.SyncPhaseToGroundTravel && (stride > 1e-3f || loco.CycleLengthOverride > 1e-3f))
        {
            // Stance covers half a cycle and the planted foot sweeps one stride: the wheel turns by the distance travelled.
            float travel = loco.TravelFed ? MathF.Max(0f, loco.PendingTravel) : speed * dt;
            float cycleLength = loco.CycleLengthOverride > 1e-3f ? loco.CycleLengthOverride : 2f * stride;
            advance = travel / cycleLength;
            // Backstepping turns the wheel the other way (see PlaceIkTargets): the cycle is continuous through a reversal.
            if (loco.Reverse) advance = -advance;
        }
        else
        {
            rate = isMoving ? loco.CycleSpeed * MathF.Max(0.25f, speed) : 0f;
            advance = dt * rate * (loco.Reverse ? -1f : 1f);
        }
        loco.PendingTravel = 0f;

        loco.CurrentPhase = GaitSequenceSampler.Wrap01(loco.CurrentPhase + advance);
    }

    /// <summary>
    /// Vertical centre-of-mass bounce, ground-synced: twice per cycle (one per step), lowest just after each contact. The
    /// amplitude follows constant gravity over the step time (d = g t^2 / 8, t = stride / speed), so it is bouncier at slow
    /// jogs and flattens out at a run. The planted feet stay on their IK targets, so the knees take the drop.
    /// </summary>
    public static float BounceAmplitude(in ProceduralLocomotionComponent loco)
    {
        float speed = MathF.Max(0f, loco.SmoothedSpeed);
        float stride = ReferenceStride(loco.Limbs) * loco.StrideScale * SideStrideFactor(loco);
        if (speed < 0.05f || stride < 1e-3f) return 0f;
        float t = stride / speed;
        float a = MathF.Min(MathF.Max(0f, loco.BounceMax), MathF.Max(0f, loco.BounceScale) * 9.81f * t * t / 8f);
        // Fades with the stride at a stop; a sneak gait glides lower and flatter.
        return a * Math.Clamp(loco.StrideAmount, 0f, 1f) * Math.Clamp(loco.GaitWeight, 0f, 1f) * (1f - 0.5f * Math.Clamp(loco.Sneak, 0f, 1f));
    }

    private static void ApplyBounce(Entity rig, ref ProceduralLocomotionComponent loco, Dictionary<string, BonePoseSample> working)
    {
        float a = BounceAmplitude(loco);
        loco.BounceAmplitude = a;
        loco.Bounce = 0f;
        if (a < 1e-4f || !rig.Has<SkeletonComponent>()) return;
        Entity root = rig.Get<SkeletonComponent>().RootBone;
        if (!SkeletonHierarchy.IsAlive(root)) return;
        // 0 at mid-step, -a at (just after) each contact: phase 0 and 0.5 are the left and right contacts.
        float y = -a * 0.5f * (1f + MathF.Cos(4f * MathF.PI * (loco.CurrentPhase - loco.BounceLag)));
        Asswipe.Client.Systems.Animation.RigPoseMath.TransformRoot(rig, root, working, Quaternion.Identity, Vector3.Zero, new Vector3(0f, y, 0f));
        loco.Bounce = y;
    }

    private static CrawlPoseConfigComponent CrawlConfig(Entity rig) => rig.Has<CrawlPoseConfigComponent>() ? rig.Get<CrawlPoseConfigComponent>() : new CrawlPoseConfigComponent();

    /// <summary>On one leg the body has to leave the ground for the foot to come forward.</summary>
    private void ApplyHop(Entity rig, in ProceduralLocomotionComponent loco, Dictionary<string, BonePoseSample> working)
    {
        if (!rig.Has<LostLegsComponent>() || !rig.Has<SkeletonComponent>() || loco.Limbs == null) return;
        var lost = rig.Get<LostLegsComponent>();
        float height = HopHeight(loco, lost, CrawlConfig(rig).HopHeight);
        if (height > 1e-4f) RigPoseMath.TransformRoot(rig, _grounding.RootBone(rig), working, Quaternion.Identity, Vector3.Zero, Vector3.UnitY * height);
    }

    /// <summary>How high (m) the body is in a hop now: on the ground while its last foot stands, and up while that swings.</summary>
    public static float HopHeight(in ProceduralLocomotionComponent loco, in LostLegsComponent lost, float most)
    {
        foreach (var limb in loco.Limbs)
        {
            if (limb.EndEffectorBone != lost.Foot) continue;
            float swing = (GaitSequenceSampler.Wrap01(loco.CurrentPhase + limb.PhaseOffset) - 0.5f) * 2f;
            return swing <= 0f ? 0f : most * lost.Hop * Math.Clamp(loco.StrideAmount, 0f, 1f) * MathF.Sin(MathF.PI * swing);
        }
        return 0f;
    }

    /// <summary>Key the legs take for a side step (feet together; the stride targets shuffle the feet apart and back).</summary>
    public string SideStepPose = "Idle";

    /// <summary>How sideways the movement was for a rig last frame, 0..1 (tests, debug).</summary>
    public readonly RigMap<float> SideStepWeight = new();

    /// <summary>
    /// Side steps. The gaits are forward strides (and backward, played in reverse), so moving sideways while the body faces
    /// another way (squared up, guarding, striking) used to swing the thighs and the hips forward and back while the foot
    /// targets went sideways: a moonwalk. By how sideways the movement is in the body's frame, the legs and hips blend
    /// toward <see cref="SideStepPose"/>, and the stride targets (which follow <see cref="ProceduralLocomotionComponent.MoveDirection"/>)
    /// step the feet apart and together along the movement; the knees follow the feet (IK, LegAlignmentSystem). Either way
    /// sideways is the same shuffle, the stride running toward the movement.
    /// </summary>
    private void ApplySideStep(Entity rig, ref ProceduralLocomotionComponent loco, in PoseEvaluationEvent ev)
    {
        float weight = 0f;
        // Squared up in the combat stance, every direction is the shuffle (the feet step apart and together along the
        // movement, the stance kept), never the forward walk cycle swinging the hips and thighs.
        bool combat = rig.Has<CombatMovementComponent>()
            && rig.Get<CombatMovementComponent>().SquaredUp;
        if (loco.StrideAmount > 1e-3f && rig.Has<TransformComponent>() && loco.MoveDirection.LengthSquared() > 1e-6f)
        {
            Vector3 local = Vector3.Transform(loco.MoveDirection, Quaternion.Inverse(rig.Get<TransformComponent>().Rotation));
            float flat = MathF.Sqrt(local.X * local.X + local.Z * local.Z);
            if (flat > 1e-4f)
            {
                // Fully sideways past ~65 degrees off the facing, none inside ~25 degrees.
                float side = MathF.Abs(local.X) / flat;
                float t = Math.Clamp((side - 0.42f) / (0.9f - 0.42f), 0f, 1f);
                weight = t * t * (3f - 2f * t) * Math.Clamp(loco.StrideAmount, 0f, 1f) * Math.Clamp(loco.GaitWeight, 0f, 1f);
            }
            if (combat) weight = MathF.Max(weight, Math.Clamp(loco.StrideAmount, 0f, 1f) * Math.Clamp(loco.GaitWeight, 0f, 1f));
        }
        // Eased, so turning from a strafe into a walk doesn't snap the legs.
        float prev = SideStepWeight.TryGetValue(rig, out var p) ? p : 0f;
        float k = 1f - MathF.Exp(-10f * MathF.Max(0f, ev.DeltaTime));
        weight = prev + (weight - prev) * k;
        loco.SideStep = weight < 1e-3f ? 0f : weight;
        if (weight < 1e-3f) { SideStepWeight.Remove(rig); return; }
        SideStepWeight[rig] = weight;
        ev.Blend(SideStepPose, weight, SideStepMask);
    }

    private static readonly Func<string, bool> SideStepMask = b =>
        b == "hips" || Asswipe.Client.Systems.Animation.RigPoseMath.IsLowerBody(b);

    private static float SideStrideFactor(in ProceduralLocomotionComponent loco) =>
        1f - (1f - Math.Clamp(loco.SideStepStride, 0.2f, 1f)) * Math.Clamp(loco.SideStep, 0f, 1f);

    private static float SafeScale(float s) => float.IsFinite(s) && s > 0f ? s : 1f;

    /// <summary>The longest foot stride (feet carry the body; arms just swing along).</summary>
    private static float ReferenceStride(List<ProceduralGaitLimbData>? limbs)
    {
        float stride = 0f;
        if (limbs == null) return stride;
        foreach (var limb in limbs)
        {
            if ((limb.Role is GaitLimbRole.LeftFoot or GaitLimbRole.RightFoot) && float.IsFinite(limb.StrideLength))
                stride = MathF.Max(stride, limb.StrideLength);
        }
        return stride;
    }

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (!ev.RootEntity.Has<ProceduralLocomotionComponent>())
            return;

        switch (ev.Stage)
        {
            case PoseEvaluationStage.Locomotion:
                _sampler.Apply(ev.Poses, in ev.RootEntity.Get<ProceduralLocomotionComponent>(), ev.WorkingBones);
                ApplySideStep(ev.RootEntity, ref ev.RootEntity.Get<ProceduralLocomotionComponent>(), ev);
                ApplyBounce(ev.RootEntity, ref ev.RootEntity.Get<ProceduralLocomotionComponent>(), ev.WorkingBones);
                ApplyLimpFeet(ev.RootEntity, ev);
                break;

            // After the pose layers, which would put the hips back.
            case PoseEvaluationStage.Priority:
                ApplyHop(ev.RootEntity, in ev.RootEntity.Get<ProceduralLocomotionComponent>(), ev.WorkingBones);
                break;

            case PoseEvaluationStage.IkTargets:
                if (ev.RootEntity.Has<FabrikChainSourceComponent>() && ev.RootEntity.Has<TransformComponent>())
                    PlaceIkTargets(ev.RootEntity, ev.WorkingBones, ev.RestPose, ev.DeltaTime);
                break;
        }
    }

    private void PlaceIkTargets(Entity rootEntity, Dictionary<string, BonePoseSample> working, IReadOnlyDictionary<string, BonePoseSample>? rest, float dt)
    {
        ref var loco = ref rootEntity.Get<ProceduralLocomotionComponent>();
        if (loco.Limbs == null || loco.Limbs.Count == 0)
            return;

        // Fresh world transform of the rig, kept in double.
        Matrix4X4<double> rootWorld = SkeletonHierarchy.ComputeWorldMatrix(rootEntity);
        if (!SkeletonHierarchy.IsFinite(rootWorld))
            return;

        Vector3D<double> rootPos = rootWorld.GetTranslation();
        Quaternion rootRot = WorldRotation(rootEntity);

        // Stride direction: the way we move, flipped to the facing side when backstepping. Together with the phase running
        // backwards this keeps every foot target continuous when the character reverses (stride sign x phase direction).
        // It lies across the floor the body stands on, whichever way up that is.
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rootRot));
        Vector3 flatMove = Upright.Level(loco.MoveDirection, up);
        Vector3 moveDir = flatMove.LengthSquared() > 1e-6f ? Vector3.Normalize(flatMove) : Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, rootRot));
        if (loco.Reverse) moveDir = -moveDir;
        Vector3 rightDir = Vector3.Normalize(Vector3.Cross(up, moveDir));

        // Bones by name through the parent-child hierarchy (cached per rig, rebuilt when the skeleton changes).
        var boneLookup = GetBoneLookup(rootEntity);

        ref var chainSource = ref rootEntity.Get<FabrikChainSourceComponent>();
        chainSource.Chains ??= new List<FabrikChainSpec>(loco.Limbs.Count);

        float strideScale = (loco.StrideScale > 0f ? loco.StrideScale : 1f) * SideStrideFactor(loco);
        float amount = Math.Clamp(loco.StrideAmount, 0f, 1f);
        _placed.Clear();
        var (hurtL, hurtR) = LimpOf(rootEntity);
        Vector3 turning = TurnRate(rootEntity, rootRot, dt);

        foreach (var limb in loco.Limbs)
        {
            if (string.IsNullOrWhiteSpace(limb.EndEffectorBone))
                continue;

            if (!boneLookup.TryGetValue(limb.EndEffectorBone, out Entity effector) || !effector.IsAlive())
            {
                LogError($"Missing bone '{limb.EndEffectorBone}' on entity #{rootEntity.Id}; removing ProceduralLocomotionComponent.");
                _invalidRigs.Add(rootEntity);
                return;
            }

            // A limb without an authored chain gets a 3-joint chain: effector + 2 parent hops (foot <- shin <- thigh,
            // hand <- forearm <- upper_arm). MaxChainLength counts hops, not joints; 3 hops reached the hips/clavicle,
            // so both leg chains rooted at the hips and every leg solve swung the whole body.
            int chainIndex = FindOrCreateChainIndex(ref chainSource, limb.EndEffectorBone, parentHops: 2);

            float phase = GaitSequenceSampler.Wrap01(loco.CurrentPhase + limb.PhaseOffset);
            Vector3 offset;
            float hurt = limb.Role == GaitLimbRole.LeftFoot ? hurtL : limb.Role == GaitLimbRole.RightFoot ? hurtR : 0f;
            if (hurt > 0.001f)
            {
                // The limp: a hurt leg takes a shorter step, at an odd angle (toed out, set wide), and spends less of the
                // cycle bearing weight (its stance is cut short, the sound leg carries the body longer).
                // Outward: the side of the body the foot rests on (rightDir is up × the move, the way +yaw turns it).
                float side = Vector3.Dot(Vector3.Transform(limb.RestLocalOffset, rootRot), rightDir);
                float outSide = MathF.Abs(side) > 1e-4f ? MathF.Sign(side) : (limb.Role == GaitLimbRole.LeftFoot ? 1f : -1f);
                float angle = outSide * hurt * LimpStepAngle * MathF.PI / 180f;
                var turn = Quaternion.CreateFromAxisAngle(up, angle);
                Vector3 legDir = Vector3.Normalize(Vector3.Transform(moveDir, turn));
                Vector3 legRight = Vector3.Normalize(Vector3.Cross(up, legDir));
                float stance = 0.5f - LimpStanceCut * hurt;
                float warped = phase < stance ? phase / stance * 0.5f : 0.5f + (phase - stance) / (1f - stance) * 0.5f;
                offset = EvaluateStrideOffset(legDir, legRight, rootRot, limb, warped, amount, strideScale * (1f - LimpStrideCut * hurt))
                         + rightDir * (outSide * LimpWiden * hurt);
            }
            else offset = EvaluateStrideOffset(moveDir, rightDir, rootRot, limb, phase, amount, strideScale);

            if (turning != Vector3.Zero)
            {
                Vector3 rests = Vector3.Transform(limb.RestLocalOffset, rootRot);
                offset += TurnStep(turning, rests, Vector3.Dot(offset - rests, moveDir), loco.MoveSpeed, limb.StrideLength * strideScale);
            }

            bool foot = limb.Role is GaitLimbRole.LeftFoot or GaitLimbRole.RightFoot, standsOn = true;
            if (foot && rootEntity.Has<LostLegsComponent>() && rootEntity.Get<LostLegsComponent>() is var lost)
            {
                standsOn = limb.EndEffectorBone == lost.Foot;
                // The last foot goes under the middle of the body.
                if (standsOn)
                {
                    Vector3 left = Vector3.Transform(Vector3.UnitX, rootRot), rests = Vector3.Transform(limb.RestLocalOffset, rootRot) + rightDir * limb.LateralOffset;
                    offset -= left * (Vector3.Dot(rests, left) * CrawlConfig(rootEntity).HopFootUnder * lost.Hop);
                }
            }

            if (FabrikSolver.IsFinite(offset))
            {
                var spec = chainSource.Chains[chainIndex];
                spec.TargetPosition = rootPos + offset.ToDouble(); // offset in float, absolute position in double
                chainSource.Chains[chainIndex] = spec;
                if (standsOn) _placed.Add(new PlacedLimb(chainIndex, foot, limb.EndEffectorBone));
            }
        }

        ApplyGuardStance(rootEntity, ref chainSource, boneLookup, working, rest, rootRot);
        ApplySurface(rootEntity, ref loco, ref chainSource, boneLookup, working, rootPos, rootRot, dt);
        ApplyHeadLook(rootEntity, ref loco, ref chainSource, boneLookup, working, rest, rootRot, dt);
    }

    [Dependency] private GuardAnimationSystem _guards = default!;
    [Dependency] private RigGroundingSystem _grounding = default!;

    /// <summary>Last guard stance shift of the feet per rig (m, largest foot; tests, debug).</summary>
    public readonly RigMap<float> LastStanceShift = new();

    /// <summary>
    /// The guard's stance (a guard pose that places the feet, Atk_GuardAlt's bladed side-on stance): each foot target is
    /// moved across the ground by how far the posed foot sits from the rest pose's foot, so the stride steps around the
    /// stance instead of around the feet-together rest, and standing still the feet stay where the guard puts them
    /// (TurnStepAnimationSystem steps them there).
    /// </summary>
    private void ApplyGuardStance(Entity rig, ref FabrikChainSourceComponent source, Dictionary<string, Entity> bones,
        Dictionary<string, BonePoseSample> working, IReadOnlyDictionary<string, BonePoseSample>? rest, Quaternion rootRot)
    {
        if (rest == null || _guards.GuardWeight(rig) <= 0.001f) { LastStanceShift.Remove(rig); return; }
        if (!rig.Has<CombatMovementComponent>() || !rig.Get<CombatMovementComponent>().SquaredUp)
        { LastStanceShift.Remove(rig); return; }
        var restPose = rest as Dictionary<string, BonePoseSample> ?? new Dictionary<string, BonePoseSample>(rest);
        Vector3 scale = rig.Has<TransformComponent>() ? rig.Get<TransformComponent>().Scale : Vector3.One;
        float largest = 0f;
        foreach (var limb in _placed)
        {
            if (!limb.Foot || !bones.TryGetValue(limb.Bone, out var foot) || !SkeletonHierarchy.IsAlive(foot)) continue;
            Vector3 shift = Asswipe.Client.Systems.Animation.RigPoseMath.CharPosition(rig, foot, working)
                          - Asswipe.Client.Systems.Animation.RigPoseMath.CharPosition(rig, foot, restPose);
            shift.Y = 0f; // across the ground; the gait and the surface keep the height
            shift *= scale;
            // On one leg there is no stance to hold: the foot stays under the body.
            if (rig.Has<LostLegsComponent>()) shift *= 1f - rig.Get<LostLegsComponent>().Hop * CrawlConfig(rig).HopFootUnder;
            if (!FabrikSolver.IsFinite(shift)) continue;
            var spec = source.Chains[limb.Chain];
            spec.TargetPosition += Vector3.Transform(shift, rootRot).ToDouble();
            source.Chains[limb.Chain] = spec;
            largest = MathF.Max(largest, shift.Length());
        }
        LastStanceShift[rig] = largest;
    }

    /// <summary>The procedural limp: shortest share of the stride a useless leg keeps (it takes this much less), its
    /// step angle (degrees, toed out), how far out it is set (m), and how much of the cycle's stance it gives up.</summary>
    public float LimpStrideCut { get; set; } = 0.55f;
    public float LimpStepAngle { get; set; } = 28f;
    public float LimpWiden { get; set; } = 0.07f;
    public float LimpStanceCut { get; set; } = 0.15f;
    /// <summary>Leg function where the limp starts, and where it is full.</summary>
    public float LimpFrom { get; set; } = 0.7f;
    public float LimpFull { get; set; } = 0.15f;

    /// <summary>How much each leg limps (0 whole .. 1 full limp), from the body's limb condition.</summary>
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

    /// <summary>Locomotion stage: a limping foot is turned out (toes pointing off the line it walks).</summary>
    private void ApplyLimpFeet(Entity rig, in PoseEvaluationEvent ev)
    {
        var (l, r) = LimpOf(rig);
        if (l <= 0.001f && r <= 0.001f) return;
        var bones = GetBoneLookup(rig);
        const float deg = MathF.PI / 180f;
        if (l > 0.001f && bones.TryGetValue("foot.L", out var fl))
            Asswipe.Client.Systems.Animation.RigPoseMath.RotateBoneInCharSpace(rig, fl, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitY, l * LimpStepAngle * deg));
        if (r > 0.001f && bones.TryGetValue("foot.R", out var fr))
            Asswipe.Client.Systems.Animation.RigPoseMath.RotateBoneInCharSpace(rig, fr, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -r * LimpStepAngle * deg));
    }

    /// <summary>Bones by name, through the shared per-rig map (rebuilt when the skeleton changes or a bone dies).</summary>
    private static Dictionary<string, Entity> GetBoneLookup(Entity rig) => SkeletonHierarchy.BoneMap(rig);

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

    /// <summary>
    /// Reuses a chain (from YAML or an earlier frame) that ends at <paramref name="boneName"/>, or adds an unresolved one
    /// that FABRIKSolverSystem resolves through the hierarchy (<paramref name="parentHops"/> parent hops, so <c>parentHops + 1</c> joints).
    /// </summary>
    private static int FindOrCreateChainIndex(ref FabrikChainSourceComponent source, string boneName, int parentHops)
    {
        for (int i = 0; i < source.Chains.Count; i++)
        {
            if (string.Equals(source.Chains[i].EndEffectorBone, boneName, StringComparison.Ordinal))
                return i;
        }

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

    /// <summary>
    /// Stride target relative to the rig's world position.
    /// Stance [0, 0.5): the foot moves back <em>linearly</em>, because it is planted and the body moves at constant
    /// speed (any easing here would make it slide). Swing [0.5, 1): the foot accelerates forward and decelerates into
    /// the next contact (SmootherStep) while lifting on a sine arc, instead of the old constant-velocity swing.
    /// </summary>
    public static Vector3 EvaluateStrideOffset(
        Vector3 forwardDir,
        Vector3 rightDir,
        Quaternion rootRot,
        in ProceduralGaitLimbData limb,
        float phase,
        float amount,
        float strideScale)
    {
        Vector3 baseOffset = Vector3.Transform(limb.RestLocalOffset, rootRot) + rightDir * limb.LateralOffset;

        if (amount <= 0.0001f)
            return baseOffset;

        float strideLength = limb.StrideLength * strideScale * amount;
        float strideHeight = limb.StrideHeight * MathF.Sqrt(strideScale) * amount;

        float stridePos;
        float lift = 0f;

        if (phase < 0.5f)
        {
            float t = phase / 0.5f; // 0 -> 1
            stridePos = float.Lerp(strideLength * 0.5f, -strideLength * 0.5f, t);
        }
        else
        {
            float t = (phase - 0.5f) / 0.5f; // 0 -> 1
            float eased = t * t * t * (t * (t * 6f - 15f) + 10f);
            stridePos = float.Lerp(-strideLength * 0.5f, strideLength * 0.5f, eased);
            lift = MathF.Sin(t * MathF.PI) * strideHeight;
        }

        return baseOffset + forwardDir * stridePos + Vector3.Transform(Vector3.UnitY, rootRot) * lift;
    }
}
