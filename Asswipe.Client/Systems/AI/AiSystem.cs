using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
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
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private BladeGeometrySystem _blades = default!;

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

    private readonly List<Entity> _deadViewKeys = new();

    /// <summary>A hit that reached the body: a grudge for the brain hit, and a beatdown blow if the target was down.</summary>
    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        if (ev.Attacker == Entity.Null || ev.Attacker == ev.Target) return;
        if (_downNow.Contains(ev.Target) && ev.Attacker.Has<AiComponent>())
        {
            if (BeatdownHits.Count >= 2048) BeatdownHits.RemoveRange(0, 1024);
            BeatdownHits.Add((ev.Attacker, ev.Target));
        }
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
            if (GrudgesTaken.Count >= 2048) GrudgesTaken.RemoveRange(0, 1024);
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

    private int _aiFrame;
    private int _losRaysThisFrame;
    private const int MaxLosRaysPerFrame = 96;
    private SenseRulesPrototype _cachedSenseRules = new();

    private const double AiCellSize = 10.0;
    private readonly Dictionary<(long, long, long), List<int>> _aiGrid = new();
    private readonly List<List<int>> _aiUsedBuckets = new();
    private readonly Stack<List<int>> _aiBucketPool = new();

    private static (long, long, long) AiCell(in Vector3D<double> p) =>
        ((long)Math.Floor(p.X / AiCellSize), (long)Math.Floor(p.Y / AiCellSize), (long)Math.Floor(p.Z / AiCellSize));

    public override void Update(float deltaTime)
    {
        if (!Active) return;
        _aiFrame++;
        _losRaysThisFrame = 0;
        _cachedSenseRules = Proto.TryIndex<SenseRulesPrototype>(SenseRulesPrototype.DefaultId) ?? _cachedSenseRules;
        float dt = Math.Clamp(deltaTime, 0f, 0.05f);
        // Rebuild the 10 m spatial vision grid every 3rd frame in large crowds (characters move < 0.25 m in 50 ms).
        if (_all.Count <= 40 || (_aiFrame % 3) == 1)
        {
            _all.Clear();
            _downNow.Clear();
            for (int i = 0; i < _aiUsedBuckets.Count; i++) { _aiUsedBuckets[i].Clear(); _aiBucketPool.Push(_aiUsedBuckets[i]); }
            _aiUsedBuckets.Clear();
            _aiGrid.Clear();
            Core.World.Query(in _characters, (Entity e, ref TransformComponent t) =>
            {
                bool down = OnFloor(e);
                if (down) _downNow.Add(e);
                var pos = CombatActionSystem.BodyPosition(e, t);
                bool alive = !IsDown(e);
                int idx = _all.Count;
                _all.Add((e, pos, e.Has<AiComponent>() ? e.Get<AiComponent>().Team : 0, alive, down));
                if (alive)
                {
                    var cell = AiCell(pos);
                    if (!_aiGrid.TryGetValue(cell, out var bucket))
                    {
                        bucket = _aiBucketPool.Count > 0 ? _aiBucketPool.Pop() : new List<int>(8);
                        _aiGrid[cell] = bucket;
                        _aiUsedBuckets.Add(bucket);
                    }
                    bucket.Add(idx);
                }
            });
        }
        _list.Clear();
        Core.World.Query(in _brains, (Entity e) => _list.Add(e));
        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        bool crowd = _list.Count > 40 && eye != default;
        uint frame = Timing.CurFrame;
        int count = _list.Count;
        int start = count > 1 ? (int)((frame * 17u) % (uint)count) : 0;
        _wield.BeginFloorWeaponBatch();
        try
        {
            for (int i = 0; i < count; i++)
            {
                var e = _list[(start + i) % count];
                if (!SkeletonHierarchy.IsAlive(e)) continue;
                if (crowd)
                {
                    double d2 = (e.Get<TransformComponent>().Position - eye).LengthSquared;
                    double nearSq = count > 80 ? 6.0 * 6.0 : 10.0 * 10.0;
                    if (d2 > nearSq)
                    {
                        uint stride = count > 80
                            ? (d2 > 22.0 * 22.0 ? 6u : (d2 > 12.0 * 12.0 ? 4u : 2u))
                            : (d2 > 40.0 * 40.0 ? 6u : (d2 > 22.0 * 22.0 ? 4u : 2u));
                        if ((((uint)e.Id + frame) % stride) != 0u) continue;
                        Think(e, MathF.Min(0.1f, dt * stride));
                        continue;
                    }
                }
                Think(e, dt);
            }
        }
        finally
        {
            _wield.EndFloorWeaponBatch();
        }
        if ((_aiFrame & 127) == 0 && LastView.Count > 0)
        {
            _deadViewKeys.Clear();
            foreach (var k in LastView.Keys)
                if (!SkeletonHierarchy.IsAlive(k)) _deadViewKeys.Add(k);
            for (int i = 0; i < _deadViewKeys.Count; i++) LastView.Remove(_deadViewKeys[i]);
        }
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
            SetAiming(e, false);
            return;
        }
        if (ai.DrawOnly)
        {
            ai.DrawWeapons = true;
            if (hasAction) DrawWeapon(e, ref ai, 10f);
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
            SetAiming(e, false);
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

        var currentWeapon = hasAction ? _weaponry.CurrentWeapon(e) : null;
        bool wieldingFirearm = currentWeapon?.Kind == WeaponKind.Firearm;
        bool carriesFirearm = wieldingFirearm || (hasAction && ai.DrawWeapons && HasCarriedFirearm(e));
        bool firearmMode = !beatdown && carriesFirearm;

        // How close it comes: firearms hold tactical shooting range (12-34 m) instead of rushing into 1.6 m melee!
        float range = firearmMode ? Math.Clamp(ai.ViewDistance * 0.68f, 14f, 34f) : _reach.WeaponRange(e);
        bool spacing = ai.SpacingTolerance >= 0f;
        float reach = beatdown ? ai.BeatdownRange : (firearmMode ? range : (spacing ? range + ai.SpacingTolerance : ai.AttackRange));
        Vector3 to = (goal - t.Position).ToFloat();
        to -= up * Vector3.Dot(to, up);
        float dist = to.Length();
        Vector3 dir = dist > 1e-3f ? to / dist : facing;

        // S.T.A.L.K.E.R. squad tactical steering: flankers and suppressing/regrouping members steer toward the
        // squad leader's OrderPoint while keeping eyes/aim on the enemy!
        Vector3 moveGoalDir = dir;
        float moveGoalDist = dist;
        if (e.Has<SquadMemberComponent>() && !beatdown)
        {
            var sm = e.Get<SquadMemberComponent>();
            if (sm.Order is SquadOrder.FlankLeft or SquadOrder.FlankRight or SquadOrder.TakeCover or SquadOrder.Suppress or SquadOrder.Advance && sm.OrderTimer > 0f)
            {
                Vector3 toOrder = (sm.OrderPoint - t.Position).ToFloat();
                toOrder -= up * Vector3.Dot(toOrder, up);
                float od = toOrder.Length();
                if (od > 1.5f)
                {
                    moveGoalDir = toOrder / od;
                    moveGoalDist = od;
                }
            }
        }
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
            SetAiming(e, false);
            return;
        }
        ai.SearchTime = 0f;

        if (!mem.Visible || dist > reach || (!firearmMode && moveGoalDist > 2.2f))
        {
            ai.State = AiState.Chase;
            // Walk toward it, in the body's frame (the movement reads the intent relative to the facing).
            Vector3 fwd = CombatMovementSystem.Forward(up, move.Yaw);
            Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up));
            float speed = MathF.Cos(MathF.Min(MathF.Abs(turn), MathF.PI * 0.5f)); // turn first, then go
            // Easing off as it comes to its distance, so it settles there instead of overshooting into the target.
            float ease = mem.Visible ? Math.Clamp((moveGoalDist - reach) / 0.4f, 0.5f, 1f) : 1f;
            move.Intent.Move = new Vector2(Vector3.Dot(moveGoalDir, right), Vector3.Dot(moveGoalDir, fwd)) * MathF.Max(0.25f, speed) * ease;
            // Aggressive brains rush a target on the floor or reeling, before it can get its feet (or guard) back.
            move.Intent.Run = moveGoalDist > ai.RunDistance || ((beatdown || reeling) && dist > reach + 0.6f && ai.Aggression >= 0.5f);
        }
        else
        {
            ai.State = AiState.Fight;
            // Too close: step back to the kept distance (firearm soldiers hold ~8.5 m tactical stand-off).
            float keep = beatdown ? ai.BeatdownKeepDistance : (firearmMode ? 8.5f : (spacing ? range - ai.SpacingTolerance : 0f));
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
        if (!beatdown) DrawWeapon(e, ref ai, dist);
        if (beatdown) { SetAiming(e, false); BeatDown(e, ref ai, dist, dt); return; }
        if (wieldingFirearm && currentWeapon != null)
        {
            FightFirearm(e, ref ai, mem, currentWeapon, dist, up, CombatMovementSystem.Forward(up, move.Yaw), dt);
            return;
        }
        SetAiming(e, false);
        Fight(e, ref ai, ref move, mem.Entity, dist, range, mem.Visible, reeling, up, dt);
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

    private bool HasCarriedFirearm(Entity e)
    {
        if (!e.Has<NaturalWeaponsComponent>()) return false;
        var l = new WeaponView(e);
        for (int i = 0; i < l.Count; i++)
        {
            if (l.ThrownAt(i)) continue;
            var id = l.IdAt(i);
            if (id != null && Proto.TryIndex<CombatWeaponPrototype>(id) is { Kind: WeaponKind.Firearm }) return true;
        }
        return false;
    }

    private static void SetAiming(Entity e, bool aiming, float dt = 0.05f)
    {
        if (!e.Has<Asswipe.Shared.Components.Player.AimComponent>()) return;
        ref var aim = ref e.Get<Asswipe.Shared.Components.Player.AimComponent>();
        aim.Aiming = aiming;
        if (!aiming)
        {
            aim.HasGunTarget = false;
            aim.Zoom = MathF.Max(0f, aim.Zoom - dt * 5f);
        }
    }

    /// <summary>
    /// Evaluates whether an AI's physical rear-to-front sight vector (<paramref name="sightDir"/>) is lined up
    /// closely enough with the direction to a target vital point (<paramref name="toVital"/>) to pull the trigger.
    /// </summary>
    public static bool SightSolutionReady(
        Vector3 sightDir,
        Vector3 toVital,
        float zoom,
        float distance,
        float fireInterval,
        bool injured,
        out float angleRad,
        out float allowedRad)
    {
        angleRad = MathF.PI;
        allowedRad = 0f;
        if (sightDir.LengthSquared() < 1e-6f || toVital.LengthSquared() < 1e-6f) return false;
        float dot = Math.Clamp(Vector3.Dot(Vector3.Normalize(sightDir), Vector3.Normalize(toVital)), -1f, 1f);
        angleRad = MathF.Acos(dot);

        // Tighter angular tolerance at longer distances (vital chest half-width ~0.26 m), slightly looser for rapid MGs/injured shooters.
        float geomTol = Math.Clamp(MathF.Atan2(0.26f, MathF.Max(2.5f, distance)), 0.022f, 0.115f);
        float rapidMult = fireInterval <= 0.12f ? 1.35f : 1.0f;
        float hurtMult = injured ? 1.25f : 1.0f;
        allowedRad = geomTol * rapidMult * hurtMult;
        return zoom >= 0.65f && angleRad <= allowedRad;
    }

    /// <summary>Resolves the actual world position of a vital bone (chest/heart/spine/head) on the target character.</summary>
    private static Vector3D<double> ResolveVitalPoint(Entity target, Vector3D<double> fallbackPos, Vector3 up, bool down)
    {
        if (SkeletonHierarchy.IsAlive(target))
        {
            var bones = SkeletonHierarchy.BoneMap(target);
            string primary = down ? "spine" : "chest";
            if (bones.TryGetValue(primary, out var bone) && SkeletonHierarchy.IsAlive(bone))
                return SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation() + (up * (down ? 0.03f : 0.09f)).ToDouble();
            if (bones.TryGetValue("spine", out var spine) && SkeletonHierarchy.IsAlive(spine))
                return SkeletonHierarchy.ComputeWorldMatrix(spine).GetTranslation() + (up * 0.12f).ToDouble();
            if (bones.TryGetValue("head", out var head) && SkeletonHierarchy.IsAlive(head))
                return SkeletonHierarchy.ComputeWorldMatrix(head).GetTranslation();
        }
        return fallbackPos + (up * (down ? 0.35f : 1.26f)).ToDouble();
    }

    /// <summary>
    /// Going for a target on its feet with empty hands (nothing drawn, or the drawn weapon thrown away): draws the best weapon
    /// it carries, the way the player does with a number key (the hand reaches for the holster).
    /// Beyond melee range (> 3.5 m), prefers firearms and bows so soldiers unholster rifles first; in close melee prefers blades/blunt.
    /// </summary>
    private void DrawWeapon(Entity e, ref AiComponent ai, float enemyDist)
    {
        if (!ai.DrawWeapons || !e.Has<NaturalWeaponsComponent>()) return;
        ref var a = ref e.Get<CombatActionComponent>();
        if (a.State is not (CombatActionState.Idle or CombatActionState.Recovery)) return;
        if (e.Has<StartingWeaponComponent>()) return;
        if (_wield.IsArmed(e)) return; // already armed
        bool preferRanged = enemyDist > 3.5f;
        string? best = null;
        int bestRank = int.MaxValue;
        foreach (var (id, _, ammo) in _wield.CarriedWeapons(e))
        {
            if (Proto.TryIndex<CombatWeaponPrototype>(id) is not { } w) continue;
            int rank = w.Kind switch
            {
                WeaponKind.Firearm => preferRanged ? 0 : 3,
                WeaponKind.Bow when ammo > 0 => preferRanged ? 1 : 2,
                WeaponKind.Blade => preferRanged ? 2 : 0,
                WeaponKind.Blunt => preferRanged ? 3 : 1,
                _ => int.MaxValue,
            };
            if (rank < bestRank) { bestRank = rank; best = id; }
        }
        if (best != null) _wield.RequestDraw(e, best);
    }

    /// <summary>
    /// Operates a drawn firearm: physically raises the rifle to ADS, lines up the rear-to-front sight vector
    /// with a vital bone on the target, and fires along the real barrel once the sight solution is "close enough".
    /// </summary>
    private void FightFirearm(Entity e, ref AiComponent ai, in AiMemory mem, CombatWeaponPrototype gun, float dist, Vector3 up, Vector3 facing, float dt)
    {
        ref var a = ref e.Get<CombatActionComponent>();
        SetBlock(e, false);
        var weapons = new WeaponView(e);
        int ammo = weapons.Current >= 0 ? weapons.AmmoAt(weapons.Current) : 0;

        if (!mem.Visible || dist > ai.ViewDistance)
        {
            SetAiming(e, false, dt);
            if (ammo <= 0 && a.State == CombatActionState.Idle) a.Intent.Reload = true;
            return;
        }

        if (!e.Has<Asswipe.Shared.Components.Player.AimComponent>())
            AddComponent(e, new Asswipe.Shared.Components.Player.AimComponent());

        ref var aim = ref e.Get<Asswipe.Shared.Components.Player.AimComponent>();
        var myPos = e.Get<TransformComponent>().Position;
        Vector3D<double> eyeOrigin = myPos + (up * 1.56f).ToDouble();
        if (e.Has<AimSocketsComponent>() && FirearmViewSystem.TrySocket(e, PoseAuthoring.GetRigFrame(e), e.Get<AimSocketsComponent>().Eye, out var sockEye))
            eyeOrigin = sockEye;

        var vitalPos = ResolveVitalPoint(mem.Entity, mem.Position, up, mem.Down);
        Vector3 rawDir = (vitalPos - eyeOrigin).ToFloat();
        float len = rawDir.Length();
        Vector3 aimDir = len > 1e-3f ? rawDir / len : facing;

        // Smooth ADS raise speed scaled by weapon weight and arm strength
        var def = Proto.TryIndex<WeaponDefinitionPrototype>(gun.ID);
        var massInfo = Asswipe.Shared.Weapons.FirearmRecoilModel.ResolveMass(def, gun);
        float adsRate = Asswipe.Shared.Weapons.FirearmRecoilModel.ComputeAdsSpeed(massInfo.MassKg, true, AttributesComponent.StrengthOf(e));

        aim.Initialized = true;
        aim.Aiming = true;
        aim.Zoom = MathF.Min(1f, aim.Zoom + dt * adsRate);
        aim.Origin = eyeOrigin;
        aim.Direction = aimDir;
        aim.Target = vitalPos;
        aim.Yaw = CombatMovementSystem.YawOf(up, aimDir);
        aim.Pitch = MathF.Asin(Math.Clamp(Vector3.Dot(aimDir, up), -0.95f, 0.95f));
        aim.GunItem = weapons.Held;

        bool injured = (e.Has<NerveComponent>() && e.Get<NerveComponent>().InPain)
            || LimbConditionComponent.StrengthOf(e, Limb.ArmR) < 0.75f
            || LimbConditionComponent.StrengthOf(e, Limb.ArmL) < 0.75f;

        bool hasPhysicalSights = e.Has<FirearmViewComponent>()
            && e.Get<FirearmViewComponent>() is { AiAiming: true, SocketAimed: true } fv
            && fv.MuzzleRotation.LengthSquared() > 0.5f
            && fv.SightDirection.LengthSquared() > 0.5f;

        bool solutionReady;
        if (hasPhysicalSights)
        {
            ref readonly var view = ref e.Get<FirearmViewComponent>();
            Vector3 muzzleDir = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, view.MuzzleRotation));
            Vector3 toVital = (vitalPos - view.SightPosition).ToFloat();
            aim.GunOrigin = view.MuzzlePosition;
            aim.GunDirection = muzzleDir;
            aim.HasGunTarget = true;
            solutionReady = SightSolutionReady(view.SightDirection, toVital, aim.Zoom, dist, gun.FireInterval, injured, out _, out _);
        }
        else
        {
            // Fallback for distant culled AI (> AiSightIkRange) so 300-bot skirmishes still resolve smoothly.
            float spreadRad = 0.032f + (injured ? 0.045f : 0f);
            Vector3 right = Vector3.Cross(aimDir, up);
            if (right.LengthSquared() < 1e-4f) right = Vector3.UnitX; else right = Vector3.Normalize(right);
            Vector3 orthoUp = Vector3.Normalize(Vector3.Cross(right, aimDir));
            float sx = ((_random.NextSingle() * 2f) - 1f) * spreadRad;
            float sy = ((_random.NextSingle() * 2f) - 1f) * spreadRad;
            aim.GunOrigin = eyeOrigin + (aimDir * 0.65f).ToDouble();
            aim.GunDirection = Vector3.Normalize(aimDir + right * sx + orthoUp * sy);
            aim.HasGunTarget = true;
            Vector3 flatTo = aimDir - up * Vector3.Dot(aimDir, up);
            float flatLen = flatTo.Length();
            float align = flatLen > 1e-3f ? Vector3.Dot(facing, flatTo / flatLen) : 1f;
            solutionReady = aim.Zoom >= 0.65f && align > 0.88f;
        }

        if (a.State != CombatActionState.Idle) return;
        if (ammo <= 0)
        {
            a.Intent.Reload = true;
            return;
        }

        // Pull trigger ONLY once the physical rear-to-front sight vector aligns closely enough with the vital point!
        ai.AttackTimer -= dt;
        if (solutionReady && ai.AttackTimer <= 0f && a.FireCooldown <= 0f)
        {
            a.Intent.Attack = true;
            if (e.Has<FirearmViewComponent>()) e.Get<FirearmViewComponent>().AiShotsFired++;
            bool rapid = gun.FireInterval <= 0.12f;
            ai.AttackTimer = rapid
                ? (_random.NextSingle() < 0.78f ? gun.FireInterval : 0.25f + _random.NextSingle() * 0.35f)
                : MathF.Max(gun.FireInterval, 0.30f + _random.NextSingle() * 0.45f) * (1.15f - 0.45f * Math.Clamp(ai.Aggression, 0f, 1f));
        }
    }

    private static bool HasFreeHand(Entity e)
    {
        var hands = Hands.HandsSystem.All(e);
        for (int i = 0; i < hands.Length; i++)
            if (Hands.HandsSystem.Free(hands[i])) return true;
        return false;
    }

    /// <summary>
    /// Wants a weapon (bare-handed, nothing carried): looks over a weapon lying on the floor in view, and if it is within
    /// reach takes it, else turns and walks closer to it.
    /// </summary>
    private void SeekWeapon(Entity e, ref AiComponent ai, ref CombatMovementComponent move, in TransformComponent t, Vector3 up, float dt)
    {
        if (!ai.DrawWeapons || !e.Has<NaturalWeaponsComponent>() || _wield.IsArmed(e) || _wield.HasCarriedWeapon(e)) return;
        if (Hands.HandReachSystem.Busy(e) || !Asswipe.Shared.Combat.ActRules.CanAct(e) || !HasFreeHand(e)) return;
        if (!_wield.NearestFloorWeapon(e, ai.ViewDistance * Eyes(e).Best, out var item, out double itemDist)) return;
        if (itemDist <= 2.2 && _wield.TryPickUp(e, item)) return;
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

    private void Fight(Entity e, ref AiComponent ai, ref CombatMovementComponent move, Entity enemy, float dist, float weaponRange, bool visible, bool reeling, Vector3 up, float dt)
    {
        ref var a = ref e.Get<CombatActionComponent>();
        float agility = AttributesComponent.AgilityOf(e) * MathF.Max(0.05f, NerveComponent.LimbSpeedScaleOf(e));
        bool hasStyle = e.Has<CombatStyleComponent>();
        bool armed = _weaponry.CurrentWeapon(e) is { Kind: not WeaponKind.Unarmed };
        float familiarity = 0.55f;
        WeaponGripStyle currentGrip = WeaponGripStyle.TwoHanded;
        if (hasStyle)
        {
            ref readonly var st = ref e.Get<CombatStyleComponent>();
            familiarity = armed
                ? (st.SwordStyle == SwordSchool.Nameless ? 0.55f : st.FamiliarityOf(st.SwordStyle))
                : (st.UnarmedStyle == UnarmedSchool.Nameless ? 0.50f : st.FamiliarityOf(st.UnarmedStyle));
            currentGrip = st.GripStyle;
        }
        float skill = CombatTacticalPlanner.ComputeSkill(familiarity, agility, ai.Skill);

        // Read enemy combat state and live 3D blade position in our body frame so fighters treat weapons & bodies dynamically!
        CombatActionState enemyState = CombatActionState.Idle;
        float enemyPhase = 0f;
        bool enemyHeavy = false;
        MoveDirection enemyDir = MoveDirection.Neutral;
        if (enemy != Entity.Null && enemy.Has<CombatActionComponent>())
        {
            ref readonly var ea = ref enemy.Get<CombatActionComponent>();
            enemyState = ea.State;
            enemyPhase = ea.StateLength > 1e-4f ? Math.Clamp(ea.StateTime / ea.StateLength, 0f, 1f) : 0f;
            enemyHeavy = ea.HeavyAttack;
            enemyDir = ea.Intent.Direction;
        }

        GuardLine enemyGuardLine = GuardLine.Mid;
        if (enemy != Entity.Null && enemy.Has<Asswipe.Shared.Components.Player.AimComponent>() && enemy.Get<Asswipe.Shared.Components.Player.AimComponent>().Initialized)
        {
            var eAim = enemy.Get<Asswipe.Shared.Components.Player.AimComponent>().Direction;
            float ePitch = MathF.Atan2(Vector3.Dot(eAim, up), MathF.Max(0.15f, (eAim - up * Vector3.Dot(eAim, up)).Length()));
            enemyGuardLine = CombatTacticalPlanner.PitchRadToGuardLine(ePitch);
        }

        bool hasEnemyBlade = false;
        float enemyBladeSide = 0f;
        float enemyBladeHeight = 0f;
        if (visible && enemy != Entity.Null && _blades.TryBladeSegment(enemy, out var bGrip, out var bTip, out _, out _))
        {
            hasEnemyBlade = true;
            Vector3 fwd = CombatMovementSystem.Forward(up, move.Yaw);
            Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up));
            Vector3 left = -right;
            var myPos = e.Get<TransformComponent>().Position;
            Vector3 relTip = (bTip - myPos).ToFloat();
            enemyBladeSide = Math.Clamp(Vector3.Dot(relTip, left) / 0.75f, -1f, 1f);
            enemyBladeHeight = Vector3.Dot(relTip, up) - 0.96f;
        }

        // Legacy reaction timer for non-AutoDefend brains
        bool threat = visible && dist < 2.6f && enemyState is CombatActionState.Windup or CombatActionState.Active;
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

        ai.AttackTimer -= dt;
        if (reeling && ai.Aggression > 0f) ai.AttackTimer = MathF.Min(ai.AttackTimer, 0.3f * (1f - ai.Aggression));

        bool inFightReach = ai.State == AiState.Fight || (dist < 2.2f && visible);
        bool canAttackNow = inFightReach && ai.AttackTimer <= 0f;

        var snap = new CombatSpatialSnapshot
        {
            Distance = dist,
            WeaponRange = weaponRange,
            SpacingTolerance = ai.SpacingTolerance,
            Skill = skill,
            Aggression = ai.Aggression,
            Agility = agility,
            Dt = dt,
            Armed = armed,
            Visible = visible,
            EnemyReeling = reeling,
            InCounterWindow = a.CounterWindow > 0f && a.CounterFrom != Entity.Null,
            AutoDefend = a.AutoDefend,
            BlockedLockout = a.BlockedLockout > 0f,
            SelfStaggered = a.State == CombatActionState.Staggered,
            SelfFeinting = a.Feinting,
            SelfState = a.State,
            SelfPhase = a.StateLength > 1e-4f ? Math.Clamp(a.StateTime / a.StateLength, 0f, 1f) : 0f,
            SelfGrip = currentGrip,
            EnemyState = enemyState,
            EnemyPhase = enemyPhase,
            EnemyHeavy = enemyHeavy,
            EnemyDirection = enemyDir,
            EnemyGuardLine = enemyGuardLine,
            HasEnemyBlade = hasEnemyBlade,
            EnemyBladeSide = enemyBladeSide,
            EnemyBladeHeight = enemyBladeHeight,
        };

        var decision = CombatTacticalPlanner.Decide(
            in snap,
            ref ai.TacticalPlan,
            canAttackNow,
            _random.NextSingle(),
            _random.NextSingle());

        // Apply dynamic melee guard pitch so ProceduralAnimationSystem.Combat visibly shifts High / Mid / Low guards!
        if (visible && inFightReach)
        {
            if (!e.Has<Asswipe.Shared.Components.Player.AimComponent>())
                AddComponent(e, new Asswipe.Shared.Components.Player.AimComponent());
            ref var aim = ref e.Get<Asswipe.Shared.Components.Player.AimComponent>();
            float pitch = CombatTacticalPlanner.GuardLineToPitchRad(decision.DesiredGuard);
            Vector3 horizLook = ai.Look - up * Vector3.Dot(ai.Look, up);
            if (horizLook.LengthSquared() > 1e-4f)
            {
                horizLook = Vector3.Normalize(horizLook);
                aim.Direction = Vector3.Normalize(horizLook * MathF.Cos(pitch) + up * MathF.Sin(pitch));
                aim.Initialized = true;
            }
        }

        // Apply dynamic grip adaptation (e.g. Half-Sword in tight measure, Two-Handed at standard range)
        if (decision.DesiredGrip.HasValue && hasStyle)
            e.Get<CombatStyleComponent>().GripStyle = decision.DesiredGrip.Value;

        // Apply dynamic 2D footwork (circling, angle-off voiding, diagonal counter-step) during melee engagement!
        // Keep back-off spacing priority when the entity is already stepping back out of kept distance.
        if (decision.HasMoveOverride && ai.State == AiState.Fight && move.Intent.Move.LengthSquared() < 1e-4f)
            move.Intent.Move = decision.MoveOverride;

        // Guard timing (respects AutoDefend so automatic defense & deliberate block never fight each other)
        bool guard = (ai.GuardHold > 0f || decision.WantBlock) && !a.AutoDefend;
        SetBlock(e, guard);
        if (guard) return;

        // Propagate live feint hold/release state every tick
        a.Intent.AttackHeld = decision.AttackHeld;

        if (!decision.WantAttack) return;

        a.Intent.Attack = true;
        a.Intent.Heavy = decision.WantHeavy;
        a.Intent.Direction = decision.AttackDirection;
        a.Intent.HoldToStrike = decision.HoldToStrike;
        ai.AttackTimer = Interval(ai, ai.AttackIntervalMin, ai.AttackIntervalMax) * Math.Clamp(decision.NextIntervalScale, 0.2f, 1.5f);
    }

    private static void SetBlock(Entity e, bool on)
    {
        if (e.Has<CombatActionComponent>()) e.Get<CombatActionComponent>().Intent.Block = on;
    }

    // =========================================================================================================
    // Seeing
    // =========================================================================================================

    private readonly List<(int Index, float Score)> _seeCandidates = new(8);

    private void See(Entity e, ref AiComponent ai, Vector3D<double> me, Vector3 up)
    {
        // Stagger AI vision sweeps across 6 frames (~10 Hz per soldier) when crowds are large.
        int stride = _all.Count > 24 ? 6 : (_all.Count > 8 ? 3 : 1);
        if (stride > 1 && ((e.Id + _aiFrame) % stride) != 0) return;
        int rayLimit = _list.Count > 80 ? 36 : MaxLosRaysPerFrame;
        // Never wipe existing visibility if this frame's global LOS ray budget is already exhausted.
        if (_losRaysThisFrame >= rayLimit) return;

        var eyes = Eyes(e);
        float sees = ai.ViewDistance * eyes.Best, angle = ai.ViewAngle * MathF.PI / 180f;
        float cosLeft = MathF.Cos(angle * SideView(eyes.Left, eyes.Best)), cosRight = MathF.Cos(angle * SideView(eyes.Right, eyes.Best));
        Vector3 right = Vector3.Cross(ai.Look, up);
        float viewDistSq = ai.ViewDistance * ai.ViewDistance;

        // In skirmishes and large battles, select up to 3 highest-priority hostiles in FOV (current target + nearest)
        // before raycasting so no soldier wastes LOS rays on distant enemies behind closer threats.
        if (_all.Count > 8)
        {
            _seeCandidates.Clear();
            if (_all.Count > 24)
            {
                int span = Math.Clamp((int)Math.Ceiling(ai.ViewDistance / AiCellSize), 1, 4);
                var (cx, cy, cz) = AiCell(me);
                for (long dx = -span; dx <= span; dx++)
                for (long dy = -span; dy <= span; dy++)
                for (long dz = -span; dz <= span; dz++)
                {
                    if (!_aiGrid.TryGetValue((cx + dx, cy + dy, cz + dz), out var bucket)) continue;
                    for (int bi = 0; bi < bucket.Count; bi++)
                    {
                        int idx = bucket[bi];
                        if (InFieldOfView(e, in ai, in me, up, right, sees, viewDistSq, cosLeft, cosRight, _all[idx], out float score))
                            InsertTopCandidate(idx, score, maxCount: 3);
                    }
                }
            }
            else
            {
                for (int idx = 0; idx < _all.Count; idx++)
                {
                    if (InFieldOfView(e, in ai, in me, up, right, sees, viewDistSq, cosLeft, cosRight, _all[idx], out float score))
                        InsertTopCandidate(idx, score, maxCount: 3);
                }
            }
            for (int i = 0; i < ai.Memory!.Count; i++) { var m = ai.Memory[i]; m.Visible = false; ai.Memory[i] = m; }
            for (int ci = 0; ci < _seeCandidates.Count; ci++)
            {
                if (_losRaysThisFrame >= rayLimit) break;
                var other = _all[_seeCandidates[ci].Index];
                _losRaysThisFrame++;
                if (!LineOfSight(me + (up * EyeHeight).ToDouble(), other.Pos + (up * (other.Down ? 0.25f : ChestHeight)).ToDouble())) continue;
                RecordSighting(ref ai, other);
            }
            return;
        }

        for (int i = 0; i < ai.Memory!.Count; i++) { var m = ai.Memory[i]; m.Visible = false; ai.Memory[i] = m; }
        for (int oi = 0; oi < _all.Count; oi++)
        {
            if (!CheckSeeCandidate(e, ref ai, me, up, right, sees, viewDistSq, cosLeft, cosRight, _all[oi]))
                break;
        }
    }

    private void InsertTopCandidate(int idx, float score, int maxCount)
    {
        if (_seeCandidates.Count == maxCount && score >= _seeCandidates[maxCount - 1].Score) return;
        int pos = _seeCandidates.Count;
        while (pos > 0 && score < _seeCandidates[pos - 1].Score) pos--;
        if (_seeCandidates.Count < maxCount) _seeCandidates.Add(default);
        for (int i = _seeCandidates.Count - 1; i > pos; i--) _seeCandidates[i] = _seeCandidates[i - 1];
        _seeCandidates[pos] = (idx, score);
    }

    private bool InFieldOfView(Entity e, in AiComponent ai, in Vector3D<double> me, Vector3 up, Vector3 right,
        float sees, float viewDistSq, float cosLeft, float cosRight,
        in (Entity E, Vector3D<double> Pos, int Team, bool Alive, bool Down) other, out float score)
    {
        score = float.MaxValue;
        if (other.E == e || !other.Alive) return false;
        bool hostile = other.Team != ai.Team || HasGrudge(ai, other.E) || (ai.Infighting && ai.Beatdown && other.Down);
        if (!hostile || (other.Down && !ai.Beatdown)) return false;
        Vector3 to = (other.Pos - me).ToFloat();
        if (to.LengthSquared() > viewDistSq) return false;
        Vector3 flat = to - up * Vector3.Dot(to, up);
        float d = flat.Length();
        bool felt = d <= FeltWithin;
        if (d > ai.ViewDistance || d > sees && !felt || d < 1e-3f) return false;
        if (!felt && Vector3.Dot(flat / d, ai.Look) < (Vector3.Dot(flat, right) > 0f ? cosRight : cosLeft)) return false;
        // Prioritize current target, standing enemies over downed, and closer threats.
        score = d + (other.Down ? 10f : 0f) - (other.E == ai.Target ? 20f : 0f);
        return true;
    }

    private static void RecordSighting(ref AiComponent ai, in (Entity E, Vector3D<double> Pos, int Team, bool Alive, bool Down) other)
    {
        int at = -1;
        for (int mi = 0; mi < ai.Memory!.Count; mi++)
            if (ai.Memory[mi].Entity == other.E) { at = mi; break; }
        var entry = new AiMemory { Entity = other.E, Position = other.Pos, Age = 0f, Visible = true, Down = other.Down };
        if (at >= 0 && other.Down) { entry.DownFor = ai.Memory[at].DownFor; entry.Spared = ai.Memory[at].Spared; }
        if (at >= 0) ai.Memory[at] = entry; else ai.Memory.Add(entry);
    }

    private bool CheckSeeCandidate(Entity e, ref AiComponent ai, in Vector3D<double> me, Vector3 up, Vector3 right,
        float sees, float viewDistSq, float cosLeft, float cosRight, in (Entity E, Vector3D<double> Pos, int Team, bool Alive, bool Down) other)
    {
        if (!InFieldOfView(e, in ai, in me, up, right, sees, viewDistSq, cosLeft, cosRight, other, out _)) return true;
        if (_losRaysThisFrame >= MaxLosRaysPerFrame) return false;
        _losRaysThisFrame++;
        if (!LineOfSight(me + (up * EyeHeight).ToDouble(), other.Pos + (up * (other.Down ? 0.25f : ChestHeight)).ToDouble())) return true;
        RecordSighting(ref ai, other);
        return true;
    }

    private SenseRulesPrototype SenseRules => _cachedSenseRules;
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
