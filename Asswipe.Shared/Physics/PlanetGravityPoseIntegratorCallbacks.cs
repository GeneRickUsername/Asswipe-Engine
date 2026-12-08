using System.Numerics;

using BepuPhysics;
using BepuUtilities;

namespace Asswipe.Shared.Physics;

public struct PlanetGravityPoseIntegratorCallbacks : IPoseIntegratorCallbacks
{
    public float LinearDamping;
    public float AngularDamping;

    // Buffer containing active planet positions/masses for the current frame
    public PlanetGravityData[] Planets;
    public int ActivePlanetCount;

    /// <summary>
    /// Uniform gravity (m/s²) used when no planet is active, e.g. flat arena maps. Without it ragdolls would float.
    /// </summary>
    public Vector3 FallbackGravity;

    private Vector<float> _linearDampingDt;
    private Vector<float> _angularDampingDt;

    public PlanetGravityPoseIntegratorCallbacks(float linearDamping = 0.03f, float angularDamping = 0.03f)
    {
        LinearDamping = linearDamping;
        AngularDamping = angularDamping;
        Planets = Array.Empty<PlanetGravityData>();
        ActivePlanetCount = 0;
        FallbackGravity = new Vector3(0f, -9.81f, 0f);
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
        // Vectorized accumulation for linear acceleration across SIMD lanes
        Vector3Wide accumulatedAccel = default;

        if (ActivePlanetCount > 0)
        {
            for (int p = 0; p < ActivePlanetCount; p++)
            {
                ref readonly var planet = ref Planets[p];

                // Broadcast planet center to SIMD wide vectors
                Vector3Wide planetCenter;
                planetCenter.X = new Vector<float>(planet.Center.X);
                planetCenter.Y = new Vector<float>(planet.Center.Y);
                planetCenter.Z = new Vector<float>(planet.Center.Z);

                // Vector towards planet center: planetCenter - bodyPosition
                Vector3Wide.Subtract(planetCenter, position, out var dirToPlanet);
                Vector3Wide.Length(dirToPlanet, out var distance);

                // Safeguard against divide-by-zero at planet core
                Vector<float> safeDistance = Vector.Max(new Vector<float>(1e-4f), distance);

                // Normalize direction
                Vector3Wide.Scale(dirToPlanet, Vector<float>.One / safeDistance, out var normalizedDir);

                // Constant surface gravity approximation or inverse-square law:
                // Option A: Constant gravity strength towards planet center
                Vector<float> accelMag = new Vector<float>(planet.GravitationalParameter);

                // Option B (Uncomment for Inverse-Square Gravity G*M / r^2):
                // Vector<float> accelMag = new Vector<float>(planet.GravitationalParameter) / (safeDistance * safeDistance);

                // Accumulate acceleration: direction * gravityMagnitude
                Vector3Wide.Scale(normalizedDir, accelMag, out var planetAccel);
                Vector3Wide.Add(accumulatedAccel, planetAccel, out accumulatedAccel);
            }
        }

        else
        {
            accumulatedAccel.X = new Vector<float>(FallbackGravity.X);
            accumulatedAccel.Y = new Vector<float>(FallbackGravity.Y);
            accumulatedAccel.Z = new Vector<float>(FallbackGravity.Z);
        }

        // Apply linear damping and accumulated gravity velocity change (a * dt)
        Vector3Wide.Scale(accumulatedAccel, dt, out var velocityDelta);
        velocity.Linear = velocity.Linear * _linearDampingDt + velocityDelta;
        velocity.Angular = velocity.Angular * _angularDampingDt;
    }

    /// <summary>Gravity acceleration at <paramref name="position"/>, the same field the integrator applies.</summary>
    public readonly Vector3 GravityAt(Vector3 position)
    {
        if (ActivePlanetCount <= 0) return FallbackGravity;
        Vector3 sum = Vector3.Zero;
        for (int p = 0; p < ActivePlanetCount; p++)
        {
            Vector3 d = Planets[p].Center - position;
            float len = d.Length();
            if (len > 1e-4f) sum += d / len * Planets[p].GravitationalParameter;
        }
        return sum;
    }
}
