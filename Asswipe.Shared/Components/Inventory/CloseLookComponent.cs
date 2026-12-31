using System.Numerics;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>
/// On an item (<c>- type: CloseLook</c>): how whoever has it in hand brings it up to their eyes, to see it in first person. Items without it
/// get one from their size.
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

    /// <summary>The same look for the left hand, as in a mirror.</summary>
    public readonly CloseLookComponent Mirrored() => this with
    {
        TurnDegrees = TurnDegrees * new Vector3(1f, -1f, -1f), Center = Center * new Vector3(-1f, 1f, 1f), Hand = Hand * new Vector3(-1f, 1f, 1f)
    };
}
