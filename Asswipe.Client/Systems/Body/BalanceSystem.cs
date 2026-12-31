using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Items;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Data.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Systems.Physics;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Dynamic balance for standing characters: the body as an inverted pendulum over its feet.
/// <list type="bullet">
/// <item><b>Centre of mass</b>: the mass-weighted centre of the ragdoll profile's bodies, at the animated bones, and the
/// <b>base of support</b>: the area between the feet, however many there are, and half a foot's length around it (FootSupport).</item>
/// <item><b>Pushes</b>: hits (and clinch pulls, trips, a buckling knee: <see cref="Push"/>) give the centre of mass a
/// velocity across the ground. Gravity tips it further the further it is off; the legs' muscles pull it back (stiffness by
/// leg function and the pain's motor gain), and the body leans with it.</item>
/// <item><b>Capture point</b>: where the centre of mass would have to be stepped under to stop it (its offset plus the
/// velocity times sqrt(height / g)). While that stays over the feet, the ankles and hips hold it: the torso leans against
/// the push and the arms go out. Once it leaves them, a <b>recovery step</b> takes the feet under it (the movement's
/// <see cref="CombatMovementComponent.RecoverVelocity"/>: the gait steps by itself), a few times if need be. A capture point
/// further than the legs can step, or one still outside after the last step, is a fall: the active ragdoll takes over with
/// the body's momentum.</item>
/// <item><b>The body's state</b> (<see cref="LimbConditionComponent"/>): hurt legs step shorter and hold less, a badly
/// hurt one limps (the body leans off it and the pace drops) and buckles now and then; pain sags the knees, and when the
/// legs and the motor gain together can no longer hold the body up, it collapses under its own weight.</item>
/// </list>
/// Runs at Main / -72, before the movement (-70) that steps the feet.
/// </summary>
public sealed class BalanceSystem : EntitySystem
{
    [Dependency] private HitReactionSystem _reactions = default!;
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private AnimationEvaluationSystem _evaluation = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -72;

    public bool Enabled { get; set; } = true;
    /// <summary>Share of a hit's impulse that moves the whole body's centre of mass (the rest turns the struck part).</summary>
    public float HitTransfer { get; set; } = 0.55f;
    /// <summary>Muscle stiffness pulling the centre of mass back over the feet (1/s², at full legs and gain).</summary>
    public float Stiffness { get; set; } = 40f;
    /// <summary>Damping of the pull (1/s).</summary>
    public float Damping { get; set; } = 9f;
    /// <summary>Half width of the support strip (m): about half a foot's length.</summary>
    public float FootRadius { get; set; } = 0.12f;
    /// <summary>Longest recovery step (m, at full legs).</summary>
    public float MaxStep { get; set; } = 0.6f;
    /// <summary>Seconds a recovery step takes, and the most steps in a row before it gives up and falls.</summary>
    public float StepTime { get; set; } = 0.24f;
    public int MaxSteps { get; set; } = 3;
    /// <summary>Most the centre of mass can be off (m) before the body has gone past saving.</summary>
    public float MaxOffset { get; set; } = 0.45f;
    /// <summary>Muscle of the ragdoll a lost balance falls with.</summary>
    public float FallMuscle { get; set; } = 0.35f;
    /// <summary>Body lean (degrees) per metre the centre of mass is off, and the most lean.</summary>
    public float LeanPerMetre { get; set; } = 70f;
    public float MaxLean { get; set; } = 22f;
    /// <summary>How far (degrees) the arms go out at the edge of balance, and the torso leans back against the push.</summary>
    public float ArmOutDegrees { get; set; } = 65f;
    public float CounterLeanDegrees { get; set; } = 14f;
    /// <summary>Legs times motor gain below which the body cannot stand and collapses.</summary>
    public float CollapseStrength { get; set; } = 0.18f;
    /// <summary>A leg below this function can buckle; the mean seconds between buckles of a useless leg.</summary>
    public float BuckleFunction { get; set; } = 0.5f;
    public float BuckleInterval { get; set; } = 2.5f;
    /// <summary>Share of the pace a full limp (one leg useless, the other whole) takes off.</summary>
    public float LimpSlow { get; set; } = 0.35f;
    /// <summary>Lean (degrees) off a hurt leg per unit of difference between the legs.</summary>
    public float LimpLean { get; set; } = 10f;
    /// <summary>Seconds after a get-up during which a push only makes the body step (no fall, no collapse).</summary>
    public float GetUpGrace { get; set; } = 0.9f;

