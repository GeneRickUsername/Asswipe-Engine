using System.Numerics;

namespace Asswipe.Shared.Components.Furniture;

/// <summary>On a character that sits in a chair. ChairSystem adds and removes it, and the server decides online. Knocked out or dead
/// it stays in only if the chair has a belt (<see cref="ChairComponent.Buckle"/>).</summary>
public struct SeatedComponent : IComponent
{
    public Entity Chair;

    // Properties, not fields: each side keeps these for itself.
    /// <summary>How long it has been sitting (s), and where in the chair's space it began to sit down.</summary>
    public float Time { get; set; }
    public Vector3 From { get; set; }
    public Quaternion FromTurn { get; set; }
}
