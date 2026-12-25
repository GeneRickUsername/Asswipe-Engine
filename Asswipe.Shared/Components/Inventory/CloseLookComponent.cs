using System.Numerics;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>
/// On an item (<c>- type: CloseLook</c>): whoever has it in hand can bring it up to their eyes and see it in first person.
/// Unturned, its +Z faces the eyes and its +Y is up. Lengths are in metres.
/// </summary>
public struct CloseLookComponent : IComponent
{
    /// <summary>How wide and high it is as the eyes see it. The view closes in until just that fits.</summary>
    public Vector2 Size = new(0.15f, 0.15f);
    /// <summary>How far from the eyes it is held.</summary>
    public float Distance = 0.3f;
    /// <summary>How it is turned for that (degrees about X, Y and Z).</summary>
    public Vector3 TurnDegrees;
    /// <summary>How much further down than usual the eyes look at it (degrees).</summary>
    public float TiltDegrees;
    /// <summary>The point of it that comes to the middle of the view, in its own space.</summary>
    public Vector3 Center;
    /// <summary>Where the hand has it, from that point, as the eyes see it: right, up, toward them.</summary>
    public Vector3 Hand = new(0f, -0.1f, -0.03f);
    /// <summary>How near the cursor has to pass to one of its parts or its magazine well to take it (weapons).</summary>
    public float SocketRadius = 0.05f;

    public CloseLookComponent() { }
}
