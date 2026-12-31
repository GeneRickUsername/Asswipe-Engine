using System.Numerics;

namespace Asswipe.Shared.Components.Furniture;

/// <summary>Something one character can sit on (<c>- type: Chair</c>). Its front is +Z and its origin is on the floor. See ChairSystem.</summary>
public struct ChairComponent : IComponent
{
    /// <summary>The top of the seat, where the hips go, in the chair's space (m).</summary>
    public Vector3 Seat = new(0f, 0.46f, 0f);
    /// <summary>The box a click must hit: its full size and its middle, in the chair's space (m).</summary>
    public Vector3 Size = new(0.5f, 0.95f, 0.52f), Center = new(0f, 0.475f, 0f);
    /// <summary>The box nothing walks or falls through, up to the seat. No size, no box.</summary>
    public Vector3 SolidSize = new(0.5f, 0.46f, 0.52f), SolidCenter = new(0f, 0.23f, 0f);
    /// <summary>How near (m) the middle of a body must be to the seat to sit down.</summary>
    public float Reach = 1.6f;
    /// <summary>It has a belt: whoever is knocked out or killed in it stays in. Without one they fall out.</summary>
    public bool Buckle = false;
    /// <summary>How long sitting down takes (s).</summary>
    public float SitTime = 0.6f;

    public ChairComponent() { }
}
