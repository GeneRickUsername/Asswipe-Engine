using System.Numerics;
using Asswipe.Engine.Extensions;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Constraints;
using Silk.NET.Maths;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Where the simulation counts from, and the exact places of what stays put in it. The simulation has floats, which are only fine near their
/// own zero, so that zero moves along with whoever is looking.
/// </summary>
public sealed class PhysicsPlaces(Simulation simulation)
{
    private readonly Dictionary<StaticHandle, Vector3D<double>> _statics = new();
    private readonly Dictionary<ConstraintHandle, Vector3D<double>> _tethers = new();

    /// <summary>The place in the world that is zero in the simulation.</summary>
    public Vector3D<double> Origin { get; private set; }

    public Vector3 In(in Vector3D<double> world) => (world - Origin).ToFloat();

    public Vector3D<double> Out(Vector3 local) => Origin + local.ToDouble();

    public RigidPose In(in WorldPose world) => new(In(world.Position), world.Orientation);

    public WorldPose Out(in RigidPose local) => new(Out(local.Position), local.Orientation);

    public StaticHandle AddStatic(in Vector3D<double> at, Quaternion turn, TypedIndex shape)
    {
        var handle = simulation.Statics.Add(new StaticDescription(new RigidPose(In(at), turn), shape));
        _statics[handle] = at;
        return handle;
    }

    public void RemoveStatic(StaticHandle handle)
    {
        _statics.Remove(handle);
        simulation.Statics.Remove(handle);
    }

    /// <summary>Remembers the world place a tether pulls to.</summary>
    public void Tether(ConstraintHandle handle, in Vector3D<double> to) => _tethers[handle] = to;

    /// <summary>A constraint is gone, and its handle may come back as another one.</summary>
    public void Forget(ConstraintHandle handle) => _tethers.Remove(handle);

    /// <summary>Counts from another place from now on. Nothing moves in the world, wakes up or loses its contacts.</summary>
    public void MoveTo(in Vector3D<double> origin)
    {
        if (origin == Origin) return;
        var by = Origin - origin;
        Origin = origin;

        var bodies = simulation.Bodies;
        for (int s = 0; s < bodies.Sets.Length; s++)
        {
            ref var set = ref bodies.Sets[s];
            if (!set.Allocated) continue;
            for (int i = 0; i < set.Count; i++)
            {
                ref var position = ref set.SolverStates[i].Motion.Pose.Position;
                position = (position.ToDouble() + by).ToFloat();
                bodies.UpdateBounds(set.IndexToHandle[i]);
            }
        }
        foreach (var (handle, at) in _statics)
        {
            simulation.Statics[handle].Pose.Position = In(at);
            simulation.Statics.UpdateBounds(handle);
        }
        foreach (var (handle, to) in _tethers)
        {
            simulation.Solver.GetDescription(handle, out OneBodyLinearServo pull);
            pull.Target = In(to);
            simulation.Solver.ApplyDescriptionWithoutWaking(handle, pull);
        }
    }
}
