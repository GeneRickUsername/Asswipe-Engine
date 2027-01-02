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
/// <para>The small spaces (ships, towns) lie round the middle of the world. Seen from far round a planet they get a zero of their own, so what is in
/// them stays exact. Anything else that is too far off for floats keeps its exact place, and waits there until someone comes near.</para>
/// </summary>
public sealed class PhysicsPlaces(Simulation simulation)
{
    private readonly Dictionary<StaticHandle, Vector3D<double>> _statics = new();
    private readonly Dictionary<ConstraintHandle, Vector3D<double>> _tethers = new();

    private readonly Dictionary<BodyHandle, WorldPose> _far = new();
    private readonly List<BodyHandle> _gone = [];

    /// <summary>Further than this from zero along an axis (m) a body only waits: floats step by more than a centimetre there.</summary>
    public const float Furthest = 130_000f;
    /// <summary>How far the view has to be from the middle of the world before the small spaces get their own zero (m), and how far under the view they then
    /// lie in the simulation. That clears the ground and the whole sky/orbit above it, however the view stands.</summary>
    private const double Apart = 60_000, Over = 92_000;
    /// <summary>How much of down has to go along the axis the small spaces are on. Every up has an axis with more.</summary>
    private const float Along = 0.55f;

    /// <summary>Tells whether a place is in one of the small spaces, and how far those reach from the middle of the world (m). Null when there are none.</summary>
    public Func<Vector3D<double>, bool>? InSmall;
    public double SmallExtent;

    private Vector3? _over;

    /// <summary>The place in the world that is zero in the simulation, but for the small spaces when they have their own.</summary>
    public Vector3D<double> Origin { get; private set; }

    /// <summary>What counts as zero for a place: the small spaces may have another than the rest.</summary>
    public Vector3D<double> OriginFor(in Vector3D<double> world) =>
        _over is { } over && Near(world) && InSmall?.Invoke(world) == true ? -over.ToDouble() : Origin;

    private bool Near(in Vector3D<double> at) => Math.Max(Math.Abs(at.X), Math.Max(Math.Abs(at.Y), Math.Abs(at.Z))) <= SmallExtent;

    public Vector3 In(in Vector3D<double> world) => (world - OriginFor(world)).ToFloat();

    public Vector3D<double> Out(Vector3 local)
    {
        if (_over is { } over)
        {
            var small = local.ToDouble() - over.ToDouble();
            if (Near(small) && InSmall?.Invoke(small) == true) return small;
        }
        return Origin + local.ToDouble();
    }

    /// <summary>Where a body is. Exact for one that waits far off too.</summary>
    public WorldPose Of(BodyHandle handle)
    {
        var pose = simulation.Bodies[handle].Pose;
        return Waits(handle, pose.Position, out var at) ? at : Out(pose);
    }

    /// <summary>How many bodies wait far off.</summary>
    public int Waiting => _far.Count;

    /// <summary>Remembers the exact place a body was just put, if it is too far off for the simulation's floats.</summary>
    public void Put(BodyHandle handle, in WorldPose at)
    {
        if (IsFar(In(at.Position))) _far[handle] = at; else _far.Remove(handle);
    }

    private static bool IsFar(Vector3 local) => MathF.Max(MathF.Abs(local.X), MathF.Max(MathF.Abs(local.Y), MathF.Abs(local.Z))) > Furthest;

    // Handles are used again, and bodies get moved by others. One that isn't where it was left no longer waits.
    private bool Waits(BodyHandle handle, Vector3 local, out WorldPose at) => _far.TryGetValue(handle, out at) && In(at.Position) == local;

