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
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes.Combat;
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
/// with its entity and position; one already remembered has its position refreshed.</item>
/// <item><b>Go.</b> The nearest remembered enemy is the target. The brain turns toward its remembered position and walks
/// (runs when far). Arriving there with the enemy out of sight it searches (sweeps its look) and forgets it after
/// <see cref="AiComponent.MemorySeconds"/>.</item>
/// <item><b>Fight.</b> In reach it stops and strikes on a rhythm through the move map (light, heavy or a side hook at
/// random; the kick comes by range), and when the enemy winds up a blow it raises its guard after its reaction time
/// (scaled by agility), holding it until the blow is over.</item>
/// </list>
///
/// It writes the same intents the player's input does (movement intent and combat intent), so it fights with exactly the
/// player's rules. Runs at Main / -73: after input and target awareness, before movement (-70) and combat (-65).
/// </summary>
public sealed class AiSystem : EntitySystem
{
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -73;

    /// <summary>Off: the brains stop deciding (the characters stand where they are). Tests and tools switch it off.</summary>
    public bool Active { get; set; } = true;

    public float EyeHeight = 1.6f;
    public float ChestHeight = 1.2f;

    private readonly QueryDescription _brains = new QueryDescription().WithAll<AiComponent, CombatMovementComponent, TransformComponent>();
    private readonly QueryDescription _characters = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private readonly List<Entity> _list = new();
    private readonly List<(Entity E, Vector3D<double> Pos, int Team, bool Alive)> _all = new();
    private readonly Random _random = new(1234);

    /// <summary>Last frame's view per brain (tests, debug): look direction and whether it saw its target.</summary>
    public readonly Dictionary<Entity, (Vector3 Look, bool SeesTarget)> LastView = new();

    public override void Update(float deltaTime)
    {
        if (!Active) return;
        float dt = Math.Clamp(deltaTime, 0f, 0.05f);
        _all.Clear();
        Core.World.Query(in _characters, (Entity e, ref TransformComponent t) =>
            _all.Add((e, t.Position, e.Has<AiComponent>() ? e.Get<AiComponent>().Team : 0, !Disabled(e))));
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

        // ---------------------------------------------------------------- look and see
        float phase0 = ai.ScanPhase;
        ai.ScanPhase += dt * ai.ScanRate * MathF.Tau;
        bool sweptRound = MathF.Floor(ai.ScanPhase / MathF.Tau) > MathF.Floor(phase0 / MathF.Tau);
        float sweep = ai.State is AiState.Scan or AiState.Search ? MathF.Sin(ai.ScanPhase) * ai.ScanSweep * MathF.PI / 180f : 0f;
        ai.Look = CombatMovementSystem.Forward(up, move.Yaw + sweep);
        See(e, ref ai, t.Position, up);

        for (int i = ai.Memory.Count - 1; i >= 0; i--)
        {
            var m = ai.Memory[i];
            if (!m.Visible) m.Age += dt;
            bool gone = !SkeletonHierarchy.IsAlive(m.Entity) || IsDown(m.Entity) || m.Age > ai.MemorySeconds;
            if (gone) ai.Memory.RemoveAt(i); else ai.Memory[i] = m;
        }

        // The nearest remembered enemy (seen ones first).
        int pick = -1;
        double best = double.MaxValue;
        for (int i = 0; i < ai.Memory.Count; i++)
        {
            double d = (ai.Memory[i].Position - t.Position).Length + (ai.Memory[i].Visible ? 0 : 5);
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
            TendWounds(e);
            return;
        }

        var mem = ai.Memory[pick];
        ai.Target = mem.Entity;
        ai.ScanTurn = 0f;
        LastView[e] = (ai.Look, mem.Visible);
        // Seen now: go for where it is; else for where it was last seen.
        Vector3D<double> goal = mem.Visible ? mem.Entity.Get<TransformComponent>().Position : mem.Position;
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
            TendWounds(e);
            return;
        }
        ai.SearchTime = 0f;

