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
/// The overlay half of the unarmed, 13-keyframe movement (Overgrowth-style; the gait cycles are ProceduralLocomotion's),
/// on top of locomotion. Every key is a <see cref="PosePrototype"/> in <c>Assets/Prototypes/Poses</c>, so each can be
/// re-authored in the Animation Editor; no transition is keyframed, the curves below make them:
///
/// <list type="bullet">
/// <item><b>Idle &lt;-&gt; crouch</b>: <c>Crouch</c> at <see cref="CombatMovementComponent.Crouch"/>, a spring-damper (easing
/// in and follow-through for free). Moving, the crouch walk carries the crouch instead. Landings push the same spring down.</item>
/// <item><b>Jumps</b>: <c>Jump_Up</c> while rising, easing into <c>Jump_Land</c> (knees up, reaching for the ground) while falling.</item>
/// <item><b>Flip</b>: the body turns about its centre of mass on the flip curve (a wind-up, then the spin, easing out). It is
/// balled up in <c>Flip</c> while the spin is fast and opens back into the jump pose as it slows, like a skater.</item>
/// <item><b>Roll</b>: the same turn on the ground with <c>Roll_Front</c> and <c>Roll_Side</c>, interpolated by the roll's
/// angle to the body, so it always goes over a shoulder; the tucked body is kept on the floor.</item>
/// <item><b>Acceleration tilt</b>: the whole body leans about the feet by <see cref="CombatMovementComponent.Tilt"/>.</item>
/// <item><b>Wall run</b>: along the wall, straight up it, or anything between. The body leans out from the wall about the
/// hips (back from it going up), the arms keep the run key's pump, and the feet are IK on the face: a surveyor wheel in the
/// run's direction on the wall, planted below the hips and swinging off the face between steps. Hands are kept out of it.</item>
/// <item><b>Ledge</b>: <c>Ledge_Hang</c>, with the hands put on the edge by IK and stepping along it as it shimmies (a surveyor
/// wheel for the hands); the pull-up keeps the hands on the edge while the body rises and blends into <c>Crouch</c>.</item>
/// <item><b>Get-up</b>: out of a ragdoll, <c>GetUp_FaceDown</c> (hands and knees) or <c>GetUp_FaceUp</c> (sitting) by which way
/// the hips faced, the body turned onto the floor about the hips, then turning up into the crouch as the key fades.</item>
/// </list>
///
/// <para>The body is kept on the ground by foot planting: after the pose is blended, the root bone is lowered so the
/// lower foot sits at its rest height, which is what makes a deep crouch bend the knees instead of sinking the model.
/// At the IkOverrides stage the limbs are handed to the baked pose (locked) while a roll, a jump or a crouch is on.</para>
/// </summary>
public sealed partial class ManeuverAnimationSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    // The overlay's keyframes (the other seven are the gait cycles' Idle, Walk, Run and CrouchWalk keys).
    public const string CrouchPose = "Crouch";
    public const string JumpUpPose = "Jump_Up";
    public const string JumpLandPose = "Jump_Land";
    public const string FlipPose = "Flip";
    public const string RollFrontPose = "Roll_Front";
    public const string RollSidePose = "Roll_Side";
    /// <summary>The ledge grab's one key (14th): the hands, the shimmy and the pull-up around it are IK and the crouch spring.</summary>
    public const string LedgeHangPose = "Ledge_Hang";
    /// <summary>Get-up keys, picked by which way the hips faced when the ragdoll came to rest.</summary>
    public const string GetUpFaceDownPose = "GetUp_FaceDown";
    public const string GetUpFaceUpPose = "GetUp_FaceUp";
    /// <summary>How far the body starts turned onto the floor in each get-up key (degrees, about the hips): forward onto
    /// the hands and knees, back onto the seat.</summary>
    public float GetUpFaceDownAngle = 76f;
    public float GetUpFaceUpAngle = 64f;
    /// <summary>Last frame's get-up: key weight and body angle (tests, debug).</summary>
    public (float Key, float Angle) LastGetUp { get; private set; }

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
    /// <summary>Last frame's roll keyframe weights: Roll_Front and Roll_Side (tests, debug).</summary>
    public (float Front, float Side) LastRollMix { get; private set; }
    /// <summary>Last frame's Flip pose weight (tests, debug).</summary>
    public float LastFlipTuck { get; private set; }
    /// <summary>Last frame's crouch key weight and acceleration tilt (degrees forward, to the left) (tests, debug).</summary>
    public float LastCrouchWeight { get; private set; }
    public Vector2 LastTilt { get; private set; }
    /// <summary>Last frame's jump weights: how much of the jump layer is on, and Jump_Up (0) .. Jump_Down (1).</summary>
    public (float Air, float Down) LastJump { get; private set; }

    private readonly Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);
    private static readonly string[] Effectors = { "foot.L", "foot.R", "hand.L", "hand.R" };
    /// <summary>Per rig: how far the jump layer is faded in (eases in at take-off and out on landing).</summary>
    private readonly Dictionary<Entity, (float Weight, float Velocity)> _air = new();

    /// <summary>Jump pose spring: natural frequency (Hz) and damping ratio (below 1 it follows through a little).</summary>
    public float AirFrequency = 2.6f;
    public float AirDamping = 0.7f;
    /// <summary>Jump layer blend-out after touch-down (Hz, critically damped).</summary>
    public float AirOutFrequency = 1.4f;

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        Entity rig = ev.RootEntity;
        if (!rig.Has<CombatMovementComponent>()) return;
        ref var move = ref rig.Get<CombatMovementComponent>();

        switch (ev.Stage)
        {
            case PoseEvaluationStage.OverlayPose: Pose(rig, ref move, ev); BlendRecovery(rig, ev); break;
            case PoseEvaluationStage.IkOverrides: PlaceTargets(rig, in move, ev); break;
        }
    }

    /// <summary>
    /// Out of a ragdoll: the snapshot of the pose it lay in goes over everything this layer did (the get-up key, the turn
    /// onto the floor, the foot plant, the tilt), so the first frame is exactly the ragdoll's pose and the get-up grows out
    /// of it as the snapshot's weight decays (AnimationFightSystem), instead of snapping to the get-up's turn.
    /// </summary>
    private static void BlendRecovery(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<Asswipe.Shared.Components.Animation.AnimationFightComponent>()) return;
        var fight = rig.Get<Asswipe.Shared.Components.Animation.AnimationFightComponent>();
        if (fight.TemporaryRecoveryPose == null || fight.Weight <= 1e-4f) return;
        // Eased: the body leaves the lying pose slowly, then moves into the get-up.
        float w = Math.Clamp(fight.Weight, 0f, 1f);
        Asswipe.Shared.Extensions.PoseMath.BlendPoseIntoWorking(ev.WorkingBones, fight.TemporaryRecoveryPose, w * w * (3f - 2f * w));
    }

    // ---------------------------------------------------------------------------------------------------------
    // Pose
    // ---------------------------------------------------------------------------------------------------------

    private void Pose(Entity rig, ref CombatMovementComponent move, in PoseEvaluationEvent ev)
    {
        float crouch = Math.Clamp(move.Crouch, 0f, 1.3f);
        var kind = move.Maneuver;
        float air = StepAir(rig, in move, ev.DeltaTime);
        Vector2 tilt = move.Tilt;
        bool tilted = MathF.Abs(tilt.X) > 0.01f || MathF.Abs(tilt.Y) > 0.01f;
        // The debug values follow the player (every rig runs through here; the last one would win otherwise).
        bool record = move.PlayerControlled;
        if (record) { LastTilt = tilt; LastCrouchWeight = 0f; LastFlipTuck = 0f; }
        if (_nearWalls.TryGetValue(rig, out var staleWalls)) staleWalls.Clear(); // found again below when it applies

        if (move.Mode == MovementMode.Climb || _climb.ContainsKey(rig))
        {
            if (PoseClimb(rig, in move, ev, record)) return;
        }
        if (move.Mode is MovementMode.LedgeHang or MovementMode.LedgeClimb || _hang.ContainsKey(rig))
        {
            if (PoseLedge(rig, in move, ev, air, record)) return;
        }
        float wallLean = StepWallLean(rig, in move, ev.DeltaTime);
        PoseGuard(rig, in move, ev, record);
        PoseDefense(rig, ev, record);

        if (crouch <= 0.001f && kind == Maneuver.None && air <= 0.001f && !tilted && wallLean <= 0.001f && move.GetUpKind == GetUpKind.None
            && !_wallPitch.ContainsKey(rig) && !_jumpLean.ContainsKey(rig))
        {
            if (RootBone(rig) is var idleRoot && idleRoot != Entity.Null) KeepOffWalls(rig, idleRoot, ev, record);
            return;
        }
        float angle = 0f;        // whole-body turn this frame, degrees
        Vector3 turnAxis = Vector3.UnitX;
        bool grounded = false;   // a ground roll: keep the tucked body on the floor

        // Jumps and flips: up while rising, the landing reach while falling. A flip opens back out into these.
        if (air > 0.001f)
        {
            float down = StepDown(rig, in move, ev.DeltaTime);
            if (record) LastJump = (air, down);
            ev.BlendPose(JumpUpPose, air);
            ev.BlendPose(JumpLandPose, air * down);
        }

        // The crouch spring goes on top of the jump layer: a landing's give shows while the jump pose is still fading out
        // (under it, the jump pose hid most of the compression).
        // Idle <-> crouch: the spring's value is the Crouch key's weight (it may overshoot a little past the pose and settle).
        // While striding, the crouch walk keys carry the crouch, so the key fades with the stride.
        float crouchWeight = crouch * (1f - SneakStride(rig));
        // A landing's give (the spring pushed past where it is heading) shows even mid-stride: the knees take a running
        // landing too, not only a standing one.
        float give = Math.Clamp(crouch - move.CrouchRest, 0f, 1f);
        crouchWeight = MathF.Max(crouchWeight, give);
        if (crouchWeight > 0.001f) ev.BlendPose(CrouchPose, crouchWeight);
        if (record) LastCrouchWeight = crouchWeight;

        if (kind == Maneuver.AirFlip)
        {
            // Balled up while it spins fast, opening into the jump pose as it slows (the ease-out of the turn and the
            // un-tuck are the same curve, so the angular momentum reads as conserved: fast when small, slow when open).
            float tuck = FlipTuck(move.RollPhase, move.FlipAnticipation);
            if (record) LastFlipTuck = tuck;
            ev.BlendPose(FlipPose, tuck);
            var d = new Vector3(MathF.Sin(move.RollHeading), 0f, MathF.Cos(move.RollHeading));
            turnAxis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, d));
            angle = move.RollAngle;
            if (angle == 0f) angle = 1e-3f;
        }
        else if (kind == Maneuver.Roll)
        {
            // Two keys interpolated by the roll's angle to the body: straight ahead (or back) over the front, square to the
            // side over the side, anything between a mix, so it always rolls over the shoulders, never the spine or head.
            float side = MathF.Abs(MathF.Sin(move.RollHeading));
            // Tuck in quickly (a flip that became a roll on touch-down is already tucked), open out of it over the last
            // stretch of the turn so the body comes up into the crouch (Ctrl held) or onto its feet.
            float tuck = Smooth(Math.Clamp(MathF.Max(move.ManeuverTime / 0.1f, move.RollAngle / 40f), 0f, 1f));
            float toUpright = 360f - Math.Clamp(move.RollAngle, 0f, 360f);
            // A turn that runs into another stays tucked through the upright point.
            if (!move.RollContinues) tuck *= Smooth(Math.Clamp(toUpright / 90f, 0f, 1f));
            if (record) LastRollMix = (tuck * (1f - side), tuck * side);
            if (ev.Baked != null && ev.Bake(RollFrontPose) is { } front && ev.Bake(RollSidePose) is { } sideKey)
                PoseBaking.BlendBaked(ev.WorkingBones, ev.Baked.Skeleton, front, sideKey, side, tuck);
            else
            {
                ev.BlendPose(RollFrontPose, tuck);
                ev.BlendPose(RollSidePose, tuck * side);
            }
            var d = new Vector3(MathF.Sin(move.RollHeading), 0f, MathF.Cos(move.RollHeading));
            turnAxis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, d));
            angle = move.RollAngle;
            grounded = move.Grounded;
            if (angle == 0f) angle = 1e-3f;
        }

        if (move.GetUpKind != GetUpKind.None && kind == Maneuver.None)
        {
            // Get-up: lying in the face-down or face-up key, turned onto the floor about the hips (the ragdoll's snapshot
            // blends into this), then turning up off the floor into the crouch on one smooth curve while the key fades.
            float u = Smooth(move.GetUpRiseProgress);
            bool down = move.GetUpKind == GetUpKind.FaceDown;
            ev.BlendPose(down ? GetUpFaceDownPose : GetUpFaceUpPose, 1f - u);
            float a = (down ? GetUpFaceDownAngle : -GetUpFaceUpAngle) * (1f - u);
            if (record) LastGetUp = (1f - u, a);
            if (MathF.Abs(a) > 1e-3f) { angle = a; turnAxis = Vector3.UnitX; grounded = true; }
        }
        else if (record) LastGetUp = (0f, 0f);

        var rootBone = RootBone(rig);
        if (rootBone == Entity.Null) return;

        if (angle != 0f)
        {
            if (record) LastBodyAngle = angle;
            // Turn the whole body about the hips (its centre of mass).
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
                    if (record) LastRollClearance = lowest;
                    RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.Identity, Vector3.Zero, new Vector3(0f, -lowest, 0f));
                }
            }
            return; // the body is off its feet; planting them would fight the turn
        }

        // How much the feet are planted: a spring toward 1 on the ground and 0 in the air. It used to switch on in the frame
        // of touch-down, dropping the hips by the whole of the airborne pose's tucked feet at once (the landing snap).
        float plant = StepPlant(rig, PlantFeet && move.Grounded, ev.DeltaTime);
        if (PlantFeet && plant > 1e-3f)
        {
            // Foot planting: drop the root until the lower foot is back at its rest height, so a crouch bends the knees
            // instead of lowering the model through the floor (and the spring's overshoot is a real dip).
            float posed = GroundedFootHeight(rig, ev, out float rest);
            float drop = (posed - rest) * plant;
            if (MathF.Abs(drop) > 0.0005f && float.IsFinite(drop))
            {
                if (record) LastRootDrop = -drop;
                RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.Identity, Vector3.Zero, new Vector3(0f, -drop, 0f));
            }
        }

        PitchAlongWall(rig, rootBone, in move, ev, record);
        if (wallLean > 0.001f) LeanOffWall(rig, rootBone, in move, ev, wallLean, record);
        LeanIntoJump(rig, rootBone, in move, ev, air, record);

        if (tilted)
        {
            // Acceleration tilt: lean the whole body about the ground under it, forward (+X axis turns the top toward +Z)
            // and to the left (-Z axis turns the top toward +X), so the centre of mass leads into the acceleration.
            const float deg = MathF.PI / 180f;
            var lean = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, tilt.X * deg),
                                              Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -tilt.Y * deg));
            RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, lean, Vector3.Zero, Vector3.Zero);
        }

        // Last: nothing of the posed body inside a wall (a wall run places its own limbs on the face).
        if (move.Mode != MovementMode.WallRun) KeepOffWalls(rig, rootBone, ev, record);
        else _nearWalls.Remove(rig);
    }

    /// <summary>
    /// The Flip key's weight at flip progress <paramref name="u"/>: the turn rate of <see cref="Asswipe.Shared.Movement.CombatMovementSystem.FlipCurve"/>
    /// relative to its peak (tucked while fast, opening as it slows), and pulled in quickly during the wind-up.
    /// </summary>
    public static float FlipTuck(float u, float anticipation)
    {
        u = Math.Clamp(u, 0f, 1f);
        const float h = 1e-3f;
        float Rate(float x) => (Asswipe.Shared.Movement.CombatMovementSystem.FlipCurve(MathF.Min(1f, x + h), anticipation)
                              - Asswipe.Shared.Movement.CombatMovementSystem.FlipCurve(MathF.Max(0f, x - h), anticipation)) / (2f * h);
        float peak = MathF.Max(1e-3f, Rate(0.5f));
        float spin = Math.Clamp(Rate(u) / peak * 1.4f, 0f, 1f);
        float windUp = Smooth(Math.Clamp(u / 0.2f, 0f, 1f)); // balling up during the anticipation
        return u < 0.5f ? MathF.Max(spin, windUp) : spin;
    }

    /// <summary>Per rig: how much the feet are planted (0 in the air, 1 on the ground) and its rate.</summary>
    private readonly Dictionary<Entity, (float Weight, float Velocity)> _plant = new();
    /// <summary>Foot planting spring: natural frequency (Hz), critically damped.</summary>
    public float PlantFrequency = 9f;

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
        bool inAir = !move.Grounded && move.Mode == MovementMode.Airborne && move.Maneuver is Maneuver.None or Maneuver.AirFlip;
        var (w, v) = _air.GetValueOrDefault(rig);
        // In with a little follow-through; out slower and critically damped, so a landing passes through the jump pose
        // into the crouch spring's give instead of cutting straight to the idle or the walk cycle.
        if (inAir) SpringDamper.Step(ref w, ref v, 1f, AirFrequency, AirDamping, MathF.Max(0f, dt));
        else SpringDamper.Step(ref w, ref v, 0f, AirOutFrequency, 1f, MathF.Max(0f, dt));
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
    /// landing or standing up hands the feet back to ground placement without a snap. The hands are always locked to the
    /// pose unless claimed.
    /// </summary>
    private void PlaceTargets(Entity rig, in CombatMovementComponent move, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<FabrikChainSourceComponent>()) return;
        var chains = rig.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;

        bool air = _air.ContainsKey(rig);
        bool maneuver = move.Maneuver != Maneuver.None;
        // Crouched, the feet belong to the crouch keys. Not for the combat stance's slight crouch: squared up, the body moves
        // every way while facing the opponent, and the forward walk keys would moonwalk it sideways; the stride targets
        // step the feet along the actual movement instead (ProceduralLocomotion, MoveDirection).
        bool stance = move.SquaredUp && move.Crouch <= move.CombatStanceCrouch + 0.05f;
        bool low = move.Crouch > 0.05f && !stance;
        // Out of a ragdoll the limbs are the lying pose's at once (no ground placement pulling the feet to it mid blend).
        bool recovering = rig.Has<Asswipe.Shared.Components.Animation.AnimationFightComponent>()
            && rig.Get<Asswipe.Shared.Components.Animation.AnimationFightComponent>().TemporaryRecoveryPose != null;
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
            // The arms always belong to the keyframes: they hang off the chest, so they turn with the look twist and lean
            // with the acceleration tilt. Secondary IK only takes a hand when a layer claims it on purpose (a grip, a
            // clutch, a ledge), and a claim overrides this lock (FabrikChainSpec.EffectiveLock).
            if (name.StartsWith("hand", StringComparison.Ordinal)) want = 1f;
            if (name == "head" && move.IsRolling) want = 1f; // the head look would push the upside-down head into the floor
            // Running on a wall or hanging from a ledge, the feet belong to the keys (the ground placement would pull them
            // down to the floor); on a ledge the feet and hands are claimed below while they are on the wall or the edge.
            if (foot && (move.Mode is MovementMode.WallRun or MovementMode.LedgeHang or MovementMode.LedgeClimb or MovementMode.Climb)) want = 1f;
            var spec = chains[i];

            var key = (rig, name);
            float current = _locks.GetValueOrDefault(key);
            current = want > current ? MathF.Min(want, current + step) : MathF.Max(want, current - step);
            if (recovering && limb) current = 1f;
            if (current <= 0f) _locks.Remove(key); else _locks[key] = current;
            spec.PoseLock = Smooth(current);
            chains[i] = spec;
        }
        if (_locks.Count > 4096) _locks.Clear();

        if (move.Mode == MovementMode.Climb || (_climb.ContainsKey(rig) && move.Mode is not (MovementMode.LedgeHang or MovementMode.LedgeClimb)))
            ClaimClimbLimbs(rig, in move, chains);
        else if (move.Mode is MovementMode.LedgeHang or MovementMode.LedgeClimb) ClaimLedgeLimbs(rig, in move, chains);
        else if (_wall.ContainsKey(rig)) ClaimWallLimbs(rig, in move, chains);
        else ClaimDefenseLimbs(rig, chains, ev);
        if (_nearWalls.TryGetValue(rig, out var near) && move.Mode is not (MovementMode.LedgeHang or MovementMode.LedgeClimb))
            PushHandsOutOfWalls(rig, chains, near, WallBoneClearance);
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

    /// <summary>Feet whose posed heights are within this much (m) of each other both stand: the body is set to their
    /// average height. Further apart, the lower foot stands and the other stays raised (a lifted lead foot, a kick chamber).</summary>
    public float FootMergeTolerance = 0.1f;

    /// <summary>
    /// Character-space height the posed legs stand at, and the rig's rest-pose foot height (cached): the average of the two
    /// feet when they are close together in height (<see cref="FootMergeTolerance"/>), else the lower foot. Lowering the
    /// root by (this - rest) puts the standing foot (or both) on the floor.
    /// </summary>
    private float GroundedFootHeight(Entity rig, in PoseEvaluationEvent ev, out float restHeight)
    {
        var bones = Bones(rig);
        float low = float.MaxValue, high = float.MinValue;
        foreach (string name in Feet)
        {
            if (!bones.TryGetValue(name, out Entity bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            float y = RigPoseMath.CharPosition(rig, bone, ev.WorkingBones).Y;
            low = MathF.Min(low, y); high = MathF.Max(high, y);
        }
        restHeight = RestFootHeight(rig, ev);
        if (low == float.MaxValue) return restHeight;
        return RigPoseMath.StandingFootHeight(low, high, FootMergeTolerance);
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
