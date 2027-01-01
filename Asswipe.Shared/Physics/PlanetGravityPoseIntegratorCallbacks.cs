using System.Numerics;
using Silk.NET.Maths;

using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Gravity;
using BepuPhysics;
using BepuUtilities;

namespace Asswipe.Shared.Physics;

public struct PlanetGravityPoseIntegratorCallbacks : IPoseIntegratorCallbacks
{
    public float LinearDamping;
    public float AngularDamping;

    /// <summary>What pulls, and where. Nothing until the client's GravitySystem hands over its own.</summary>
    public GravityField Field;

    /// <summary>What 1 g does to a loose thing (m/s²).</summary>
    public float Acceleration;

    /// <summary>Where the simulation's places are in the world. Null while it counts from the middle of the world.</summary>
    public PhysicsPlaces? Places;

    private Vector<float> _linearDampingDt;
    private Vector<float> _angularDampingDt;

    public PlanetGravityPoseIntegratorCallbacks(float linearDamping = 0.03f, float angularDamping = 0.03f)
    {
        LinearDamping = linearDamping;
        AngularDamping = angularDamping;
        Field = new GravityField();
        Acceleration = 9.81f;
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

    public void IntegrateVelocity(
        Vector<int> bodyIndices,
        Vector3Wide position,
        QuaternionWide orientation,
        BodyInertiaWide localInertia,
        Vector<int> integrationMask,
        int workerIndex,
        Vector<float> dt,
        ref BodyVelocityWide velocity)
    {
        // Each body asks for itself: what pulls it depends on where it is.
        Vector3Wide accumulatedAccel = default;
        for (int lane = 0; lane < Vector<int>.Count; lane++)
        {
            if (integrationMask[lane] == 0) continue;
            Vector3Wide.ReadSlot(ref position, lane, out var at);
            Vector3Wide.ReadSlot(ref velocity.Linear, lane, out var moves);
            var place = Places?.Out(at) ?? at.ToDouble();
            Vector3Wide.WriteSlot(Field.At(place, moves) * Acceleration + Field.DriftAt(place, moves), lane, ref accumulatedAccel);
        }

        // Apply linear damping and accumulated gravity velocity change (a * dt)
        Vector3Wide.Scale(accumulatedAccel, dt, out var velocityDelta);
        velocity.Linear = velocity.Linear * _linearDampingDt + velocityDelta;
        velocity.Angular = velocity.Angular * _angularDampingDt;
    }

    /// <summary>Gravity acceleration at a place in the world, the same field the integrator applies.</summary>
    public readonly Vector3 GravityAt(in Vector3D<double> position) => Field.At(position) * Acceleration;
}
