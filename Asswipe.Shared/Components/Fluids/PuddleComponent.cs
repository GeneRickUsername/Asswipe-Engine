using System.Numerics;

namespace Asswipe.Shared.Components.Fluids;

/// <summary>
/// A puddle of fluid lying on the ground. What it holds is the entity's <see cref="Body.FluidContainersComponent"/> (one
/// live container, <see cref="Container"/>), so its fluids react like any other container's (FluidSystem). PuddleSystem
/// grows it from the drops that land in it, spreads it out to the size its volume covers, and merges puddles that touch.
/// </summary>
public struct PuddleComponent : IComponent
{
    public const string Container = "Puddle";

    /// <summary>World centre on the ground.</summary>
    public Vector3 Center;
    /// <summary>Radius it covers now (m): it spreads toward <see cref="TargetRadius"/> over time.</summary>
    public float Radius;
    /// <summary>Radius its volume covers at the fluid film's thickness.</summary>
    public float TargetRadius;
    /// <summary>Where it reads the noise that shapes its edge (each puddle has its own outline).</summary>
    public Vector2 Seed;
    /// <summary>Mixed colour of its fluids (by volume share), updated as they change.</summary>
    public Vector4 Color;
    /// <summary>Seconds since it was made.</summary>
    public float Age;
}
