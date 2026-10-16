using System.Numerics;

namespace Asswipe.Shared.Physics;

public struct PlanetGravityData
{
    public Vector3 Center;
    public float GravitationalParameter; // G * Mass (e.g., 9.81f * radius^2)
    public float MaxRadius;              // Radius of influence cutoff
}
