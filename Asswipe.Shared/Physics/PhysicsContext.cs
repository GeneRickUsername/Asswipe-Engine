using BepuPhysics;
using BepuUtilities;
using BepuUtilities.Memory;

namespace Asswipe.Shared.Physics;

/// <summary>How many threads a physics step uses.</summary>
public enum PhysicsThreading
{
    /// <summary>One while few bodies move, all of them for a crowd (<see cref="PhysicsContext.ThreadsFromBodies"/>).</summary>
    Auto,
    One,
    All
}

public sealed class PhysicsContext : EngineClass, IDisposable
{
    public BufferPool BufferPool { get; }
    public ThreadDispatcher ThreadDispatcher { get; }
    public Simulation Simulation { get; }

    public PhysicsThreading Threading { get; set; } = PhysicsThreading.Auto;

    /// <summary>With <see cref="PhysicsThreading.Auto"/>, this many awake bodies are worth more than one thread.</summary>
    public int ThreadsFromBodies { get; set; } = 64;

    /// <summary>The next step uses more than one thread.</summary>
    public bool Threaded => Threading == PhysicsThreading.All || Threading == PhysicsThreading.Auto && Simulation.Bodies.ActiveSet.Count >= ThreadsFromBodies;

    /// <summary>Where the simulation counts from: its positions are floats near the player, not places in the world.</summary>
    public PhysicsPlaces Places { get; }

    /// <summary>Same-group contact filter shared with the narrow phase (ragdoll bodies of one character).</summary>
    public BodyCollisionGroups CollisionGroups { get; } = new();

    // Direct referenceable callbacks struct for direct frame updates
    public PlanetGravityPoseIntegratorCallbacks GravityCallbacks;

    public PhysicsContext()
    {
        BufferPool = new BufferPool();
        // Reserve 2 cores for the main/Vulkan render threads so Bepu never oversubscribes or starves rendering.
        ThreadDispatcher = new ThreadDispatcher(Math.Clamp(Environment.ProcessorCount - 2, 2, 8));

        GravityCallbacks = new PlanetGravityPoseIntegratorCallbacks(linearDamping: 0.01f, angularDamping: 0.01f);

        // Bepu copies GravityCallbacks during Simulation.Create, 
        // but we can query it via the generic PoseIntegrator if using PoseIntegrator<T>
        // 2 substeps x 2 velocity iterations: same solver budget as (4, 1) while doubling effective
        // integration rate to 120 Hz, keeping high-mass-ratio articulated ragdolls rock-solid.
        Simulation = Simulation.Create(
            BufferPool,
            new SimpleNarrowPhaseCallbacks(CollisionGroups),
            GravityCallbacks,
            new SolveDescription(2, 2)
        );
        Places = new PhysicsPlaces(Simulation);
    }

    /// <summary>Before each step, with its length (s): the time to push bodies.</summary>
    public event Action<float>? Stepping;

    public double LastSolverMs { get; private set; }

    public void Update(float dt)
    {
        Stepping?.Invoke(dt);
        GravityCallbacks.Origin = Places.Origin;
        // Sync our local GravityCallbacks struct state into Bepu's generic PoseIntegrator
        if (Simulation.PoseIntegrator is PoseIntegrator<PlanetGravityPoseIntegratorCallbacks> poseIntegrator)
        {
            poseIntegrator.Callbacks = GravityCallbacks;
        }

        SanitizeActiveBodies();
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        Simulation.Timestep(dt, Threaded ? ThreadDispatcher : null);
        LastSolverMs = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        SanitizeActiveBodies();
    }

    private const float MaxBodyLinearSpeed = 60f;
    private const float MaxBodyAngularSpeed = 35f;
    private const float MaxBodyLocalCoord = 500_000f;

    /// <summary>
    /// Guards every active dynamic body against NaN/Infinity poses, extreme coordinates, and runaway velocities
    /// that can corrupt Bepu's broadphase BVH tree and trigger an uncatchable stack overflow.
    /// </summary>
    private void SanitizeActiveBodies()
    {
        ref var activeSet = ref Simulation.Bodies.ActiveSet;
        int count = activeSet.Count;
        const float maxLinSq = MaxBodyLinearSpeed * MaxBodyLinearSpeed;
        const float maxAngSq = MaxBodyAngularSpeed * MaxBodyAngularSpeed;

        for (int i = 0; i < count; i++)
        {
            ref var state = ref activeSet.SolverStates[i];
            if (state.Inertia.Local.InverseMass <= 0f) continue; // kinematic

            ref var pose = ref state.Motion.Pose;
            ref var vel = ref state.Motion.Velocity;

            bool badPose = !float.IsFinite(pose.Position.X) || !float.IsFinite(pose.Position.Y) || !float.IsFinite(pose.Position.Z)
                        || MathF.Abs(pose.Position.X) > MaxBodyLocalCoord
                        || MathF.Abs(pose.Position.Y) > MaxBodyLocalCoord
                        || MathF.Abs(pose.Position.Z) > MaxBodyLocalCoord;
            if (badPose)
            {
                pose.Position = System.Numerics.Vector3.Zero;
                vel.Linear = System.Numerics.Vector3.Zero;
                vel.Angular = System.Numerics.Vector3.Zero;
                Simulation.Bodies.UpdateBounds(activeSet.IndexToHandle[i]);
            }

            bool badOri = !float.IsFinite(pose.Orientation.X) || !float.IsFinite(pose.Orientation.Y)
                       || !float.IsFinite(pose.Orientation.Z) || !float.IsFinite(pose.Orientation.W)
                       || pose.Orientation.LengthSquared() < 1e-6f;
            if (badOri)
            {
                pose.Orientation = System.Numerics.Quaternion.Identity;
                vel.Angular = System.Numerics.Vector3.Zero;
            }

            if (!float.IsFinite(vel.Linear.X) || !float.IsFinite(vel.Linear.Y) || !float.IsFinite(vel.Linear.Z))
                vel.Linear = System.Numerics.Vector3.Zero;
            else
            {
                float linSq = vel.Linear.LengthSquared();
                if (linSq > maxLinSq) vel.Linear *= MaxBodyLinearSpeed / MathF.Sqrt(linSq);
            }

            if (!float.IsFinite(vel.Angular.X) || !float.IsFinite(vel.Angular.Y) || !float.IsFinite(vel.Angular.Z))
                vel.Angular = System.Numerics.Vector3.Zero;
            else
            {
                float angSq = vel.Angular.LengthSquared();
                if (angSq > maxAngSq) vel.Angular *= MaxBodyAngularSpeed / MathF.Sqrt(angSq);
            }
        }
    }

    public void Dispose()
    {
        Simulation.Dispose();
        ThreadDispatcher.Dispose();
        BufferPool.Clear();
    }
}
