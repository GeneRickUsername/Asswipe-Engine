using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Systems.Physics;
using BepuPhysics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Physics;

/// <summary>
/// When any <see cref="DestructibleComponent"/> entity reaches 0% integrity (or is queued for gibbing/destruction),
/// detaches all child entities (organs, limbs, machine parts, PCB boards, stored items), converts them into physical
/// loose rigid bodies, and launches them with the parent's inherited velocity + an outward radial burst + spin before
/// despawning the destroyed parent.
/// </summary>
public sealed class DestructionScatterSystem : EntitySystem
{
    [Dependency] private EntityHierarchySystem _hierarchy = default!;
    [Dependency] private LooseBodySystem _looseBodies = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -45; // after BodySystem / DamageSystem

    private static readonly QueryDescription Destructibles = new QueryDescription().WithAll<DestructibleComponent, TransformComponent>();
    private readonly List<Entity> _toScatter = new();
    private readonly List<Entity> _childrenScratch = new();
    private readonly List<(Entity Item, Vector3 Linear, Vector3 Angular, int FramesLeft)> _pendingLaunches = new();

    public override void Update(float deltaTime)
    {
        FlushPendingLaunches();

        _toScatter.Clear();
        Core.World.Query(in Destructibles, (Entity e, ref DestructibleComponent d) =>
        {
            if (!d.Destroyed && d.Integrity <= 0f) _toScatter.Add(e);
        });

        for (int i = 0; i < _toScatter.Count; i++)
            ScatterAndDestroy(_toScatter[i]);
    }

    private void FlushPendingLaunches()
    {
        for (int i = _pendingLaunches.Count - 1; i >= 0; i--)
        {
            var p = _pendingLaunches[i];
            if (!SkeletonHierarchy.IsAlive(p.Item) || p.FramesLeft <= 0)
            {
                _pendingLaunches.RemoveAt(i);
                continue;
            }
            if (p.Item.Has<RigidBodyComponent>() && p.Item.Get<RigidBodyComponent>() is { IsCreated: true } rb)
            {
                _bepu.SetVelocity(rb.Handle, new BodyVelocity(p.Linear, p.Angular));
                _pendingLaunches.RemoveAt(i);
            }
            else
            {
                _pendingLaunches[i] = p with { FramesLeft = p.FramesLeft - 1 };
            }
        }
    }

    /// <summary>Detaches and launches all children of <paramref name="parent"/> with inherited velocity + radial burst, then despawns it.</summary>
    public void ScatterAndDestroy(Entity parent, Vector3 extraImpulse = default)
    {
        if (!SkeletonHierarchy.IsAlive(parent) || !parent.Has<DestructibleComponent>()) return;
        ref var d = ref parent.Get<DestructibleComponent>();
        if (d.Destroyed) return;
        d.Destroyed = true;

        Vector3 baseVel = extraImpulse;
        if (parent.Has<CombatMovementComponent>())
            baseVel += parent.Get<CombatMovementComponent>().Velocity;
        var origin = parent.Has<TransformComponent>() ? parent.Get<TransformComponent>().Position : Vector3D<double>.Zero;
        float burst = MathF.Max(1.5f, d.ScatterSpeed * (d.Explosive ? 1.6f : 1f));

        // Gather direct children (and organ entities if this is a BodyComponent torso gib).
        _childrenScratch.Clear();
        if (parent.Has<ChildrenComponent>() && parent.Get<ChildrenComponent>().Entities is { } kids)
            foreach (var c in kids)
                if (SkeletonHierarchy.IsAlive(c)) _childrenScratch.Add(c);

        if (parent.Has<BodyComponent>() && parent.Get<BodyComponent>().OrganEntities is { } organs)
            foreach (var o in organs)
                if (SkeletonHierarchy.IsAlive(o) && !_childrenScratch.Contains(o)) _childrenScratch.Add(o);

        for (int i = 0; i < _childrenScratch.Count; i++)
        {
            var child = _childrenScratch[i];
            if (!SkeletonHierarchy.IsAlive(child)) continue;

            var worldMat = SkeletonHierarchy.ComputeWorldMatrix(child);
            var worldPos = worldMat.GetTranslation();
            if (SkeletonHierarchy.TryGetParent(child, out var p))
                _hierarchy.DetachChild(p, child);

            if (!child.Has<TransformComponent>()) AddComponent(child, new TransformComponent());
            ref var ct = ref child.Get<TransformComponent>();
            ct.Position = worldPos;
            if (!child.Has<TransformDirtyComponent>()) AddComponent(child, new TransformDirtyComponent());
            if (!child.Has<FloorItemComponent>()) AddComponent(child, new FloorItemComponent());

            if (!_looseBodies.TryLoosen(child) && !child.Has<RigidBodyComponent>())
            {
                AddComponent(child, new RigidBodyComponent
                {
                    ShapeKind = RigidBodyShapeKind.Box,
                    MotionKind = RigidBodyMotionKind.Dynamic,
                    Dimensions = new Vector3(0.22f, 0.22f, 0.22f),
                    Mass = 1.5f
                });
            }

            Vector3 radial = (worldPos - origin).ToFloat();
            if (radial.LengthSquared() < 1e-4f)
            {
                float ang = (i * 2.39996f) + Random.Shared.NextSingle();
                radial = new Vector3(MathF.Cos(ang), 0.35f, MathF.Sin(ang));
            }
            radial = Vector3.Normalize(radial);
            Vector3 launchVel = baseVel + radial * (burst * (0.65f + 0.7f * Random.Shared.NextSingle())) + Vector3.UnitY * (1.2f + Random.Shared.NextSingle() * 1.6f);
            Vector3 spin = new Vector3(Random.Shared.NextSingle() - 0.5f, Random.Shared.NextSingle() - 0.5f, Random.Shared.NextSingle() - 0.5f) * 10f;

            _pendingLaunches.Add((child, launchVel, spin, 5));
        }

        DespawnEntity(parent);
    }
}
