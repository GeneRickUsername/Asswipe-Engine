using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Finding the opponent a fighter is squared up against: the nearest living character in front within the scan range.
/// Tuned by the fighter's <see cref="CombatTargetConfigComponent"/> (the arc, the scan range and the down-kick range).
/// </summary>
public sealed class CombatTargetSystem : EntitySystem
{
    private readonly QueryDescription _opponents = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    private const double CellSize = 4.0;
    private readonly List<(Entity Entity, Vector3D<double> Pos)> _living = new();
    private readonly Dictionary<(long, long, long), List<int>> _grid = new();
    private readonly List<List<int>> _usedBuckets = new();
    private readonly Stack<List<int>> _bucketPool = new();
    private readonly Dictionary<Entity, (float Dist, Entity Target)> _frameCache = new();
    private bool _gridActive;

    private static (long, long, long) CellOf(in Vector3D<double> p) =>
        ((long)Math.Floor(p.X / CellSize), (long)Math.Floor(p.Y / CellSize), (long)Math.Floor(p.Z / CellSize));

    public void BeginCombatFrame()
    {
        _living.Clear();
        _frameCache.Clear();
        for (int i = 0; i < _usedBuckets.Count; i++) { _usedBuckets[i].Clear(); _bucketPool.Push(_usedBuckets[i]); }
        _usedBuckets.Clear();
        _grid.Clear();
        Core.World.Query(in _opponents, (Entity o, ref TransformComponent ot) =>
        {
            if (o.Has<DeadComponent>()) return;
            if (o.Has<HitReactionComponent>() && o.Get<HitReactionComponent>().Dead) return;
            var pos = CombatRules.BodyPosition(o, ot);
            int idx = _living.Count;
            _living.Add((o, pos));
            var cell = CellOf(pos);
            if (!_grid.TryGetValue(cell, out var bucket))
            {
                bucket = _bucketPool.Count > 0 ? _bucketPool.Pop() : new List<int>(6);
                _grid[cell] = bucket;
                _usedBuckets.Add(bucket);
            }
            bucket.Add(idx);
        });
        _gridActive = true;
    }

    public void EndCombatFrame() => _gridActive = false;

    public static CombatTargetConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<CombatTargetConfigComponent>() ? e.Get<CombatTargetConfigComponent>() : new CombatTargetConfigComponent();

    /// <summary>Horizontal distance to the nearest living character in front (float.MaxValue when none).</summary>
    public float NearestOpponent(Entity e, out Entity target)
    {
        if (_gridActive && _frameCache.TryGetValue(e, out var cached))
        {
            target = cached.Target;
            return cached.Dist;
        }
        target = Entity.Null;
        float best = float.MaxValue;
        var cfg = Config(e);
        var t = e.Get<TransformComponent>();
        Vector3 up = CombatRules.Up(t), facing = CombatRules.Facing(t);
        float cosArc = MathF.Cos(cfg.UnarmedTargetArc * MathF.PI / 180f);
        Entity found = Entity.Null;

        if (_gridActive)
        {
            int span = Math.Clamp((int)Math.Ceiling(cfg.ScanRange / CellSize), 1, 4);
            var (cx, cy, cz) = CellOf(t.Position);
            float scanSq = cfg.ScanRange * cfg.ScanRange;
            for (long dx = -span; dx <= span; dx++)
            for (long dy = -span; dy <= span; dy++)
            for (long dz = -span; dz <= span; dz++)
            {
                if (!_grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var bucket)) continue;
                for (int bi = 0; bi < bucket.Count; bi++)
                {
                    var (o, pos) = _living[bucket[bi]];
                    if (o == e) continue;
                    Vector3 to = (pos - t.Position).ToFloat();
                    to -= up * Vector3.Dot(to, up);
                    float d2 = to.LengthSquared();
                    if (d2 < 1e-6f || d2 > scanSq) continue;
                    float d = MathF.Sqrt(d2);
                    if (d >= best || Vector3.Dot(to / d, facing) < cosArc) continue;
                    best = d;
                    found = o;
                }
            }
            _frameCache[e] = (best, found);
            target = found;
            return best;
        }

        Core.World.Query(in _opponents, (Entity o, ref TransformComponent ot) =>
        {
            if (o == e || o.Has<DeadComponent>()) return;
            if (o.Has<HitReactionComponent>() && o.Get<HitReactionComponent>().Dead) return;
            Vector3 to = (CombatRules.BodyPosition(o, ot) - t.Position).ToFloat();
            to -= up * Vector3.Dot(to, up);
            float d = to.Length();
            if (d < 1e-3f || d >= best || d > cfg.ScanRange) return;
            if (Vector3.Dot(to / d, facing) < cosArc) return;
            best = d;
            found = o;
        });
        target = found;
        return best;
    }
}