    /// <summary>Keeps what is too far off where it is. Before and after each step.</summary>
    internal void HoldFar()
    {
        ref var set = ref simulation.Bodies.ActiveSet;
        for (int i = 0; i < set.Count; i++)
        {
            ref var state = ref set.SolverStates[i];
            ref var pose = ref state.Motion.Pose;
            var handle = set.IndexToHandle[i];
            if (!IsFar(pose.Position)) { if (_far.Count > 0) _far.Remove(handle); continue; }
            // A step may have pushed it a little. Further than that, someone else put it there.
            if (!_far.TryGetValue(handle, out var at) || Vector3.DistanceSquared(In(at.Position), pose.Position) > 16f) _far[handle] = at = Out(pose);
            pose = In(at);
            state.Motion.Velocity = default;
        }
        if (_far.Count == 0) return;
        _gone.Clear();
        foreach (var handle in _far.Keys) if (!simulation.Bodies.BodyExists(handle)) _gone.Add(handle);
        foreach (var handle in _gone) _far.Remove(handle);
    }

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

    /// <summary>Moves and rotates an existing static collider (e.g. a hinged door leaf) and updates its broadphase bounds.</summary>
    public void UpdateStaticPose(StaticHandle handle, in Vector3D<double> at, Quaternion turn)
    {
        if (!simulation.Statics.StaticExists(handle)) return;
        _statics[handle] = at;
        var shape = simulation.Statics[handle].Shape;
        simulation.Statics.ApplyDescription(handle, new StaticDescription(new RigidPose(In(at), Quaternion.Normalize(turn)), shape));
    }

    /// <summary>Remembers the world place a tether pulls to.</summary>
    public void Tether(ConstraintHandle handle, in Vector3D<double> to) => _tethers[handle] = to;

    /// <summary>A constraint is gone, and its handle may come back as another one.</summary>
    public void Forget(ConstraintHandle handle) => _tethers.Remove(handle);

    /// <summary>Counts from another place from now on. Nothing moves in the world, wakes up or loses its contacts.</summary>
    /// <param name="up">Away from the ground there, for where the small spaces go when they are far off. +Y when left out.</param>
    public void MoveTo(in Vector3D<double> origin, Vector3 up = default)
    {
        var next = OverFrom(origin, up == Vector3.Zero ? Vector3.UnitY : up);
        if (origin == Origin && next == _over) return;

        // Where everything is, before zero moves.
        var bodies = simulation.Bodies;
        var places = new List<(BodyHandle Handle, WorldPose At)>();
        for (int s = 0; s < bodies.Sets.Length; s++)
        {
            ref var set = ref bodies.Sets[s];
            if (!set.Allocated) continue;
            for (int i = 0; i < set.Count; i++)
            {
                var (handle, pose) = (set.IndexToHandle[i], set.SolverStates[i].Motion.Pose);
                places.Add((handle, Waits(handle, pose.Position, out var at) ? at : Out(pose)));
            }
        }
        (Origin, _over) = (origin, next);

        _far.Clear();
        foreach (var (handle, at) in places)
        {
            Put(handle, at);
            var location = bodies.HandleToLocation[handle.Value];
            bodies.Sets[location.SetIndex].SolverStates[location.Index].Motion.Pose.Position = In(at.Position);
            bodies.UpdateBounds(handle);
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

    private Vector3? OverFrom(in Vector3D<double> origin, Vector3 up)
    {
        if (InSmall == null || SmallExtent <= 0 || Math.Max(Math.Abs(origin.X), Math.Max(Math.Abs(origin.Y), Math.Abs(origin.Z))) < Apart) return null;
        // Put small spaces underground along -up so nothing flying in the atmosphere or low orbit overhead collides with them.
        // Stays on its axis while that will do, so that not everything in the small spaces moves all the time.
        var down = -up;
        if (_over is { } now && Vector3.Dot(now, down) >= Along * (float)Over) return now;
        var size = Vector3.Abs(down);
        var axis = size.Y >= size.X && size.Y >= size.Z ? new Vector3(0, MathF.Sign(down.Y), 0) : size.X >= size.Z ? new Vector3(MathF.Sign(down.X), 0, 0) : new Vector3(0, 0, MathF.Sign(down.Z));
        return axis * (float)Over;
    }
}
