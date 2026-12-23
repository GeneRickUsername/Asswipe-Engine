using System.Numerics;

namespace Asswipe.Shared.Components.Movement;

/// <summary>On a body that floats (<see cref="MovementMode.Float"/>).</summary>
public struct FloatingComponent : IComponent
{
    /// <summary>How it tumbles about its center of mass (radians a second, along world axes).</summary>
    public Vector3 Spin;
}
