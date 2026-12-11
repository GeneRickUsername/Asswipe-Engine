using Asswipe.Engine;
using BepuPhysics;
using BepuUtilities.Memory;
using BepuUtilities;

namespace Asswipe.Shared.Physics;

public sealed class PhysicsContext : EngineClass, IDisposable
{
    public BufferPool BufferPool { get; }
    public ThreadDispatcher ThreadDispatcher { get; }
    public Simulation Simulation { get; }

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
            // 4 substeps: ragdoll joints are springs at 120 Hz (see BepuPhysicsSystem.Ragdoll), which a single 60 Hz solve
            // cannot hold; at 1 substep and 30 Hz a falling body's sockets stretched 3 to 4 cm (a limb shifted off its joint).
            new SolveDescription(8, 4)
        );
    }

    public void Update(float dt)
    {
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
