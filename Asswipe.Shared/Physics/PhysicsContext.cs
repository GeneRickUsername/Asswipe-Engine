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

    /// <summary>With <see cref="PhysicsThreading.Auto"/>, this many awake bodies are worth more than one thread. Below it, handing
    /// out the work takes longer than doing it.</summary>
    public int ThreadsFromBodies { get; set; } = 400;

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
        ThreadDispatcher = new ThreadDispatcher(Environment.ProcessorCount);

        GravityCallbacks = new PlanetGravityPoseIntegratorCallbacks(linearDamping: 0.01f, angularDamping: 0.01f);

        // Bepu copies GravityCallbacks during Simulation.Create, 
        // but we can query it via the generic PoseIntegrator if using PoseIntegrator<T>
        Simulation = Simulation.Create(
            BufferPool,
            new SimpleNarrowPhaseCallbacks(CollisionGroups),
            GravityCallbacks,
            new SolveDescription(8, 1)
        );
        Places = new PhysicsPlaces(Simulation);
    }

    /// <summary>Before each step, with its length (s): the time to push bodies.</summary>
    public event Action<float>? Stepping;

    public void Update(float dt)
    {
        Stepping?.Invoke(dt);
        GravityCallbacks.Origin = Places.Origin;
        // Sync our local GravityCallbacks struct state into Bepu's generic PoseIntegrator
        if (Simulation.PoseIntegrator is PoseIntegrator<PlanetGravityPoseIntegratorCallbacks> poseIntegrator)
        {
            poseIntegrator.Callbacks = GravityCallbacks;
        }

        Simulation.Timestep(dt, Threaded ? ThreadDispatcher : null);
    }

    public void Dispose()
    {
        Simulation.Dispose();
        ThreadDispatcher.Dispose();
        BufferPool.Clear();
    }
}