    public sealed class State : StandingBalance
    {
        /// <summary>0..1: how near the edge of balance (1 = at the edge), eased; poses the arms and the counter-lean.</summary>
        public float Alarm;
        public Vector3 CounterDir;
        /// <summary>Last measure (tests, debug).</summary>
        public Vector3 CenterOfMass;
        public bool Fell;
        public bool WasGettingUp;
        /// <summary>A phase for the arms thrashing while the body is in pain.</summary>
        public float FlailPhase;
        /// <summary>The body is in pain on its feet: the arms thrash.</summary>
        public bool Thrashing;
    }

    private readonly Dictionary<Entity, State> _states = new();
    private readonly List<Entity> _scratch = new();
    private readonly List<(Leg Leg, Vector3 At)> _feet = new();
    private static readonly Leg Stick = new();
    private readonly List<(Entity Rig, Vector3 Velocity)> _falls = new();
    private readonly QueryDescription _query = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent, RagdollComponent>();
    private readonly Random _random = new(9137);

    /// <summary>Balance state of a character (tests, debug).</summary>
    public State? StateOf(Entity rig) => _states.TryGetValue(rig, out var s) ? s : null;
    /// <summary>Recovery steps taken and falls from lost balance so far (tests).</summary>
    public int StepCount { get; private set; }
    public int FallCount { get; private set; }

