using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Body;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Systems.Physics;
using BepuPhysics;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The clinch: close quarters between two fighters (<see cref="ClinchComponent"/>).
/// <list type="number">
/// <item><b>Engagement.</b> Two squared-up fighters inside <see cref="ClinchComponent.EngageDistance"/> (closer than a
/// strike can wind up in) lock up. Each takes a step to its own side of the line between them and turns bladed, and their
/// bumpers tighten, so shoulders and arms have room instead of the two standing nose to nose. The move map offers only
/// the clinch's moves while it lasts (<see cref="CombatActionComponent.ClinchWith"/>).</item>
/// <item><b>Grips.</b> A grip move (<see cref="MoveKind.Grip"/>) reaches its hand to a socket on the other body (collar,
/// shoulder, underarm, wrist, hip) with arm IK. When the hand gets there the grip takes: the arm goes into the partial
/// ragdoll and a soft Bepu servo tethers its hand body to the socket, as strong as the arm (strength, the arm's condition,
/// the pain), so the two push and pull through it. A grip stretched past the arm's reach pulls both bodies' balance (the
/// one held toward the one holding, and back) and tears loose past <see cref="ClinchComponent.BreakStretch"/>.</item>
/// <item><b>Close-quarters moves.</b> Knees, elbows and the shoulder are strikes (the usual hit, contact impulse and
/// damage). A shove (<see cref="MoveKind.Shove"/>) breaks every grip and pushes both apart, back out to striking range. A
/// trip or pull (<see cref="MoveKind.Trip"/>) pushes the other's centre of mass across its stance, where the feet hold it
/// worst, and a sweep at the legs hobbles its steps for a moment: BalanceSystem then stumbles it or takes it down.</item>
/// </list>
/// Runs at Main / -68: after the movement (-70), before the combat actions (-65).
/// </summary>
public sealed class ClinchSystem : EntitySystem
{
    [Dependency] private BalanceSystem _balance = default!;
    private readonly List<(Leg Leg, Vector3 At)> _feet = new();
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;
    [Dependency] private CombatActionSystem _combat = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -68;

    /// <summary>Off for now: the clinch had the two bodies walking into each other and trading blows on the same frame.
    /// Turn it back on from the console or a test.</summary>
    public bool Enabled { get; set; } = false;

    public sealed class Grip
    {
        public Entity Holder, Held;
        public bool LeftHand;
        public ClinchSocket Socket = null!;
        public float Age;
        public ConstraintHandle? Tether;
        public float Stretch;
    }

    private sealed class Pair
    {
        public Entity A, B;
        public float Time;
        public bool Engaged;
    }

    private readonly List<Pair> _pairs = new();
    public readonly List<Grip> Grips = new();
    private readonly Dictionary<Entity, float> _cooldown = new();
    private readonly Dictionary<Entity, (int Combo, int Chain)> _fired = new();
    private readonly List<Entity> _fighters = new();
    private readonly QueryDescription _query = new QueryDescription().WithAll<ClinchComponent, CombatActionComponent, CombatMovementComponent, TransformComponent>();

    /// <summary>Last clinch events (tests, debug).</summary>
    public int Engagements { get; private set; }
    public (Entity Holder, Entity Held, string Socket)? LastGrip { get; private set; }

    /// <summary>How far the last reaching hand was from its socket (diagnostics).</summary>
    public float LastReachGap { get; private set; } = float.NaN;
    public (Entity From, Entity To, MoveKind Kind, Vector3 Push)? LastMoveEffect { get; private set; }

    public static bool InClinch(Entity e) => e.IsAlive() && e.Has<CombatActionComponent>() && e.Get<CombatActionComponent>().ClinchWith != Entity.Null;

    /// <summary>The grips <paramref name="e"/> holds.</summary>
    public IEnumerable<Grip> GripsOf(Entity e) => Grips.Where(g => g.Holder == e);

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        float dt = MathF.Min(deltaTime, 0.05f);
        _fighters.Clear();
        Core.World.Query(in _query, (Entity e) => _fighters.Add(e));
        foreach (var k in _cooldown.Keys.ToList()) { _cooldown[k] -= dt; if (_cooldown[k] <= 0f) _cooldown.Remove(k); }

