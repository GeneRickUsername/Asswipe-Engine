using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Body;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.AI;

/// <summary>
/// Runs every <see cref="AiComponent"/> brain: scan, remember, go, fight.
///
/// <list type="number">
/// <item><b>Scan.</b> The look direction sweeps <see cref="AiComponent.ScanSweep"/> either side of the facing (and the body
/// turns with it while nothing is remembered). Every character of another team inside the view cone, within
/// <see cref="AiComponent.ViewDistance"/> and with a clear line of sight (a world raycast eye to chest) goes into memory
/// with its entity and position; one already remembered has its position refreshed. Hurt eyes see less far, a lost one
/// takes most of the view to its side, and without any it only notices who is right next to it.</item>
/// <item><b>Go.</b> The nearest remembered enemy is the target. The brain turns toward its remembered position and walks
/// (runs when far). Arriving there with the enemy out of sight it searches (sweeps its look) and forgets it after
/// <see cref="AiComponent.MemorySeconds"/>.</item>
/// <item><b>Fight.</b> In reach it stops and strikes on a rhythm through the move map (light, heavy or a side hook at
/// random; the kick comes by range), and when the enemy winds up a blow it raises its guard after its reaction time
/// (scaled by agility), holding it until the blow is over.</item>
/// <item><b>Beat down.</b> A target that goes down (ragdoll on the floor, knocked down, out cold) stays a target: the brain
/// stands over it and kicks it (any press at a body on the floor is a kick, see MoveMapSystem.PickMove) on
/// <see cref="AiComponent.BeatdownIntervalMin"/>..<see cref="AiComponent.BeatdownIntervalMax"/> until it gets up, dies, or
/// <see cref="AiComponent.BeatdownSeconds"/> pass. Several brains that see it all join in.</item>
/// <item><b>Infighting.</b> With <see cref="AiComponent.Infighting"/>, a character that strikes the brain (a hit or a blocked
/// blow) is a target for <see cref="AiComponent.GrudgeSeconds"/> whatever its team, and a character of its own team lying
/// on the floor in sight is a target too (it joins the beatdown).</item>
/// </list>
///
/// It writes the same intents the player's input does (movement intent and combat intent), so it fights with exactly the
/// player's rules. Runs at Main / -73: after input and target awareness, before movement (-70) and combat (-65).
/// </summary>
public sealed class AiSystem : EntitySystem
{
    [Dependency] private BepuPhysicsSystem _bepu = default!;
    [Dependency] private CombatActionSystem _combat = default!;
    [Dependency] private WeaponReachSystem _reach = default!;
    [Dependency] private WieldSystem _wield = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -73;

    /// <summary>Off: the brains stop deciding (the characters stand where they are). Tests and tools switch it off.</summary>
    public bool Active { get; set; } = true;

    public float EyeHeight = 1.6f;
    public float ChestHeight = 1.2f;
    /// <summary>Within this (m) others are felt, seen or not.</summary>
    public float FeltWithin = 1.5f;

    private readonly QueryDescription _brains = new QueryDescription().WithAll<AiComponent, CombatMovementComponent, TransformComponent>()
        .WithNone<Asswipe.Shared.Components.PossessedComponent>();
    private readonly QueryDescription _characters = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private readonly List<Entity> _list = new();
    private readonly List<(Entity E, Vector3D<double> Pos, int Team, bool Alive, bool Down)> _all = new();
    /// <summary>Characters lying on the floor this tick (so a hit that drops one is not counted as a beatdown blow).</summary>
    private readonly HashSet<Entity> _downNow = new();
    private readonly Random _random = new(1234);

    /// <summary>Last frame's view per brain (tests, debug): look direction and whether it saw its target.</summary>
    public readonly Dictionary<Entity, (Vector3 Look, bool SeesTarget)> LastView = new();

    /// <summary>Frames in which a brain stepped back to keep its distance (tests, debug).</summary>
    public int BackingOff { get; private set; }

    /// <summary>Blows (hits that reached the body) thrown by a brain at a character already lying on the floor (tests, debug).</summary>
    public readonly List<(Entity Attacker, Entity Target)> BeatdownHits = new();

