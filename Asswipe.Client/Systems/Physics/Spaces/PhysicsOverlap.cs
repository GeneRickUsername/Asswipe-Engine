using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities;

namespace Asswipe.Systems.Physics.Spaces;

/// <summary>Collect first. Never mutate the broad phase while traversing it.</summary>
internal struct PhysicsOverlap(List<CollidableReference> hits) : IBreakableForEach<CollidableReference>
{
    public bool LoopBody(CollidableReference hit)
    {
        hits.Add(hit);
        return true;
    }

    public static void Find(Simulation simulation, Vector3 center, Vector3 half, List<CollidableReference> results)
    {
        results.Clear();
        var collect = new PhysicsOverlap(results);
        var min = center - half;
        var max = center + half;
        simulation.BroadPhase.GetOverlaps(min, max, ref collect);
    }
}
