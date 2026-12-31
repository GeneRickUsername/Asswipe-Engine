using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.AI;

/// <summary>
/// S.T.A.L.K.E.R.-style autonomous squad coordinator for three-way faction combat (Blue, Red, Purple).
/// <list type="bullet">
/// <item>Syncs <see cref="FactionComponent.Faction"/> to <see cref="AiComponent.Team"/> so all three factions engage each other.</item>
/// <item>Auto-groups ungrouped same-faction AI within <see cref="JoinRadius"/> into squads of up to <see cref="MaxSquadSize"/>,
/// electing a <see cref="SquadRole.Leader"/> and assigning Gunner / Flanker / Rifleman roles.</item>
/// <item>Shares spotted enemy intel across the entire squad (radio callout effect).</item>
/// <item>Issues tactical directives at 2 Hz (<see cref="SquadOrder.Suppress"/>, <see cref="SquadOrder.FlankLeft"/>,
/// <see cref="SquadOrder.FlankRight"/>, <see cref="SquadOrder.Advance"/>, <see cref="SquadOrder.TakeCover"/>,
/// <see cref="SquadOrder.Patrol"/>) consumed by <see cref="AiSystem"/>.</item>
/// </list>
/// Runs at Main / -74 (immediately before <see cref="AiSystem"/> at -73).
/// </summary>
public sealed class SquadAiSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -74;

    public const float JoinRadius = 24f;
    public const int MaxSquadSize = 10;
    private const float DirectiveInterval = 0.5f; // 2 Hz per squad for 300-player scalability

    private static readonly QueryDescription SquadEntities = new QueryDescription()
        .WithAll<FactionComponent, AiComponent, CombatMovementComponent, TransformComponent>()
        .WithNone<Asswipe.Shared.Components.PossessedComponent>();

    private sealed class SquadState
    {
        public int Id;
        public FactionId Faction;
        public Entity Leader;
        public readonly List<Entity> Members = new(MaxSquadSize);
        public Vector3D<double> Centroid;
        public Entity PrimaryEnemy;
        public Vector3D<double> EnemyPos;
        public bool HasEnemy;
        public float DirectiveTimer;
        public float PatrolAngle;
    }

    private readonly Dictionary<int, SquadState> _squads = new();
    private readonly List<Entity> _all = new();
    private readonly List<int> _emptySquads = new();
    private int _nextSquadId = 1;
    private float _updateAccum;

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f || !float.IsFinite(deltaTime)) return;
        _updateAccum += deltaTime;
        if (_all.Count > 24 && _updateAccum < 0.1f) return;
        deltaTime = _updateAccum;
        _updateAccum = 0f;

        _all.Clear();
        Core.World.Query(in SquadEntities, (Entity e) => _all.Add(e));
        if (_all.Count == 0) return;

        foreach (var sq in _squads.Values) sq.Members.Clear();

        // 1. Sync faction -> AI team, ensure SquadMemberComponent exists, and bucket live members.
        foreach (var e in _all)
        {
            if (!SkeletonHierarchy.IsAlive(e) || !IsCombatCapable(e)) continue;
            var faction = e.Get<FactionComponent>().Faction;
            if (faction == FactionId.Neutral) continue;

            ref var ai = ref e.Get<AiComponent>();
            ai.Team = (int)faction;

            if (!e.Has<SquadMemberComponent>())
                AddComponent(e, new SquadMemberComponent());

            ref var sm = ref e.Get<SquadMemberComponent>();
            if (sm.SquadId > 0 && _squads.TryGetValue(sm.SquadId, out var existing) && existing.Faction == faction && existing.Members.Count < MaxSquadSize)
            {
                existing.Members.Add(e);
            }
            else
            {
                sm.SquadId = 0;
            }
        }

        // 2. Auto-group ungrouped same-faction AI into nearby squads (or form a new squad).
        foreach (var e in _all)
        {
            if (!SkeletonHierarchy.IsAlive(e) || !IsCombatCapable(e) || !e.Has<SquadMemberComponent>()) continue;
            var faction = e.Get<FactionComponent>().Faction;
            if (faction == FactionId.Neutral) continue;
            ref var sm = ref e.Get<SquadMemberComponent>();
            if (sm.SquadId > 0) continue;

            var pos = e.Get<TransformComponent>().Position;
            SquadState? best = null;
            double bestDistSq = JoinRadius * JoinRadius;
            foreach (var sq in _squads.Values)
            {
                if (sq.Faction != faction || sq.Members.Count == 0 || sq.Members.Count >= MaxSquadSize) continue;
                var anchor = sq.Members[0].Get<TransformComponent>().Position;
                double d2 = (anchor - pos).LengthSquared;
                if (d2 < bestDistSq) { bestDistSq = d2; best = sq; }
            }

            if (best == null)
            {
                int id = _nextSquadId++;
                best = new SquadState { Id = id, Faction = faction, PatrolAngle = (id * 1.618f) % MathF.Tau };
                _squads[id] = best;
            }
            sm.SquadId = best.Id;
            best.Members.Add(e);
        }

        // 3. Prune empty squads and run commander logic per active squad.
        _emptySquads.Clear();
        foreach (var (id, sq) in _squads)
        {
            if (sq.Members.Count == 0) { _emptySquads.Add(id); continue; }
            TickSquad(sq, deltaTime);
        }
        foreach (int id in _emptySquads) _squads.Remove(id);
    }

    private void TickSquad(SquadState sq, float dt)
    {
        // Elect leader if missing/dead and compute squad centroid.
        if (!sq.Members.Contains(sq.Leader)) sq.Leader = sq.Members[0];

        Vector3D<double> sum = default;
        sq.HasEnemy = false;
        sq.PrimaryEnemy = Entity.Null;
        double nearestEnemyDistSq = double.MaxValue;

        for (int i = 0; i < sq.Members.Count; i++)
        {
            var m = sq.Members[i];
            var pos = m.Get<TransformComponent>().Position;
            sum += pos;

            ref var sm = ref m.Get<SquadMemberComponent>();
            sm.Role = m == sq.Leader
                ? SquadRole.Leader
                : (i % 3 == 1 ? SquadRole.Gunner : SquadRole.Flanker);
            sm.OrderTimer = MathF.Max(0f, sm.OrderTimer - dt);

            var ai = m.Get<AiComponent>();
            if (ai.Memory != null)
            {
                foreach (var mem in ai.Memory)
                {
                    if (!SkeletonHierarchy.IsAlive(mem.Entity) || !mem.Visible) continue;
                    double d2 = (mem.Position - pos).LengthSquared;
                    if (d2 < nearestEnemyDistSq)
                    {
                        nearestEnemyDistSq = d2;
                        sq.HasEnemy = true;
                        sq.PrimaryEnemy = mem.Entity;
                        sq.EnemyPos = mem.Position;
                    }
                }
            }
        }
        sq.Centroid = sum / sq.Members.Count;

        // Share spotted enemy intel with every squad member (S.T.A.L.K.E.R. squad callouts).
        if (sq.HasEnemy && SkeletonHierarchy.IsAlive(sq.PrimaryEnemy))
        {
            foreach (var m in sq.Members)
            {
                ref var ai = ref m.Get<AiComponent>();
                ai.Memory ??= new List<AiMemory>();
                bool known = false;
                for (int k = 0; k < ai.Memory.Count; k++)
                {
                    if (ai.Memory[k].Entity == sq.PrimaryEnemy)
                    {
                        var mem = ai.Memory[k];
                        mem.Position = sq.EnemyPos;
                        mem.Age = 0f;
                        ai.Memory[k] = mem;
                        known = true;
                        break;
                    }
                }
                if (!known)
                {
                    ai.Memory.Add(new AiMemory { Entity = sq.PrimaryEnemy, Position = sq.EnemyPos, Age = 0f, Visible = false });
                }
            }
        }

        sq.DirectiveTimer -= dt;
        if (sq.DirectiveTimer > 0f) return;
        sq.DirectiveTimer = DirectiveInterval;

        IssueDirectives(sq);
    }

    /// <summary>Computes tactical orders for each squad member based on faction doctrine and enemy contact.</summary>
    public static void ComputeTacticalOrders(
        FactionId faction,
        Vector3D<double> centroid,
        Vector3D<double> enemyPos,
        bool hasEnemy,
        float patrolAngle,
        int memberIndex,
        SquadRole role,
        out SquadOrder order,
        out Vector3D<double> point)
    {
        if (!hasEnemy)
        {
            // Loose staggered patrol formation around the leader's heading.
            float angle = patrolAngle + memberIndex * 1.1f;
            float radius = role == SquadRole.Leader ? 6.0f : 3.2f;
            order = role == SquadRole.Leader ? SquadOrder.Patrol : SquadOrder.Regroup;
            point = centroid + new Vector3D<double>(MathF.Sin(angle) * radius, 0.0, MathF.Cos(angle) * radius);
            return;
        }

        Vector3 toEnemy = (enemyPos - centroid).ToFloat();
        toEnemy.Y = 0f;
        float dist = toEnemy.Length();
        Vector3 fwd = dist > 1e-3f ? toEnemy / dist : Vector3.UnitZ;
        Vector3 right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, fwd));

        // Faction engagement ranges: Blue heavy (18 m), Red belt-fed suppress (14 m), Purple exotic flank/mid (15 m)
        float preferredRange = faction switch
        {
            FactionId.Blue => 18f,
            FactionId.Red => 14f,
            FactionId.Purple => 15f,
            _ => 12f
        };

        if (role == SquadRole.Gunner || (role == SquadRole.Leader && dist <= preferredRange + 4f))
        {
            // Pin enemy from preferred standoff range
            order = SquadOrder.Suppress;
            float holdDist = MathF.Max(preferredRange * 0.85f, MathF.Min(dist, preferredRange));
            point = enemyPos - (fwd * holdDist).ToDouble();
        }
        else if (role == SquadRole.Flanker)
        {
            // Split flankers left and right at +/- 55 degrees around the enemy
            bool goLeft = (memberIndex & 1) == 0;
            order = goLeft ? SquadOrder.FlankLeft : SquadOrder.FlankRight;
            float sign = goLeft ? 1f : -1f;
            Vector3 flankDir = Vector3.Normalize(-fwd * 0.55f + right * (sign * 0.84f));
            point = enemyPos + (flankDir * (preferredRange * 0.72f)).ToDouble();
        }
        else
        {
            order = SquadOrder.Advance;
            point = enemyPos - (fwd * (preferredRange * 0.65f)).ToDouble();
        }
    }

    private static void IssueDirectives(SquadState sq)
    {
        if (!sq.HasEnemy) sq.PatrolAngle = (sq.PatrolAngle + 0.35f) % MathF.Tau;
        for (int i = 0; i < sq.Members.Count; i++)
        {
            var m = sq.Members[i];
            ref var sm = ref m.Get<SquadMemberComponent>();
            ComputeTacticalOrders(sq.Faction, sq.Centroid, sq.EnemyPos, sq.HasEnemy, sq.PatrolAngle, i, sm.Role, out var order, out var point);
            // Halo-style shield awareness: if a trooper's energy shield is broken or critically low, fall back to TakeCover to recharge.
            if (sq.HasEnemy && m.Has<EnergyShieldComponent>())
            {
                ref readonly var shield = ref m.Get<EnergyShieldComponent>();
                if (shield.Broken || (shield.CurrentShield >= 0f && shield.Fraction < 0.2f))
                {
                    order = SquadOrder.TakeCover;
                    Vector3 away = (m.Get<TransformComponent>().Position - sq.EnemyPos).ToFloat();
                    away.Y = 0f;
                    away = away.LengthSquared() > 1e-4f ? Vector3.Normalize(away) : -Vector3.UnitZ;
                    point = m.Get<TransformComponent>().Position + (away * 10f).ToDouble();
                }
            }
            sm.Order = order;
            sm.OrderPoint = point;
            sm.OrderTarget = sq.HasEnemy ? sq.PrimaryEnemy : Entity.Null;
            sm.OrderTimer = DirectiveInterval * 2.5f;
        }
    }

    private static bool IsCombatCapable(Entity e)
    {
        if (e.Has<NerveComponent>() && e.Get<NerveComponent>().Unconscious) return false;
        if (e.Has<Asswipe.Shared.Components.Physics.RagdollComponent>() && e.Get<Asswipe.Shared.Components.Physics.RagdollComponent>().PhysicsOwnsPose) return false;
        return true;
    }
}
