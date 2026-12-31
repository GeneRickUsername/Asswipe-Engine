using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Close-quarters awareness for every character (<see cref="CombatMovementComponent"/>): the nearest other living
/// character within <see cref="CombatMovementComponent.LookTargetRange"/> in front becomes the look target, and the head
/// turns to face that character's head (ProceduralLocomotion's head look). Within
/// <see cref="CombatMovementComponent.FaceTargetRange"/> (any direction) the whole body turns to face them: a target override
/// on the facing (CombatMovementSystem), while the keys still move the body as before, so it circles and backs off
/// facing them. Runs before the movement (Main, -74).
/// </summary>
public sealed class TargetAwarenessSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -74;

    /// <summary>Half-angle of the head's field of view for picking a look target (degrees from the facing).</summary>
    public float LookArc = 110f;
    /// <summary>Eye height above a character's feet (m), where the look aims when no head bone is found.</summary>
    public float EyeHeight = 1.62f;

    private const double CellSize = 8.0;
    private readonly QueryDescription _characters = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private readonly List<(Entity E, Vector3D<double> Pos, Vector3 Up, Vector3 Facing, bool Alive, bool Living)> _all = new();
    private readonly Dictionary<(long, long, long), List<int>> _grid = new();
    private readonly List<List<int>> _usedBuckets = new();
    private readonly Stack<List<int>> _bucketPool = new();
    private readonly Dictionary<Entity, Entity> _heads = new();

    /// <summary>Last look and face target per character (tests, debug).</summary>
    public readonly Dictionary<Entity, (Entity Look, Entity Face)> LastTargets = new();

    private static (long, long, long) CellOf(in Vector3D<double> p) =>
        ((long)Math.Floor(p.X / CellSize), (long)Math.Floor(p.Y / CellSize), (long)Math.Floor(p.Z / CellSize));

    public override void Update(float deltaTime)
    {
        if (_all.Count > 40 && (Timing.CurFrame & 3u) != 0u) return;
        _all.Clear();
        for (int i = 0; i < _usedBuckets.Count; i++)
        {
            _usedBuckets[i].Clear();
            _bucketPool.Push(_usedBuckets[i]);
        }
        _usedBuckets.Clear();
        _grid.Clear();

        Core.World.Query(in _characters, (Entity e, ref TransformComponent t) =>
        {
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            Vector3 facing = Vector3.Transform(Vector3.UnitZ, t.Rotation);
            // A living body that is down (ragdolled) is still a target, where its body lies (not where it fell from).
            var at = t.Position;
            if (e.Has<RagdollComponent>() && e.Get<RagdollComponent>() is { HasRootBody: true } r && r.Mode is RagdollMode.Active or RagdollMode.Limp)
                at = r.RootBodyPosition;
            bool living = !Dead(e);
            int idx = _all.Count;
            _all.Add((e, at, up, facing, !Disabled(e), living));
            if (living)
            {
                var cell = CellOf(at);
                if (!_grid.TryGetValue(cell, out var bucket))
                {
                    bucket = _bucketPool.Count > 0 ? _bucketPool.Pop() : new List<int>(8);
                    _grid[cell] = bucket;
                    _usedBuckets.Add(bucket);
                }
                bucket.Add(idx);
            }
        });
        LastTargets.Clear();

        float cosArc = MathF.Cos(LookArc * MathF.PI / 180f);
        for (int mi = 0; mi < _all.Count; mi++)
        {
            var me = _all[mi];
            ref var move = ref me.E.Get<CombatMovementComponent>();
            move.HasLookTarget = false;
            move.HasFaceTarget = false;
            move.FaceTargetDown = false;
            // Only while it can fight: not down, dying, or on its way up off the floor.
            if (!me.Alive || move.GettingUp) continue;
            float maxRange = MathF.Max(move.FaceTargetRange, move.LookTargetRange);
            if (maxRange <= 0f) continue;

            Entity look = Entity.Null, face = Entity.Null;
            float bestLook = float.MaxValue, bestFace = float.MaxValue;
            Vector3D<double> lookAt = default, faceAt = default;
            bool faceDown = false;

            int span = Math.Clamp((int)Math.Ceiling(maxRange / CellSize), 1, 4);
            var (cx, cy, cz) = CellOf(me.Pos);
            for (long dx = -span; dx <= span; dx++)
            for (long dy = -span; dy <= span; dy++)
            for (long dz = -span; dz <= span; dz++)
            {
                if (!_grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var bucket)) continue;
                for (int bi = 0; bi < bucket.Count; bi++)
                {
                    var other = _all[bucket[bi]];
                    if (other.E == me.E) continue;
                    Vector3 to = (other.Pos - me.Pos).ToFloat();
                    to -= me.Up * Vector3.Dot(to, me.Up);
                    float d2 = to.LengthSquared();
                    if (d2 < 1e-6f || d2 > maxRange * maxRange) continue;
                    float d = MathF.Sqrt(d2);
                    if (d <= move.FaceTargetRange && d < bestFace) { bestFace = d; face = other.E; faceAt = other.Pos; faceDown = !other.Alive; }
                    if (d <= move.LookTargetRange && d < bestLook && Vector3.Dot(to / d, me.Facing) >= cosArc)
                    {
                        bestLook = d; look = other.E;
                        lookAt = HeadOf(other.E, other.Pos, other.Up);
                    }
                }
            }
            if (look != Entity.Null) { move.HasLookTarget = true; move.LookTarget = lookAt; }
            if (face != Entity.Null) { move.HasFaceTarget = true; move.FaceTarget = faceAt; move.FaceTargetDown = faceDown; move.FaceTargetEntity = face; }
            if (look != Entity.Null || face != Entity.Null) LastTargets[me.E] = (look, face);
        }
        if (_heads.Count > 512) _heads.Clear();
    }

    /// <summary>The character's head bone (world), else its eye height above the feet.</summary>
    private Vector3D<double> HeadOf(Entity e, Vector3D<double> pos, Vector3 up)
    {
        if (!_heads.TryGetValue(e, out var head) || !SkeletonHierarchy.IsAlive(head))
        {
            var bones = SkeletonHierarchy.BoneMap(e);
            head = bones.TryGetValue("head", out var h) ? h : Entity.Null;
            _heads[e] = head;
        }
        return head != Entity.Null && SkeletonHierarchy.IsAlive(head)
            ? head.Get<TransformComponent>().WorldMatrix.GetTranslation()
            : pos + (up * EyeHeight).ToDouble();
    }

    /// <summary>Dead or dying: no longer anyone's target.</summary>
    public static bool Dead(Entity e) =>
        e.Has<DeadComponent>() || (e.Has<HitReactionComponent>() && (e.Get<HitReactionComponent>().Dead || e.Get<HitReactionComponent>().Dying));

    /// <summary>A living character lying in its ragdoll (knocked down, out cold).</summary>
    public static bool IsDown(Entity e) =>
        !Dead(e) && e.Has<RagdollComponent>() && e.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp;

    private static bool Disabled(Entity e)
    {
        if (e.Has<DeadComponent>()) return true;
        if (e.Has<RagdollComponent>() && e.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp) return true;
        if (e.Has<HitReactionComponent>() && (e.Get<HitReactionComponent>().Dead || e.Get<HitReactionComponent>().Dying)) return true;
        return false;
    }
}