    /// <summary>
    /// Pushes a standing character's centre of mass: <paramref name="velocity"/> (m/s, world; the part across the ground
    /// counts). A trip, a clinch pull, a shove, a buckling knee.
    /// </summary>
    public void Push(Entity rig, Vector3 velocity)
    {
        if (!Enabled || !SkeletonHierarchy.IsAlive(rig) || !rig.Has<CombatMovementComponent>()) return;
        if (!_states.TryGetValue(rig, out var s)) _states[rig] = s = new State();
        Vector3 up = Up(rig);
        s.Velocity += velocity - up * Vector3.Dot(velocity, up);
        s.CalmTime = 0f;
    }

    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev)
    {
        if (!Enabled || ev.Impulse <= 0f || (ev.Flags & (HitFlags.Knockdown | HitFlags.Launch | HitFlags.Lethal)) != 0) return;
        Entity rig = ev.Target;
        if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<CombatMovementComponent>() || !Standing(rig)) return;
        float mass = MathF.Max(20f, rig.Get<CombatMovementComponent>().Mass);
        // Higher on the body, more of it tips the body over (a blow at the feet mostly slides them).
        float height = HeightShare(rig, ev.Point);
        float share = HitTransfer * (0.45f + 0.75f * height);
        if ((ev.Flags & HitFlags.Blocked) != 0) share *= 0.6f; // the guard takes some of it
        Push(rig, SafeNormalize(ev.Direction) * (ev.Impulse * share / mass));
    }

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        float dt = MathF.Min(deltaTime, 0.05f);
        _scratch.Clear();
        Core.World.Query(in _query, (Entity e) => _scratch.Add(e));
        bool crowd = _scratch.Count > 40;
        uint frame = Timing.CurFrame;
        foreach (var rig in _scratch)
        {
            if (!SkeletonHierarchy.IsAlive(rig) || rig.Has<DeadComponent>()) continue;
            var rm = rig.Get<RagdollComponent>().Mode;
            if (rm is RagdollMode.Active or RagdollMode.Limp) continue;
            if (!_states.TryGetValue(rig, out var s)) _states[rig] = s = new State();
            // Skip 17-bone CoM balance math for calm, healthy, unpushed soldiers whose animation is deferred this frame!
            if (_evaluation.Deferred(rig) && !s.Thrashing && s.Alarm < 1e-3f &&
                s.Velocity.LengthSquared() < 1e-4f && s.Offset.LengthSquared() < 1e-4f && s.CalmTime > 0.25f)
                continue;
            if (crowd && !rig.Get<CombatMovementComponent>().PlayerControlled && (((uint)rig.Id + frame) & 1u) != 0u)
                continue;
            Step(rig, s, crowd && !rig.Get<CombatMovementComponent>().PlayerControlled ? MathF.Min(0.08f, dt * 2f) : dt);
        }
        // Falls outside the query: knockdowns add components.
        foreach (var (rig, v) in _falls)
        {
            if (!_reactions.KnockDown(rig, FallMuscle)) continue;
            _ragdolls.QueueVelocity(rig, v);
            FallCount++;
        }
        _falls.Clear();
        if (_states.Count > _scratch.Count + 8)
            foreach (var gone in _states.Keys.Where(k => !SkeletonHierarchy.IsAlive(k)).ToList()) _states.Remove(gone);
    }

    private bool Standing(Entity rig)
    {
        if (rig.Has<DeadComponent>()) return false;
        var mode = rig.Get<RagdollComponent>().Mode;
        if (mode is RagdollMode.Active or RagdollMode.Limp) return false;
        var move = rig.Get<CombatMovementComponent>();
        if (move.Mode is MovementMode.Disabled or MovementMode.Float or MovementMode.Swim or MovementMode.Sit or MovementMode.WallRun or MovementMode.Climb or MovementMode.Scramble or MovementMode.LedgeHang or MovementMode.LedgeClimb) return false;
        if (rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>().KnockedDown) return false;
        return true;
    }

    private void Step(Entity rig, State s, float dt)
    {
        ref var move = ref rig.Get<CombatMovementComponent>();
        var cond = rig.Has<LimbConditionComponent>() ? rig.Get<LimbConditionComponent>() : new LimbConditionComponent();
        // What the legs can stand on: mostly the better one (a hurt leg limps; one good leg still holds the body up).
        // A crutch makes up for some of what they lack.
        float legs = LegsComponent.Strength(rig), gain = cond.MotorGain, without = 1f - CrutchComponent.Help(rig);
        legs = 1f - (1f - legs) * without;
        float fL = cond.Function(Limb.LegL), fR = cond.Function(Limb.LegR);

        // The body's state shows whether pushed or not: the pace the legs allow, the knees sagging under pain, a limp.
        move.SpeedFactor = (0.35f + 0.65f * legs) * (1f - LimpSlow * LegsComponent.Limp(rig) * without);

        // Without legs it drags itself along, as fast as the arms can. Nothing is left to balance on.
        bool crawls = LegsComponent.Standing(rig).Count == 0;
        if (crawls) move.SpeedFactor = 0.5f * (cond.Function(Limb.ArmL) + cond.Function(Limb.ArmR));

        bool standing = Enabled && !crawls && Standing(rig) && !move.GettingUp && move.Woozy < 0.25f;
        // Just up off the floor: a short grace, so a body doesn't fall straight back down on its first frame up.
        if (move.GettingUp) s.WasGettingUp = true;
        else if (s.WasGettingUp) { s.WasGettingUp = false; s.Grace = GetUpGrace; s.Steps = 0; }
        s.Grace = MathF.Max(0f, s.Grace - dt);
        if (!standing)
        {
            s.Offset = s.Velocity = Vector3.Zero;
            s.StepLeft = 0f; s.Steps = 0; s.Alarm = 0f; s.Thrashing = false;
            move.RecoverWeight = 0f; move.BalanceLean = Vector2.Zero; move.BodyCrouch = 0f;
            return;
        }

        Vector3 up = Up(rig);
        if (!TryMeasure(rig, up, _feet, out Vector3 com, out float height))
        {
            move.RecoverWeight = 0f; move.BalanceLean = Vector2.Zero;
            return;
        }
        s.CenterOfMass = com;
        int stepped = s.Steps;

        // Buckles: a badly hurt leg gives way now and then under the body's weight.
        ref var c = ref rig.Has<LimbConditionComponent>() ? ref rig.Get<LimbConditionComponent>() : ref _dummy;
        c.BuckleL = MathF.Max(0f, c.BuckleL - dt * 2.5f);
        c.BuckleR = MathF.Max(0f, c.BuckleR - dt * 2.5f);
        if (rig.Has<LimbConditionComponent>() && move.Grounded)
        {
            foreach (var (leg, at) in _feet)
            {
                float f = LegsComponent.Function(rig, leg);
                if (f >= BuckleFunction || leg.Limb is not { } limb) continue;
                float rate = (BuckleFunction - f) / BuckleFunction / MathF.Max(0.2f, BuckleInterval);
                if (_random.NextSingle() >= rate * dt) continue;
                if (limb == Limb.LegL) c.BuckleL = 1f; else c.BuckleR = 1f;
                // The body drops toward the leg that gave.
                Vector3 side = at - Middle(_feet);
                side -= up * Vector3.Dot(side, up);
                if (side.LengthSquared() > 1e-6f) s.Velocity += Vector3.Normalize(side) * (0.5f * (1f - f));
            }
        }
        float buckle = MathF.Max(c.BuckleL, c.BuckleR);
        move.BodyCrouch = (1f - legs) * 0.15f + buckle * 0.4f;

        // Too weak to stand: it goes down under its own weight.
        if (legs * gain < CollapseStrength && s.Grace <= 0f)
        {
            s.Fell = true;
            _falls.Add((rig, s.Velocity));
            s.Offset = s.Velocity = Vector3.Zero;
            move.RecoverWeight = 0f;
            return;
        }

        // ----------------------------------------------------------- the pendulum over the feet
        Vector3 floor = _feet[0].At;
        var tuning = new BalanceTuning
        {
            Stiffness = Stiffness, Damping = Damping, FootRadius = FootRadius, MaxStep = MaxStep, StepTime = StepTime, MaxSteps = MaxSteps, MaxOffset = MaxOffset,
        };
        float localGravity = BodyCenterOfMass.GravityOf(rig);
        var outcome = s.Step(tuning, new Stance(Flatten(com, up, floor), height, legs, gain, buckle), _feet.Select(f => f.At).ToList(), up, dt, localGravity);
        if (outcome == BalanceOutcome.Falls)
        {
            // Past saving: it falls the way it was going.
            s.Fell = true;
            _falls.Add((rig, s.Velocity * 1.2f + move.Velocity));
            s.Offset = s.Velocity = Vector3.Zero;
            move.RecoverWeight = 0f;
            return;
        }
        if (s.Steps > stepped) StepCount++;
        move.RecoverWeight = outcome == BalanceOutcome.Steps ? 1f : 0f;
        move.RecoverVelocity = s.StepVelocity;

        // In pain on its feet: the arms thrash (the pose overlay below); a hand holding the hurt place keeps it (clutch IK).
        bool thrashing = rig.Has<NerveComponent>() && rig.Get<NerveComponent>().InPain && !rig.Get<NerveComponent>().Unconscious;
        s.Thrashing = thrashing;
        if (thrashing) s.FlailPhase += dt;

        // ----------------------------------------------------------- lean and counter-balance
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, rig.Get<TransformComponent>().Rotation);
        forward -= up * Vector3.Dot(forward, up);
        forward = forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : Vector3.UnitZ;
        Vector3 left = Vector3.Normalize(Vector3.Cross(up, forward));
        Vector3 lean = s.Offset * LeanPerMetre;
        Vector2 leanBody = new(Vector3.Dot(lean, forward), Vector3.Dot(lean, left));
        float maxLean = MaxLean;
        if (leanBody.Length() > maxLean) leanBody *= maxLean / leanBody.Length();
        if (thrashing) move.BodyCrouch = MathF.Max(move.BodyCrouch, 0.15f);
        // A limp: the body leans off the hurt leg (toward the sound one).
        leanBody.Y += (fL - fR) * LimpLean * (move.Velocity.LengthSquared() > 0.25f ? 1f : 0.5f);
        if (cond.Weakness > 0f)
        {
            float p = cond.SwayPhase, w = cond.Weakness;
            leanBody += w * new Vector2(6f + 4f * MathF.Sin(1.3f * p), 7f * MathF.Sin(p) + 2f * MathF.Sin(2.7f * p));
        }
        move.BalanceLean = leanBody;

        float edge = Math.Clamp((s.Offset.Length() + s.Velocity.Length() / s.Tips) / MathF.Max(0.05f, s.Reach), 0f, 1f);
        if (thrashing) edge = MathF.Max(edge, 0.5f);
        s.Alarm += (edge - s.Alarm) * MathF.Min(1f, dt * (edge > s.Alarm ? 14f : 4f));
        Vector3 push = s.Offset + s.Velocity / s.Tips;
        if (push.LengthSquared() > 1e-6f) s.CounterDir = Vector3.Normalize(push);
    }

    private LimbConditionComponent _dummy = new();

    /// <summary>
    /// Counter-balance in the OverlayAdditive stage: near the edge of balance the arms swing out and the chest leans back against
    /// the push (the hip strategy), so the body works to stay up before it steps or falls.
    /// </summary>
    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.OverlayAdditive) return;
        Entity rig = ev.RootEntity;
        if (!_states.TryGetValue(rig, out var s) || (s.Alarm < 0.02f && !s.Thrashing) || !rig.Has<TransformComponent>()) return;
        var bones = BonesOf(rig);
        if (bones == null) return;
        const float deg = MathF.PI / 180f;
        float w = s.Alarm * s.Alarm * (3f - 2f * s.Alarm);
        // Arms out to the sides (about the body's forward axis, each its own way), a little forward too.
        // In pain, they thrash: each arm wheels about its own beat, out of step with the other.
        float flail = s.Thrashing ? 1f : 0f;
        float p = s.FlailPhase;
        float outL = ArmOutDegrees * w + flail * 18f * MathF.Sin(p * 9.1f);
        float outR = ArmOutDegrees * w + flail * 18f * MathF.Sin(p * 8.3f + 1.7f);
        float wheelL = flail * 32f * MathF.Sin(p * 6.7f + 0.4f), wheelR = flail * 32f * MathF.Sin(p * 7.3f + 2.2f);
        if (bones.TryGetValue("upper_arm.L", out var ul))
            RigPoseMath.RotateBoneInCharSpace(rig, ul, ev.WorkingBones,
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, -wheelL * deg) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -outL * deg));
        if (bones.TryGetValue("upper_arm.R", out var ur))
            RigPoseMath.RotateBoneInCharSpace(rig, ur, ev.WorkingBones,
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, -wheelR * deg) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, outR * deg));
        // The chest leans back against the push.
        Vector3 local = Vector3.Transform(-s.CounterDir, Quaternion.Inverse(rig.Get<TransformComponent>().Rotation));
        Vector3 axis = Vector3.Cross(Vector3.UnitY, new Vector3(local.X, 0f, local.Z));
        if (axis.LengthSquared() > 1e-6f && bones.TryGetValue("chest", out var chest))
            RigPoseMath.RotateBoneInCharSpace(rig, chest, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), CounterLeanDegrees * w * deg));
    }

    // =========================================================================================================
    // Measures
    // =========================================================================================================

    private Dictionary<string, Entity>? BonesOf(Entity rig)
    {
        var map = SkeletonHierarchy.BoneMap(rig);
        if (map.Count == 0) return null;
        return map;
    }

    /// <summary>
    /// Centre of mass and its height over the feet, and where the middle of each sole is, measured from the body's own place. A leg that is gone has none.
    /// False for a body with nothing to stand on.
    /// </summary>
    public bool TryMeasure(Entity rig, Vector3 up, List<(Leg Leg, Vector3 At)> feet, out Vector3 com, out float height)
    {
        com = default; height = 0f;
        feet.Clear();
        var bones = BonesOf(rig);
        if (bones == null) return false;
        var stands = rig.Get<TransformComponent>();
        Vector3 Here(Vector3D<double> at) => (at - stands.Position).ToFloat();
        Vector3? At(string bone) => bones.TryGetValue(bone, out var b) && SkeletonHierarchy.IsAlive(b) ? Here(b.Get<TransformComponent>().WorldMatrix.GetTranslation()) : null;
        foreach (var leg in LegsComponent.Of(rig))
        {
            if (LegsComponent.Function(rig, leg) <= 0f || At(leg.Foot) is not { } ankle) continue;
            // The foot bone is at the ankle: the sole's middle is halfway to the toes.
            feet.Add((leg, At(leg.Toe) is { } toe ? (ankle + toe) * 0.5f : ankle));
        }
        if (feet.Count == 0) return false;
        // A crutch stands on the ground beside the body, as one more foot.
        foreach (var (crutch, left) in CrutchComponent.Of(rig))
            feet.Add((Stick, Vector3.Transform(Vector3.UnitX * (left ? crutch.Side : -crutch.Side), stands.Rotation) + up * Vector3.Dot(feet[0].At, up)));

        var profile = BodyCenterOfMass.ResolveProfile(rig, Proto);
        if (!BodyCenterOfMass.TryComputeFromWorldSkeleton(rig, profile, out com, out _))
        {
            if (!bones.TryGetValue("spine", out var pelvis)) return false;
            com = Here(pelvis.Get<TransformComponent>().WorldMatrix.GetTranslation());
        }
        height = Vector3.Dot(com - Middle(feet), up);
        return true;
    }

    /// <summary>Where on the body (0 feet .. 1 head) a point is.</summary>
    private float HeightShare(Entity rig, Silk.NET.Maths.Vector3D<double> point)
    {
        var t = rig.Get<TransformComponent>();
        Vector3 up = Up(rig);
        float h = Vector3.Dot((point - t.Position).ToFloat(), up);
        return Math.Clamp(h / 1.75f, 0f, 1f);
    }

    private static Vector3 Up(Entity rig) => Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rig.Get<TransformComponent>().Rotation));

    private static Vector3 Flatten(Vector3 p, Vector3 up, Vector3 origin) => p - up * Vector3.Dot(p - origin, up);

    private static Vector3 Middle(List<(Leg Leg, Vector3 At)> feet) => feet.Aggregate(Vector3.Zero, (sum, f) => sum + f.At) / feet.Count;

    private static Vector3 SafeNormalize(Vector3 v) => v.LengthSquared() > 1e-10f ? Vector3.Normalize(v) : Vector3.Zero;

    /// <summary>
    /// Hobbles a character's footwork for <paramref name="seconds"/> (a foot swept out from under it): it cannot take a
    /// recovery step, so a push it would have stepped out of takes it down.
    /// </summary>
    public void Hobble(Entity rig, float seconds)
    {
        if (!_states.TryGetValue(rig, out var s)) _states[rig] = s = new State();
        s.Hobbled = MathF.Max(s.Hobbled, seconds);
    }

    /// <summary>Clears a character's balance (respawn, tests).</summary>
    public void Reset(Entity rig) => _states.Remove(rig);
}
