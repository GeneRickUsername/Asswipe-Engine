using System.Numerics;
using Asswipe.Shared.Systems.Cars;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;

namespace Asswipe.Systems.Physics.Spaces;

internal sealed class VehicleContacts
{
    public Simulation Simulation = default!;
    public readonly Dictionary<CollidableReference, int> Owners = [];
    public int Target;
    public float TargetDepth;
    public Vector3 TargetOffset, Normal;
    public float Depth;
    public Vector3 Offset;

    // Use the deepest contact to attribute the net chassis impulse once per substep.
    public void Record(CarSpaceSystem.Build build, Quaternion turn, Vector3 impulse)
    {
        var inverse = Quaternion.Conjugate(turn);
        var local = Vector3.Transform(Offset, inverse) + build.Layout.Center;
        foreach (var fixture in build.Body.Fixtures)
        {
            var off = Vector3.Abs(Vector3.Transform(local - fixture.Center, Quaternion.Conjugate(fixture.Turn)));
            var half = fixture.Size * 0.5f + new Vector3(0.01f);
            if (off.X > half.X || off.Y > half.Y || off.Z > half.Z) continue;
            fixture.Pushed += Vector3.Transform(impulse, inverse);
            return;
        }
        if (build.Layout.CornerCells.Count == 0) return;
        int nearest = 0;
        float best = float.MaxValue;
        for (int i = 0; i < build.Layout.Corners.Count; i++)
        {
            float distance = Vector3.DistanceSquared(local, build.Layout.Corners[i]);
            if (distance < best) (nearest, best) = (i, distance);
        }
        var cell = build.Layout.CornerCells[nearest];
        build.Body.Struck[cell] = build.Body.Struck.GetValueOrDefault(cell) + impulse;
    }
}

internal struct VehicleCallbacks(VehicleContacts contact) : INarrowPhaseCallbacks
{
    public void Initialize(Simulation simulation) => contact.Simulation = simulation;
    public bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin) =>
        a.Mobility == CollidableMobility.Dynamic || b.Mobility == CollidableMobility.Dynamic;
    public bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => true;
    public bool ConfigureContactManifold<T>(int workerIndex, CollidablePair pair, ref T manifold, out PairMaterialProperties material)
        where T : unmanaged, IContactManifold<T>
    {
        material = new PairMaterialProperties(0.7f, 2f, new SpringSettings(30, 1));
        bool first = pair.A.Mobility == CollidableMobility.Dynamic;
        int target = contact.Owners.GetValueOrDefault(first ? pair.B : pair.A);
        for (int i = 0; i < manifold.Count; i++)
        {
            manifold.GetContact(i, out var offset, out var normal, out var depth, out _);
            if (!first)
            {
                var bodies = contact.Simulation.Bodies;
                offset += bodies[pair.A.BodyHandle].Pose.Position - bodies[pair.B.BodyHandle].Pose.Position;
                normal = -normal;
            }
            if (target > 0 && depth > contact.TargetDepth)
                (contact.Target, contact.TargetDepth, contact.TargetOffset, contact.Normal) = (target, depth, offset, normal);
            if (depth > contact.Depth) (contact.Depth, contact.Offset) = (depth, offset);
        }
        return true;
    }
    public bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold) => true;
    public void Dispose() { }
}