    /// <summary>Grudges taken (victim, attacker) when one character struck another (tests, debug).</summary>
    public readonly List<(Entity Victim, Entity Attacker)> GrudgesTaken = new();

    /// <summary>A hit that reached the body: a grudge for the brain hit, and a beatdown blow if the target was down.</summary>
    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        if (ev.Attacker == Entity.Null || ev.Attacker == ev.Target) return;
        if (_downNow.Contains(ev.Target) && ev.Attacker.Has<AiComponent>()) BeatdownHits.Add((ev.Attacker, ev.Target));
        Provoke(ev.Target, ev.Attacker);
    }

    /// <summary>A blow that was blocked, ducked or parried still was a blow: a grudge all the same.</summary>
    [Event]
    public void OnHitDefended(ref HitDefendedEvent ev)
    {
        if (ev.Attacker == Entity.Null || ev.Attacker == ev.Target) return;
        Provoke(ev.Target, ev.Attacker);
    }

    /// <summary>
    /// <paramref name="attacker"/> struck <paramref name="victim"/>: a brain with infighting takes a grudge against it (a
    /// target whatever its team, for <see cref="AiComponent.GrudgeSeconds"/>), and every brain remembers where it was, so
    /// one struck from behind turns on whoever did it.
    /// </summary>
    public void Provoke(Entity victim, Entity attacker)
    {
        if (!SkeletonHierarchy.IsAlive(victim) || !SkeletonHierarchy.IsAlive(attacker) || !victim.Has<AiComponent>()
            || !attacker.Has<CombatMovementComponent>() || !attacker.Has<TransformComponent>()) return;
        ref var ai = ref victim.Get<AiComponent>();
        bool hostile = TeamOf(attacker) != ai.Team;
        if (!hostile && ai.Infighting)
        {
            ai.Grudges ??= new List<AiGrudge>();
            int at = ai.Grudges.FindIndex(g => g.Entity == attacker);
            var grudge = new AiGrudge { Entity = attacker, Left = ai.GrudgeSeconds };
            if (at >= 0) ai.Grudges[at] = grudge; else ai.Grudges.Add(grudge);
            GrudgesTaken.Add((victim, attacker));
            hostile = true;
        }
        if (!hostile) return;
        ai.Memory ??= new List<AiMemory>();
        if (ai.Memory.FindIndex(m => m.Entity == attacker) < 0)
            ai.Memory.Add(new AiMemory { Entity = attacker, Position = BodyPosition(attacker), Age = 0f, Visible = false });
    }

    private static int TeamOf(Entity e) => e.Has<AiComponent>() ? e.Get<AiComponent>().Team : 0;

    private static bool HasGrudge(in AiComponent ai, Entity other)
    {
        if (ai.Grudges == null) return false;
        foreach (var g in ai.Grudges) if (g.Entity == other) return true;
        return false;
    }

    private static Vector3D<double> BodyPosition(Entity e) => CombatActionSystem.BodyPosition(e, e.Get<TransformComponent>());

    /// <summary>Lying on the floor: the ragdoll down (knocked down, out cold) and not dead.</summary>
    private static bool OnFloor(Entity e) =>
        !IsDown(e) && (TargetAwarenessSystem.IsDown(e) || (e.Has<HitReactionComponent>() && e.Get<HitReactionComponent>().KnockedDown));

    /// <summary>Reeling: stumbling, woozy or getting up, so not able to fight back right now.</summary>
    private static bool Reeling(Entity e)
    {
        if (e.Has<HitReactionComponent>() && e.Get<HitReactionComponent>() is { } hr && (hr.Stumbling || hr.Dying)) return true;
        if (e.Has<CombatMovementComponent>() && e.Get<CombatMovementComponent>() is { } m && (m.GettingUp || m.Woozy > 0.25f)) return true;
        return e.Has<CombatActionComponent>() && e.Get<CombatActionComponent>().State == CombatActionState.Staggered;
    }

    public override void Update(float deltaTime)
    {
        if (!Active) return;
        float dt = Math.Clamp(deltaTime, 0f, 0.05f);
        _all.Clear();
        _downNow.Clear();
        Core.World.Query(in _characters, (Entity e, ref TransformComponent t) =>
        {
            bool down = OnFloor(e);
            if (down) _downNow.Add(e);
            _all.Add((e, CombatActionSystem.BodyPosition(e, t), e.Has<AiComponent>() ? e.Get<AiComponent>().Team : 0, !IsDown(e), down));
        });
        _list.Clear();
        Core.World.Query(in _brains, (Entity e) => _list.Add(e));
        foreach (var e in _list) if (SkeletonHierarchy.IsAlive(e)) Think(e, dt);
    }

    private void Think(Entity e, float dt)
    {
        ref var ai = ref e.Get<AiComponent>();
        ref var move = ref e.Get<CombatMovementComponent>();
        var t = e.Get<TransformComponent>();
        Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
        Vector3 facing = CombatMovementSystem.Forward(up, move.Yaw);
        ai.Memory ??= new List<AiMemory>();

        move.Intent.Move = Vector2.Zero;
        move.Intent.Run = false;
        bool hasAction = e.Has<CombatActionComponent>();
        if (Disabled(e))
        {
            if (hasAction) e.Get<CombatActionComponent>().Intent.Block = false;
            return;
        }
        if (ai.DrawOnly)
        {
            ai.DrawWeapons = true;
            if (hasAction) DrawWeapon(e, ref ai);
            return;
        }

        // ---------------------------------------------------------------- look and see
        float phase0 = ai.ScanPhase;
        ai.ScanPhase += dt * ai.ScanRate * MathF.Tau;
        bool sweptRound = MathF.Floor(ai.ScanPhase / MathF.Tau) > MathF.Floor(phase0 / MathF.Tau);
        float sweep = ai.State is AiState.Scan or AiState.Search ? MathF.Sin(ai.ScanPhase) * ai.ScanSweep * MathF.PI / 180f : 0f;
        ai.Look = CombatMovementSystem.Forward(up, move.Yaw + sweep);
        See(e, ref ai, t.Position, up);

        if (ai.Grudges != null)
            for (int i = ai.Grudges.Count - 1; i >= 0; i--)
            {
                var g = ai.Grudges[i];
                g.Left -= dt;
                if (g.Left <= 0f || !SkeletonHierarchy.IsAlive(g.Entity) || IsDown(g.Entity)) ai.Grudges.RemoveAt(i); else ai.Grudges[i] = g;
            }

        for (int i = ai.Memory.Count - 1; i >= 0; i--)
        {
            var m = ai.Memory[i];
            if (!m.Visible) m.Age += dt;
            // Beating a body on the floor: after BeatdownSeconds of it, leave it be until it is up again.
            if (m.Visible && m.Down && m.Entity == ai.Target) { m.DownFor += dt; if (m.DownFor > ai.BeatdownSeconds) m.Spared = true; }
            // One of its own side it went for while it lay on the floor is let be once it is up (unless it holds a grudge).
            bool friend = !m.Down && SkeletonHierarchy.IsAlive(m.Entity) && TeamOf(m.Entity) == ai.Team && !HasGrudge(ai, m.Entity);
            bool gone = !SkeletonHierarchy.IsAlive(m.Entity) || IsDown(m.Entity) || m.Age > ai.MemorySeconds || friend;
            if (gone) ai.Memory.RemoveAt(i); else ai.Memory[i] = m;
        }

        // The nearest remembered enemy (seen ones first; one on its feet before one on the floor, unless the floored one is
        // much closer; the current target a little before others, so a beatdown is seen through).
        int pick = -1;
        double best = double.MaxValue;
        for (int i = 0; i < ai.Memory.Count; i++)
        {
            var m = ai.Memory[i];
            if (m.Spared && m.Down) continue;
            double d = (m.Position - t.Position).Length + (m.Visible ? 0 : 5) + (m.Down ? 1.5 : 0) - (m.Entity == ai.Target ? 1.0 : 0);
            if (d < best) { best = d; pick = i; }
        }
        if (pick < 0)
        {
            ai.Target = Entity.Null;
            ai.State = AiState.Scan;
            // Nothing in mind: the body stays put and only the look sweeps (the head turns, the torso half as far; see
            // LookAnimationSystem). It used to turn the whole body with the scan, which read as the fighter spinning round.
            /* move.Yaw = LaneMath.WrapAngle(move.Yaw + dt * ai.ScanRate * 1.6f); */
            // After a whole sweep with nothing found, the body turns once to face a new way (135 degrees), then looks again.
            if (sweptRound) ai.ScanTurn += 135f * MathF.PI / 180f;
            if (ai.ScanTurn > 0f)
            {
                float step = MathF.Min(ai.ScanTurn, ai.TurnRate * 0.4f * MathF.PI / 180f * dt);
                move.Yaw = LaneMath.WrapAngle(move.Yaw + step);
                ai.ScanTurn -= step;
            }
            SetBlock(e, false);
            LastView[e] = (ai.Look, false);
            if (hasAction) SeekWeapon(e, ref ai, ref move, t, up, dt);
            return;
        }

        var mem = ai.Memory[pick];
        ai.Target = mem.Entity;
        ai.ScanTurn = 0f;
        LastView[e] = (ai.Look, mem.Visible);
        // Seen now: go for where it is (the body itself when it lies on the floor); else for where it was last seen.
        Vector3D<double> goal = mem.Position;
        bool beatdown = mem.Visible && mem.Down;
        bool reeling = mem.Visible && !mem.Down && Reeling(mem.Entity);
        // How close it comes: over a body on the floor its beatdown range; to one on its feet its weapon's range (arm plus
        // weapon) give or take its spacing tolerance.
        float range = _reach.WeaponRange(e);
        bool spacing = ai.SpacingTolerance >= 0f;
        float reach = beatdown ? ai.BeatdownRange : spacing ? range + ai.SpacingTolerance : ai.AttackRange;
        Vector3 to = (goal - t.Position).ToFloat();
        to -= up * Vector3.Dot(to, up);
        float dist = to.Length();
        Vector3 dir = dist > 1e-3f ? to / dist : facing;
        // The eyes go to it first; the body turns after (the head leads, the torso follows halfway).
        if (ai.State != AiState.Search || mem.Visible) ai.Look = dir;

        // Turn toward it.
        float want = CombatMovementSystem.YawOf(up, dir);
        float turn = LaneMath.WrapAngle(want - move.Yaw);
        float maxTurn = ai.TurnRate * MathF.PI / 180f * dt;
        move.Yaw = LaneMath.WrapAngle(move.Yaw + Math.Clamp(turn, -maxTurn, maxTurn));

        if (!mem.Visible && dist < 0.8f)
        {
            // Got to where it was and it isn't here: look around until it turns up or is forgotten.
            ai.State = AiState.Search;
            ai.SearchTime += dt;
            SetBlock(e, false);
            return;
        }
        ai.SearchTime = 0f;

        if (!mem.Visible || dist > reach)
        {
            ai.State = AiState.Chase;
            // Walk toward it, in the body's frame (the movement reads the intent relative to the facing).
            Vector3 fwd = CombatMovementSystem.Forward(up, move.Yaw);
            Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up));
            float speed = MathF.Cos(MathF.Min(MathF.Abs(turn), MathF.PI * 0.5f)); // turn first, then go
            // Easing off as it comes to its distance, so it settles there instead of overshooting into the target.
            float ease = mem.Visible ? Math.Clamp((dist - reach) / 0.4f, 0.5f, 1f) : 1f;
            move.Intent.Move = new Vector2(Vector3.Dot(dir, right), Vector3.Dot(dir, fwd)) * MathF.Max(0.2f, speed) * ease;
            // Aggressive brains rush a target on the floor or reeling, before it can get its feet (or guard) back.
            move.Intent.Run = dist > ai.RunDistance || ((beatdown || reeling) && dist > reach + 0.6f && ai.Aggression >= 0.5f);
        }
        else
        {
            ai.State = AiState.Fight;
            // Too close: step back to the kept distance (it doesn't stand in the target's face, or on a body on the floor).
            float keep = beatdown ? ai.BeatdownKeepDistance : spacing ? range - ai.SpacingTolerance : 0f;
            if (keep > 0f && dist < keep)
            {
                Vector3 fwd = CombatMovementSystem.Forward(up, move.Yaw);
                Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up));
                float back = Math.Clamp((keep - dist) / 0.2f, 0.4f, 1f);
                move.Intent.Move = new Vector2(Vector3.Dot(-dir, right), Vector3.Dot(-dir, fwd)) * back;
                BackingOff = BackingOff + 1;
            }
        }

        if (!hasAction) return;
        if (!beatdown) DrawWeapon(e, ref ai);
        if (beatdown) { BeatDown(e, ref ai, dist, dt); return; }
        Fight(e, ref ai, mem.Entity, dist, mem.Visible, reeling, dt);
    }

    // =========================================================================================================
    // Fighting
    // =========================================================================================================

    /// <summary>
    /// The target lies on the floor: no guard against it, and a press every beatdown interval once over it. Any press at
    /// a body on the floor within reach is a kick brought down onto it (MoveMapSystem.PickMove, AttackAnimationSystem's
    /// LowerOntoDown).
    /// </summary>
    private void BeatDown(Entity e, ref AiComponent ai, float dist, float dt)
    {
        ref var a = ref e.Get<CombatActionComponent>();
        ai.GuardHold = 0f; ai.ReactTimer = -1f;
        SetBlock(e, false);
        ai.AttackTimer -= dt;
        if (ai.State != AiState.Fight || ai.AttackTimer > 0f || a.BlockedLockout > 0f || a.State is CombatActionState.Staggered) return;
        a.Intent.Attack = true;
        a.Intent.Direction = MoveDirection.Neutral;
        ai.AttackTimer = Interval(ai, ai.BeatdownIntervalMin, ai.BeatdownIntervalMax);
    }

    /// <summary>
    /// Going for a target on its feet with empty hands (nothing drawn, or the drawn weapon thrown away): draws the best weapon
    /// it carries, the way the player does with a number key (the hand reaches for the holster).
    /// Melee weapons first (blades, then blunt), then bows and guns; throwables and shields are not drawn. A beatdown keeps
    /// the fists (the kick), and nothing is drawn mid-swing.
    /// </summary>
    private void DrawWeapon(Entity e, ref AiComponent ai)
    {
        if (!ai.DrawWeapons || !e.Has<NaturalWeaponsComponent>()) return;
        ref var a = ref e.Get<CombatActionComponent>();
        if (a.State is not (CombatActionState.Idle or CombatActionState.Recovery)) return;
        if (e.Has<StartingWeaponComponent>()) return;
        if (_wield.IsArmed(e)) return; // already armed
        string? best = null;
        int bestRank = int.MaxValue;
        foreach (var (id, _, ammo) in _wield.CarriedWeapons(e))
        {
            if (Proto.TryIndex<CombatWeaponPrototype>(id) is not { } w) continue;
            int rank = w.Kind switch
            {
                WeaponKind.Blade => 0,
                WeaponKind.Blunt => 1,
                WeaponKind.Bow when ammo > 0 => 2,
                WeaponKind.Firearm when ammo > 0 => 3,
                _ => int.MaxValue,
            };
            if (rank < bestRank) { bestRank = rank; best = id; }
        }
        if (best != null) _wield.RequestDraw(e, best);
    }

    /// <summary>
    /// Wants a weapon (bare-handed, nothing carried): looks over a weapon lying on the floor in view, and if it is within
    /// reach takes it, else turns and walks closer to it.
    /// </summary>
    private void SeekWeapon(Entity e, ref AiComponent ai, ref CombatMovementComponent move, in TransformComponent t, Vector3 up, float dt)
    {
        if (!ai.DrawWeapons || !e.Has<NaturalWeaponsComponent>() || _wield.IsArmed(e) || _wield.CarriedWeapons(e).Count > 0) return;
        if (Hands.HandReachSystem.Busy(e)) return;
        if (!_wield.NearestFloorWeapon(e, ai.ViewDistance * Eyes(e).Best, out var item, out _)) return;
        if (_wield.TryPickUp(e, item)) return;
        Vector3 to = (item.Get<TransformComponent>().Position - t.Position).ToFloat();
        to -= up * Vector3.Dot(to, up);
        float dist = to.Length();
        if (dist < 1e-3f) return;
        Vector3 dir = to / dist;
        float turn = LaneMath.WrapAngle(CombatMovementSystem.YawOf(up, dir) - move.Yaw);
        move.Yaw = LaneMath.WrapAngle(move.Yaw + Math.Clamp(turn, -ai.TurnRate * MathF.PI / 180f * dt, ai.TurnRate * MathF.PI / 180f * dt));
        Vector3 fwd = CombatMovementSystem.Forward(up, move.Yaw);
        Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up));
        move.Intent.Move = new Vector2(Vector3.Dot(dir, right), Vector3.Dot(dir, fwd)) * MathF.Cos(MathF.Min(MathF.Abs(turn), MathF.PI * 0.5f));
    }

    /// <summary>A gap between blows in [min, max], shortened by up to half by the brain's aggression.</summary>
    private float Interval(in AiComponent ai, float min, float max) =>
        (min + (max - min) * _random.NextSingle()) * (1f - 0.5f * Math.Clamp(ai.Aggression, 0f, 1f));

    private void Fight(Entity e, ref AiComponent ai, Entity enemy, float dist, bool visible, bool reeling, float dt)
    {
        ref var a = ref e.Get<CombatActionComponent>();
        float agility = AttributesComponent.AgilityOf(e) * MathF.Max(0.05f, NerveComponent.LimbSpeedScaleOf(e));

        // Guard: the enemy winding up (or throwing) a blow within reach is the cue; after the reaction time the guard goes up.
        bool threat = visible && dist < 2.6f && enemy.Has<CombatActionComponent>()
            && enemy.Get<CombatActionComponent>().State is CombatActionState.Windup or CombatActionState.Active;
        if (threat && ai.ReactTimer < 0f && ai.GuardHold <= 0f)
            ai.ReactTimer = _random.NextSingle() < ai.GuardChance ? ai.ReactionTime / agility : float.MaxValue;
        if (ai.ReactTimer >= 0f)
        {
            ai.ReactTimer -= dt;
            if (ai.ReactTimer <= 0f && ai.ReactTimer > -1f) { ai.GuardHold = 0.25f; ai.ReactTimer = -1f; }
            if (!threat) ai.ReactTimer = -1f;
        }
        if (threat && ai.GuardHold > 0f) ai.GuardHold = MathF.Max(ai.GuardHold, 0.15f);
        ai.GuardHold = MathF.Max(0f, ai.GuardHold - dt);
        // With the automatic defence on, the body defends itself (intercept, check, slip, lean): the brain's own guard
        // timing stays out of its way.
        bool guard = ai.GuardHold > 0f && !a.AutoDefend;
        SetBlock(e, guard);
        if (guard) return;

        // Well inside its kept distance (a blow carried it in): it steps back out before it strikes again.
        if (ai.SpacingTolerance >= 0f && dist < _reach.WeaponRange(e) - ai.SpacingTolerance - 0.1f) { ai.AttackTimer -= dt; return; }

        // Strike on a rhythm when in reach (the move map picks the kick by range on its own). A reeling target is pressed:
        // an aggressive brain hits it again almost at once.
        ai.AttackTimer -= dt;
        if (reeling && ai.Aggression > 0f) ai.AttackTimer = MathF.Min(ai.AttackTimer, 0.3f * (1f - ai.Aggression));
        if (ai.State != AiState.Fight && !(dist < 2.2f && visible)) return;
        // Just parried a blow (the attacker is still off line): sometimes answer with a riposte, at the arm (attack) or the head (heavy).
        if (a.CounterWindow > 0f && a.CounterFrom != Entity.Null && a.State is CombatActionState.Idle or CombatActionState.Recovery
            && _random.NextSingle() < dt * 4f)
        {
            a.Intent.Attack = true;
            a.Intent.Direction = MoveDirection.Neutral;
            return;
        }
        if (ai.AttackTimer > 0f || a.BlockedLockout > 0f || a.State is CombatActionState.Staggered) return;
        // Attack throws a strike straight out; heavy loads a windup from the guard first (a heavy blow), sideways the hook.
        float roll = _random.NextSingle();
        if (roll < 0.55f) { a.Intent.Attack = true; a.Intent.Direction = MoveDirection.Neutral; }
        else if (roll < 0.8f) { a.Intent.Attack = true; a.Intent.Direction = _random.Next(2) == 0 ? MoveDirection.Left : MoveDirection.Right; }
        else { a.Intent.Attack = true; a.Intent.Direction = MoveDirection.Neutral; }
        ai.AttackTimer = Interval(ai, ai.AttackIntervalMin, ai.AttackIntervalMax);
    }

    private static void SetBlock(Entity e, bool on)
    {
        if (e.Has<CombatActionComponent>()) e.Get<CombatActionComponent>().Intent.Block = on;
    }

    // =========================================================================================================
    // Seeing
    // =========================================================================================================

    private void See(Entity e, ref AiComponent ai, Vector3D<double> me, Vector3 up)
    {
        var eyes = Eyes(e);
        float sees = ai.ViewDistance * eyes.Best, angle = ai.ViewAngle * MathF.PI / 180f;
        float cosLeft = MathF.Cos(angle * SideView(eyes.Left, eyes.Best)), cosRight = MathF.Cos(angle * SideView(eyes.Right, eyes.Best));
        Vector3 right = Vector3.Cross(ai.Look, up);
        for (int i = 0; i < ai.Memory!.Count; i++) { var m = ai.Memory[i]; m.Visible = false; ai.Memory[i] = m; }
        foreach (var other in _all)
        {
            if (other.E == e || !other.Alive) continue;
            // Another team's, one it holds a grudge against, or (infighting) anyone lying on the floor.
            bool hostile = other.Team != ai.Team || HasGrudge(ai, other.E) || (ai.Infighting && ai.Beatdown && other.Down);
            if (!hostile || (other.Down && !ai.Beatdown)) continue;
            Vector3 to = (other.Pos - me).ToFloat();
            Vector3 flat = to - up * Vector3.Dot(to, up);
            float d = flat.Length();
            bool felt = d <= FeltWithin;
            if (d > ai.ViewDistance || d > sees && !felt || d < 1e-3f) continue;
            // Right next to it, it is felt whatever the look; further out it must be in the cone.
            if (!felt && Vector3.Dot(flat / d, ai.Look) < (Vector3.Dot(flat, right) > 0f ? cosRight : cosLeft)) continue;
            // The body on the floor is seen at its pelvis (BodyPosition is the ragdoll's root then), standing at its chest.
            if (!LineOfSight(me + (up * EyeHeight).ToDouble(), other.Pos + (up * (other.Down ? 0.25f : ChestHeight)).ToDouble())) continue;
            int at = ai.Memory.FindIndex(m => m.Entity == other.E);
            var entry = new AiMemory { Entity = other.E, Position = other.Pos, Age = 0f, Visible = true, Down = other.Down };
            // Down time and sparing carry over while it stays down; back up, it starts over.
            if (at >= 0 && other.Down) { entry.DownFor = ai.Memory[at].DownFor; entry.Spared = ai.Memory[at].Spared; }
            if (at >= 0) ai.Memory[at] = entry; else ai.Memory.Add(entry);
        }
    }

    private SenseRulesPrototype SenseRules => Proto.TryIndex<SenseRulesPrototype>(SenseRulesPrototype.DefaultId) ?? new SenseRulesPrototype();
    private Senses Eyes(Entity e) => BodySenses.Of(e, OrganKind.Eye, SenseRules.FullAt);

    /// <summary>The share of the view to one side that is left, by how well that eye does against the better one.</summary>
    private float SideView(float eye, float best) => best <= 0f ? 1f : float.Lerp(SenseRules.LostSideView, 1f, eye / best);

    private bool LineOfSight(Vector3D<double> from, Vector3D<double> to)
    {
        Vector3 d = (to - from).ToFloat();
        float len = d.Length();
        if (len < 1e-3f) return true;
        return !_bepu.RaycastWorld(from, d / len, len - 0.1f, out _);
    }

    private static bool IsDown(Entity e) =>
        e.Has<DeadComponent>() || (e.Has<HitReactionComponent>() && (e.Get<HitReactionComponent>().Dead || e.Get<HitReactionComponent>().Dying));

    private static bool Disabled(Entity e)
    {
        if (IsDown(e)) return true;
        if (e.Has<RagdollComponent>() && e.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp) return true;
        if (e.Has<HitReactionComponent>() && e.Get<HitReactionComponent>().KnockedDown) return true;
        return false;
    }
}
