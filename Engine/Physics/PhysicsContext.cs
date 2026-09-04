using BepuPhysics;
using BepuUtilities;
using BepuUtilities.Memory;

namespace Asswipe.Engine.Physics;

public sealed class PhysicsContext : IDisposable
{
    public BufferPool BufferPool { get; }
    public ThreadDispatcher ThreadDispatcher { get; }
    public Simulation Simulation { get; }

    public PhysicsContext()
    {
        BufferPool = new BufferPool();
        ThreadDispatcher = new ThreadDispatcher(Environment.ProcessorCount);

        Simulation = Simulation.Create(
            BufferPool,
            new SimpleNarrowPhaseCallbacks(),
            new PointAttractionPoseIntegratorCallbacks(attractionStrength: 9.81f * 0.5f, linearDamping: 0.03f, angularDamping: 0.03f),
            new SolveDescription(8, 1)
        );
    }

    public void Update(float dt)
    {
        Simulation.Timestep(dt, ThreadDispatcher);
    }

    public void Dispose()
    {
        Simulation.Dispose();
        ThreadDispatcher.Dispose();
        BufferPool.Clear();
    }
}