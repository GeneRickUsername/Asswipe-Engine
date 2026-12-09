using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Poses the crouch spring, jumps and the evasive maneuvers (<see cref="Maneuver"/>) that
/// <see cref="Asswipe.Shared.Movement.CombatMovementSystem"/> drives, as an Overlay layer on top of locomotion. Every pose is
/// a cached <see cref="PosePrototype"/> (<c>Assets/Prototypes/Poses</c>) fetched through the event's pose cache, so they can be
/// re-authored in the Animation Editor:
///
/// <list type="bullet">
/// <item><b>Crouch</b>: <c>Crouch</c> at <see cref="CombatMovementComponent.Crouch"/> (a spring, so a fast crouch dips past
/// the pose and settles, and a landing compresses the knees). While sneaking with sneak gaits, the gait carries the crouch.</item>
/// <item><b>Jumps</b>: <c>Jump_Up</c> while rising, crossfading into <c>Jump_Down</c> (knees up for the landing) while falling.</item>
/// <item><b>Dodge leaps</b> (Q/E): <c>Leap_Tuck</c>, knees up, eased in at the take-off and out before the landing.</item>
/// <item><b>Duck</b> (F): a pose sequence, current pose, <c>Crouch</c>, <c>Duck_GetUp_Face</c> (down on the hands, getting
/// up off the face), <c>Crouch</c>, current pose.</item>
/// <item><b>Ball roll</b>: the over-the-head tuck (<c>Roll_Forward_0_Tuck</c>) and the side tuck (<c>Roll_Side_0_Tuck</c>),
/// mixed by the roll's direction relative to the body, with the whole body turned about the hips by the rolled angle.</item>
/// <item><b>Back leap</b> (backstep standing): a low hop back, <c>Leap_Tuck</c> lightly then <c>Jump_Down</c>; the feet reach
/// for the ground under them (ray cast) on the way down and stay planted where they touched while the body settles.</item>
/// </list>
///
/// <para>The body is kept on the ground by foot planting: after the pose is blended, the root bone is lowered so the
/// lower foot sits at its rest height, which is what makes a deep crouch bend the knees instead of sinking the model.
/// At the IkOverrides stage the limbs' IK targets are moved onto the posed limbs, so the solver follows the maneuver
/// rather than the walk cycle's targets.</para>
/// </summary>
public sealed partial class ManeuverAnimationSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public const string StandPose = "Stand";
    public const string CrawlPose = "Crawl", PronePose = "Prone";
    public const string CrouchPose = "Crouch";
    public const string JumpUpPose = "Jump_Up";
    public const string JumpDownPose = "Jump_Down";
    public const string LeapPose = "Leap_Tuck";
    public const string DuckFacePose = "Duck_GetUp_Face";
    public const string RollPose = "Roll_Tuck";
    public const string RollForwardTuck = "Roll_Forward_0_Tuck", RollForwardOpen = "Roll_Forward_1_Open";
    public const string RollSideTuck = "Roll_Side_0_Tuck", RollSideOpen = "Roll_Side_1_Open";
    /// <summary>The quick duck's pose chain (per-step durations); without it the duck falls back to <see cref="DuckWeights"/>.</summary>
    public const string QuickDuckChain = "Maneuver_QuickDuck";

    /// <summary>Before AnimationEvaluationSystem (Main / -50), so the frame's debug values are cleared first.</summary>
    public override int Order => -100;

    /// <summary>Clears the debug values; the pose layer fills them in again while the rigs are evaluated.</summary>
    public override void Update(float deltaTime)
    {
        LastRootDrop = 0f;
        LastBodyAngle = 0f;
    }

    /// <summary>Feet are planted while grounded and not mid-air maneuver (set false to see the raw pose).</summary>
    public bool PlantFeet = true;
    /// <summary>Last frame's root drop in metres (tests, debug).</summary>
    public float LastRootDrop { get; private set; }
    /// <summary>Last frame's whole-body turn in degrees (tests, debug).</summary>
    public float LastBodyAngle { get; private set; }
    /// <summary>Last frame's continuous stance (0 stand .. 3 prone), and how low the body's lowest contact put the root (tests).</summary>
    public float LastStance { get; private set; }
    /// <summary>Last frame's roll keyframe weights: over-the-head tuck and side tuck (tests, debug).</summary>
    public (float OverHead, float Side) LastRollMix { get; private set; }
    /// <summary>Last frame's weights of the duck sequence's two keys (tests, debug).</summary>
    public (float Crouch, float Face) LastDuckWeights { get; private set; }
    /// <summary>Last frame's jump weights: how much of the jump layer is on, and Jump_Up (0) .. Jump_Down (1).</summary>
    public (float Air, float Down) LastJump { get; private set; }

    private readonly Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);
    private static readonly string[] Effectors = { "foot.L", "foot.R", "hand.L", "hand.R" };
    /// <summary>Per rig: how far the jump layer is faded in (eases in at take-off and out on landing).</summary>
    private readonly Dictionary<Entity, (float Weight, float Velocity)> _air = new();

    /// <summary>Jump pose spring: natural frequency (Hz) and damping ratio (below 1 it follows through a little).</summary>
    public float AirFrequency = 2.6f;
    public float AirDamping = 0.7f;

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        Entity rig = ev.RootEntity;
        if (!rig.Has<CombatMovementComponent>()) return;
        ref var move = ref rig.Get<CombatMovementComponent>();

        switch (ev.Stage)
        {
            case PoseEvaluationStage.Overlay: Pose(rig, ref move, ev); break;
            case PoseEvaluationStage.IkOverrides: PlaceTargets(rig, in move, ev); break;
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Pose
    // ---------------------------------------------------------------------------------------------------------

    private readonly BakedPose?[] _stanceKeys = new BakedPose?[3];

    private BakedPose?[] FillStanceKeys(BakedPose? crouch, BakedPose? duck, BakedPose? prone)
    {
        _stanceKeys[0] = crouch; _stanceKeys[1] = duck; _stanceKeys[2] = prone;
        return _stanceKeys;
    }

    private void Pose(Entity rig, ref CombatMovementComponent move, in PoseEvaluationEvent ev)
    {
        float crouch = Math.Clamp(move.Crouch, 0f, 1.3f);
        var kind = move.Maneuver;
        float p = move.ManeuverProgress;
        float air = StepAir(rig, in move, ev.DeltaTime);

        if (crouch <= 0.001f && kind == Maneuver.None && air <= 0.001f) return;
        float angle = 0f;        // whole-body turn this frame, degrees
        Vector3 turnAxis = Vector3.UnitX;
        bool grounded = false;   // a ground roll: keep the tucked body on the floor

        // The held crouch (a sneak gait already strides crouched). It stays under the duck: the duck's chain blends in from
        // the live pose and back out to it, so ducking out of a crouch or a run doesn't snap to standing at either end.
        // Below the crouch the stance chain runs Crouch -> Duck -> Prone along Low (0 = crouch, 1 = duck, 2 = prone):
        // one piecewise lerp between neighbouring baked keys, so Tab-to-prone passes through every stage with no
        // pose popping in or out. Moving, the crawl gaits carry the low stances instead.
        float low = Math.Clamp(move.Low, 0f, 2f);
        float lowStill = 1f - Stride(rig);
        float crouchWeight = crouch * (1f - SneakStride(rig));
        float lowWeight = lowStill + (1f - lowStill) * (1f - HasLowGaits(rig));
        var kCrouch = ev.Bake(CrouchPose);
        var kDuck = ev.Bake(DuckFacePose);
        var kProne = ev.Bake(PronePose);
        if (low <= 0.001f)
        {
            if (crouchWeight > 0.001f) ev.BlendPose(CrouchPose, crouchWeight);
        }
        else if (ev.Baked != null && kCrouch != null && kDuck != null && kProne != null)
        {
            float w = crouchWeight + (lowWeight - crouchWeight) * Math.Clamp(low / 0.15f, 0f, 1f);
            if (w > 0.001f)
                PoseBaking.BlendAlong(ev.WorkingBones, ev.Baked.Skeleton, FillStanceKeys(kCrouch, kDuck, kProne), low, w);
        }
        else
        {
            float duck = Math.Clamp(low, 0f, 1f), prone = Math.Clamp(low - 1f, 0f, 1f);
            if (crouchWeight > 0.001f) ev.BlendPose(CrouchPose, crouchWeight * (1f - duck));
            ev.BlendPose(DuckFacePose, duck * (1f - prone) * lowWeight);
            if (prone > 0.001f) ev.BlendPose(PronePose, prone * lowWeight);
        }
        LastStance = move.Stance;
        LastStance = move.Stance;

        // Jumps (not maneuvers): up while rising, down (knees up for the landing) while falling.
        if (air > 0.001f && kind == Maneuver.None)
        {
            float down = StepDown(rig, in move, ev.DeltaTime);
            LastJump = (air, down);
            ev.BlendPose(JumpUpPose, air);
            ev.BlendPose(JumpDownPose, air * down);
        }

        switch (kind)
        {
            case Maneuver.LeapLeft or Maneuver.LeapRight:
                // In and out with the jump, strongest around the apex.
                ev.BlendPose(LeapPose, Ramp(p, 0.18f, 0.75f));
                break;

            case Maneuver.QuickDuck when Proto.TryIndex<PoseChainPrototype>(QuickDuckChain) is { Steps.Count: > 0 } duckChain:
            {
                // The authored chain, sampled in real seconds: each step travels over its own duration.
                PoseChainMath.Sample(duckChain.Steps, move.ManeuverTime, duckChain.Return, false, false, out int from, out int to, out float w);
                var (wFrom, wTo) = PoseChainMath.Apply(ev.Poses, duckChain.Steps, from, to, w, ev.WorkingBones);
                // Visible share of each key: the "to" pose is blended over the "from" pose, so "from" shows by 1 - wTo.
                float c = 0f, f = 0f, fromShown = wFrom * (to >= 0 ? 1f - wTo : 1f);
                if (from >= 0) { if (duckChain.Steps[from].Pose.Id == DuckFacePose) f += fromShown; else c += fromShown; }
                if (to >= 0) { if (duckChain.Steps[to].Pose.Id == DuckFacePose) f += wTo; else c += wTo; }
                LastDuckWeights = (MathF.Min(1f, c + f), f);
                break;
            }

            case Maneuver.QuickDuck:
            {
                DuckWeights(p, out float wCrouch, out float wFace);
                LastDuckWeights = (wCrouch, wFace);
                ev.BlendPose(CrouchPose, wCrouch);
                ev.BlendPose(DuckFacePose, wFace);
                break;
            }

            case Maneuver.Roll or Maneuver.AirFlip:
            {
                // Two keyframes mixed by the roll's angle to the body: straight ahead (or back) is the over-the-head
                // tuck, square to the side the side tuck, anything between a mix of both.
                float side = MathF.Abs(MathF.Sin(move.RollHeading));
                // Tuck in quickly (a flip that became a roll on touch-down is already tucked), open out of it over the last
                // stretch of the turn so the body comes up into the crouch (Ctrl held) or onto its feet.
                float tuck = Smooth(Math.Clamp(MathF.Max(move.ManeuverTime / 0.1f, move.RollAngle / 40f), 0f, 1f));
                float toUpright = 360f - Math.Clamp(move.RollAngle, 0f, 360f);
                // A turn that runs into another stays tucked through the upright point.
                if (!(kind == Maneuver.Roll && move.RollContinues)) tuck *= Smooth(Math.Clamp(toUpright / 90f, 0f, 1f));
                LastRollMix = (tuck * (1f - side), tuck * side);
                ev.BlendPose(RollForwardTuck, tuck);
                ev.BlendPose(RollSideTuck, tuck * side);
                // Turn about the axis square to the roll's direction (in the body's frame, +X = left).
                var d = new Vector3(MathF.Sin(move.RollHeading), 0f, MathF.Cos(move.RollHeading));
                turnAxis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, d));
                angle = move.RollAngle;
                grounded = kind == Maneuver.Roll && move.Grounded;
                if (angle == 0f) angle = 1e-3f;
                break;
            }

            case Maneuver.BackLeap:
            {
                // Tucked a little in the air, knees coming up for the landing on the way down, settling after touch-down.
                float airT = move.ManeuverAirTime > 1e-3f ? Math.Clamp(move.ManeuverTime / move.ManeuverAirTime, 0f, 1f) : 1f;
                float settle = move.Grounded && move.ManeuverTime > move.ManeuverAirTime * 0.5f
                    ? Math.Clamp((move.ManeuverTime - move.ManeuverAirTime) / MathF.Max(0.05f, move.BackLeapSettle), 0f, 1f) : 0f;
                float fade = 1f - Smooth(settle);
                ev.BlendPose(LeapPose, 0.45f * Ramp(airT, 0.25f, 0.6f) * fade);
                ev.BlendPose(JumpDownPose, Smooth(Math.Clamp((airT - 0.45f) / 0.45f, 0f, 1f)) * fade);
                break;
            }
        }

        var rootBone = RootBone(rig);
        if (rootBone == Entity.Null) return;

        if (angle != 0f)
        {
            LastBodyAngle = angle;
            // Turn the whole body about the hips.
            Vector3 pivot = new(0f, HipHeight(rig, ev.WorkingBones), 0f);
            var rotation = Quaternion.CreateFromAxisAngle(turnAxis, angle * (MathF.PI / 180f));
            RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, rotation, pivot, Vector3.Zero);
            if (grounded)
            {
                // A ground roll touches the floor all the way round: drop (or lift) the turned body so its lowest part
                // (head, back, shoulders, hips or shins, each with its thickness) rests on the ground instead of the ball
                // turning about standing hip height above it.
                float lowest = LowestBodyPoint(rig, ev.WorkingBones);
                if (float.IsFinite(lowest))
                {
                    LastRollClearance = lowest;
                    RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.Identity, Vector3.Zero, new Vector3(0f, -lowest, 0f));
                }
            }
            return; // the body is off its feet; planting them would fight the turn
        }

        // How much the feet are planted: a spring toward 1 on the ground and 0 in the air. It used to switch on in the frame
        // of touch-down, dropping the hips by the whole of the airborne pose's tucked feet at once (the landing snap).
        float plant = StepPlant(rig, PlantFeet && move.Grounded, ev.DeltaTime);
        if (!PlantFeet || plant <= 1e-3f) return;

        // Foot planting: drop the root until the lower foot is back at its rest height, so a crouch bends the knees
        // instead of lowering the model through the floor (and the spring's overshoot is a real dip).
        float posed = move.Low > 0.02f ? LowestContact(rig, ev, out float rest) : LowestFoot(rig, ev, out rest);
        float drop = (posed - rest) * plant;
        if (MathF.Abs(drop) > 0.0005f && float.IsFinite(drop))
        {
            LastRootDrop = -drop;
            RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.Identity, Vector3.Zero, new Vector3(0f, -drop, 0f));
        }
    }

    /// <summary>
    /// The duck sequence's key weights at progress <paramref name="p"/>: current pose, Crouch (0.22), Duck_GetUp_Face
    /// (0.5), Crouch (0.78), current pose. Crouch is blended first and the face pose over it, so between the middle keys
    /// the face weight alone moves the body from the crouch to the ground and back.
    /// </summary>
    public static void DuckWeights(float p, out float crouch, out float face)
    {
        p = Math.Clamp(p, 0f, 1f);
        const float a = 0.22f, b = 0.5f, c = 0.78f;
        crouch = p < a ? Smooth(p / a) : p > c ? 1f - Smooth((p - c) / (1f - c)) : 1f;
        face = p <= a || p >= c ? 0f : p < b ? Smooth((p - a) / (b - a)) : 1f - Smooth((p - b) / (c - b));
    }

    /// <summary>Per rig: how much the feet are planted (0 in the air, 1 on the ground) and its rate.</summary>
    private readonly Dictionary<Entity, (float Weight, float Velocity)> _plant = new();
    /// <summary>Foot planting spring: natural frequency (Hz), critically damped.</summary>
    public float PlantFrequency = 4.5f;

    /// <summary>Last frame's foot-planting weight (tests, debug).</summary>
    public float LastPlantWeight { get; private set; }

    private float StepPlant(Entity rig, bool grounded, float dt)
    {
        var (w, v) = _plant.TryGetValue(rig, out var st) ? st : (grounded ? 1f : 0f, 0f);
        SpringDamper.Step(ref w, ref v, grounded ? 1f : 0f, PlantFrequency, 1f, MathF.Max(0f, dt));
        w = Math.Clamp(w, 0f, 1f);
        _plant[rig] = (w, v);
        if (_plant.Count > 512) _plant.Clear();
        LastPlantWeight = w;
        return w;
    }

    /// <summary>Eases the jump layer in while airborne (not wall running, no maneuver) and out after landing.</summary>
    private float StepAir(Entity rig, in CombatMovementComponent move, float dt)
    {
        // A spring-damper, not a ramp: the jump poses ease in with a little follow-through and, on touch-down, ease out while
        // the crouch spring takes the landing impulse (CombatMovementSystem), so there is no separate landing snap.
        bool inAir = !move.Grounded && move.Mode == MovementMode.Airborne && move.Maneuver == Maneuver.None;
        var (w, v) = _air.GetValueOrDefault(rig);
        SpringDamper.Step(ref w, ref v, inAir ? 1f : 0f, AirFrequency, AirDamping, MathF.Max(0f, dt));
        w = Math.Clamp(w, 0f, 1.1f);
        if (!inAir && w <= 1e-3f && MathF.Abs(v) < 1e-2f) { _air.Remove(rig); _down.Remove(rig); return 0f; }
        _air[rig] = (w, v);
        if (_air.Count > 512) _air.Clear();
        return w;
    }

    /// <summary>Per rig: the jump layer's Jump_Up .. Jump_Down mix and its rate.</summary>
    private readonly Dictionary<Entity, (float Value, float Velocity)> _down = new();

    /// <summary>
    /// The Jump_Up .. Jump_Down mix, followed by a spring while airborne and <em>held</em> once grounded. It used to be read
    /// straight from the vertical speed, so the frame the feet touched (speed 0) it jumped from Jump_Down to a half-and-half
    /// mix with Jump_Up: the arms and legs snapped to another keyframe on every landing.
    /// </summary>
    private float StepDown(Entity rig, in CombatMovementComponent move, float dt)
    {
        float target = JumpDownFraction(rig, in move);
        var (d, v) = _down.TryGetValue(rig, out var st) ? st : (target, 0f);
        if (!move.Grounded) SpringDamper.Step(ref d, ref v, target, 5f, 1f, MathF.Max(0f, dt));
        else v = 0f;
        d = Math.Clamp(d, 0f, 1f);
        _down[rig] = (d, v);
        if (_down.Count > 512) _down.Clear();
        return d;
    }

    /// <summary>0 at take-off speed going up, 0.5 at the apex, 1 falling at half the take-off speed.</summary>
    private static float JumpDownFraction(Entity rig, in CombatMovementComponent move)
    {
        Vector3 up = rig.Has<TransformComponent>() ? Vector3.Transform(Vector3.UnitY, rig.Get<TransformComponent>().Rotation) : Vector3.UnitY;
        float vUp = Vector3.Dot(move.Velocity, up);
        float j = MathF.Max(1f, move.JumpSpeed);
        return Smooth(Math.Clamp(0.5f - vUp / j, 0f, 1f));
    }

    private static float Stride(Entity rig) =>
        rig.Has<ProceduralLocomotionComponent>() ? Math.Clamp(rig.Get<ProceduralLocomotionComponent>().StrideAmount, 0f, 1f) : 0f;

    /// <summary>1 when the rig has crawl gaits (they carry the low pose while moving), else 0.</summary>
    private static float HasLowGaits(Entity rig) =>
        rig.Has<ProceduralLocomotionComponent>() && rig.Get<ProceduralLocomotionComponent>().CrawlGaits is { Count: > 0 } ? 1f : 0f;

    /// <summary>How much a sneak gait is striding (it carries the crouch then), 0 without sneak gaits.</summary>
    private static float SneakStride(Entity rig)
    {
        if (!rig.Has<ProceduralLocomotionComponent>()) return 0f;
        ref var loco = ref rig.Get<ProceduralLocomotionComponent>();
        if (loco.SneakGaits == null || loco.SneakGaits.Count == 0) return 0f;
        return Math.Clamp(loco.StrideAmount, 0f, 1f);
    }

    /// <summary>0 -> 1 -> 0 over the maneuver, flat through the middle (in over <paramref name="inFrac"/>, out after <paramref name="outFrac"/>).</summary>
    public static float Ramp(float p, float inFrac, float outFrac)
    {
        p = Math.Clamp(p, 0f, 1f);
        float w = p < inFrac ? p / MathF.Max(1e-3f, inFrac)
                : p > outFrac ? 1f - (p - outFrac) / MathF.Max(1e-3f, 1f - outFrac)
                : 1f;
        return Smooth(Math.Clamp(w, 0f, 1f));
    }

    /// <summary>A single smooth bump: 0 at the ends, 1 in the middle.</summary>
    public static float Bump(float p) => Smooth(MathF.Sin(MathF.PI * Math.Clamp(p, 0f, 1f)));

    /// <summary>Turn fraction over a maneuver: slow out of the start, fast through the middle, slow into the landing.</summary>
    public static float Spin(float p)
    {
        p = Math.Clamp(p, 0f, 1f);
        return p * p * (3f - 2f * p);
    }

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    // ---------------------------------------------------------------------------------------------------------
    // IK targets
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>Seconds a limb takes to hand over between the pose and secondary IK (both ways).</summary>
    public float PoseLockTime = 0.22f;

    /// <summary>Per rig and effector bone: how far the pose owns the chain (0 = secondary IK, 1 = the baked pose).</summary>
    private readonly Dictionary<(Entity Rig, string Bone), float> _locks = new();

    /// <summary>Last frame's pose lock of a chain (tests, debug).</summary>
    public float PoseLock(Entity rig, string bone) => _locks.GetValueOrDefault((rig, bone));

    /// <summary>
    /// While a maneuver, a jump or a crouch is on, the limbs belong to the baked pose: their chains are locked
    /// (<see cref="FabrikChainSpec.PoseLock"/>), so FABRIK does not solve them at all. They used to be solved toward targets
    /// copied from the posed limbs, warm-started from last frame's solve, which let a knee flip to the other side mid-roll
    /// and dragged the feet through the body between poses. The lock eases in and out over <see cref="PoseLockTime"/>, so
    /// landing or standing up hands the feet back to ground placement without a snap. A back leap's feet stay with
    /// secondary IK: they reach for the ground under them and plant where they touched.
    /// </summary>
    private void PlaceTargets(Entity rig, in CombatMovementComponent move, in PoseEvaluationEvent ev)
    {
        if (move.Maneuver != Maneuver.BackLeap) _plants.Remove(rig);
        if (!rig.Has<FabrikChainSourceComponent>()) return;
        var chains = rig.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;

        bool air = _air.ContainsKey(rig);
        bool maneuver = move.Maneuver != Maneuver.None;
        bool low = move.Crouch > 0.05f || move.Low > 0.02f;
        float step = ev.DeltaTime / MathF.Max(0.01f, PoseLockTime);
        Dictionary<string, Entity>? bones = null;

        for (int i = 0; i < chains.Count; i++)
        {
            string name = chains[i].EndEffectorBone;
            if (string.IsNullOrEmpty(name)) continue;
            bool limb = Array.IndexOf(Effectors, name) >= 0;
            bool foot = name.StartsWith("foot", StringComparison.Ordinal);
            float want = 0f;
            if (limb && (maneuver || air || low)) want = 1f;
            if (name == "head" && move.IsRolling) want = 1f; // the head look would push the upside-down head into the floor
            var spec = chains[i];

            if (move.Maneuver == Maneuver.BackLeap && foot)
            {
                // World-grounded secondary IK: the posed foot, pulled onto the ground and planted on touch-down.
                bones ??= Bones(rig);
                if (bones.TryGetValue(name, out Entity bone) && SkeletonHierarchy.IsAlive(bone))
                {
                    Vector3 local = RigPoseMath.CharPosition(rig, bone, ev.WorkingBones);
                    if (float.IsFinite(local.X) && float.IsFinite(local.Y) && float.IsFinite(local.Z))
                    {
                        spec.TargetPosition = PlantFoot(rig, in move, ev, name, RigPoseMath.ToWorld(rig, local));
                        spec.HasTargetRotation = false;
                        spec.Claimed = true;
                        want = 0f;
                    }
                }
            }

            var key = (rig, name);
            float current = _locks.GetValueOrDefault(key);
            current = want > current ? MathF.Min(want, current + step) : MathF.Max(want, current - step);
            if (current <= 0f) _locks.Remove(key); else _locks[key] = current;
            spec.PoseLock = Smooth(current);
            chains[i] = spec;
        }
        if (_locks.Count > 4096) _locks.Clear();
    }

    /// <summary>Per rig, the world positions where a back leap's feet touched down (planted until the maneuver ends).</summary>
    private readonly Dictionary<Entity, Dictionary<string, Vector3D<double>>> _plants = new();

    /// <summary>Last back-leap foot targets and the ground found under them (tests, debug).</summary>
    public readonly Dictionary<string, (Vector3D<double> Target, double GroundUp, bool Planted)> LastPlant = new(StringComparer.Ordinal);

    /// <summary>
    /// A back leap's foot target: on the way down (past 45% of the air time) it is pulled onto the ground under the foot
    /// (ray cast along the rig's down axis) at the foot's rest height; it never goes below that ground; and from the first
    /// grounded frame it stays fixed in the world, so the feet plant while the knees absorb the landing.
    /// </summary>
    private Vector3D<double> PlantFoot(Entity rig, in CombatMovementComponent move, in PoseEvaluationEvent ev, string foot, Vector3D<double> posed)
    {
        if (!_plants.TryGetValue(rig, out var planted)) _plants[rig] = planted = new Dictionary<string, Vector3D<double>>(StringComparer.Ordinal);
        if (_plants.Count > 256) { _plants.Clear(); _plants[rig] = planted; }
        if (planted.TryGetValue(foot, out var locked))
        {
            LastPlant[foot] = (locked, 0, true);
            return locked;
        }

        var frame = PoseAuthoring.GetRigFrame(rig);
        Vector3 up = Vector3.Transform(Vector3.UnitY, frame.Rotation);
        float restFoot = RestFootHeight(rig, ev);
        Vector3D<double> result = posed;

        // Ground under the foot (from a metre above it). Without a hit, the plane the rig stands on (its origin).
        double ground = Vector3D.Dot(frame.Origin, up.ToDouble());
        var from = posed + (up * 1.0f).ToDouble();
        if (Core.WorldQuery != null && Core.WorldQuery.RaycastWorld(from.ToFloat(), -up, 3.0f, out var hit))
            ground = Vector3D.Dot(from, up.ToDouble()) - hit.Distance;

        double floor = ground + restFoot;
        double height = Vector3D.Dot(posed, up.ToDouble());
        float airT = move.ManeuverAirTime > 1e-3f ? Math.Clamp(move.ManeuverTime / move.ManeuverAirTime, 0f, 1f) : 1f;
        float reach = Smooth(Math.Clamp((airT - 0.45f) / 0.4f, 0f, 1f));
        double want = Math.Max(floor, height + (floor - height) * reach);
        result = posed + up.ToDouble() * (want - height);

        bool touch = move.Grounded && move.ManeuverTime > move.ManeuverAirTime * 0.5f;
        if (touch) planted[foot] = result;
        LastPlant[foot] = (result, ground, touch);
        return result;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Rig lookups
    // ---------------------------------------------------------------------------------------------------------

    private Dictionary<string, Entity> Bones(Entity rig)
    {
        _bones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(rig, _bones);
        return _bones;
    }

    /// <summary>The rig's root bone (the hips' top-most bone parent under the rig).</summary>
    private Entity RootBone(Entity rig)
    {
        if (rig.Has<Asswipe.Shared.Components.Bones.SkeletonComponent>())
        {
            Entity root = rig.Get<Asswipe.Shared.Components.Bones.SkeletonComponent>().RootBone;
            if (SkeletonHierarchy.IsAlive(root) && root.Has<Asswipe.Shared.Components.Bones.BoneComponent>()) return root;
        }
        return Bones(rig).TryGetValue("hips", out var hips) ? hips : Entity.Null;
    }

    private float HipHeight(Entity rig, Dictionary<string, BonePoseSample> working) =>
        Bones(rig).TryGetValue("hips", out var hips) ? MathF.Max(0.2f, RigPoseMath.CharPosition(rig, hips, working).Y) : 0.9f;

    /// <summary>Character-space height of the lower foot in the posed pose, and in the rig's rest pose (cached).</summary>
    private float LowestFoot(Entity rig, in PoseEvaluationEvent ev, out float restHeight)
    {
        var bones = Bones(rig);
        float posed = float.MaxValue;
        foreach (string name in Feet)
        {
            if (!bones.TryGetValue(name, out Entity bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            posed = MathF.Min(posed, RigPoseMath.CharPosition(rig, bone, ev.WorkingBones).Y);
        }
        restHeight = RestFootHeight(rig, ev);
        return posed == float.MaxValue ? restHeight : posed;
    }

    private static readonly string[] Feet = { "foot.L", "foot.R" };

    /// <summary>How far the lowest part of a ground roll was above the floor before it was put down (tests, debug).</summary>
    public float LastRollClearance { get; private set; }

    /// <summary>Body parts a roll can touch the floor with, and their thickness (m) around the bone head.</summary>
    private static readonly (string Bone, float Radius)[] RollContacts =
    {
        ("head", 0.11f), ("neck", 0.07f), ("chest", 0.14f), ("spine", 0.13f), ("hips", 0.12f),
        ("upper_arm.L", 0.06f), ("upper_arm.R", 0.06f), ("forearm.L", 0.045f), ("forearm.R", 0.045f),
        ("hand.L", 0.04f), ("hand.R", 0.04f), ("thigh.L", 0.08f), ("thigh.R", 0.08f),
        ("shin.L", 0.055f), ("shin.R", 0.055f), ("foot.L", 0.05f), ("foot.R", 0.05f),
    };

    /// <summary>Lowest point of the body surface in character space (0 = the floor under the root).</summary>
    private float LowestBodyPoint(Entity rig, Dictionary<string, BonePoseSample> working)
    {
        var bones = Bones(rig);
        float lowest = float.PositiveInfinity;
        foreach (var (name, radius) in RollContacts)
        {
            if (!bones.TryGetValue(name, out Entity bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            lowest = MathF.Min(lowest, RigPoseMath.CharPosition(rig, bone, working).Y - radius);
        }
        return lowest;
    }

    /// <summary>What touches the floor on the hands, knees or belly, with each part's thickness below its bone (m).</summary>
    private static readonly (string Bone, float Radius)[] Contacts =
    {
        ("hand.L", 0.03f), ("hand.R", 0.03f), ("forearm.L", 0.04f), ("forearm.R", 0.04f), ("shin.L", 0.05f), ("shin.R", 0.05f),
        ("chest", 0.11f), ("spine", 0.1f), ("head", 0.1f),
    };

    /// <summary>
    /// Low stances: the lowest of the feet, hands, elbows, knees, belly and head (each less its thickness), measured like the
    /// feet so that putting it at the rest foot height lays the body on the floor.
    /// </summary>
    private float LowestContact(Entity rig, in PoseEvaluationEvent ev, out float restHeight)
    {
        float posed = LowestFoot(rig, ev, out restHeight);
        var bones = Bones(rig);
        foreach (var (name, radius) in Contacts)
        {
            if (!bones.TryGetValue(name, out Entity bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            posed = MathF.Min(posed, RigPoseMath.CharPosition(rig, bone, ev.WorkingBones).Y - radius + restHeight);
        }
        return posed;
    }
    private readonly Dictionary<Entity, float> _restFoot = new();
    private readonly Dictionary<string, BonePoseSample> _restWorking = new(StringComparer.Ordinal);

    /// <summary>The lower foot's height in the rest pose, in metres above the rig root (same for every rig of a shape).</summary>
    private float RestFootHeight(Entity rig, in PoseEvaluationEvent ev)
    {
        if (_restFoot.TryGetValue(rig, out float cached)) return cached;

        PoseMath.CopyInto(_restWorking, ev.RestPose);
        var bones = Bones(rig);
        float height = float.MaxValue;
        foreach (string name in Feet)
            if (bones.TryGetValue(name, out Entity bone) && SkeletonHierarchy.IsAlive(bone))
                height = MathF.Min(height, RigPoseMath.CharPosition(rig, bone, _restWorking).Y);

        if (height == float.MaxValue) height = 0f;
        _restFoot[rig] = height;
        return height;
    }
}
