using System.Numerics;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Gravity;

/// <summary>Which way is up for a body. It turns toward the local up at a limited speed, and stays as it is where nothing pulls.</summary>
[NotReplicated]
public struct BodyUpComponent : IComponent
{
    public Vector3 Up;
    /// <summary>The part of its speed that a place that spins has given it since it left the ground (m/s). Steering in the air doesn't stop it.</summary>
    public Vector3 Drift;
}
