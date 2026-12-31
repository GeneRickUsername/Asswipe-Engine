using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Craft;
using Silk.NET.Maths;

namespace Asswipe.Shared.Craft;

/// <summary>
/// Shared continuous point-to-point structural frame builder used both in-game (holding <c>FrameTubes</c> / <c>MetalRod</c>)
/// and in the Factory Floor. Snaps beam endpoints to existing <see cref="FrameGraph"/> nodes within <see cref="NodeSnapRadius"/>
/// or spawns a new continuous <see cref="FrameGraphComponent"/> vehicle chassis entity on bare ground.
/// </summary>
public static class CraftFrameBuilder
{
    public const float NodeSnapRadius = 0.28f;
    public const float MinBeamLength = 0.12f;
    public const float MaxBeamLength = 4.5f;

    public readonly record struct SnapResult(Entity FrameEntity, int NodeIndex, Vector3D<double> WorldPoint, bool SnappedToNode);

    /// <summary>Finds the nearest existing <see cref="FrameGraph"/> node within <paramref name="snapRadius"/> of <paramref name="worldPoint"/>.</summary>
    public static SnapResult FindNearestNode(Arch.Core.World world, Vector3D<double> worldPoint, float snapRadius = NodeSnapRadius)
    {
        var query = new QueryDescription().WithAll<FrameGraphComponent, TransformComponent>();
        Entity bestEnt = Entity.Null;
        int bestNode = -1;
        Vector3D<double> bestWorld = worldPoint;
        double bestDistSq = snapRadius * snapRadius;

        world.Query(in query, (Entity e, ref FrameGraphComponent fg, ref TransformComponent t) =>
        {
            var graph = CraftDesign.ResolveFrame(ref fg);
            if (graph == null) return;
            var rot = t.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(t.Rotation) : Quaternion.Identity;
            for (int i = 0; i < graph.Nodes.Count; i++)
            {
                var nodeW = t.Position + Vector3.Transform(graph.Nodes[i].Position, rot).ToDouble();
                double dSq = (nodeW - worldPoint).LengthSquared;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestEnt = e;
                    bestNode = i;
                    bestWorld = nodeW;
                }
            }
        });

        return new SnapResult(bestEnt, bestNode, bestWorld, bestEnt != Entity.Null);
    }

    /// <summary>
    /// Places a continuous structural beam between <paramref name="worldA"/> and <paramref name="worldB"/>.
    /// Attaches to an existing <see cref="FrameGraphComponent"/> if either endpoint snaps to (or specifies) one;
    /// otherwise creates a new vehicle chassis entity anchored at <paramref name="worldA"/>.
    /// </summary>
    public static bool TryPlaceBeam(
        Arch.Core.World world,
        Vector3D<double> worldA,
        Vector3D<double> worldB,
        BeamProfile profile,
        out Entity targetEntity,
        out int beamIndex,
        Entity preferredFrame = default,
        float radius = 0.045f,
        HullMaterialKind material = HullMaterialKind.StructuralSteel)
    {
        targetEntity = Entity.Null;
        beamIndex = -1;

        double len = (worldB - worldA).Length;
        if (len < MinBeamLength || len > MaxBeamLength) return false;

        var snapA = FindNearestNode(world, worldA);
        var snapB = FindNearestNode(world, worldB);

        Entity frameEnt = snapA.SnappedToNode ? snapA.FrameEntity
            : snapB.SnappedToNode ? snapB.FrameEntity
            : (preferredFrame != Entity.Null && world.IsAlive(preferredFrame) && world.Has<FrameGraphComponent>(preferredFrame) ? preferredFrame : Entity.Null);

        if (frameEnt == Entity.Null)
        {
            var graph = new FrameGraph();
            beamIndex = graph.AddBeam(Vector3.Zero, (worldB - worldA).ToFloat(), radius, profile, material, materialSlot: 4, climbable: true);

            var comp = new FrameGraphComponent { Graph = graph, Collide = true };
            CraftDesign.SyncFrameData(ref comp);
            frameEnt = world.Create(
                new TransformComponent { Position = worldA, Rotation = Quaternion.Identity, Scale = Vector3.One },
                comp);
            targetEntity = frameEnt;
            return beamIndex >= 0;
        }

        ref var fg = ref frameEnt.Get<FrameGraphComponent>();
        var existing = CraftDesign.ResolveFrame(ref fg);
        if (existing == null) return false;

        var tf = frameEnt.Get<TransformComponent>();
        var invRot = Quaternion.Inverse(tf.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(tf.Rotation) : Quaternion.Identity);
        Vector3 localA = Vector3.Transform((snapA.WorldPoint - tf.Position).ToFloat(), invRot);
        Vector3 localB = Vector3.Transform((snapB.WorldPoint - tf.Position).ToFloat(), invRot);

        beamIndex = existing.AddBeam(localA, localB, radius, profile, material, materialSlot: 4, climbable: true);
        if (beamIndex < 0) return false;
        CraftDesign.SyncFrameData(ref fg);
        targetEntity = frameEnt;
        return true;
    }
}
