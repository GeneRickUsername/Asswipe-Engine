using System.Numerics;
using BepuPhysics;
using BepuUtilities;

namespace Asswipe.Shared.Physics;

public struct SimplePoseIntegratorCallbacks : IPoseIntegratorCallbacks
{
    public Vector3 Gravity;
    public float LinearDamping;
    public float AngularDamping;

    // Vectorized fields initialized in Initialize()
    private Vector3Wide _gravityWide;
    private Vector<float> _linearDampingDt;
    private Vector<float> _angularDampingDt;

    public SimplePoseIntegratorCallbacks(Vector3 gravity, float linearDamping = 0.03f, float angularDamping = 0.03f)
    {
        Gravity = gravity;
        LinearDamping = linearDamping;
        AngularDamping = angularDamping;
        _gravityWide = default;
        _linearDampingDt = default;
        _angularDampingDt = default;
    }

    public readonly AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;

    // Required interface member for substeps
    public readonly bool AllowSubstepsForUnconstrainedBodies => false;

    // Required interface member for kinematics integration setting
    public readonly bool IntegrateVelocityForKinematics => false;

    public void Initialize(Simulation simulation) { }

    // Prepare vectorized constants for the SIMD integration step
    public void PrepareForIntegration(float dt)
    {
        Vector3Wide.Broadcast(Gravity, out _gravityWide);
        _linearDampingDt = new Vector<float>(MathF.Pow(MathF.Max(0, 1 - LinearDamping), dt));
        _angularDampingDt = new Vector<float>(MathF.Pow(MathF.Max(0, 1 - AngularDamping), dt));
    }

    public void IntegrateVelocity(Vector<int> bodyIndices, Vector3Wide position, QuaternionWide orientation, BodyInertiaWide localInertia, Vector<int> integrationMask, int workerIndex, Vector<float> dt, ref BodyVelocityWide velocity)
    {
        // Apply linear damping and gravity acceleration
        velocity.Linear = velocity.Linear * _linearDampingDt + _gravityWide * dt;
        // Apply angular damping
        velocity.Angular = velocity.Angular * _angularDampingDt;
    }
}

