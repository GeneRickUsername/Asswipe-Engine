using System.Numerics;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Gravity;

/// <summary>Which way is up for a body. It turns toward the local up at a limited speed, and stays as it is where nothing pulls.</summary>
[NotReplicated]
public struct BodyUpComponent : IComponent
{
    public Vector3 Up;
}
