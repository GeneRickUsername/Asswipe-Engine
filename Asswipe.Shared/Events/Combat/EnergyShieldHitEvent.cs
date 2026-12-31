using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Combat;

/// <summary>
/// Raised whenever a Halo-style <see cref="Asswipe.Shared.Components.Combat.EnergyShieldComponent"/> intercepts
/// (or breaks from) an incoming hit.
/// </summary>
public struct EnergyShieldHitEvent
{
    public Entity Target;
    public Vector3D<double> Point;
    public Vector3 Normal;
    public float Absorbed;
    public float Remaining;
    public bool Broke;

    public EnergyShieldHitEvent(Entity target, Vector3D<double> point, Vector3 normal, float absorbed, float remaining, bool broke)
    {
        Target = target;
        Point = point;
        Normal = normal;
        Absorbed = absorbed;
        Remaining = remaining;
        Broke = broke;
    }
}
