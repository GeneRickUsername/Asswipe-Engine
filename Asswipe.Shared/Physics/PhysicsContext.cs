using BepuPhysics;
using BepuUtilities;
using BepuUtilities.Memory;

namespace Asswipe.Shared.Physics;

public sealed class PhysicsContext : EngineClass, IDisposable
{
    public BufferPool BufferPool { get; }
    public ThreadDispatcher ThreadDispatcher { get; }
    public Simulation Simulation { get; }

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

    public void Update(float dt)
    {
        GravityCallbacks.Origin = Places.Origin;
        // Sync our local GravityCallbacks struct state into Bepu's generic PoseIntegrator
        if (Simulation.PoseIntegrator is PoseIntegrator<PlanetGravityPoseIntegratorCallbacks> poseIntegrator)
        {
            poseIntegrator.Callbacks = GravityCallbacks;
        }

        Simulation.Timestep(dt, ThreadDispatcher);
    }

    public void Dispose()
    {
        Simulation.Dispose();
        ThreadDispatcher.Dispose();
        BufferPool.Clear();
    }
}