        // Each fighter's clinch fields are worked out afresh.
        foreach (var e in _fighters)
        {
            ref var m = ref e.Get<CombatMovementComponent>();
            m.ClinchShift = Vector3.Zero; m.ClinchYaw = 0f; m.BumperScale = 1f;
            ref var act = ref e.Get<CombatActionComponent>();
            act.ClinchWith = Entity.Null;
            act.GripHands = 0;
        }
        if (!Enabled) { ReleaseAll(); return; }

        UpdatePairs(dt);
        foreach (var g in Grips)
            if (SkeletonHierarchy.IsAlive(g.Holder) && g.Holder.Has<CombatActionComponent>())
                g.Holder.Get<CombatActionComponent>().GripHands |= (byte)(g.LeftHand ? 1 : 2);
        foreach (var p in _pairs)
        {
            if (!p.Engaged) continue;
            Hold(p.A, p.B, dt);
            Hold(p.B, p.A, dt);
        }
        StepMoves();
        StepGrips(dt);
    }

    // =========================================================================================================
    // Engagement
    // =========================================================================================================

    private bool Able(Entity e)
    {
        if (!SkeletonHierarchy.IsAlive(e) || !ActRules.CanAct(e)) return false;
        var mode = e.Has<RagdollComponent>() ? e.Get<RagdollComponent>().Mode : RagdollMode.Animated;
        if (mode is RagdollMode.Active or RagdollMode.Limp) return false;
        var move = e.Get<CombatMovementComponent>();
        if (move.Mode == MovementMode.Disabled || !move.Grounded || move.GettingUp || move.Woozy > 0.25f) return false;
        if (e.Has<HitReactionComponent>() && e.Get<HitReactionComponent>().KnockedDown) return false;
        return true;
    }

    private void UpdatePairs(float dt)
    {
        // Keep the pairs that still fit, drop the rest (their grips go with them).
        for (int i = _pairs.Count - 1; i >= 0; i--)
        {
            var p = _pairs[i];
            if (!SkeletonHierarchy.IsAlive(p.A) || !SkeletonHierarchy.IsAlive(p.B) || !p.A.Has<ClinchComponent>())
            {
                _pairs.RemoveAt(i);
                continue;
            }
            bool ok = Able(p.A) && Able(p.B) && !_cooldown.ContainsKey(p.A) && !_cooldown.ContainsKey(p.B);
            float d = ok ? Distance(p.A, p.B) : float.MaxValue;
            var c = p.A.Get<ClinchComponent>();
            float limit = p.Engaged ? c.ReleaseDistance : c.EngageDistance;
            if (!ok || d > limit || !Facing(p.A, p.B) || !Facing(p.B, p.A))
            {
                if (p.Engaged) BreakGrips(p.A, p.B);
                _pairs.RemoveAt(i);
                continue;
            }
            // Locking up waits for both to be between blows: a strike's lunge passing through close range is not a clinch.
            bool between = Between(p.A) && Between(p.B);
            p.Time = p.Engaged || between ? p.Time + dt : 0f;
            if (!p.Engaged && p.Time >= c.EngageTime) { p.Engaged = true; Engagements++; }
        }
        // New pairs: the nearest squared-up opponent inside engage distance, one clinch per fighter.
        foreach (var a in _fighters)
        {
            if (InPair(a) || !Able(a) || _cooldown.ContainsKey(a) || !a.Get<CombatMovementComponent>().SquaredUp) continue;
            Entity best = Entity.Null; float bestD = float.MaxValue;
            foreach (var b in _fighters)
            {
                if (b == a || InPair(b) || !Able(b) || _cooldown.ContainsKey(b)) continue;
                float d = Distance(a, b);
                if (d < a.Get<ClinchComponent>().EngageDistance && d < bestD && Facing(a, b) && Facing(b, a)) { bestD = d; best = b; }
            }
            if (best != Entity.Null) _pairs.Add(new Pair { A = a, B = best });
        }
    }

    private static bool Between(Entity e) =>
        e.Get<CombatActionComponent>().State is not (CombatActionState.Windup or CombatActionState.Active);

    private bool InPair(Entity e) => _pairs.Any(p => p.A == e || p.B == e);

    /// <summary>Holds <paramref name="e"/> in the clinch with <paramref name="o"/>: its side offset, the bladed turn, the bumpers.</summary>
    private void Hold(Entity e, Entity o, float dt)
    {
        var c = e.Get<ClinchComponent>();
        ref var move = ref e.Get<CombatMovementComponent>();
        e.Get<CombatActionComponent>().ClinchWith = o;
        Vector3 up = Up(e);
        Vector3 pe = e.Get<TransformComponent>().Position.ToFloat(), po = o.Get<TransformComponent>().Position.ToFloat();
        Vector3 line = po - pe; line -= up * Vector3.Dot(line, up);
        if (line.LengthSquared() < 1e-6f) return;
        // Offset, not chest to chest: each turns so the other sits off its right shoulder by LateralOffset (both do it, so
        // the heads pass each other). Done with the facing rather than by sliding the bodies sideways: a sideways slide
        // measured against the line between them turns that line, and the pair would spiral round each other.
        float d = line.Length();
        float offset = MathF.Atan2(2f * c.LateralOffset, MathF.Max(0.2f, d));
        move.ClinchShift = Vector3.Zero;
        move.ClinchYaw = c.BladeDegrees * MathF.PI / 180f + offset;
        move.BumperScale = c.BumperScale;
    }

    // =========================================================================================================
    // Clinch moves
    // =========================================================================================================

    private void StepMoves()
    {
        foreach (var e in _fighters)
        {
            ref readonly var a = ref e.Get<CombatActionComponent>();
            if (a.State != CombatActionState.Active) { _fired.Remove(e); continue; }
            var w = _combat.CurrentWeapon(e);
            var atk = CombatActionSystem.CurrentAttack(w, a);
            if (atk == null || atk.Kind == MoveKind.Strike) continue;
            var key = (a.ComboIndex, a.ChainCount);
            Entity o = a.ClinchWith;
            if (atk.Kind == MoveKind.Grip)
            {
                // A reaching grip takes once the hand gets to the socket (any time in the strike's window).
                if (o == Entity.Null || GripsOf(e).Any(g => g.LeftHand == IsLeft(CombatRules.PhysicalLimb(e, atk.Limb)))) continue;
                TryGrip(e, o, atk);
                continue;
            }
            if (_fired.TryGetValue(e, out var f) && f == key) continue;
            _fired[e] = key;
            if (atk.Kind == MoveKind.Shove) Shove(e, o, atk);
            else if (atk.Kind == MoveKind.Trip) Trip(e, o, atk);
        }
    }

    private static bool IsLeft(AttackLimb limb) => limb is AttackLimb.HandL or AttackLimb.ElbowL or AttackLimb.FootL or AttackLimb.KneeL;

    private void TryGrip(Entity e, Entity o, AttackDefinition atk)
    {
        if (!o.Has<ClinchComponent>()) return;
        var socket = o.Get<ClinchComponent>().Socket(atk.Socket);
        if (socket == null || !TrySocket(o, socket, out var at)) return;
        string hand = IsLeft(CombatRules.PhysicalLimb(e, atk.Limb)) ? "hand.L" : "hand.R";
        var bones = BonesOf(e);
        if (bones == null || !bones.TryGetValue(hand, out var hb)) return;
        var h = hb.Get<TransformComponent>().WorldMatrix.GetTranslation();
        LastReachGap = (float)(h - at).Length;
        if (LastReachGap > e.Get<ClinchComponent>().GripReach) return;
        var grip = new Grip { Holder = e, Held = o, LeftHand = IsLeft(CombatRules.PhysicalLimb(e, atk.Limb)), Socket = socket };
        Grips.Add(grip);
        LastGrip = (e, o, socket.Name);
    }

    private void Shove(Entity e, Entity o, AttackDefinition atk)
    {
        if (o == Entity.Null) return;
        BreakGrips(e, o);
        Vector3 dir = Across(e, o);
        float power = MathF.Max(0.5f, atk.BalancePush) * Strength(e, Limb.ArmL, Limb.ArmR) / MathF.Max(0.3f, Strength(o, Limb.LegL, Limb.LegR));
        _balance.Push(o, dir * power);
        _balance.Push(e, -dir * (power * 0.35f));
        float cd = e.Get<ClinchComponent>().ShoveCooldown;
        _cooldown[e] = cd; _cooldown[o] = cd;
        LastMoveEffect = (e, o, MoveKind.Shove, dir * power);
    }

    private void Trip(Entity e, Entity o, AttackDefinition atk)
    {
        if (o == Entity.Null) return;
        bool sweep = atk.Limb is AttackLimb.FootL or AttackLimb.FootR;
        bool held = GripsOf(e).Any(g => g.Held == o);
        if (!sweep && !held) return; // a pull needs something to pull with
        Vector3 up = Up(o);
        // Across the stance: perpendicular to the line between its feet, where the base is narrowest; toward the puller
        // (a pull) or the way the sweeping foot goes (a sweep: across the line between them).
        Vector3 across = Vector3.UnitX;
        Vector3 toward = -Across(e, o);
        if (_balance.TryMeasure(o, up, _feet, out _, out _))
        {
            // On one foot it is as narrow every way.
            Vector3 widest = Vector3.Zero;
            foreach (var (_, a) in _feet)
                foreach (var (_, b) in _feet)
                {
                    Vector3 feet = b - a; feet -= up * Vector3.Dot(feet, up);
                    if (feet.LengthSquared() > widest.LengthSquared()) widest = feet;
                }
            across = widest.LengthSquared() > 1e-6f ? Vector3.Normalize(Vector3.Cross(up, widest)) : toward;
        }
        Vector3 sweepDir = Vector3.Normalize(Vector3.Cross(up, Across(e, o))) * (IsLeft(CombatRules.PhysicalLimb(e, atk.Limb)) ? -1f : 1f);
        Vector3 want = sweep ? sweepDir : toward;
        if (Vector3.Dot(across, want) < 0f) across = -across;
        Vector3 dir = Vector3.Normalize(across * 0.7f + want * 0.3f);
        float power = MathF.Max(0.5f, atk.BalancePush) * Strength(e, Limb.ArmL, Limb.ArmR) / MathF.Max(0.3f, Strength(o, Limb.LegL, Limb.LegR));
        _balance.Push(o, dir * power);
        if (sweep) _balance.Hobble(o, 0.45f);
        LastMoveEffect = (e, o, MoveKind.Trip, dir * power);
    }

    private static float Strength(Entity e, Limb a, Limb b) =>
        AttributesComponent.StrengthOf(e) * 0.5f * (LimbConditionComponent.StrengthOf(e, a) + LimbConditionComponent.StrengthOf(e, b));

    // =========================================================================================================
    // Grips
    // =========================================================================================================

    private void StepGrips(float dt)
    {
        for (int i = Grips.Count - 1; i >= 0; i--)
        {
            var g = Grips[i];
            if (!InClinch(g.Holder) || g.Holder.Get<CombatActionComponent>().ClinchWith != g.Held || !Able(g.Holder) || !Able(g.Held)
                || !TrySocket(g.Held, g.Socket, out var socket))
            {
                Release(i);
                continue;
            }
            g.Age += dt;
            var c = g.Holder.Get<ClinchComponent>();
            string hand = g.LeftHand ? "hand.L" : "hand.R";
            string shoulderName = g.LeftHand ? "upper_arm.L" : "upper_arm.R";
            var bones = BonesOf(g.Holder);
            if (bones == null || !bones.TryGetValue(shoulderName, out var sh)) { Release(i); continue; }
            var shoulder = sh.Get<TransformComponent>().WorldMatrix.GetTranslation();
            float reach = ArmLength(bones, g.LeftHand) * 0.95f;

            // The hold: the arm simulated, its hand tethered to the socket as hard as the arm can pull.
            float strength = AttributesComponent.StrengthOf(g.Holder) * LimbConditionComponent.StrengthOf(g.Holder, g.LeftHand ? Limb.ArmL : Limb.ArmR);
            float force = c.GripForce * strength;
            ref var rag = ref g.Holder.Get<RagdollComponent>();
            if (rag.Mode != RagdollMode.Partial || rag.PartialTimeLeft < 0.25f) _ragdolls.EnterPartial(g.Holder, hand, 3, 0.6f);
            if (_ragdolls.TryGetDynamicBody(g.Holder, hand, out BodyHandle body, out _))
            {
                if (g.Tether is { } t && _bepu.ConstraintExists(t)) _bepu.SetTether(t, Vector3.Zero, socket, force, c.GripFrequency);
                else g.Tether = _bepu.AddTether(body, Vector3.Zero, socket, force, c.GripFrequency);
            }

            // Past the arm's reach the grip pulls the two together (the one held toward the one holding, and back), as the
            // tether's force over the bodies' masses; too far and it tears loose.
            float span = (float)(shoulder - socket).Length;
            g.Stretch = MathF.Max(0f, span - reach);
            if (g.Stretch > c.BreakStretch) { Release(i); continue; }
            if (g.Stretch > 0f)
            {
                Vector3 dir = Vector3.Normalize((shoulder - socket).ToFloat());
                float pull = MathF.Min(force, force * g.Stretch / 0.1f) * dt;
                _balance.Push(g.Held, dir * (pull / MassOf(g.Held)));
                _balance.Push(g.Holder, -dir * (pull / MassOf(g.Holder)));
            }
        }
    }

    private void Release(int i)
    {
        var g = Grips[i];
        if (g.Tether is { } t && _bepu.ConstraintExists(t)) _bepu.RemoveConstraint(t);
        Grips.RemoveAt(i);
    }

    /// <summary>Lets go of every grip between the two (either way).</summary>
    public void BreakGrips(Entity a, Entity b)
    {
        for (int i = Grips.Count - 1; i >= 0; i--)
            if ((Grips[i].Holder == a && Grips[i].Held == b) || (Grips[i].Holder == b && Grips[i].Held == a)) Release(i);
    }

    private void ReleaseAll()
    {
        for (int i = Grips.Count - 1; i >= 0; i--) Release(i);
        _pairs.Clear();
    }

    /// <summary>World position of a socket on a body.</summary>
    public bool TrySocket(Entity rig, ClinchSocket socket, out Vector3D<double> world)
    {
        world = default;
        var bones = BonesOf(rig);
        if (bones == null || !bones.TryGetValue(socket.Bone, out var b) || !SkeletonHierarchy.IsAlive(b)) return false;
        var rot = rig.Get<TransformComponent>().Rotation;
        world = b.Get<TransformComponent>().WorldMatrix.GetTranslation() + Vector3.Transform(socket.Offset, rot).ToDouble();
        return true;
    }

    // =========================================================================================================
    // Pose: the gripping (or reaching) arm on the socket
    // =========================================================================================================

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage is not (PoseEvaluationStage.OverlayPose or PoseEvaluationStage.IkOverrides)) return;
        Entity rig = ev.RootEntity;
        if (!rig.Has<ClinchComponent>() || !rig.Has<CombatActionComponent>()) return;
        var a = rig.Get<CombatActionComponent>();
        if (a.ClinchWith == Entity.Null) return;
        var bones = BonesOf(rig);
        if (bones == null) return;

        // The hands that hold, and the one reaching for a grip this move.
        Span<(bool Left, Vector3D<double> Target, float Weight)> arms = stackalloc (bool, Vector3D<double>, float)[2];
        int n = 0;
        foreach (var g in Grips)
        {
            if (g.Holder != rig || n >= 2 || !TrySocket(g.Held, g.Socket, out var at)) continue;
            arms[n++] = (g.LeftHand, at, 1f);
        }
        var w = _combat.CurrentWeapon(rig);
        var atk = CombatActionSystem.CurrentAttack(w, a);
        if (atk is { Kind: MoveKind.Grip } && n < 2 && a.State is CombatActionState.Windup or CombatActionState.Active
            && a.ClinchWith.Has<ClinchComponent>() && a.ClinchWith.Get<ClinchComponent>().Socket(atk.Socket) is { } socket
            && TrySocket(a.ClinchWith, socket, out var reachAt))
        {
            float t = a.StateLength > 0f ? Math.Clamp(a.StateTime / a.StateLength, 0f, 1f) : 1f;
            float weight = a.State == CombatActionState.Windup ? t * 0.6f : 0.6f + 0.4f * t;
            arms[n++] = (IsLeft(CombatRules.PhysicalLimb(rig, atk.Limb)), reachAt, weight);
        }
        if (n == 0) return;

        var frame = PoseAuthoring.GetRigFrame(rig);
        Vector3 scale = rig.Get<TransformComponent>().Scale;
        for (int i = 0; i < n; i++)
        {
            var (left, target, weight) = arms[i];
            Vector3 local = frame.ToLocal(target) / new Vector3(MathF.Max(1e-4f, scale.X), MathF.Max(1e-4f, scale.Y), MathF.Max(1e-4f, scale.Z));
            string[] names = left ? ArmL : ArmR;
            if (ev.Stage == PoseEvaluationStage.OverlayPose) ReachArm(rig, bones, names, ev.WorkingBones, local, weight);
            else PlaceHandTarget(rig, bones, names[2], ev);
        }
    }

    private static readonly string[] ArmL = { "upper_arm.L", "forearm.L", "hand.L" };
    private static readonly string[] ArmR = { "upper_arm.R", "forearm.R", "hand.R" };

    /// <summary>The hand's FABRIK chain follows the posed hand, so the effector IK agrees with the reach.</summary>
    private static void PlaceHandTarget(Entity rig, Dictionary<string, Entity> bones, string handName, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<FabrikChainSourceComponent>() || !bones.TryGetValue(handName, out var hand)) return;
        var chains = rig.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (chains[i].EndEffectorBone != handName) continue;
            Vector3 local = RigPoseMath.CharPosition(rig, hand, ev.WorkingBones);
            if (!float.IsFinite(local.X) || !float.IsFinite(local.Y) || !float.IsFinite(local.Z)) continue;
            var spec = chains[i];
            spec.TargetPosition = RigPoseMath.ToWorld(rig, local); spec.Claimed = true;
            spec.HasTargetRotation = false;
            chains[i] = spec;
        }
    }

    /// <summary>Two-bone IK in character space: the upper arm and forearm bend so the wrist reaches the target.</summary>
    private static void ReachArm(Entity rig, Dictionary<string, Entity> bones, string[] names, Dictionary<string, BonePoseSample> working, Vector3 target, float weight)
    {
        if (!bones.TryGetValue(names[0], out var upper) || !bones.TryGetValue(names[1], out var fore) || !bones.TryGetValue(names[2], out var hand)) return;
        Vector3 s = RigPoseMath.CharPosition(rig, upper, working);
        Vector3 e = RigPoseMath.CharPosition(rig, fore, working);
        Vector3 h = RigPoseMath.CharPosition(rig, hand, working);
        float a = Vector3.Distance(s, e), b = Vector3.Distance(e, h);
        if (a < 1e-3f || b < 1e-3f) return;
        Vector3 goal = Vector3.Lerp(h, target, Math.Clamp(weight, 0f, 1f));
        Vector3 toGoal = goal - s;
        float d = Math.Clamp(toGoal.Length(), MathF.Abs(a - b) + 1e-3f, a + b - 1e-3f);
        Vector3 u = toGoal.LengthSquared() > 1e-8f ? Vector3.Normalize(toGoal) : Vector3.Normalize(h - s);
        Vector3 bendDir = (e - s) - u * Vector3.Dot(e - s, u);
        if (bendDir.LengthSquared() < 1e-6f) bendDir = new Vector3(0f, -1f, 0f) - u * Vector3.Dot(new Vector3(0f, -1f, 0f), u);
        if (bendDir.LengthSquared() < 1e-6f) return;
        Vector3 v = Vector3.Normalize(bendDir);
        float cosA = Math.Clamp((a * a + d * d - b * b) / (2f * a * d), -1f, 1f);
        float sinA = MathF.Sqrt(MathF.Max(0f, 1f - cosA * cosA));
        Vector3 elbow = s + a * (u * cosA + v * sinA);
        RigPoseMath.RotateBoneInCharSpace(rig, upper, working, FromTo(e - s, elbow - s));
        e = RigPoseMath.CharPosition(rig, fore, working);
        h = RigPoseMath.CharPosition(rig, hand, working);
        RigPoseMath.RotateBoneInCharSpace(rig, fore, working, FromTo(h - e, s + u * d - e));
    }

    private static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        if (from.LengthSquared() < 1e-10f || to.LengthSquared() < 1e-10f) return Quaternion.Identity;
        from = Vector3.Normalize(from); to = Vector3.Normalize(to);
        float dot = Vector3.Dot(from, to);
        if (dot > 0.99999f) return Quaternion.Identity;
        if (dot < -0.99999f)
        {
            Vector3 ortho = MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(from, ortho)), MathF.PI);
        }
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), 1f + dot));
    }

    // =========================================================================================================
    // Helpers
    // =========================================================================================================

    private static Dictionary<string, Entity>? BonesOf(Entity rig)
    {
        var map = SkeletonHierarchy.BoneMap(rig);
        return map.Count == 0 ? null : map;
    }

    private static float ArmLength(Dictionary<string, Entity> bones, bool left)
    {
        var n = left ? ArmL : ArmR;
        if (!bones.TryGetValue(n[0], out var u) || !bones.TryGetValue(n[1], out var f) || !bones.TryGetValue(n[2], out var h)) return 0.6f;
        Vector3 pu = u.Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat();
        Vector3 pf = f.Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat();
        Vector3 ph = h.Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat();
        return Vector3.Distance(pu, pf) + Vector3.Distance(pf, ph);
    }

    private static Vector3 Up(Entity e) => Vector3.Normalize(Vector3.Transform(Vector3.UnitY, e.Get<TransformComponent>().Rotation));

    private static float Distance(Entity a, Entity b)
    {
        Vector3 d = (b.Get<TransformComponent>().Position - a.Get<TransformComponent>().Position).ToFloat();
        Vector3 up = Up(a);
        d -= up * Vector3.Dot(d, up);
        return d.Length();
    }

    /// <summary>From <paramref name="a"/> toward <paramref name="b"/> across the ground.</summary>
    private static Vector3 Across(Entity a, Entity b)
    {
        Vector3 d = (b.Get<TransformComponent>().Position - a.Get<TransformComponent>().Position).ToFloat();
        Vector3 up = Up(a);
        d -= up * Vector3.Dot(d, up);
        return d.LengthSquared() > 1e-8f ? Vector3.Normalize(d) : Vector3.UnitX;
    }

    private static bool Facing(Entity a, Entity b)
    {
        Vector3 f = Vector3.Transform(Vector3.UnitZ, a.Get<TransformComponent>().Rotation);
        return Vector3.Dot(Vector3.Normalize(f), Across(a, b)) > 0.4f;
    }

    private static float MassOf(Entity e) => MathF.Max(20f, e.Get<CombatMovementComponent>().Mass);
}