        if (!mem.Visible || dist > ai.AttackRange)
        {
            ai.State = AiState.Chase;
            // Walk toward it, in the body's frame (the movement reads the intent relative to the facing).
            Vector3 fwd = CombatMovementSystem.Forward(up, move.Yaw);
            Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up));
            float speed = MathF.Cos(MathF.Min(MathF.Abs(turn), MathF.PI * 0.5f)); // turn first, then go
            move.Intent.Move = new Vector2(Vector3.Dot(dir, right), Vector3.Dot(dir, fwd)) * MathF.Max(0.2f, speed);
            move.Intent.Run = dist > ai.RunDistance;
        }
        else ai.State = AiState.Fight;

        if (!hasAction) return;
        Fight(e, ref ai, mem.Entity, dist, mem.Visible, dt);
    }

    // =========================================================================================================
    // Fighting
    // =========================================================================================================

    private void Fight(Entity e, ref AiComponent ai, Entity enemy, float dist, bool visible, float dt)
    {
        ref var a = ref e.Get<CombatActionComponent>();
        float agility = AttributesComponent.AgilityOf(e);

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

        // Strike on a rhythm when in reach (the move map picks the kick by range on its own).
        ai.AttackTimer -= dt;
        if (ai.State != AiState.Fight && !(dist < 2.2f && visible)) return;
        if (ai.AttackTimer > 0f || a.State is CombatActionState.Staggered or CombatActionState.Bound) return;
        float roll = _random.NextSingle();
        if (roll < 0.55f) { a.Intent.Attack = true; a.Intent.Direction = MoveDirection.Neutral; }
        else if (roll < 0.8f) { a.Intent.Attack = true; a.Intent.Direction = _random.Next(2) == 0 ? MoveDirection.Left : MoveDirection.Right; }
        else { a.Intent.Heavy = true; a.Intent.Direction = MoveDirection.Neutral; }
        ai.AttackTimer = ai.AttackIntervalMin + (ai.AttackIntervalMax - ai.AttackIntervalMin) * _random.NextSingle();
    }

    /// <summary>Bleeding external blood faster than this (litres/s) with no enemy in sight, a brain presses on its wound.</summary>
    public float TendBleedRate = 0.004f;

    /// <summary>With nobody to fight, a bleeding brain holds its worst wound (CirculationSystem.PressWound).</summary>
    private void TendWounds(Entity e)
    {
        if (!e.Has<CirculationComponent>()) return;
        var worst = Asswipe.Client.Systems.Body.CirculationSystem.WorstBleed(e.Get<CirculationComponent>());
        if (worst == null || (worst.Rate < TendBleedRate && !worst.Arterial)) return;
        Asswipe.Client.Systems.Body.CirculationSystem.PressWound(e);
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
        float cos = MathF.Cos(ai.ViewAngle * MathF.PI / 180f);
        for (int i = 0; i < ai.Memory!.Count; i++) { var m = ai.Memory[i]; m.Visible = false; ai.Memory[i] = m; }
        foreach (var other in _all)
        {
            if (other.E == e || !other.Alive || other.Team == ai.Team) continue;
            Vector3 to = (other.Pos - me).ToFloat();
            Vector3 flat = to - up * Vector3.Dot(to, up);
            float d = flat.Length();
            if (d > ai.ViewDistance || d < 1e-3f) continue;
            // Right next to it, it is felt whatever the look; further out it must be in the cone.
            if (d > 1.5f && Vector3.Dot(flat / d, ai.Look) < cos) continue;
            if (!LineOfSight(me + (up * EyeHeight).ToDouble(), other.Pos + (up * ChestHeight).ToDouble())) continue;
            int at = ai.Memory.FindIndex(m => m.Entity == other.E);
            var entry = new AiMemory { Entity = other.E, Position = other.Pos, Age = 0f, Visible = true };
            if (at >= 0) ai.Memory[at] = entry; else ai.Memory.Add(entry);
        }
    }

    private bool LineOfSight(Vector3D<double> from, Vector3D<double> to)
    {
        Vector3 d = (to - from).ToFloat();
        float len = d.Length();
        if (len < 1e-3f) return true;
        return !_bepu.RaycastWorld(from.ToFloat(), d / len, len - 0.1f, out _);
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
