using System.Numerics;

using BepuPhysics;
using BepuUtilities;

namespace Asswipe.Shared.Physics;

public struct PointAttractionPoseIntegratorCallbacks : IPoseIntegratorCallbacks
{
    public float AttractionStrength;
    public float LinearDamping;
    public float AngularDamping;

    private Vector<float> _linearDampingDt;
    private Vector<float> _angularDampingDt;

    public PointAttractionPoseIntegratorCallbacks(float attractionStrength = 9.81f, float linearDamping = 0.03f, float angularDamping = 0.03f)
    {
        AttractionStrength = attractionStrength;
        LinearDamping = linearDamping;
        AngularDamping = angularDamping;
        _linearDampingDt = default;
        _angularDampingDt = default;
    }

    public readonly AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
    public readonly bool AllowSubstepsForUnconstrainedBodies => false;
    public readonly bool IntegrateVelocityForKinematics => false;

    public void Initialize(Simulation simulation) { }

    public void PrepareForIntegration(float dt)
    {
        _linearDampingDt = new Vector<float>(MathF.Pow(MathF.Max(0, 1 - LinearDamping), dt));
        _angularDampingDt = new Vector<float>(MathF.Pow(MathF.Max(0, 1 - AngularDamping), dt));
    }

    public void IntegrateVelocity(Vector<int> bodyIndices, Vector3Wide position, QuaternionWide orientation, BodyInertiaWide localInertia, Vector<int> integrationMask, int workerIndex, Vector<float> dt, ref BodyVelocityWide velocity)
    {
        // Compute direction vector to origin (0,0,0) per SIMD lane
        Vector3Wide.Negate(position, out var directionToOrigin);
        Vector3Wide.Length(directionToOrigin, out var distance);

        // Compute normalized direction
        Vector3Wide.Scale(directionToOrigin, Vector<float>.One / Vector.Max(new Vector<float>(1e-5f), distance), out var normalizedDir);

        // Acceleration = direction * strength * dt
        Vector3Wide.Scale(normalizedDir, new Vector<float>(AttractionStrength) * dt, out var acceleration);

        // Apply linear damping and point attraction acceleration
        velocity.Linear = velocity.Linear * _linearDampingDt + acceleration;
        velocity.Angular = velocity.Angular * _angularDampingDt;
    }
}
