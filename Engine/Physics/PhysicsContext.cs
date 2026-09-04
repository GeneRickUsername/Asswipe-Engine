using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuUtilities;
using BepuUtilities.Memory;

namespace Asswipe.Engine.Physics;

// Minimal pose integrator callback for gravity and damping
public struct SimplePoseIntegratorCallbacks : IPoseIntegratorCallbacks
{
    public Vector3 Gravity;
    public float LinearDamping;
    public float AngularDamping;

    public SimplePoseIntegratorCallbacks(Vector3 gravity, float linearDamping = 0.03f, float angularDamping = 0.03f)
    {
        Gravity = gravity;
        LinearDamping = linearDamping;
        AngularDamping = angularDamping;
    }

    public readonly AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonorientational;
    public readonly bool AllowSubsteppingForTwist => false;
    public readonly bool IntegrateVelocityForLethargicBodies => false;

    public void Initialize(Simulation simulation) { }

    public void PrepareForIntegration(float dt) { }

    public void IntegrateVelocity(int bodyIndex, int isolateInBundle, int subGroupIndex, Vector3 widePosition, Quaternion wideOrientation, BodyInertia wideInertia, int bodyIndexInBundle, Vector3 wideLinearVelocity, Vector3 wideAngularVelocity, out Vector3 integratedLinearVelocity, out Vector3 integratedAngularVelocity)
    {
        integratedLinearVelocity = wideLinearVelocity * MathF.Pow(1f - LinearDamping, dt) + Gravity * dt;
        integratedAngularVelocity = wideAngularVelocity * MathF.Pow(1f - AngularDamping, dt);
    }
}

// Minimal narrow phase callback for standard contact response
public struct SimpleNarrowPhaseCallbacks : INarrowPhaseCallbacks
{
    public void Initialize(Simulation simulation) { }
    public readonly bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin) => true;
    public readonly bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => true;
    public readonly bool ConfigureContactManifold<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold, out PairMaterialProperties pairMaterial) where TManifold : unmanaged, IContactManifold<TManifold>
    {
        pairMaterial.FrictionCoefficient = 1f;
        pairMaterial.MaximumRecoveryVelocity = 2f;
        pairMaterial.SpringSettings = new SpringSettings(30, 1);
        return true;
    }
    public readonly bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold, out PairMaterialProperties pairMaterial)
    {
        pairMaterial.FrictionCoefficient = 1f;
        pairMaterial.MaximumRecoveryVelocity = 2f;
        pairMaterial.SpringSettings = new SpringSettings(30, 1);
        return true;
    }
    public void Dispose() { }
}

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
            new SimplePoseIntegratorCallbacks(new Vector3(0, -9.81f, 0)),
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