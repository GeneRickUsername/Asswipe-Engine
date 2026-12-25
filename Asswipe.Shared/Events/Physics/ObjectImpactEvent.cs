using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Physics;

/// <summary>What a loose thing ran into.</summary>
public enum ImpactAgainst
{
    /// <summary>The ground, a wall: whatever stands still at the point.</summary>
    World,
    /// <summary>Another loose thing.</summary>
    Object,
    /// <summary>Someone.</summary>
    Body,
}

/// <summary>Raised on a loose thing when it hits something. Only clients simulate those, so only they raise it.</summary>
/// <param name="Other">The other loose thing, or none.</param>
/// <param name="Normal">Out of what it hit.</param>
/// <param name="Speed">The speed it lost (m/s).</param>
/// <param name="Mass">What it weighs (kg).</param>
public record struct ObjectImpactEvent(ImpactAgainst Against, Entity Other, Vector3D<double> Point, Vector3 Normal, float Speed, float Mass);

/// <summary>Raised on an item that was dropped when it comes to lie.</summary>
/// <param name="Up">Out of what it lies on.</param>
/// <param name="Speed">How fast it fell (m/s).</param>
public record struct ItemLandedEvent(Vector3 Up, float Speed);

/// <summary>Broadcast when a thrown weapon hits the world instead of someone. It isn't an entity in flight.</summary>
/// <param name="Normal">Out of what it hit.</param>
public record struct ThrownStruckWorldEvent(Vector3D<double> Point, Vector3 Normal, float Speed, float Mass);
