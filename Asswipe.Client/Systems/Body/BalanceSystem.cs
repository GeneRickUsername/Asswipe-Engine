using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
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
/// <b>base of support</b>: the strip between the two feet, a foot's half length wide.</item>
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

    /// <summary>
    /// The stagger (HitReactionComponent.Staggering, from a blow that would have floored the body): the legs hold less
    /// (<see cref="StaggerStiffness"/>), so the push carries the body into a run of recovery steps, up to
    /// <see cref="StaggerMaxSteps"/>, each chasing the capture point as far as a leg can reach. The arms flail out, the
    /// torso leans with the fall, the knees bend. Calm for <see cref="StaggerCalmTime"/> and it has righted itself; still
    /// going when the stagger's time is up, out of steps, or too far off, and it falls with its momentum.
    /// </summary>
    public float StaggerStiffness { get; set; } = 0.2f;
    public int StaggerMaxSteps { get; set; } = 7;
    public float StaggerCalmTime { get; set; } = 0.35f;
    /// <summary>Shortest stagger (s): even a body that finds its feet at once wobbles this long before it fights on.</summary>
    public float StaggerMinSeconds { get; set; } = 0.8f;
    public float StaggerMaxOffset { get; set; } = 0.7f;
    public float StaggerStepTime { get; set; } = 0.2f;
    /// <summary>Longest step (m) while staggering.</summary>
    public float StaggerStepLength { get; set; } = 0.3f;
    /// <summary>Staggers righted and staggers that ended in a fall (tests, debug).</summary>
    public int StaggersRighted { get; private set; }
    public int StaggersFallen { get; private set; }

    public sealed class State
    {
        /// <summary>Centre of mass offset from where the pose has it (m, world, across the ground), and its velocity.</summary>
        public Vector3 Offset, Velocity;
        public float StepLeft;
        public int Steps;
        public float CalmTime;
        /// <summary>0..1: how near the edge of balance (1 = at the edge), eased; poses the arms and the counter-lean.</summary>
        public float Alarm;
        public Vector3 CounterDir;
        /// <summary>Last measures (tests, debug).</summary>
        public Vector3 CenterOfMass, Capture;
        public float Outside, Reach;
        public bool Fell;
        /// <summary>Seconds the feet cannot step (a sweep).</summary>
        public float Hobbled;
        /// <summary>Seconds of grace after getting up (it steps, but doesn't fall straight back down).</summary>
        public float Grace;
        public bool WasGettingUp;
        /// <summary>Staggering: seconds calm, and a phase for the flailing arms.</summary>
        public float StaggerCalm, StaggerTime;
        public float FlailPhase;
        public bool Staggering;
    }

    private readonly Dictionary<Entity, State> _states = new();
    private readonly Dictionary<Entity, Dictionary<string, Entity>> _bones = new();
    private readonly List<Entity> _scratch = new();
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
        foreach (var rig in _scratch)
        {
            if (!SkeletonHierarchy.IsAlive(rig)) continue;
            if (!_states.TryGetValue(rig, out var s)) _states[rig] = s = new State();
            Step(rig, s, dt);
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
            foreach (var gone in _states.Keys.Where(k => !SkeletonHierarchy.IsAlive(k)).ToList()) { _states.Remove(gone); _bones.Remove(gone); }
    }

    private bool Standing(Entity rig)
    {
        if (rig.Has<DeadComponent>()) return false;
        var mode = rig.Get<RagdollComponent>().Mode;
        if (mode is RagdollMode.Active or RagdollMode.Limp) return false;
        var move = rig.Get<CombatMovementComponent>();
        if (move.Mode is MovementMode.Disabled or MovementMode.WallRun or MovementMode.Climb or MovementMode.LedgeHang or MovementMode.LedgeClimb) return false;
        if (rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>().KnockedDown) return false;
        return true;
    }

    private void Step(Entity rig, State s, float dt)
    {
        ref var move = ref rig.Get<CombatMovementComponent>();
        var cond = rig.Has<LimbConditionComponent>() ? rig.Get<LimbConditionComponent>() : new LimbConditionComponent();
        // What the legs can stand on: mostly the better one (a hurt leg limps; one good leg still holds the body up).
        float legs = cond.StandingLegs, gain = cond.MotorGain;
        float fL = cond.Function(Limb.LegL), fR = cond.Function(Limb.LegR);

        // The body's state shows whether pushed or not: the pace the legs allow, the knees sagging under pain, a limp.
        move.SpeedFactor = (0.35f + 0.65f * legs) * (0.55f + 0.45f * gain) * (1f - LimpSlow * cond.Limp);

        bool standing = Enabled && Standing(rig) && !move.GettingUp && move.Woozy < 0.25f;
        // Just up off the floor: a short grace, so a body doesn't fall straight back down on its first frame up.
        if (move.GettingUp) s.WasGettingUp = true;
        else if (s.WasGettingUp) { s.WasGettingUp = false; s.Grace = GetUpGrace; s.Steps = 0; }
        s.Grace = MathF.Max(0f, s.Grace - dt);
        bool hasReaction = rig.Has<HitReactionComponent>();
        bool staggering = standing && hasReaction && rig.Get<HitReactionComponent>().Staggering;
        if (!standing && hasReaction && rig.Get<HitReactionComponent>().Staggering)
        {
            ref var hr0 = ref rig.Get<HitReactionComponent>();
            hr0.Staggering = false; hr0.StaggerPush = Vector3.Zero;
        }
        if (staggering != s.Staggering)
        {
            s.Staggering = staggering;
            s.StaggerCalm = 0f;
            s.StaggerTime = 0f;
            if (staggering) s.Steps = 0;
        }
        if (!standing)
        {
            s.Offset = s.Velocity = Vector3.Zero;
            s.StepLeft = 0f; s.Steps = 0; s.Alarm = 0f;
            move.RecoverWeight = 0f; move.BalanceLean = Vector2.Zero; move.BodyCrouch = 0f;
            return;
        }

        Vector3 up = Up(rig);
        if (!TryMeasure(rig, up, out Vector3 com, out Vector3 footL, out Vector3 footR, out float height))
        {
            move.RecoverWeight = 0f; move.BalanceLean = Vector2.Zero;
            return;
        }
        s.CenterOfMass = com;

        // Buckles: a badly hurt leg gives way now and then under the body's weight.
        ref var c = ref rig.Has<LimbConditionComponent>() ? ref rig.Get<LimbConditionComponent>() : ref _dummy;
        c.BuckleL = MathF.Max(0f, c.BuckleL - dt * 2.5f);
        c.BuckleR = MathF.Max(0f, c.BuckleR - dt * 2.5f);
        if (rig.Has<LimbConditionComponent>() && move.Grounded)
        {
            foreach (var (limb, f) in new[] { (Limb.LegL, fL), (Limb.LegR, fR) })
            {
                if (f >= BuckleFunction) continue;
                float rate = (BuckleFunction - f) / BuckleFunction / MathF.Max(0.2f, BuckleInterval);
                if (_random.NextSingle() >= rate * dt) continue;
                if (limb == Limb.LegL) c.BuckleL = 1f; else c.BuckleR = 1f;
                // The body drops toward the leg that gave.
                Vector3 side = (limb == Limb.LegL ? footL : footR) - (footL + footR) * 0.5f;
                side -= up * Vector3.Dot(side, up);
                if (side.LengthSquared() > 1e-6f) s.Velocity += Vector3.Normalize(side) * (0.5f * (1f - f));
            }
        }
        float buckle = MathF.Max(c.BuckleL, c.BuckleR);
        move.BodyCrouch = (1f - gain) * 0.45f + (1f - legs) * 0.15f + buckle * 0.4f;

        // Too weak to stand: it goes down under its own weight.
        if (legs * gain < CollapseStrength && s.Grace <= 0f)
        {
            s.Fell = true;
            _falls.Add((rig, s.Velocity));
            s.Offset = s.Velocity = Vector3.Zero;
            move.RecoverWeight = 0f;
            return;
        }

        s.Hobbled = MathF.Max(0f, s.Hobbled - dt);

        if (staggering)
        {
            ref var hr = ref rig.Get<HitReactionComponent>();
            if (hr.StaggerPush.LengthSquared() > 0f)
            {
                s.Velocity += hr.StaggerPush - up * Vector3.Dot(hr.StaggerPush, up);
                hr.StaggerPush = Vector3.Zero;
                s.CalmTime = 0f;
            }
            hr.StaggerLeft -= dt;
            // Little say over the feet while it staggers, and no jumping or rolling out of it.
            move.Intent.Move *= 0.2f;
            move.Intent.Jump = false;
            move.Intent.Roll = false;
        }

        // ----------------------------------------------------------- the pendulum
        float g = 9.81f;
        float h = MathF.Max(0.4f, height);
        float stiffness = Stiffness * (0.25f + 0.75f * legs) * (0.3f + 0.7f * gain) * (1f - 0.6f * buckle) * (staggering ? StaggerStiffness : 1f);
        Vector3 accel = s.Offset * (g / h - stiffness) - s.Velocity * Damping;
        s.Velocity += accel * dt;
        s.Velocity -= up * Vector3.Dot(s.Velocity, up);
        s.Offset += s.Velocity * dt;
        s.Offset -= up * Vector3.Dot(s.Offset, up);

        // ----------------------------------------------------------- the base and the capture point
        Vector3 comG = Flatten(com, up, footL);
        Vector3 a = Flatten(footL, up, footL), b = Flatten(footR, up, footL);
        float omega = MathF.Sqrt(g / h);
        Vector3 capture = comG + s.Offset + s.Velocity / omega;
        float baseOut = MathF.Max(0f, SegmentDistance(comG, a, b) - FootRadius);
        float outside = MathF.Max(0f, SegmentDistance(capture, a, b) - FootRadius - baseOut);
        float reach = MaxStep * (0.35f + 0.65f * legs) * (0.5f + 0.5f * gain);
        s.Capture = capture; s.Outside = outside; s.Reach = reach;

        if (s.StepLeft > 0f)
        {
            // Stepping: the feet are going under the body, which takes the offset and the momentum out with it.
            s.StepLeft -= dt;
            float absorb = MathF.Min(1f, dt / MathF.Max(0.05f, staggering ? StaggerStepTime : StepTime) * (staggering ? 0.9f : 1.6f));
            s.Offset *= 1f - absorb;
            // Staggering, each step takes out less of the momentum: it takes a run of them.
            s.Velocity *= 1f - absorb * (staggering ? 0.5f : 0.85f);
            move.RecoverWeight = 1f;
            if (s.StepLeft <= 0f) move.RecoverWeight = 0f;
        }
        else if (outside > 0.02f)
        {
            Vector3 toCapture = capture - comG;
            float distance = toCapture.Length();
            bool lost = staggering
                ? s.Steps >= StaggerMaxSteps || s.Offset.Length() > StaggerMaxOffset || s.Hobbled > 0f
                : distance > reach * 1.6f || s.Steps >= MaxSteps || s.Offset.Length() > MaxOffset || s.Hobbled > 0f;
            // Just up off the floor: it steps instead of falling straight back down.
            if (lost && s.Grace > 0f && s.Hobbled <= 0f) { lost = false; s.Steps = Math.Min(s.Steps, MaxSteps - 1); }
            if (lost)
            {
                if (staggering) { EndStagger(rig, s, fell: true); }
                // Past saving: it falls the way it was going.
                s.Fell = true;
                _falls.Add((rig, s.Velocity * 1.2f + move.Velocity));
                s.Offset = s.Velocity = Vector3.Zero;
                s.Steps = 0;
                move.RecoverWeight = 0f;
                return;
            }
            // A recovery step: the feet go under the capture point, a little past it.
            // Staggering, the steps are short and hurried: it takes a run of them to catch the body.
            float stepLength = MathF.Min(staggering ? MathF.Min(reach, StaggerStepLength) : reach, distance + 0.05f);
            Vector3 dir = distance > 1e-4f ? toCapture / distance : Vector3.Zero;
            float stepTime = staggering ? StaggerStepTime : StepTime;
            move.RecoverVelocity = dir * (stepLength / MathF.Max(0.08f, stepTime));
            move.RecoverWeight = 1f;
            s.StepLeft = stepTime;
            s.Steps++;
            StepCount++;
        }
        else move.RecoverWeight = 0f;

        s.CalmTime = s.Offset.LengthSquared() < 1e-4f && s.Velocity.LengthSquared() < 0.01f ? s.CalmTime + dt : 0f;
        if (s.CalmTime > 0.4f && !staggering) s.Steps = 0;

        if (staggering)
        {
            // Righted: settled over its feet for a moment. Out of time still moving: it goes down.
            bool calm = s.StepLeft <= 0f && s.Offset.Length() < 0.06f && s.Velocity.Length() < 0.25f;
            s.StaggerCalm = calm ? s.StaggerCalm + dt : 0f;
            ref var hr = ref rig.Get<HitReactionComponent>();
            s.StaggerTime += dt;
            if (s.StaggerCalm >= StaggerCalmTime && s.StaggerTime >= StaggerMinSeconds) EndStagger(rig, s, fell: false);
            else if (hr.StaggerLeft <= 0f)
            {
                if (calm || s.Offset.Length() < 0.12f) EndStagger(rig, s, fell: false);
                else
                {
                    EndStagger(rig, s, fell: true);
                    _falls.Add((rig, s.Velocity * 1.2f + move.Velocity));
                    s.Offset = s.Velocity = Vector3.Zero;
                    s.Steps = 0;
                    move.RecoverWeight = 0f;
                    return;
                }
            }
            s.FlailPhase += dt;
        }

        // ----------------------------------------------------------- lean and counter-balance
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, rig.Get<TransformComponent>().Rotation);
        forward -= up * Vector3.Dot(forward, up);
        forward = forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : Vector3.UnitZ;
        Vector3 left = Vector3.Normalize(Vector3.Cross(up, forward));
        Vector3 lean = (s.Offset + (staggering ? s.Velocity * 0.12f : Vector3.Zero)) * LeanPerMetre;
        Vector2 leanBody = new(Vector3.Dot(lean, forward), Vector3.Dot(lean, left));
        float maxLean = staggering ? MaxLean * 1.5f : MaxLean;
        if (leanBody.Length() > maxLean) leanBody *= maxLean / leanBody.Length();
        if (staggering) move.BodyCrouch = MathF.Max(move.BodyCrouch, 0.25f);
        // A limp: the body leans off the hurt leg (toward the sound one).
        leanBody.Y += (fL - fR) * LimpLean * (move.Velocity.LengthSquared() > 0.25f ? 1f : 0.5f);
        move.BalanceLean = leanBody;

        float edge = Math.Clamp((s.Offset.Length() + s.Velocity.Length() / omega) / MathF.Max(0.05f, reach), 0f, 1f);
        if (staggering) edge = MathF.Max(edge, 0.65f);
        s.Alarm += (edge - s.Alarm) * MathF.Min(1f, dt * (edge > s.Alarm ? 14f : 4f));
        Vector3 push = s.Offset + s.Velocity / omega;
        if (push.LengthSquared() > 1e-6f) s.CounterDir = Vector3.Normalize(push);
    }

    private LimbConditionComponent _dummy = new();

    private void EndStagger(Entity rig, State s, bool fell)
    {
        s.Staggering = false;
        s.StaggerCalm = 0f;
        s.Steps = 0;
        if (rig.Has<HitReactionComponent>())
        {
            ref var hr = ref rig.Get<HitReactionComponent>();
            hr.Staggering = false;
            hr.StaggerLeft = 0f;
            hr.StaggerPush = Vector3.Zero;
        }
        if (fell) StaggersFallen++; else StaggersRighted++;
    }

    /// <summary>
    /// Counter-balance in the OverlayAdditive stage: near the edge of balance the arms swing out and the chest leans back against
    /// the push (the hip strategy), so the body works to stay up before it steps or falls.
    /// </summary>
    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.OverlayAdditive) return;
        Entity rig = ev.RootEntity;
        if (!_states.TryGetValue(rig, out var s) || s.Alarm < 0.02f || !rig.Has<TransformComponent>()) return;
        var bones = BonesOf(rig);
        if (bones == null) return;
        const float deg = MathF.PI / 180f;
        float w = s.Alarm * s.Alarm * (3f - 2f * s.Alarm);
        // Arms out to the sides (about the body's forward axis, each its own way), a little forward too.
        // Staggering, they flail: each arm wheels about its own beat, out of step with the other.
        float flail = s.Staggering ? 1f : 0f;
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
        if (!_bones.TryGetValue(rig, out var map))
        {
            map = new Dictionary<string, Entity>(StringComparer.Ordinal);
            SkeletonHierarchy.BuildBoneNameMap(rig, map);
            if (map.Count == 0) return null;
            _bones[rig] = map;
        }
        return map;
    }

    /// <summary>Centre of mass (world), both feet, and the centre of mass's height over the feet.</summary>
    public bool TryMeasure(Entity rig, Vector3 up, out Vector3 com, out Vector3 footL, out Vector3 footR, out float height)
    {
        com = footL = footR = default; height = 0f;
        var bones = BonesOf(rig);
        if (bones == null || !bones.TryGetValue("foot.L", out var fl) || !bones.TryGetValue("foot.R", out var fr)) return false;
        if (!SkeletonHierarchy.IsAlive(fl) || !SkeletonHierarchy.IsAlive(fr)) { _bones.Remove(rig); return false; }
        footL = fl.Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat();
        footR = fr.Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat();
        // The foot bone is at the ankle: the sole's middle is halfway to the toes.
        if (bones.TryGetValue("toe.L", out var tl) && SkeletonHierarchy.IsAlive(tl))
            footL = (footL + tl.Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat()) * 0.5f;
        if (bones.TryGetValue("toe.R", out var tr) && SkeletonHierarchy.IsAlive(tr))
            footR = (footR + tr.Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat()) * 0.5f;

        var profileId = rig.Get<RagdollComponent>().Profile;
        var profile = profileId.IsValid ? Proto.TryIndex<RagdollProfilePrototype>(profileId.Id!) : null;
        Vector3 sum = Vector3.Zero; float mass = 0f;
        if (profile != null)
        {
            foreach (var def in profile.Bodies)
            {
                if (!bones.TryGetValue(def.Bone, out var b) || !SkeletonHierarchy.IsAlive(b)) continue;
                float m = MathF.Max(0f, def.MassFraction);
                var center = BoneColliderMath.GetWorldPose(b.Get<TransformComponent>().WorldMatrix, def).Center.ToFloat();
                sum += center * m; mass += m;
            }
        }
        if (mass <= 0f)
        {
            if (!bones.TryGetValue("spine", out var pelvis)) return false;
            com = pelvis.Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat();
        }
        else com = sum / mass;
        Vector3 mid = (footL + footR) * 0.5f;
        height = Vector3.Dot(com - mid, up);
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

    private static float SegmentDistance(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float t = ab.LengthSquared() > 1e-8f ? Math.Clamp(Vector3.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f) : 0f;
        return Vector3.Distance(p, a + ab * t);
    }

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
